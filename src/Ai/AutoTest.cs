using System;
using System.Collections.Generic;
using System.IO;
using SeaPower;

namespace SeaPowerTogether.Ai
{
    /// <summary>
    /// Unattended campaign run / 无人值守通关测试.
    ///
    /// Cycle per scenario: load it -> autopilot takes the conn -> clock pinned at the
    /// measured ceiling -> wait for the mission to resolve -> append the outcome ->
    /// load the next one. Loading goes through MissionManager.DoLoad, so nobody has
    /// to click a menu.
    ///
    /// The harness only *runs* scenarios; it does not fix anything. Defeats land in
    /// spt-autotest.log with enough detail (time, ships left, damage) to act on, and
    /// the fixes are code changes made between runs.
    /// </summary>
    public static class AutoTest
    {
        private static bool _running;
        private static bool _waitingForLoad;
        private static bool _reported;
        // The first scenario must be chosen by the player: loading from the main
        // menu still trips UnitMetadataProvider in SceneCreator on 0.8.7. Once a
        // mission has run, the queue may chain the rest from inside the game.
        private static bool _everLoaded;
        private static bool _wasLoaded;
        private static float _startedAt;
        private static float _checkAccum;
        private static float _lastSpeedPush;
        private static float _loadRequestedAt;

        private static List<string> _queue;
        private static int _index;
        private static string _current;
        private static int _passed;
        private static int _failed;
        private static int _skipped;

        private static readonly string LogPath = Path.Combine(
            Path.GetDirectoryName(UnityEngine.Application.dataPath), "spt-autotest.log");

        /// <summary>Measured ceiling on 0.8.6: 50x keeps the simulation up (~487 ticks/s).</summary>
        private const float TargetCompression = 50f;

        /// <summary>Give a load request this long before giving up on it.</summary>
        private const float LoadTimeout = 240f;   // big NATO scenarios take a while at 50x preload
        // A mission whose victory conditions the bot never triggers would otherwise
        // wedge the whole queue on scenario one. Twenty minutes of wall time at 50x
        // is far more than any stock scenario needs.
        private const float MissionTimeout = 2700f;   // 45 min: long enough for a 90 km extraction, short enough that a stalemate does not eat the queue

        private static readonly string[] DefaultFolders = { "PLAN" };

        private static string[] Folders()
        {
            try
            {
                var cfg = Plugin.Instance?.CfgAutoTestFolders;
                if (cfg == null || string.IsNullOrWhiteSpace(cfg.Value)) return DefaultFolders;
                var parts = cfg.Value.Split(',');
                var list = new List<string>();
                foreach (var p in parts)
                {
                    var s = p.Trim();
                    if (s.Length > 0) list.Add(s);
                }
                return list.Count > 0 ? list.ToArray() : DefaultFolders;
            }
            catch { return DefaultFolders; }
        }

        private static float _diagAt;

        public static void Tick()
        {
            var plugin = Plugin.Instance;
            if (UnityEngine.Time.unscaledTime > _diagAt)
            {
                _diagAt = UnityEngine.Time.unscaledTime + 20f;
                try
                {
                    bool l = false;
                    try { l = Singleton<SceneCreator>.InstanceExists(false) && Singleton<SceneCreator>.Instance.IsLoadingDone; } catch { }
                    Plugin.AirDiag("[AutoTest] tick cfg=" + (plugin?.CfgAutoTest?.Value.ToString() ?? "null")
                        + " autoLoad=" + (plugin?.CfgAutoLoadMissions?.Value.ToString() ?? "null")
                        + " loaded=" + l + " running=" + _running + " waiting=" + _waitingForLoad
                        + " reported=" + _reported);
                }
                catch { }
            }
            if (plugin == null || plugin.CfgAutoTest == null || !plugin.CfgAutoTest.Value) return;
            if (plugin.Net.IsRunning && !plugin.Net.IsHost) return;

            float now = UnityEngine.Time.unscaledTime;

            bool loaded = false;
            try
            {
                loaded = Singleton<SceneCreator>.InstanceExists(false)
                    && Singleton<SceneCreator>.Instance.IsLoadingDone;
            }
            catch { }

            // ── a scenario just finished loading ────────────────────────────────
            if (loaded && !_wasLoaded)
            {
                _wasLoaded = true;
                _reported = false;
                _waitingForLoad = false;
                _running = true;
                _startedAt = now;

                if (!Autopilot.Enabled) Autopilot.Set(true);
                PushMaxSpeed();

                Write("剧本加载完成 → 托管接管 (" + MissionName() + ")");
                return;
            }
            if (!loaded) _wasLoaded = false;

            // ── wait for the mission to resolve ─────────────────────────────────
            if (_running && loaded && !_reported)
            {
                if (now - _startedAt > MissionTimeout)
                {
                    _reported = true;
                    _running = false;
                    _skipped++;
                    Write("任务超时，跳过 (" + MissionName() + ")");
                    return;
                }
                _checkAccum += UnityEngine.Time.unscaledDeltaTime;
                if (_checkAccum >= 1f)
                {
                    _checkAccum = 0f;
                    if (now - _lastSpeedPush > 30f) PushMaxSpeed();
                }

                int status = ReadMissionStatus();
                if (status != 0)
                {
                    _reported = true;
                    _running = false;
                    RecordOutcome(status);
                }
                return;
            }

            // ── between scenarios: request the next load ────────────────────────
            if (_reported)
            {
                if (!_waitingForLoad) RequestNext();
                else if (now - _loadRequestedAt > LoadTimeout)
                {
                    _skipped++;
                    Write("加载超时，跳过 " + Path.GetFileName(_current ?? "?"));
                    _waitingForLoad = false;
                }
                return;
            }

            // Kick off the queue when enabled. MissionLoader now primes
            // UnitMetadataProvider first, which is what the menu path does before
            // DoLoad; without it every unit lookup throws.
            if (!loaded && !_running && !_waitingForLoad) RequestNext();


        }

