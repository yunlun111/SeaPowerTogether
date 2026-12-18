using System;
using System.Collections.Generic;
using System.IO;
using SeaPower;

namespace SeaPowerTogether.Ai
{
    /// <summary>
    /// Loads a scenario without going through the menu / 程序化加载剧本.
    ///
    /// The game's own entry is MissionManager.DoLoad(), which reads
    /// Globals.currentMissionFilePath, rebuilds the load-action list, loads scene 2
    /// and lets SceneCreator.OnStart() run the mission coroutine. Nothing in that path
    /// touches the menu UI, so setting the path and calling DoLoad is the whole job.
    ///
    /// This is what makes the unattended run possible: the harness picks the next
    /// scenario itself instead of waiting for a human to click one.
    /// </summary>
    public static class MissionLoader
    {
        /// <summary>StreamingAssets/original/missions inside the game install.</summary>
        public static string ScenarioRoot
        {
            get
            {
                try
                {
                    var data = UnityEngine.Application.dataPath;          // .../Sea Power_Data
                    var root = Path.GetDirectoryName(data);
                    return Path.Combine(root, "Sea Power_Data", "StreamingAssets", "original", "missions");
                }
                catch { return ""; }
            }
        }

        /// <summary>
        /// Scenario .ini files under the given category folders, sorted so a run is
        /// reproducible. Folder names match the game's own: "PLAN", "NATO",
        /// "Warsaw Pact", "Other", "Campaign Scenarios", "JMSDF".
        /// </summary>
        public static List<string> Enumerate(IEnumerable<string> folders)
        {
            var list = new List<string>();
            var root = ScenarioRoot;
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return list;

            foreach (var folder in folders)
            {
                if (string.IsNullOrEmpty(folder)) continue;
                var dir = Path.Combine(root, folder);
                if (!Directory.Exists(dir)) continue;

                foreach (var ini in Directory.GetFiles(dir, "*.ini", SearchOption.AllDirectories))
                {
                    var name = Path.GetFileName(ini);
                    if (name.StartsWith("_info", StringComparison.OrdinalIgnoreCase)) continue;
                    list.Add(ini);
                }
            }

            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }

        /// <summary>Load one scenario. Returns false when the game refuses.</summary>
        public static bool Load(string iniPath)
        {
            if (string.IsNullOrEmpty(iniPath) || !File.Exists(iniPath))
            {
                Plugin.Log.LogWarning("[Load] 剧本不存在: " + iniPath);
                return false;
            }

            try
            {
                // The game's menu path runs Session.OnStart() first, which fills in the
                // unit-file lookup tables (and more) that SceneCreator needs while
                // parsing the mission. Loading straight from DoLoad leaves those null and
                // blows up in CheckIfFileExists -> GetSOP. So run the same entry point,
                // and only fall back to the bare path when the session refuses.
                var session = global::SeaPower.Singleton<global::SeaPower.Session>.InstanceExists(false)
                    ? global::SeaPower.Singleton<global::SeaPower.Session>.Instance : null;
                if (session != null)
                {
                    try
                    {
                        session.StandaloneMissionFilePath = iniPath;
                        session.OnStart(SessionMode.Standalone);
                    }
                    catch (Exception e)
                    {
                        Plugin.Log.LogWarning("[Load] Session.OnStart 失败: " + e.Message);
                    }
                }

                Globals.OpenMission(iniPath);
                MissionManager.DoLoad();
                Plugin.Log.LogInfo("[Load] 加载 " + Path.GetFileName(iniPath));
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[Load] 失败 " + iniPath + ": " + e.Message);
                return false;
            }
        }
    }
}
