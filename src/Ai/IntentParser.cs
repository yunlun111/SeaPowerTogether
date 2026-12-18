using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using SeaPower;

namespace SeaPowerTogether.Ai
{
    /// <summary>
    /// Free-text order parser / 自由文本指令解析（意图分类 + 槽位填充）.
    ///
    /// The domain is closed enough that a rule pass beats a language model: an
    /// order is a tuple of (units, mission, deployment, bearing, spacing, speed,
    /// weapons, emcon), each slot with a finite vocabulary. Anything the parser
    /// cannot place is reported, never guessed - a wrong guess moves ships.
    ///
    /// Multiple clauses separated by 分号/句号/然后 are parsed independently:
    ///   "021 051 在右侧构建防空网络 间距12；052 反潜 方位270"
    /// </summary>
    public static class IntentParser
    {
        public sealed class Intent
        {
            public readonly List<ObjectBase> Units = new List<ObjectBase>();
            public TaskKind Mission = TaskKind.None;
            public FormationDeploy.Pattern? Pattern;
            public float BearingDeg = 90f;
            public bool BearingExplicit;
            public float SpacingKm = 12f;
            public int? Telegraph;                       // 0..4 speed step
            public ObjectBase.WeaponStatus? Roe;         // Free / Tight / Hold
            public bool? Emcon;                          // true = radars silent
            public string Report = "";
            public string Error;
        }

        // ── vocabulary ──────────────────────────────────────────────────────

        private static readonly (string[] Words, TaskKind Kind, FormationDeploy.Pattern? Pattern)[] Missions =
        {
            (new[] { "防空网络", "防空网", "防空伞", "建起防空", "构建防空", "建立防空" }, TaskKind.AaPatrol, FormationDeploy.Pattern.AawNet),
            (new[] { "防空巡逻", "防空", "拦截空中", "对空" }, TaskKind.AaPatrol, null),
            (new[] { "反潜屏障", "反潜警戒线", "反潜线" }, TaskKind.AswPatrol, FormationDeploy.Pattern.AswBarrier),
            (new[] { "反潜巡逻", "反潜", "搜潜", "攻潜" }, TaskKind.AswPatrol, null),
            (new[] { "反舰突击", "反舰", "对海突击", "打水面" }, TaskKind.StrikeSurface, null),
            (new[] { "消灭", "歼灭", "击沉", "摧毁", "打击", "攻击", "干掉" }, TaskKind.StrikeSurface, null),
            (new[] { "对陆攻击", "对陆", "打岸", "岸上", "登陆点" }, TaskKind.StrikeLand, null),
            (new[] { "伴随护航", "护航", "掩护船队" }, TaskKind.Escort, FormationDeploy.Pattern.EscortGroup),
            (new[] { "封锁线", "封锁" }, TaskKind.Blockade, FormationDeploy.Pattern.BlockadeLine),
            (new[] { "巡逻", "巡弋" }, TaskKind.Patrol, null),
            (new[] { "侦察", "搜索", "识别", "发现", "查找", "查明" }, TaskKind.Recon, null),
            (new[] { "跟踪", "监视", "盯住" }, TaskKind.Shadow, null),
            (new[] { "拦截", "阻止", "挡住", "阻挡", "追击", "追赶" }, TaskKind.Intercept, null),
            (new[] { "返航", "回港", "归队" }, TaskKind.Rtb, null),
            (new[] { "撤离", "脱离", "撤退", "撤" }, TaskKind.Evade, null),
            (new[] { "会合", "集结", "集合", "靠拢", "归建", "收拢" }, TaskKind.Rally, null),
            (new[] { "待机", "驻守", "守住" }, TaskKind.Hold, null),
            (new[] { "警戒", "屏护", "掩护" }, TaskKind.Screen, null),
        };

        private static readonly (string[] Words, float Deg)[] Bearings =
        {
            (new[] { "正前", "前方", "正面", "北", "北面", "north" }, 0f),
            (new[] { "右前", "东北", "northeast" }, 45f),
            (new[] { "右侧", "右翼", "右舷", "东", "东面", "east" }, 90f),
            (new[] { "右后", "东南", "southeast" }, 135f),
            (new[] { "后方", "正后", "南", "南面", "south" }, 180f),
            (new[] { "左后", "西南", "southwest" }, 225f),
            (new[] { "左侧", "左翼", "左舷", "西", "西面", "west" }, 270f),
            (new[] { "左前", "西北", "northwest" }, 315f),
        };

        private static readonly (string[] Words, int Step)[] Speeds =
        {
            (new[] { "全速", "最高速", "最大速度", "最大战速" }, 4),
            (new[] { "高速", "加速" }, 3),
            (new[] { "巡航", "标准速度", "正常速度" }, 2),
            (new[] { "慢速", "低速", "减速" }, 1),
        };

        private static readonly (string[] Words, ObjectBase.WeaponStatus Status)[] Ros =
        {
            (new[] { "自由开火", "自由射击", "开火自由" }, ObjectBase.WeaponStatus.Free),
            (new[] { "禁止开火", "不开火", "停火", "武器管制" }, ObjectBase.WeaponStatus.Hold),
            (new[] { "自卫还击", "还击", "自卫" }, ObjectBase.WeaponStatus.Tight),
        };

