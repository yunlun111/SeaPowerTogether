using System;
using System.Collections.Generic;
using LiteNetLib.Utils;
using SeaPower;
using SeaPowerTogether.Net;

namespace SeaPowerTogether.Time
{
    /// <summary>
    /// P社式联机时间控制 / Paradox-style shared clock.
    ///
    /// Every player owns a *request*: pause (0) or one of the speed tiers (1..N).
    /// The clock actually advances at the slowest request in the room, so nobody
    /// has to argue about speed and one player pausing never drags the other
    /// player's orders away by surprise. The host is the only machine that ever
    /// calls into GameTime; guests only ask.
    ///
    /// This mirrors HOI4's model (GAME_SPEED_SECONDS tiers plus "a lagging client
    /// lowers the speed / pauses the game", see common/defines/00_defines.lua
    /// LAG_DAYS_FOR_LOWER_SPEED / LAG_DAYS_FOR_PAUSE) rather than a free-for-all
    /// where whoever clicks fastest wins.
    /// </summary>
    public sealed class TimeAuthority
    {
        public const int PauseRequest = 0;
        public const int MinTier = 1;

        /// <summary>Speed ladder shown in the HUD. Index 0 is pause, 1.. = tiers.</summary>
        public static readonly float[] TierValues = { 0f, 0.5f, 1f, 2f, 5f, 10f, 20f, 50f };
        public const int MaxTier = 7;

        public sealed class Player
        {
            public string Name = "";
            public bool IsHost;
            public int RequestTier = 2; // 1x
            public bool RequestPause;
            public float LagSeconds;
        }

        private readonly Transport _net;
        private readonly List<Player> _players = new List<Player>();
        private Player _local;
        private bool _applyingAuthoritative;
        private int _effectiveTier = 2;
        private bool _effectivePaused;

        public IReadOnlyList<Player> Players => _players;
        public int EffectiveTier => _effectiveTier;
        public bool EffectivePaused => _effectivePaused;
        public bool IsApplyingAuthoritative => _applyingAuthoritative;
        public float ServerMissionSeconds { get; private set; }
        public double ServerElapsed { get; private set; }

        public TimeAuthority(Transport net)
        {
            _net = net;
            _local = new Player { Name = "you", IsHost = true, RequestTier = 2 };
            _players.Add(_local);
        }

        public void ResetSession(bool isHost)
        {
            _players.Clear();
            _local = new Player { Name = isHost ? "host" : "guest", IsHost = isHost, RequestTier = 2 };
            _players.Add(_local);
            _effectiveTier = 2;
            _effectivePaused = false;
        }

        public void SetLocalName(string name) => _local.Name = name;

        // ── local input (both roles) ─────────────────────────────────────────

        /// <summary>Player pressed a speed tier or pause in the panel.</summary>
        public void LocalRequest(int tier, bool pause)
        {
            _local.RequestTier = Math.Max(MinTier, Math.Min(MaxTier, tier));
            _local.RequestPause = pause;

            if (_net.IsHost)
            {
                RecomputeAndApply();
            }
            else
            {
                SendRequest();
            }
        }

        public void LocalPauseToggle()
        {
            if (!_net.IsHost) { SendPauseToggle(); return; }
            _local.RequestPause = !_local.RequestPause;
            RecomputeAndApply();
        }

        public void LocalSpeedUp()
        {
            int next = Math.Min(MaxTier, _local.RequestTier + 1);
            LocalRequest(next, false);
        }

        public void LocalSpeedDown()
        {
            int next = Math.Max(MinTier, _local.RequestTier - 1);
            LocalRequest(next, false);
        }

        // ── host: aggregate ──────────────────────────────────────────────────

        private static bool MissionLoaded()
        {
            try { return SeaPower.Singleton<SeaPower.SceneCreator>.InstanceExists(false) && SeaPower.Singleton<SeaPower.SceneCreator>.Instance.IsLoadingDone; }
            catch { return false; }
        }

