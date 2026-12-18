using System;
using System.Collections.Generic;
using SeaPower;

namespace SeaPowerTogether.Ai
{
    /// <summary>
    /// The adjutant / 副官.
    ///
    /// A quiet second seat on the bridge: it reads the same picture the player
    /// does (objectives, contacts, unit state, tasking) and offers a short list of
    /// course corrections, plus the historical decision the scenario is modelled
    /// on. It does not act on its own - every suggestion is a button the player
    /// still has to press.
    ///
    /// Design borrowed from the mission-analysis step of the MDMP cycle: state what
    /// the order asks for, state what the force is actually doing, name the gap.
    /// </summary>
    public static class Adjutant
    {
        public sealed class Advice
        {
            public string Text = "";
            public TaskKind? Action;
            public int Priority;      // 1 = urgent, 3 = informational
            public string Tag = "";
            /// <summary>Set when the advice concerns one hull (damage control), not the fleet.</summary>
            public ObjectBase Unit;
        }

        // ── historical notes / 历史决断 ──────────────────────────────────────

        private static readonly (string[] Match, string Note)[] History =
        {
            (new[] { "paracels", "西沙", "clash in the paracels" },
             "1974 西沙海战：我方 6604 猎潜艇与扫雷舰吨位小、火炮近，南越驱逐舰炮大射程远。" +
             "历史决断是贴身近战、集中火力先打指挥舰，绝不与其远程对射。先守'不主动开火'，遭攻击后立即反击。"),
            (new[] { "中建岛", "zhongjian" },
             "1979 中建岛：守岛部队以近战火力伏击越方运输船，强调'放近打、突然打'，不在远距离暴露火力。"),
            (new[] { "无声", "silent spear" },
             "隐蔽接敌的想定：先以侦察/被动传感器建立接触，保持 EMCON 静默，确认目标性质后再选择交战时机。"),
            (new[] { "sulu", "苏禄" },
             "突围想定：编队整体机动优先于单舰交战，保持队形与航速，避免被逐个击破。"),
        };

        public static string HistoricalNote()
        {
            string mission = "";
            try
            {
                if (Singleton<SceneCreator>.InstanceExists(false))
                    mission = Singleton<SceneCreator>.Instance.CurrentMissionName ?? "";
            }
            catch { }
            string path = "";
            try { path = Globals.currentMissionFilePath ?? ""; } catch { }

            string haystack = (mission + " " + path).ToLowerInvariant();
            foreach (var h in History)
                foreach (var m in h.Match)
                    if (haystack.Contains(m.ToLowerInvariant())) return h.Note;
            return "";
        }

        // ── live advice / 动态建议 ──────────────────────────────────────────

