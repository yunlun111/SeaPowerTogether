using System;
using System.Collections.Generic;
using System.IO;
using SeaPower;
using UnityEngine;

namespace SeaPowerTogether
{
    /// <summary>
    /// Development-only helpers. F7 loads a mission straight from the local
    /// mission tree so a two-instance test does not need someone clicking
    /// through the menu, and F6 dumps a one-line summary of the world state
    /// into the BepInEx log.
    /// </summary>
    public static class DebugTools
    {
        public static string LastLoaded = "";

        public static string ResolveMission(string relative)
        {
            // The game resolves mission files through FileManager (see
            // MainMenuView.ButtonEncyclopedia_Click), so prefer that over string
            // surgery on streamingAssetsPath.
            try
            {
                var fm = Singleton<FileManager>.InstanceExists(false) ? Singleton<FileManager>.Instance : null;
                if (fm != null)
                {
                    string mapped = fm.GetFile("missions/" + relative, LayerKind.All);
                    Plugin.Log.LogInfo("[Debug] FileManager.GetFile -> " + (mapped ?? "<null>"));
                    if (!string.IsNullOrEmpty(mapped) && File.Exists(mapped)) return mapped;
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[Debug] FileManager lookup failed: " + e.Message);
            }

            string root = Path.Combine(Application.streamingAssetsPath, "original", "missions");
            string path = Path.Combine(root, relative);
            return File.Exists(path) ? path : null;
        }

        /// <summary>
        /// Load a mission from the local tree.
        ///
        /// This mirrors what the game's own scenario menu does
        /// (ScenarioMenuViewModel.&lt;.ctor&gt;b__26_3): set Globals.currentMissionFilePath,
        /// then call DoLoad(null). The UnloadOldMission prelude is only added when a
        /// mission is already running - that is what MissionManager.UnloadMissionAndReload
        /// does, and only under SessionMode == 1. Prepending it while sitting in the main
        /// menu tears down the menu's background scene halfway through the load, which is
        /// what used to leave MainGameViewModel throwing in DM.drsWait with no
        /// ObjectsManager ever built.
        /// </summary>
        /// <summary>Queue entry point: accepts the absolute paths produced by</summary>
        /// <summary>MissionLoader.Enumerate and forwards the mission-relative part.</summary>
        public static bool LoadMissionForQueue(string absolutePath)
        {
            try
            {
                string root = Path.Combine(Application.streamingAssetsPath, "original", "missions");
                string rel = absolutePath;
                if (rel.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    rel = rel.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                LoadMission(rel);
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[Debug] queue load failed: " + e.Message);
                return false;
            }
        }

        public static void LoadMission(string relative)
        {
            string path = ResolveMission(relative);
            if (path == null)
            {
                Plugin.Log.LogWarning("[Debug] mission not found: " + relative);
                return;
            }

            // Without a populated UnitMetadataProvider every unit lookup throws inside
            // SceneCreator, so log the state before DoLoad instead of guessing later.
            try
            {
                var umD = Singleton<UnitMetadataProvider>.Instance;   // force-create: none exists in the menu scene
                if (umD == null)
                {
                    // Instance can still come back null (the auto-create path needs a
                    // scene object); build one so Start() runs and fills UnitData.
                    var goU = new UnityEngine.GameObject("SPT_UnitMetadata");
                    umD = goU.AddComponent<UnitMetadataProvider>();
                    Plugin.AirDiag("[Load] 手动创建 UnitMetadataProvider");
                }
                int nD = -1;
                try { nD = umD?.UnitData?.Count ?? -1; } catch { }
                Plugin.AirDiag("[Load] " + relative + " UnitData=" + nD);
                if (umD != null && nD <= 0)
                {
                    try { umD.EnsureStart(); } catch { }
                    int n2 = -1;
                    try { n2 = umD.UnitData?.Count ?? -1; } catch { }
                    Plugin.AirDiag("[Load] EnsureStart 后 UnitData=" + n2);
                }
            }
            catch { }

            LastLoaded = relative;
            Plugin.Log.LogInfo("[Debug] loading mission " + path);
            _resetAt = UnityEngine.Time.realtimeSinceStartup;
            _resetPhase = 1;            // wait for the old scene to go away
            _resetStableFrames = 0;
            Globals.OpenMission(path);
            IniHandler.invalidateCache();

            bool missionRunning = false;
            try
            {
                missionRunning = Singleton<SceneCreator>.InstanceExists(false)
                                 && Singleton<SceneCreator>.Instance.IsLoadingDone;
            }
            catch { }

            if (missionRunning)
            {
                Plugin.Log.LogInfo("[Debug] unloading the running mission first");
                MissionManager.DoLoad(new List<LoadAction>
                {
                    new LoadAction(99999, "UnloadOldMission", MissionManager.DoUnload(), 1),
                });
            }
            else
            {
                MissionManager.DoLoad(null);
            }
        }

        // ── 训练回路基准 / training-loop benchmark ────────────────────────────
        //
        // Two numbers decide whether this game can serve as an RL environment at all:
        // what one episode reset costs, and how much simulated time a wall second buys
        // at maximum compression. F5 resets the current mission and reports the wall
        // time; F4 runs 50x for ten wall seconds and reports the ratio.
        //
        // UnityEngine.Time is spelled out because inside namespace SeaPowerTogether the
        // bare name Time resolves to SeaPowerTogether.Time.

        private static float _resetAt = -1f;
        private static int _resetPhase;          // 0 idle, 1 waiting teardown, 2 waiting ready
        private static int _resetStableFrames;
        private static bool _benchActive;
        private static bool _probeActive;
        private static float _probeStartWall;
        private static float _probeNextSample;
        private static float _probeTarget;
        private static double _probeStartMission;
        private static long _probeStartTick;
        private static float _lastUnpause;
        private static int _unpauseCount;
        private static float _benchWall0;
        private static double _benchMission0;

        /// <summary>F5: reload the current mission and time the round trip.</summary>
        public static void ResetEpisode()
        {
            string target = string.IsNullOrEmpty(LastLoaded)
                ? "Intro/01 Red Sea Breakout 1988.ini"
                : LastLoaded;

            Plugin.Log.LogInfo("[Bench] episode reset -> " + target);
            LoadMission(target);
        }

        /// <summary>F4: 50x compression for ten wall seconds, report mission seconds gained.</summary>
        public static void SpeedBench()
        {
            try
            {
                if (GameTime.IsPaused()) GameTime.Pause(false);
                GameTime.SetTimeCompression(50f);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[Bench] could not set compression: " + e.Message);
                return;
            }

            _benchActive = true;
            _benchWall0 = UnityEngine.Time.realtimeSinceStartup;
            _benchMission0 = GameTime.missionElapsedTime;
            Plugin.Log.LogInfo("[Bench] 50x for 10s wall, mission t=" + _benchMission0.ToString("F1"));
        }

        /// <summary>
        /// F3: request an arbitrary compression and watch whether it sticks.
        ///
        /// GameTime.SetTimeCompression does not clamp to _maxTimeCompression - it only
        /// clamps UnityEngine timeScale to _physicsTimeScaleCap (10). So the stored value
        /// can be pushed past the top ladder index the menu allows; the open questions
        /// are whether anything pulls it back (SetMaxTimeCompression has several callers)
        /// and whether the simulation can keep up.
        /// </summary>
        public static void CompressionProbe(float target)
        {
            RaiseCompressionCap(target);
            // the game keeps writing its authored per-mission value (20 in these
            // scenarios) back through the property setter, so the only way to hold a
            // higher speed is to intercept that write. Scoped to the probe window.
            SeaPowerTogether.Time.CompressionFloor.Target = target;
            SeaPowerTogether.Time.CompressionFloor.TracePauses = true;
            SeaPowerTogether.Time.CompressionFloor.AutoUnpause = true;
            SeaPowerTogether.Time.CompressionFloor.ResetTrace();

            _probeTarget = target;
            _probeActive = true;
            _probeStartWall = UnityEngine.Time.realtimeSinceStartup;
            _probeNextSample = 0.5f;
            _probeStartMission = GameTime.missionElapsedTime;
            _probeStartTick = GameTime.simulationTick;

            if (GameTime.IsPaused()) GameTime.Pause(false);
            GameTime.SetTimeCompression(target);

            Plugin.Log.LogInfo("[Probe] requested tc=" + target.ToString("F0")
                + "  stored=" + GameTime.TimeCompression.ToString("F1")
                + "  unityTimeScale=" + UnityEngine.Time.timeScale.ToString("F2"));
        }

        /// <summary>
        /// Raise the ceiling the game keeps re-applying.
        ///
        /// A 100x request was accepted (stored=100) and then pulled back to 20 within
        /// half a second, so something calls SetMaxTimeCompression() continuously -
        /// that helper copies _maxTimeCompressionIndex into the current index. Setting
        /// the index (and the float it was derived from) is therefore the only way to
        /// hold a higher speed. Both are private statics on GameTime.
        /// </summary>
        private static void RaiseCompressionCap(float target)
        {
            try
            {
                var t = typeof(GameTime);
                const System.Reflection.BindingFlags F =
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;

                var fLadder = t.GetField("_timeScaleValues", F);
                var fIdx = t.GetField("_maxTimeCompressionIndex", F);
                var fMax = t.GetField("_maxTimeCompression", F);
                if (fLadder == null || fIdx == null)
                {
                    Plugin.Log.LogWarning("[Probe] compression cap fields not found");
                    return;
                }

                var ladder = (System.Collections.Generic.List<float>)fLadder.GetValue(null);
                int best = 0;
                for (int i = 0; i < ladder.Count; i++)
                    if (ladder[i] <= target + 0.001f) best = i;

                fIdx.SetValue(null, best);
                fMax?.SetValue(null, target);
                Plugin.Log.LogInfo("[Probe] cap raised: ladder[" + best + "]=" + ladder[best].ToString("F0")
                    + "x, asked " + target.ToString("F0") + "x");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[Probe] cap raise failed: " + e.Message);
            }
        }

        private static float _autoProbeAt = -1f;
        private static float[] _sweep;
        private static int _sweepIndex;
        private static float _sweepNextAt = -1f;

        /// <summary>Run the probe at several targets back to back, so one launch yields the whole curve.</summary>
        private static void BeginSweep()
        {
            _sweep = new[] { 50f, 100f, 200f };
            _sweepIndex = 0;
            _sweepNextAt = UnityEngine.Time.realtimeSinceStartup + 11f;
            CompressionProbe(_sweep[0]);
        }

        /// <summary>Called every frame from Plugin.Update.</summary>
        public static void Tick()
        {
            float now = UnityEngine.Time.realtimeSinceStartup;

            // mission popups pause the game for the player; a training run cannot afford
            // to sit there, so resume within a frame or two and count it.
            if (SeaPowerTogether.Time.CompressionFloor.AutoUnpause
                && now - _lastUnpause > 0.25f
                && GameTime.IsPaused())
            {
                _lastUnpause = now;
                _unpauseCount++;
                // UnPause, NOT Pause(false): the latter stops the clock (tc=0) and was
                // itself the thing keeping us paused.
                try { GameTime.UnPause(); } catch { }
            }

            // when a test mission was auto-loaded, do not wait for a key press: the
            // launch cycle is expensive enough that a human should only have to start
            // the game once for a measurement run.
            if (_autoProbeAt > 0f && now >= _autoProbeAt)
            {
                _autoProbeAt = -1f;
                BeginSweep();
            }

            if (_sweep != null && _sweepNextAt > 0f && now >= _sweepNextAt)
            {
                _sweepIndex++;
                if (_sweepIndex < _sweep.Length)
                {
                    _sweepNextAt = now + 11f;
                    CompressionProbe(_sweep[_sweepIndex]);
                }
                else
                {
                    _sweep = null;
                    _sweepNextAt = -1f;
                    Plugin.Log.LogInfo("[Probe] sweep finished");
                }
            }

            if (_probeActive)
            {
                float elapsed = now - _probeStartWall;
                if (elapsed >= _probeNextSample)
                {
                    _probeNextSample += 0.5f;
                    Plugin.Log.LogInfo("[Probe] t=" + elapsed.ToString("F1")
                        + "s stored=" + GameTime.TimeCompression.ToString("F1")
                        + " paused=" + GameTime.IsPaused()
                        + " mission=" + GameTime.missionElapsedTime.ToString("F0")
                        + " tick=" + GameTime.simulationTick);
                }
                if (elapsed >= 10f)
                {
                    _probeActive = false;
                    SeaPowerTogether.Time.CompressionFloor.Target = 0f;
                    SeaPowerTogether.Time.CompressionFloor.TracePauses = false;
                    SeaPowerTogether.Time.CompressionFloor.AutoUnpause = false;
                    double gained = GameTime.missionElapsedTime - _probeStartMission;
                    long ticks = GameTime.simulationTick - _probeStartTick;
                    // missionElapsedTime is the *clock*; simulationTick is how many sim
                    // steps actually ran. If the clock races while ticks crawl, the game
                    // is fast-forwarding time without simulating - useless for training.
                    Plugin.Log.LogInfo("[Probe] target=" + _probeTarget.ToString("F0")
                        + "x  clockRate=" + (gained / elapsed).ToString("F1") + "x"
                        + "  simTicks=" + ticks + "  ticksPerWallSec=" + (ticks / elapsed).ToString("F0")
                        + "  finalStored=" + GameTime.TimeCompression.ToString("F1"));
                }
            }

            if (_resetPhase != 0)
            {
                bool sceneGone, ready;
                try
                {
                    sceneGone = !Singleton<SceneCreator>.InstanceExists(false)
                                || !Singleton<SceneCreator>.Instance.IsLoadingDone;
                    ready = Singleton<SceneCreator>.InstanceExists(false)
                            && Singleton<SceneCreator>.Instance.IsLoadingDone
                            && Singleton<ObjectsManager>.InstanceExists(false);
                }
                catch { sceneGone = false; ready = false; }

                // Two phases on purpose: right after DoLoad the *old* mission's
                // singletons are still alive for many frames, so "is it ready" is true
                // before the load has even started - that is what made the first
                // version report a 0.1s reset. Wait for the teardown to be observed
                // first, then for the new mission to be up for two clean frames.
                if (_resetPhase == 1 && sceneGone) _resetPhase = 2;

                if (_resetPhase == 2)
                {
                    _resetStableFrames = ready ? _resetStableFrames + 1 : 0;
                    if (_resetStableFrames >= 2)
                    {
                        float took = now - _resetAt;
                        _resetStableFrames = 0;
                        _resetPhase = 0;
                        _resetAt = -1f;
                        Plugin.Log.LogInfo("[Bench] mission ready in " + took.ToString("F1") + "s");
                        if (Plugin.Instance != null && Plugin.Instance.CfgAutoLoadTestMission.Value)
                            _autoProbeAt = now + 3f;
                    }
                }
            }

            if (_benchActive && now - _benchWall0 >= 10f)
            {
                _benchActive = false;
                double gained = GameTime.missionElapsedTime - _benchMission0;
                float wall = now - _benchWall0;
                Plugin.Log.LogInfo("[Bench] mission +" + gained.ToString("F1") + "s over "
                    + wall.ToString("F1") + "s wall => " + (gained / wall).ToString("F1")
                    + "x realtime (tc=" + GameTime.TimeCompression + ")");
            }
        }

        public static void DumpWorld()
        {            var om = Singleton<ObjectsManager>.InstanceExists(false) ? Singleton<ObjectsManager>.Instance : null;
            if (om == null) { Plugin.Log.LogInfo("[Debug] no ObjectsManager"); return; }
            int units = om._listOfAllUnits?.Count ?? 0;
            int objs = om._listOfAllObjects?.Count ?? 0;
            int weapons = om._listOfAllWeapons?.Count ?? 0;
            Plugin.Log.LogInfo($"[Debug] objects={objs} units={units} weapons={weapons} time={GameTime.missionElapsedTime:F1} tc={GameTime.TimeCompression} paused={GameTime.IsPaused()}");
            try
            {
                foreach (var u in om._listOfAllUnits)
                {
                    if (u == null) continue;
                    Plugin.Log.LogInfo("[Radar] " + SeaPowerTogether.Ai.AiCommander.RadarReport(u) + " caps=" + SeaPowerTogether.Ai.UnitCapability.Summary(u));
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("[Radar] dump failed: " + e.Message); }
        }
    }
}