        private void RecomputeAndApply()
        {
            int slowest = MaxTier;
            bool paused = false;
            foreach (var p in _players)
            {
                if (p.RequestPause) paused = true;
                if (p.RequestTier < slowest) slowest = p.RequestTier;
            }
            if (_players.Count == 0) { slowest = 2; }

            _effectiveTier = slowest;
            _effectivePaused = paused;

            // GameTime touches singletons that only exist inside a loaded mission;
            // before that every call is a null reference. Skip until the scene is in.
            if (!MissionLoaded()) return;

            _applyingAuthoritative = true;
            try
            {
                if (paused)
                {
                    if (!GameTime.IsPaused()) GameTime.Pause(false);
                }
                else
                {
                    GameTime.SetTimeCompression(TierValues[slowest]);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("[Time] apply: " + e.Message);
            }
            finally
            {
                _applyingAuthoritative = false;
            }

            BroadcastState(_net);
        }

        public void OnGuestRequest(NetDataReader r)
        {
            if (!_net.IsHost) return;
            int tier = r.GetByte();
            bool pause = r.GetBool();
            string name = r.GetString(64);

            var p = FindOrAdd(name, false);
            p.RequestTier = Math.Max(MinTier, Math.Min(MaxTier, tier));
            p.RequestPause = pause;
            Plugin.Log.LogInfo($"[Time] {name} requests tier {p.RequestTier} pause={pause}");
            RecomputeAndApply();
        }

        public void OnGuestLeft()
        {
            if (_net.IsHost)
            {
                _players.RemoveAll(p => !p.IsHost);
                RecomputeAndApply();
            }
        }

        private Player FindOrAdd(string name, bool isHost)
        {
            foreach (var p in _players)
                if (p.Name == name) return p;
            var np = new Player { Name = name, IsHost = isHost, RequestTier = 2 };
            _players.Add(np);
            return np;
        }

        // ── host: broadcast ──────────────────────────────────────────────────

        public void BroadcastState(Transport net)
        {
            if (!net.IsHost || net.GuestCount == 0) return;
            var w = new NetDataWriter();
            w.PutId(MessageId.TimeState);
            w.Put(_effectivePaused);
            w.Put((byte)_effectiveTier);
            w.Put((double)SafeMissionSeconds());
            net.BroadcastToClients(w.CopyData());
        }

        public void BroadcastPlayerState(Transport net)
        {
            if (!net.IsHost || net.GuestCount == 0) return;
            var w = new NetDataWriter();
            w.PutId(MessageId.PlayerState);
            w.Put((byte)_players.Count);
            foreach (var p in _players)
            {
                w.Put(p.Name);
                w.Put((byte)p.RequestTier);
                w.Put(p.RequestPause);
                w.Put(p.IsHost);
            }
            net.BroadcastToClients(w.CopyData(), LiteNetLib.DeliveryMethod.Unreliable);
        }

        // ── guest: apply ─────────────────────────────────────────────────────

        public void ApplyFromHost(NetDataReader r)
        {
            if (_net.IsHost) return;
            bool paused = r.GetBool();
            int tier = r.GetByte();
            double serverTime = r.GetDouble();

            ServerElapsed = serverTime;
            _effectivePaused = paused;
            _effectiveTier = Math.Max(MinTier, Math.Min(MaxTier, tier));

            _applyingAuthoritative = true;
            try
            {
                if (paused)
                {
                    if (!GameTime.IsPaused()) GameTime.Pause(false);
                }
                else
                {
                    float want = TierValues[_effectiveTier];
                    if (Math.Abs(GameTime.TimeCompression - want) > 0.001f)
                        GameTime.SetTimeCompression(want);
                }
                SnapMissionClock(serverTime);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("[Time] guest apply: " + e.Message);
            }
            finally
            {
                _applyingAuthoritative = false;
            }
        }

        public void ApplyPlayerState(NetDataReader r)
        {
            if (_net.IsHost) return;
            int count = r.GetByte();
            var list = new List<Player>(count);
            for (int i = 0; i < count; i++)
            {
                var p = new Player
                {
                    Name = r.GetString(64),
                    RequestTier = r.GetByte(),
                    RequestPause = r.GetBool(),
                    IsHost = r.GetBool(),
                };
                list.Add(p);
            }
            _players.Clear();
            _players.AddRange(list);
            _local = FindOrAdd("you", false);
            // keep our own request visible in the roster
            if (!_players.Exists(p => !p.IsHost)) _players.Add(_local);
        }

        /// <summary>Guests render slightly behind the host; bring the mission clock to the host's.</summary>
        private void SnapMissionClock(double serverSeconds)
        {
            // GameTime.missionElapsedTime is the mission clock the whole game reads.
            // A guest that never corrected it would drift away from the host within
            // minutes and every timed system (sensors, weapons, flight deck) would
            // answer a different question than the host's simulation.
            try
            {
                var prop = typeof(GameTime).GetProperty("missionElapsedTime");
                if (prop != null)
                {
                    double current = (double)prop.GetValue(null, null);
                    double delta = serverSeconds - current;
                    if (Math.Abs(delta) > 0.05)
                    {
                        // Hard snap only on gross drift; otherwise let the game advance
                        // itself and correct in small steps so nothing jumps on screen.
                        if (Math.Abs(delta) > 2.0) prop.SetValue(null, serverSeconds, null);
                    }
                }
            }
            catch { }
        }

        private static float SafeMissionSeconds()
        {
            try { return (float)GameTime.missionElapsedTime; }
            catch { return 0f; }
        }

        // ── requests from guest ──────────────────────────────────────────────

        public void SendRequest()
        {
            if (_net.IsHost) return;
            var w = new NetDataWriter();
            w.PutId(MessageId.TimeRequest);
            w.Put((byte)_local.RequestTier);
            w.Put(_local.RequestPause);
            w.Put(_local.Name);
            _net.SendToServer(w.CopyData());
        }

        public void SendPauseToggle()
        {
            _local.RequestPause = !_local.RequestPause;
            SendRequest();
        }

        public void Tick()
        {
        }

        // ── HUD helpers ──────────────────────────────────────────────────────

        public string DescribeTier(int tier)
        {
            if (tier <= 0) return "pause";
            float v = TierValues[Math.Max(0, Math.Min(MaxTier, tier))];
            return v.ToString("0.#") + "x";
        }

        public bool LocalPaused => _local.RequestPause;
        public int LocalTier => _local.RequestTier;
    }
}