        public static List<Advice> Evaluate()
        {
            var list = new List<Advice>();
            var objectives = MissionObjectives.Read();
            var tf = Globals._playerTaskforce;
            if (tf?.TaskforceObjects == null) return list;

            var units = new List<ObjectBase>();
            foreach (var u in tf.TaskforceObjects)
                if (u != null && !u.IsDestroyed) units.Add(u);
            if (units.Count == 0) return list;

            // 0. BEFORE contact: a strung-out force concentrates first. If this fires it
            // is the only advice, otherwise a strike order would send the dispersed
            // group into action piecemeal (which is exactly how the first game went).
            if (!HasContact() && units.Count >= 2)
            {
                float spread = 0f;
                for (int i = 0; i < units.Count; i++)
                    for (int j = i + 1; j < units.Count; j++)
                    {
                        float d = AiCommander.DistanceKm(units[i]._geoPosition, units[j]._geoPosition);
                        if (d > spread) spread = d;
                    }
                if (spread > 50f && !HasTask(TaskKind.Rally))
                {
                    return new List<Advice>
                    {
                        new Advice { Priority = 0, Tag = "编队", Text = "编队分散 " + spread.ToString("0") + "km 且尚未接敌，先会合再出击", Action = TaskKind.Rally },
                    };
                }
            }

            // 1. an unfinished "destroy" objective with nothing tasked to do it
            bool wantsStrike = false, wantsRecon = false;
            foreach (var o in objectives)
            {
                if (o.Completed || o.Failed) continue;
                var k = MissionObjectives.SuggestTask(o.Text);
                if (k == TaskKind.StrikeSurface) wantsStrike = true;
                else if (k == TaskKind.Recon) wantsRecon = true;

            }

            if (wantsStrike && !HasTask(TaskKind.StrikeSurface) && !HasTask(TaskKind.Intercept))
                list.Add(new Advice { Priority = 1, Tag = "目标", Text = "目标要求消灭敌军，但全队没有攻击任务", Action = TaskKind.StrikeSurface });
            if (wantsRecon && !HasTask(TaskKind.Recon) && !HasTask(TaskKind.Shadow))
                list.Add(new Advice { Priority = 2, Tag = "侦察", Text = "尚未安排侦察/search，敌情不明", Action = TaskKind.Recon });

            // 2. contacts
            bool anyContact = HasContact();
            if (!anyContact && !HasTask(TaskKind.Recon))
                list.Add(new Advice { Priority = 2, Tag = "情报", Text = "图上没有敌方接触，先展开侦察再谈交战", Action = TaskKind.Recon });

            // 3. damage
            foreach (var u in units)
            {
                float dmg = u._overallDamage;
                if (dmg > 40f && !HasTaskFor(u, TaskKind.Evade) && !HasTaskFor(u, TaskKind.Rtb))
                    list.Add(new Advice { Priority = 1, Tag = "损管", Text = u.name + " 受损 " + dmg.ToString("0") + "%，建议脱离", Action = TaskKind.Evade, Unit = u });
                if (list.Count > 6) break;
            }

            // 4. formation dispersion
            if (units.Count >= 2)
            {
                float max = 0f;
                for (int i = 0; i < units.Count; i++)
                    for (int j = i + 1; j < units.Count; j++)
                    {
                        float d = AiCommander.DistanceKm(units[i]._geoPosition, units[j]._geoPosition);
                        if (d > max) max = d;
                    }
                if (max > 90f && !HasTask(TaskKind.Rally) && !HasTask(TaskKind.StrikeSurface) && !HasTask(TaskKind.Intercept))
                    list.Add(new Advice { Priority = 3, Tag = "编队", Text = "编队分散 " + max.ToString("0") + "km，建议会合", Action = TaskKind.Rally });
            }

            // 4b. area objective: a patrol or recon zone with the enemy inside it is no
            // longer a patrol, it is a contact that needs a decision.
            try
            {
                foreach (var job in AiCommander.All)
                {
                    if (job.Kind != TaskKind.Patrol && job.Kind != TaskKind.Recon) continue;
                    if (Math.Abs(job.Center._latitude) < 0.0001) continue;

                    var enemy = AiCommander.FindNearestContact(null, 400f);
                    if (enemy == null) continue;
                    if (AiCommander.DistanceKm(enemy._geoPosition, job.Center) > job.RadiusKm) continue;

                    list.Add(new Advice
                    {
                        Priority = 1,
                        Tag = "区域",
                        Text = "巡逻区内有敌方活动，建议转为打击",
                        Action = TaskKind.StrikeSurface,
                    });
                    break;
                }
            }
            catch { }

            // 5. no tasking at all
            if (!HasAnyTask() && units.Count > 0)
                list.Add(new Advice { Priority = 2, Tag = "指挥", Text = "全队无任务，建议先安排巡逻或按目标部署", Action = TaskKind.Patrol });

            list.Sort((a, b) => a.Priority.CompareTo(b.Priority));
            return list;
        }

        // ── helpers ─────────────────────────────────────────────────────────

        private static bool HasAnyTask()
        {
            foreach (var _ in AiCommander.All) return true;
            return false;
        }

        private static bool HasTask(TaskKind kind)
        {
            foreach (var j in AiCommander.All) if (j.Kind == kind) return true;
            return false;
        }

        private static bool HasTaskFor(ObjectBase unit, TaskKind kind)
        {
            if (unit == null) return false;
            var j = AiCommander.GetJob(unit.UniqueID);
            return j != null && j.Kind == kind;
        }

        public static bool HasContact()
        {
            try
            {
                var pt = Globals._playerTaskforce?.PlottingTable;
                var map = pt?.LocalVehicles;
                if (map == null) return false;
                foreach (var kv in map)
                {
                    var ob = kv.Key;
                    if (ob == null || ob.IsDestroyed) continue;
                    if (ob._taskforce != null && ob._taskforce.Side == Taskforce.TfType.Enemy) return true;
                }
            }
            catch { }
            return false;
        }
    }
}
