using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using SeaPower;
using UnityEngine;

namespace SeaPowerTogether.Training
{
    /// <summary>
    /// Episode generator and scorer for using this game as a training environment.
    ///
    /// Each episode picks a random mission, perturbs the starting geometry from a seed,
    /// applies the current policy's tasking radii, runs a fixed simulated horizon, and
    /// scores the outcome by damage exchanged and units lost. The score feeds
    /// <see cref="PolicySearch"/>, which improves the radii by random search.
    ///
    /// Notes that came out of measurement rather than taste:
    ///  * loading is ~3-8s and the clock can run at ~46x, so a 300 simulated-second
    ///    episode costs ~10s of wall time - variety, not raw speed, limits learning;
    ///  * only surface ships and submarines are displaced; moving aircraft or land units
    ///    breaks their basing assumptions, and deleting units makes mission scripts fail
    ///    at t=0;
    ///  * the game pauses itself when a mission popup appears, so the clock is resumed
    ///    every frame while an episode runs;
    ///  * tutorials, demos and campaigns are scripted, not contested - they are excluded.
    /// </summary>
    public static class EpisodeRunner
    {
        public static int TargetEpisodes;              // -1 = run forever
        public static float HorizonSeconds = 300f;
        public static float Compression = 50f;
        public static double RadiusKm = 40.0;

        private static readonly string[] ExcludedPrefixes = { "Tutorials/", "Demo/", "Campaign" };

        private static readonly System.Random Pick = new System.Random(20261021);

        private sealed class UnitSnap
        {
            public float Damage;
            public bool Player;
            public bool Dead;
        }

        private enum Phase { Idle, Loading, Running }

        private static Phase _phase;
        private static int _episode;
        private static int _seed;
        private static string _mission;
        private static float _loadStartedAt;
        private static int _settleFrames;
        private static float _runWallStart;
        private static double _runSimStart;
        private static long _runTickStart;
        private static Dictionary<int, UnitSnap> _startUnits;
        private static double[] _policy;
        private static int _skipStreak;
        private static float _lastTasking;

        public static bool Running => _phase != Phase.Idle;
        public static int Episode => _episode;

        /// <summary>F1: run n episodes (-1 = forever) with the current settings.</summary>
        public static void Start(int episodes)
        {
            if (_phase != Phase.Idle)
            {
                Plugin.Log.LogInfo("[Train] already running");
                return;
            }

            TargetEpisodes = episodes;
            _episode = 0;
            PolicySearch.LoadIfPresent();

            Plugin.Log.LogInfo("[Train] starting " + (episodes < 0 ? "continuous" : episodes + " episodes")
                + ", horizon=" + HorizonSeconds.ToString("F0") + "s sim"
                + ", compression=" + Compression.ToString("F0") + "x"
                + ", radius=" + RadiusKm.ToString("F0") + "km");
            BeginEpisode();
        }

        /// <summary>F2: stop after the current episode.</summary>
        public static void Stop()
        {
            TargetEpisodes = 0;
            Plugin.Log.LogInfo("[Train] stop requested (finishing the current episode)");
        }

        // ── mission selection ────────────────────────────────────────────────

        private static string[] _missions;