        private static readonly Regex NumberDegrees = new Regex(@"(\d{1,3})\s*(?:度|°|deg)", RegexOptions.Compiled);
        private static readonly Regex BearingAfterWord = new Regex(@"(?:方位|航向|方向|角度)\s*[:：]?\s*(\d{1,3})", RegexOptions.Compiled);
        private static readonly Regex Spacing = new Regex(@"(?:间距|间隔|距离)\s*(\d{1,2})\s*(?:公里|km|千米)?", RegexOptions.Compiled);
        private static readonly Regex ThreeDigit = new Regex(@"\b(\d{2,4})\b", RegexOptions.Compiled);
        private static readonly Regex ClauseSplit = new Regex(@"[；;。]|然后|接着|并且|同时|以及", RegexOptions.Compiled);

        // ── parse ───────────────────────────────────────────────────────────

        /// <summary>Parse one or more clauses; each clause is independent.</summary>
        public static List<Intent> ParseAll(string text, TaskGroups.Group currentGroup, ObjectBase selected)
        {
            var result = new List<Intent>();
            if (string.IsNullOrWhiteSpace(text)) return result;

            foreach (var clause in ClauseSplit.Split(text))
            {
                if (string.IsNullOrWhiteSpace(clause)) continue;
                var intent = Parse(clause, currentGroup, selected);
                result.Add(intent);
            }
            return result;
        }

        public static Intent Parse(string text, TaskGroups.Group currentGroup, ObjectBase selected)
        {
            var intent = new Intent();
            if (string.IsNullOrWhiteSpace(text))
            {
                intent.Error = "输入为空";
                return intent;
            }

            string t = Normalize(text);
            var group = FindGroup(t, currentGroup);
            CollectUnits(t, group, selected, intent);

            foreach (var m in Missions)
            {
                bool hit = false;
                foreach (var w in m.Words)
                    if (t.Contains(w)) { intent.Mission = m.Kind; intent.Pattern = m.Pattern; hit = true; break; }
                if (hit) break;
            }

            var degWord = BearingAfterWord.Match(t);
            var deg = degWord.Success ? degWord : NumberDegrees.Match(t);
            if (deg.Success && int.TryParse(deg.Groups[1].Value, out int parsed) && parsed >= 0 && parsed < 360)
            {
                intent.BearingDeg = parsed;
                intent.BearingExplicit = true;
            }
            else
            {
                foreach (var b in Bearings)
                    if (ContainsAny(t, b.Words)) { intent.BearingDeg = b.Deg; intent.BearingExplicit = true; break; }
            }

            var sp = Spacing.Match(t);
            if (sp.Success && int.TryParse(sp.Groups[1].Value, out int spacing) && spacing >= 2 && spacing <= 60)
                intent.SpacingKm = spacing;

            foreach (var s in Speeds)
                if (ContainsAny(t, s.Words)) { intent.Telegraph = s.Step; break; }

            foreach (var r in Ros)
                if (ContainsAny(t, r.Words)) { intent.Roe = r.Status; break; }

            if (ContainsAny(t, new[] { "无线电静默", "静默", "关闭雷达", "雷达关机" })) intent.Emcon = true;
            else if (ContainsAny(t, new[] { "开雷达", "雷达开机", "解除静默", "解除无线电静默" })) intent.Emcon = false;

            if (intent.Mission == TaskKind.AaPatrol && ContainsAny(t, new[] { "保护舰队", "掩护舰队", "护住舰队", "舰队防空", "保护编队" }))
                intent.Pattern = FormationDeploy.Pattern.AawNet;

            // a clause has to produce at least one action
            bool hasAction = intent.Mission != TaskKind.None || intent.Telegraph.HasValue
                             || intent.Roe.HasValue || intent.Emcon.HasValue;
            if (!hasAction)
                intent.Error = "没识别出动作（可写：防空网络 / 反潜屏障 / 反舰突击 / 护航 / 封锁 / 巡逻 / 侦察 / 跟踪 / 全速 / 禁止开火 / 无线电静默 / 返航 / 撤离）";
            else if (intent.Units.Count == 0)
                intent.Error = "没识别出单位（写舰名或编号，如 021、051；或先建编组）";

            intent.Report = BuildReport(intent);
            return intent;
        }

        private static void CollectUnits(string t, TaskGroups.Group group, ObjectBase selected, Intent intent)
        {
            bool everyone = ContainsAny(t, new[] { "全队", "所有", "全体", "全部", "整个编队", "整个任务组" });
            if (everyone)
            {
                if (group != null)
                {
                    intent.Units.AddRange(TaskGroups.Resolve(group));
                }
                else
                {
                    // no group yet: "the whole force" is the taskforce
                    var own = Globals._playerTaskforce;
                    if (own?.TaskforceObjects != null)
                        foreach (var u in own.TaskforceObjects)
                            if (u != null && !u.IsDestroyed) intent.Units.Add(u);
                }
                if (intent.Units.Count > 0) return;
            }

            var tf = Globals._playerTaskforce;
            if (tf?.TaskforceObjects != null)
            {
                foreach (var u in tf.TaskforceObjects)
                {
                    if (u == null || u.IsDestroyed) continue;
                    if (MentionsUnit(t, u)) intent.Units.Add(u);
                }
            }

            if (intent.Units.Count == 0 && selected != null) intent.Units.Add(selected);
        }

