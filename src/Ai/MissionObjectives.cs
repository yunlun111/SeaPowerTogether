using System.Collections.Generic;
using SeaPower;

namespace SeaPowerTogether.Ai
{
    /// <summary>
    /// Mission objectives as the game itself tracks them / 剧本任务目标.
    ///
    /// Sea Power keeps `MissionManager.Objectives` with a text line and a status
    /// per objective, so the overlay can show what the scenario actually asks for
    /// instead of making the player re-read the briefing. Each objective also gets
    /// a suggested task, which is what "按目标部署" turns into a fleet order.
    /// </summary>
    public static class MissionObjectives
    {
        public sealed class Objective
        {
            public string Text = "";
            public bool Completed;
            public bool Failed;
            public bool Canceled;

            public string State => Completed ? "完成" : Canceled ? "取消" : Failed ? "失败" : "进行中";
            public string Glyph => Completed ? "✔" : Canceled ? "–" : Failed ? "✘" : "·";
        }

        public static List<Objective> Read()
        {
            var list = new List<Objective>();
            try
            {
                var mm = Singleton<MissionManager>.InstanceExists(false) ? Singleton<MissionManager>.Instance : null;
                if (mm?.Objectives == null) return list;

                foreach (var o in mm.Objectives)
                {
                    if (o == null) continue;
                    list.Add(new Objective
                    {
                        Text = o.Text ?? "",
                        Completed = o._isCompleted,
                        Failed = o._isFailed,
                        Canceled = o._isCanceled,
                    });
                }
            }
            catch { }
            return list;
        }

        /// <summary>
        /// Best-fit task for an objective line. Deliberately conservative: an
        /// objective it cannot place returns null and the panel just shows the text.
        /// </summary>
        public static TaskKind? SuggestTask(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            string t = text.ToLowerInvariant();

            if (Has(t, "击沉", "消灭", "摧毁", "歼灭", "destroy", "sink", "eliminate")) return TaskKind.StrikeSurface;
            if (Has(t, "识别", "侦察", "搜索", "发现", "查明", "locate", "identify", "recon")) return TaskKind.Recon;
            if (Has(t, "封锁", "blockade")) return TaskKind.Blockade;
            if (Has(t, "护航", "保护", "掩护", "驱离", "escort", "protect", "screen")) return TaskKind.Screen;
            if (Has(t, "跟踪", "监视", "shadow", "track")) return TaskKind.Shadow;
            if (Has(t, "撤离", "脱离", "withdraw", "disengage")) return TaskKind.Evade;
            if (Has(t, "生存", "存活", "至少一艘", "survive")) return TaskKind.Evade;
            return null;
        }

        private static bool Has(string text, params string[] words)
        {
            foreach (var w in words) if (text.Contains(w)) return true;
            return false;
        }
    }
}