        private static string[] Missions()
        {
            if (_missions != null) return _missions;

            var found = new List<string>();
            try
            {
                string root = Path.Combine(Application.streamingAssetsPath, "original", "missions");
                if (Directory.Exists(root))
                {
                    foreach (string path in Directory.GetFiles(root, "*.ini", SearchOption.AllDirectories))
                    {
                        string rel = path.Substring(root.Length + 1).Replace('\\', '/');
                        if (IsExcluded(rel)) continue;
                        if (!LooksLikeMission(path)) continue;
                        found.Add(rel);
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[Train] mission scan failed: " + e.Message);
            }

            found.Sort(StringComparer.OrdinalIgnoreCase);
            _missions = found.ToArray();
            Plugin.Log.LogInfo("[Train] mission pool: " + _missions.Length
                + " contested scenarios (tutorials/demo/campaign excluded)");
            return _missions;
        }

        private static bool IsExcluded(string rel)
        {
            foreach (string prefix in ExcludedPrefixes)
                if (rel.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>
        /// A mission ini has a [Mission] section, but the language blocks come first, so
        /// this scans a generous prefix. Handing a non-mission ini to MissionManager used
        /// to take the main menu down with it, so the check is not optional.
        /// </summary>
        private static bool LooksLikeMission(string path)
        {
            try
            {
                using (var reader = new StreamReader(path, Encoding.UTF8, true))
                {
                    var buffer = new char[65536];
                    int read = reader.Read(buffer, 0, buffer.Length);
                    if (read <= 0) return false;
                    return new string(buffer, 0, read).IndexOf("[Mission]", StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            catch { return false; }
        }

        // ── episode flow ─────────────────────────────────────────────────────

        private static void BeginEpisode()
        {
            string[] pool = Missions();
            if (pool.Length == 0)
            {
                Plugin.Log.LogWarning("[Train] no missions found, stopping");
                TargetEpisodes = 0;
                _phase = Phase.Idle;
                return;
            }

            _seed = Pick.Next();
            _mission = pool[new System.Random(_seed).Next(pool.Length)];
            _policy = PolicySearch.Sample();
            _loadStartedAt = UnityEngine.Time.realtimeSinceStartup;
            _settleFrames = 0;
            _phase = Phase.Loading;

            Plugin.Log.LogInfo("[Train] episode " + (_episode + 1)
                + (TargetEpisodes < 0 ? "" : "/" + TargetEpisodes)
                + " seed=" + _seed
                + " trial=" + PolicySearch.Trials
                + " mission=" + _mission
                + "  policy: " + PolicySearch.Describe(_policy));
            DebugTools.LoadMission(_mission);
        }

        /// <summary>
        /// Scramble the starting geometry, but do it *relative to the enemy*.
        ///
        /// The first version jittered every unit independently within +/-40km, which
        /// usually left the two sides hundreds of kilometres apart: a 300-second horizon
        /// at 45x never brought them into contact, so every scored episode had zero
        /// damage exchanged and the search learned that doing nothing beats engaging.
        /// Placing our surface ships and submarines on a ring around the enemy's centroid
        /// guarantees the episode contains an actual engagement.
        ///
        /// Returns false when the scenario has no surface/submarine on one side - those
        /// cannot produce the signal the scorer needs and are skipped.
        /// </summary>
        private static bool Randomize(int seed)
        {
            var om = Singleton<ObjectsManager>.InstanceExists(false) ? Singleton<ObjectsManager>.Instance : null;
            if (om?._listOfAllUnits == null) return false;

            var rng = new System.Random(seed);
            var center = Globals._currentCenterTile;
            var player = Globals._playerTaskforce;

            // enemy centroid and both-side vessel counts
            double sumLat = 0, sumLon = 0;
            int enemyCount = 0, ownCount = 0;
            foreach (var u in om._listOfAllUnits)
            {
                if (u == null || u.IsDestroyed) continue;
                var t = u._type;
                if (t != ObjectBase.ObjectType.Vessel && t != ObjectBase.ObjectType.Submarine) continue;

                bool isOwn = player != null && u._taskforce == player;
                if (isOwn) { ownCount++; continue; }

                sumLat += u._geoPosition._latitude;
                sumLon += u._geoPosition._longitude;
                enemyCount++;
            }

            bool contested = ownCount > 0 && enemyCount > 0;
            if (!contested)
            {
                Plugin.Log.LogInfo("[Train] not contested (own=" + ownCount + " enemy=" + enemyCount + ")");
                return false;
            }

            var anchor = new GeoPosition(sumLat / enemyCount, sumLon / enemyCount, 0);
            int placed = 0, jittered = 0;

            foreach (var unit in om._listOfAllUnits)
            {
                if (unit == null || unit.IsDestroyed) continue;
                var type = unit._type;
                if (type != ObjectBase.ObjectType.Vessel && type != ObjectBase.ObjectType.Submarine) continue;

                GeoPosition geo;
                bool isPlayer = player != null && unit._taskforce == player;

                if (isPlayer)
                {
                    // 6-15 km from the enemy centroid on a random bearing. The first cut
                    // used 12-30 km, which looks close on a chart but is not: a 15-knot
                    // ship covers ~2.3 km in a 300-second episode, so the two sides never
                    // got within detection range and most episodes scored nothing.
                    double bearing = rng.NextDouble() * 360.0;
                    double range = 6.0 + rng.NextDouble() * 9.0;
                    double rad = bearing * Math.PI / 180.0;
                    geo = Ai.AiCommander.Offset(anchor,
                        Math.Sin(rad) * range, Math.Cos(rad) * range, 0);
                    placed++;
                }
                else
                {
                    double east = (rng.NextDouble() * 2.0 - 1.0) * RadiusKm;
                    double north = (rng.NextDouble() * 2.0 - 1.0) * RadiusKm;
                    geo = Ai.AiCommander.Offset(unit._geoPosition, east, north, 0);
                    jittered++;
                }

                unit._geoPosition = geo;
                try { unit.transform.position = Utils.longLatToLocalV3(geo, center); } catch { }
                try { unit.Heading.Value = (float)(rng.NextDouble() * 360.0); } catch { }
            }

            Plugin.Log.LogInfo("[Train] seed " + seed + ": " + placed + " own units ringed around enemy centroid"
                + " (enemies=" + enemyCount + "), " + jittered + " enemies jittered");
            return true;
        }

        /// <summary>
        /// Give every own unit a standing task using the policy's radii. This is the action
        /// side: it reuses the same delegation the panel issues, so whatever the search
        /// learns is directly usable by a human player too.
        /// </summary>
        private static void ApplyPolicy(double[] p)
        {
            var tf = Globals._playerTaskforce;
            if (tf?.TaskforceObjects == null) return;
            if (p == null) return;

            int issued = 0;
            foreach (var unit in tf.TaskforceObjects)
            {
                if (unit == null || unit.IsDestroyed) continue;

                // Tasking has to be refreshed, not issued once at t=0: at mission start no
                // radar contact exists yet, so FindNearestContact returns null, everything
                // falls back to patrol, and the fleet sails around being shot at. This runs
                // every couple of seconds and upgrades a patrol to a strike as soon as a
                // contact appears.
                var leader = Ai.AiCommander.ResolveLeader(unit) ?? unit;
                var job = Ai.AiCommander.GetJob(leader.UniqueID);
                var contact = Ai.AiCommander.FindNearestContact(unit, 150f);

                if (job != null)
                {
                    if (contact == null) continue;                       // nothing better to do
                    if (job.Kind == Ai.TaskKind.StrikeSurface || job.Kind == Ai.TaskKind.Intercept)
                        continue;                                        // already engaging
                }

                var kind = contact != null
                    ? Ai.TaskKind.StrikeSurface
                    : Ai.AiCommander.DefaultMissionFor(unit);

                if (!Ai.AiCommander.IsSuitable(kind, unit)) continue;

                float radius;
                switch (unit._type)
                {
                    case ObjectBase.ObjectType.Aircraft: radius = (float)p[0]; break;
                    case ObjectBase.ObjectType.Helicopter: radius = (float)p[1]; break;
                    case ObjectBase.ObjectType.Submarine: radius = (float)p[1]; break;
                    default: radius = (float)p[2]; break;
                }

                Ai.AiCommander.ApplyTask(kind, unit, contact, unit._geoPosition, radius, 0f, 0f);
                issued++;
            }

            if (issued > 0) Plugin.Log.LogInfo("[Train] tasking refreshed on " + issued + " units");
        }

        private static void SnapshotStart()
        {
            _startUnits = new Dictionary<int, UnitSnap>();
            var om = Singleton<ObjectsManager>.InstanceExists(false) ? Singleton<ObjectsManager>.Instance : null;
            if (om?._listOfAllUnits == null) return;

            var player = Globals._playerTaskforce;
            foreach (var u in om._listOfAllUnits)
            {
                if (u == null) continue;
                _startUnits[u.UniqueID] = new UnitSnap
                {
                    Damage = u._overallDamage,
                    Player = player != null && u._taskforce == player,
                    Dead = u.IsDestroyed,
                };
            }
        }

        /// <summary>
        /// Score the episode: damage exchanged, plus losses. Positive means the player side
        /// came out ahead. Damage carries the signal because a 300-second window often ends
        /// before anything sinks.
        /// </summary>
        private static double ScoreEpisode(out string detail, out bool engaged)
        {
            double enemyDamage = 0, ownDamage = 0;
            int enemyLost = 0, ownLost = 0, tracked = 0;

            var om = Singleton<ObjectsManager>.InstanceExists(false) ? Singleton<ObjectsManager>.Instance : null;
            if (om?._listOfAllUnits != null && _startUnits != null)
            {
                foreach (var u in om._listOfAllUnits)
                {
                    if (u == null) continue;
                    if (!_startUnits.TryGetValue(u.UniqueID, out UnitSnap snap)) continue;
                    tracked++;

                    double delta = u._overallDamage - snap.Damage;
                    if (delta < 0) delta = 0;
                    bool lostNow = u.IsDestroyed && !snap.Dead;

                    if (snap.Player) { ownDamage += delta; if (lostNow) ownLost++; }
                    else { enemyDamage += delta; if (lostNow) enemyLost++; }
                }
            }

            // a tenth of a hull's damage is worth about as much as keeping a hull alive
            double score = (enemyDamage * 0.1 + enemyLost) - (ownDamage * 0.1 + ownLost);
            // an episode where nothing was exchanged carries no information and must not
            // be scored: a zero there beats a negative from a real fight, which is how the
            // first version talked itself into passivity
            engaged = enemyDamage + ownDamage > 0.001 || enemyLost + ownLost > 0;
            detail = "enemyDmg=" + enemyDamage.ToString("F2")
                     + " ownDmg=" + ownDamage.ToString("F2")
                     + " enemyLost=" + enemyLost
                     + " ownLost=" + ownLost
                     + " tracked=" + tracked;
            return score;
        }

        // ── tick ─────────────────────────────────────────────────────────────

        public static void Tick()
        {
            if (_phase == Phase.Idle) return;
            float now = UnityEngine.Time.realtimeSinceStartup;

            if (_phase == Phase.Loading)
            {
                bool ready;
                try
                {
                    ready = Singleton<SceneCreator>.InstanceExists(false)
                            && Singleton<SceneCreator>.Instance.IsLoadingDone
                            && Singleton<ObjectsManager>.InstanceExists(false);
                }
                catch { ready = false; }

                _settleFrames = ready ? _settleFrames + 1 : 0;

                if (_settleFrames >= 3)
                {
                    bool contested = Randomize(_seed);

                    // roughly half the scenarios put no surface force against our own,
                    // and those episodes can never produce a score - resample instead of
                    // burning the slot. The streak guard stops an all-uncontested pool
                    // from spinning forever.
                    if (!contested && _skipStreak < 12)
                    {
                        _skipStreak++;
                        SkipEpisode("uncontested");
                        return;
                    }
                    _skipStreak = 0;

                    ApplyPolicy(_policy);
                    SnapshotStart();

                    SeaPowerTogether.Time.CompressionFloor.Target = Compression;
                    try
                    {
                        if (GameTime.IsPaused()) GameTime.UnPause();
                        GameTime.SetTimeCompression(Compression);
                    }
                    catch (Exception e) { Plugin.Log.LogWarning("[Train] could not start clock: " + e.Message); }

                    _runWallStart = now;
                    _runSimStart = GameTime.missionElapsedTime;
                    _runTickStart = GameTime.simulationTick;
                    _phase = Phase.Running;
                }
                else if (now - _loadStartedAt > 150f)
                {
                    Plugin.Log.LogWarning("[Train] load timed out, aborting the run");
                    EndEpisode("load timeout", 0.0);
                }
            }
            else if (_phase == Phase.Running)
            {
                // mission popups pause the game for the player; a training loop cannot
                // afford to lose the rest of the episode to one
                if (GameTime.IsPaused()) { try { GameTime.UnPause(); } catch { } }

                if (now - _lastTasking > 2f)
                {
                    _lastTasking = now;
                    ApplyPolicy(_policy);
                }

                double simGained = GameTime.missionElapsedTime - _runSimStart;
                bool horizonReached = simGained >= HorizonSeconds;
                bool wallCapReached = now - _runWallStart > 300f;

                if (horizonReached || wallCapReached)
                {
                    double score = ScoreEpisode(out string detail, out bool engaged);
                    Plugin.Log.LogInfo("[Train] outcome: " + detail
                        + (engaged ? "" : "  (no engagement - not scored)"));
                    EndEpisode(wallCapReached && !horizonReached ? "wall cap" : "horizon",
                               engaged ? score : double.NaN);
                }
            }
        }

        private static void SkipEpisode(string why)
        {
            Plugin.Log.LogInfo("[Train] episode " + (_episode + 1) + " skipped (" + why + ")");
            _episode++;
            _settleFrames = 0;
            _phase = Phase.Idle;

            if (TargetEpisodes < 0 || _episode < TargetEpisodes) BeginEpisode();
            else
            {
                TargetEpisodes = 0;
                Plugin.Log.LogInfo("[Train] run finished: " + _episode + " episodes");
            }
        }

        private static void EndEpisode(string why, double score)
        {
            float wall = UnityEngine.Time.realtimeSinceStartup - _runWallStart;
            double sim = GameTime.missionElapsedTime - _runSimStart;
            long ticks = GameTime.simulationTick - _runTickStart;

            Plugin.Log.LogInfo("[Train] episode " + (_episode + 1) + " done (" + why + ")"
                + "  sim=" + sim.ToString("F0") + "s"
                + "  wall=" + wall.ToString("F1") + "s"
                + "  rate=" + (sim / Math.Max(0.001, wall)).ToString("F1") + "x"
                + "  ticks/s=" + (ticks / Math.Max(0.001, wall)).ToString("F0")
                + "  score=" + (double.IsNaN(score) ? "n/a" : score.ToString("F2")));

            if (!double.IsNaN(score) && _startUnits != null && _policy != null) PolicySearch.Report(score);

            SeaPowerTogether.Time.CompressionFloor.Target = 0f;
            _episode++;
            _phase = Phase.Idle;

            if (TargetEpisodes < 0 || _episode < TargetEpisodes) BeginEpisode();
            else
            {
                TargetEpisodes = 0;
                Plugin.Log.LogInfo("[Train] run finished: " + _episode + " episodes");
            }
        }
    }
}