        private static bool MentionsUnit(string text, ObjectBase unit)
        {
            var name = unit.name ?? "";
            if (name.Length == 0) return false;
            if (text.Contains(name)) return true;

            // only a leading hull number counts: "021" must match "021-plan_...",
            // but a bare "21" appearing anywhere inside a type name must not
            foreach (Match m in ThreeDigit.Matches(text))
            {
                string num = m.Groups[1].Value;
                if (name.StartsWith(num, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        private static TaskGroups.Group FindGroup(string t, TaskGroups.Group current)
        {
            foreach (var g in TaskGroups.All)
            {
                if (string.IsNullOrEmpty(g.Name)) continue;
                if (t.IndexOf(g.Name, StringComparison.OrdinalIgnoreCase) >= 0) return g;
            }
            var m = Regex.Match(t, @"(?:tg|编组|编队)\s*[-_]?\s*(\d)");
            if (m.Success && int.TryParse(m.Groups[1].Value, out int idx))
            {
                var all = TaskGroups.All;
                if (idx >= 1 && idx <= all.Count) return all[idx - 1];
            }
            return current;
        }

        private static string BuildReport(Intent i)
        {
            var names = new List<string>();
            foreach (var u in i.Units) names.Add(u.name);
            string action = i.Pattern.HasValue ? FormationDeploy.PatternName(i.Pattern.Value) : i.Mission.ToString();
            if (i.Telegraph.HasValue) action += " 速度" + i.Telegraph.Value;
            if (i.Roe.HasValue) action += " " + i.Roe.Value;
            if (i.Emcon.HasValue) action += i.Emcon.Value ? " 静默" : " 开雷达";
            return "识别: " + string.Join(", ", names) + " | " + action + " | 方位 " + i.BearingDeg.ToString("0") + "° | 间距 " + i.SpacingKm.ToString("0") + "km";
        }

        // ── apply ───────────────────────────────────────────────────────────

        /// <summary>
        /// Execute one parsed intent. Chart missions run through the normal
        /// submission path (so a guest forwards them); hull-level settings are
        /// applied directly on the machine that owns the simulation.
        /// </summary>
        public static int Apply(Intent intent)
        {
            if (intent == null || intent.Units.Count == 0) return 0;

            bool authoritative = Plugin.Instance.Net.IsHost || !Plugin.Instance.Net.IsRunning;
            int acted = 0;

            foreach (var u in intent.Units)
            {
                if (u == null || u.IsDestroyed) continue;

                if (intent.Telegraph.HasValue && authoritative)
                {
                    try { u.setTelegraph(intent.Telegraph.Value); acted++; } catch { }
                }
                if (intent.Roe.HasValue && authoritative)
                {
                    try { u.SetWeaponStatus(intent.Roe.Value, true); acted++; } catch { }
                }
                if (intent.Emcon.HasValue && authoritative)
                {
                    try { u.setEMCON(intent.Emcon.Value, true); acted++; } catch { }
                }
            }

            if (intent.Pattern.HasValue)
            {
                var center = intent.Units[0]._geoPosition;
                switch (intent.Pattern.Value)
                {
                    case FormationDeploy.Pattern.AswBarrier:
                        FormationDeploy.AswBarrier(null, intent.Units, center, intent.BearingDeg, intent.SpacingKm);
                        break;
                    case FormationDeploy.Pattern.BlockadeLine:
                        FormationDeploy.BlockadeLine(null, intent.Units, center, intent.BearingDeg, intent.SpacingKm);
                        break;
                    case FormationDeploy.Pattern.EscortGroup:
                        FormationDeploy.EscortGroup(intent.Units, intent.Units[0]);
                        break;
                    default:
                        FormationDeploy.AawNet(null, intent.Units, center, intent.BearingDeg, intent.SpacingKm);
                        break;
                }
                acted++;
            }
            else if (intent.Mission != TaskKind.None)
            {
                foreach (var u in intent.Units)
                    CommanderKeys.SubmitAt(intent.Mission, u, null, u._geoPosition, intent.SpacingKm, 0f, intent.BearingDeg);
                acted++;
            }

            return acted;
        }

        // ── helpers ─────────────────────────────────────────────────────────

        private static string Normalize(string s)
        {
            var sb = new System.Text.StringBuilder(s.Length);
            foreach (char ch in s)
            {
                if (ch == '，' || ch == '、' || ch == ',' || ch == ';' || ch == '；') { sb.Append(' '); continue; }
                if (ch == '　') { sb.Append(' '); continue; }
                if (char.IsWhiteSpace(ch)) { sb.Append(' '); continue; }
                sb.Append(ch);
            }
            return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
        }

        private static bool ContainsAny(string text, string[] words)
        {
            foreach (var w in words) if (text.Contains(w)) return true;
            return false;
        }
    }
}