        private static void RequestNext()
        {
            // Manual mode: the player picks the scenario, the harness only watches it.
            // Building a queue here just to skip every entry would spam the log.
            bool autoLoad = false;
            try { autoLoad = Plugin.Instance != null && Plugin.Instance.CfgAutoLoadMissions != null && Plugin.Instance.CfgAutoLoadMissions.Value; }
            catch { }
            if (!autoLoad) return;

            // The provider is only created once the game finishes booting into the
            // menu scene; loading before that throws in SceneCreator.GetSOP. Poll
            // until UnitData is populated instead of firing the first load at t=0.
            try
            {
                var umR = Singleton<UnitMetadataProvider>.InstanceExists(false)
                    ? Singleton<UnitMetadataProvider>.Instance : null;
                int nR = -1;
                try { nR = umR?.UnitData?.Count ?? -1; } catch { }
                if (nR <= 0)
                {
                    _waitingForLoad = false;
                    return;
                }
            }
            catch { return; }

            if (_queue == null)
            {
                _queue = MissionLoader.Enumerate(Folders());
                Write("队列 " + _queue.Count + " 个剧本，目录: " + string.Join(",", Folders()));

                // Resume where the previous run stopped: the queue index is static, so
                // without this every restart re-tests the same first scenario and the
                // later ones are never reached at all.
                try
                {
                    string qfR = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "spt-queue.txt");
                    if (System.IO.File.Exists(qfR))
                    {
                        int restored;
                        if (int.TryParse(System.IO.File.ReadAllText(qfR).Trim(), out restored) && restored > 0)
                        {
                            _index = restored;
                            Write("恢复队列进度 → 第 " + (restored + 1) + " 个");
                        }
                    }
                }
                catch { }
            }

            if (_index >= _queue.Count)
            {
                Write("全部完成: 胜 " + _passed + " 负 " + _failed + " 跳过 " + _skipped);
                _running = false;
                return;
            }

            _current = _queue[_index++];
                try
                {
                    string qfW = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "spt-queue.txt");
                    System.IO.File.WriteAllText(qfW, _index.ToString());
                }
                catch { }
            _waitingForLoad = true;
            _loadRequestedAt = UnityEngine.Time.unscaledTime;
            _reported = false;

            if (!DebugTools.LoadMissionForQueue(_current))
            {
                _skipped++;
                _waitingForLoad = false;
                Write("无法加载，跳过 " + Path.GetFileName(_current));
            }
        }

        private static void RecordOutcome(int status)
        {
            string verdict = status == 1 ? "VICTORY" : status == 2 ? "DEFEAT" : "status=" + status;
            if (status == 1) _passed++; else _failed++;

            float minutes = (UnityEngine.Time.unscaledTime - _startedAt) / 60f;
            int own = CountOwn();
            float damage = AverageDamage();

            Write(string.Format("{0}  {1}  {2:0.0} min  剩 {3} 艘  均损 {4:0}%  [总 胜{5}/负{6}]",
                MissionName(), verdict, minutes, own, damage, _passed, _failed));

            try { Plugin.Instance.Hud.Log("[测试] " + MissionName() + " → " + verdict); } catch { }
        }

        private static void PushMaxSpeed()
        {
            _lastSpeedPush = UnityEngine.Time.unscaledTime;
            try
            {
                Time.CompressionFloor.Target = TargetCompression;
                GameTime.SetTimeCompression(TargetCompression);
                Plugin.Log.LogInfo("[AutoTest] 时间倍率 " + GameTime.TimeCompression.ToString("0.##") + "x");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[AutoTest] 设置倍率失败: " + e.Message); }
        }

        private static int ReadMissionStatus()
        {
            try
            {
                var mm = Singleton<MissionManager>.InstanceExists(false)
                    ? Singleton<MissionManager>.Instance : null;
                if (mm == null) return 0;

                var f = mm.GetType().GetField("_missionStatus",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic
                    | System.Reflection.BindingFlags.Public);
                if (f == null) return 0;
                return Convert.ToInt32(f.GetValue(mm));
            }
            catch { return 0; }
        }

        private static string MissionName()
        {
            try { return Singleton<SceneCreator>.Instance.CurrentMissionName ?? "?"; }
            catch { return "?"; }
        }

        private static int CountOwn()
        {
            var tf = Globals._playerTaskforce;
            if (tf?.TaskforceObjects == null) return 0;
            int n = 0;
            foreach (var u in tf.TaskforceObjects) if (u != null && !u.IsDestroyed) n++;
            return n;
        }

        private static float AverageDamage()
        {
            var tf = Globals._playerTaskforce;
            if (tf?.TaskforceObjects == null) return 0f;
            float dmg = 0f;
            int n = 0;
            foreach (var u in tf.TaskforceObjects)
            {
                if (u == null || u.IsDestroyed) continue;
                dmg += u._overallDamage;
                n++;
            }
            return n > 0 ? dmg / n : 0f;
        }

        private static void Write(string line)
        {
            try
            {
                File.AppendAllText(LogPath,
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + line + System.Environment.NewLine);
            }
            catch { }
            try { Plugin.Log.LogInfo("[AutoTest] " + line); } catch { }
        }
    }
}