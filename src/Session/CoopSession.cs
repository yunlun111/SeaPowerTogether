using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using LiteNetLib;
using LiteNetLib.Utils;
using SeaPower;
using UnityEngine;
using SeaPowerTogether.Net;

namespace SeaPowerTogether.Session
{
    public enum SessionState
    {
        Offline,
        Hosting,
        Connecting,
        Handshaking,
        SendingScene,
        LoadingScene,
        Live,
    }

    /// <summary>
    /// Host-authoritative session. The host simulates, the guest observes and
    /// orders. Every guest -> host intent is a Command; every host -> guest fact
    /// is a Snapshot or a TimeState.
    /// </summary>
    public sealed class CoopSession
    {
        public SessionState State { get; private set; } = SessionState.Offline;
        public string StatusText = "offline";
        public string GuestName = "";
        public string HostName = "";
        public string LastError = "";
        public float GuestPing;

        public bool IsLive => State == SessionState.Live;
        public bool IsHost => Net.IsHost;
        public bool IsHosting => State == SessionState.Hosting || (State >= SessionState.SendingScene && Net.IsHost);
        public bool IsConnected => Net.IsHost ? Net.GuestCount > 0 : Net.IsConnectedToHost;

        private readonly Transport Net;
        private readonly Time.TimeAuthority Time;
        private readonly SceneTransfer _scene = new SceneTransfer();
        private byte[] _sceneBytes;
        private string _pendingMissionName = "";
        private ulong _sceneHash;
        private string _sceneMission = "";
        private float _lastSceneProgressAt;
        private int _sceneNextBlock;
        private readonly Dictionary<int, PendingSceneRequest> _scenePending = new Dictionary<int, PendingSceneRequest>();

        private sealed class PendingSceneRequest
        {
            public int Offset;
            public int Length;
            public byte Attempt;
            public float SentAt;
        }

        private float _snapshotAccum;

        /// <summary>Packets one tick may spend on unit state; the cursor rotates if a mission needs more.</summary>
        private const int MaxSnapshotPacketsPerTick = 24;

        private readonly List<ObjectBase> _snapshotUnits = new List<ObjectBase>();
        private int _snapshotCursor;
        private bool _helloSent;
        private float _timeAccum;
        private float _playerStateAccum;
        private float _loadWatchStart;
        private float _loadSettledFor;
        private bool _sceneLoadRequested;
        private Coroutine _loadRoutine;

        public event Action<string> LogLine;

        public CoopSession(Transport net, Time.TimeAuthority time)
        {
            Net = net;
            Time = time;

            Net.PeerConnected += OnPeerConnected;
            Net.PeerDisconnected += OnPeerDisconnected;
            Net.MessageReceived += OnMessage;
        }

        // ── lifecycle ────────────────────────────────────────────────────────

        public void StartHost(int port)
        {
            if (!Net.StartHost(port))
            {
                LastError = "UDP port " + port + " is already in use";
                StatusText = "host failed";
                return;
            }
            State = SessionState.Hosting;
            StatusText = "hosting on UDP " + port + " — waiting for a guest";
            Time.ResetSession(true);
            Emit("hosting on " + port);
        }

        public void StartClient(string address, int port)
        {
            Net.StartClient(address, port);
            State = SessionState.Connecting;
            StatusText = "connecting to " + address + ":" + port;
            Emit("connecting to " + address + ":" + port);
        }

        public void Stop()
        {
            Net.Stop();
            State = SessionState.Offline;
            StatusText = "offline";
            GuestName = HostName = "";
            _scene.Buffer = null;
            _sceneLoadRequested = false;
            if (_loadRoutine != null && Plugin.Instance != null) Plugin.Instance.StopCoroutine(_loadRoutine);
            _loadRoutine = null;
            _helloSent = false;
            _snapshotCursor = 0;
            _snapshotUnits.Clear();
            // Frozen is a one-way latch otherwise: a guest that stops, or whose host
            // goes away, would keep every unit in the world muted until a restart.
            Sim.Puppet.Release();
        }

        public void RequestSnapshotBurst()
        {
            if (IsLive && Net.IsHost) SendSnapshot();
        }

        private void Emit(string line)
        {
            Plugin.Log.LogInfo("[Session] " + line);
            LogLine?.Invoke(line);
        }

        // ── events ───────────────────────────────────────────────────────────

        private void OnPeerConnected(NetPeer peer)
        {
            if (!Net.IsHost) return;
            State = SessionState.Handshaking;
            StatusText = "guest connected — handshaking";
            SendWelcome();
        }

        private void OnPeerDisconnected(NetPeer peer)
        {
            Time.OnGuestLeft();
            if (Net.IsHost)
            {
                State = SessionState.Hosting;
                StatusText = "guest left — waiting";
                GuestName = "";
            }
            else
            {
                State = SessionState.Offline;
                StatusText = "host disconnected";
                HostName = "";
                _helloSent = false;
                Sim.Puppet.Release();
            }
            Emit("peer left");
        }

        // ── receive ──────────────────────────────────────────────────────────

        private void OnMessage(NetPeer peer, NetDataReader r)
        {
            var id = (MessageId)r.GetByte();
            switch (id)
            {
                case MessageId.Hello:
                {
                    byte ver = r.GetByte();
                    string name = r.GetString(64);
                    if (ver != Wire.ProtocolVersion)
                    {
                        SendRefuse(peer, "protocol mismatch (host " + Wire.ProtocolVersion + ", guest " + ver + ")");
                        return;
                    }
                    GuestName = name;
                    Emit("guest '" + name + "' joined");
                    BeginSceneSend();
                    break;
                }
                case MessageId.Welcome:
                {
                    bool ok = r.GetBool();
                    string msg = r.GetString(128);
                    if (!ok) { LastError = msg; StatusText = "refused: " + msg; Emit("refused: " + msg); return; }
                    HostName = msg;
                    State = SessionState.Handshaking;
                    StatusText = "joined host '" + HostName + "'";
                    Emit("joined host '" + HostName + "'");
                    // The host waits for Hello before it captures and ships the scene;
                    // without this the session sat in Handshaking forever.
                    if (!_helloSent)
                    {
                        _helloSent = true;
                        SendHello();
                    }
                    break;
                }
                case MessageId.SceneInfo:
                {
                    string mission = r.GetString(260);
                    int total = r.GetInt();
                    _scene.Begin(mission, total);
                    _pendingMissionName = mission;
                    StatusText = "receiving scene (" + (total / 1024) + " KB)";
                    break;
                }
                case MessageId.SceneChunk:
                {
                    int offset = r.GetInt();
                    int len = r.GetUShort();
                    var chunk = r.GetRemainingBytes();
                    if (chunk != null && chunk.Length >= len) _scene.Accept(offset, chunk, len);
                    if (_scene.Complete) OnSceneReceived();
                    break;
                }
                case MessageId.SceneReady:
                    State = SessionState.Live;
                    StatusText = "live";
                    Emit("guest finished loading — live");
                    break;
                case MessageId.Snapshot:
                    Sim.Snapshot.Apply(r);
                    break;
                case MessageId.Command:
                    Sim.CommandApplier.ApplyOnHost(r);
                    break;
                case MessageId.TimeState:
                    Time.ApplyFromHost(r);
                    break;
                case MessageId.TimeRequest:
                    Time.OnGuestRequest(r);
                    break;
                case MessageId.PlayerState:
                    Time.ApplyPlayerState(r);
                    break;
                case MessageId.Ping:
                    Net.SendTo(peer, Net.Build(w => { w.PutId(MessageId.Pong); w.Put(r.GetFloat()); }));
                    break;
                case MessageId.Pong:
                    GuestPing = UnityEngine.Time.realtimeSinceStartup - r.GetFloat();
                    break;
                case MessageId.Chat:
                    Emit(r.GetString(160));
                    break;
            }
        }

        // ── host: scene send ─────────────────────────────────────────────────

        private void BeginSceneSend()
        {
            State = SessionState.SendingScene;
            StatusText = "capturing scene";

            SceneSync.Payload payload;
            try { payload = SceneSync.Capture(); }
            catch (Exception e)
            {
                LastError = e.Message;
                Emit("scene capture failed: " + e.Message);
                SendAbort(SceneAbortReason.NoMission, e.Message);
                State = SessionState.Hosting;
                return;
            }

            _sceneBytes = SceneSync.Pack(payload);
            _sceneMission = payload.MissionFileName;
            _sceneHash = SceneWire.HashOf(_sceneBytes);
            _lastSceneProgressAt = UnityEngine.Time.unscaledTime;

            if (_sceneBytes.Length > SceneWire.MaxTotalBytes)
            {
                SendAbort(SceneAbortReason.TooLarge, _sceneBytes.Length + " bytes");
                State = SessionState.Hosting;
                return;
            }

            SendSceneInfo();
            Emit("scene ready: " + (_sceneBytes.Length / 1024) + " KB, "
                + SceneWire.BlockCount(_sceneBytes.Length, SceneWire.ChunkSize) + " blocks, hash "
                + SceneWire.HashText(_sceneHash));
        }

        private void SendSceneInfo()
        {
            var w = new NetDataWriter();
            SceneWire.WriteSceneInfo(w, _sceneMission, _sceneBytes.Length, SceneWire.ChunkSize, _sceneHash);
            Net.BroadcastToClients(w.CopyData());
        }

        /// <summary>
        /// Stateless answer to one block request. There is no pump any more: the guest
        /// pulls, the host slices, so a stalled transfer cannot wedge the session in a
        /// half-sending state the way the old cursor loop could.
        /// </summary>
        private void HandleSceneChunkRequest(int offset, int length)
        {
            if (_sceneBytes == null || offset < 0 || length <= 0 || offset + length > _sceneBytes.Length)
            {
                SendAbort(SceneAbortReason.BadRequest, offset + "+" + length);
                return;
            }

            var w = new NetDataWriter();
            SceneWire.WriteSceneChunk(w, _sceneBytes, offset, length);
            Net.BroadcastToClients(w.CopyData(), DeliveryMethod.ReliableOrdered, SceneWire.Channel);
            _lastSceneProgressAt = UnityEngine.Time.unscaledTime;
        }

        private void SendAbort(SceneAbortReason reason, string detail)
        {
            var w = new NetDataWriter();
            SceneWire.WriteSceneAbort(w, reason, detail);
            if (Net.IsHost) Net.BroadcastToClients(w.CopyData());
            else Net.SendToServer(w.CopyData());
            Plugin.Log.LogWarning("[Scene] abort " + reason + " " + detail);
        }

        private void OnSceneAbort(SceneAbortReason reason, string detail)
        {
            Emit("scene transfer aborted: " + reason + " " + detail);
            _scene.Clear();
            _scenePending.Clear();
            if (Net.IsHost)
            {
                State = SessionState.Hosting;
                StatusText = "scene aborted (" + reason + ")";
            }
            else
            {
                State = SessionState.Handshaking;
                StatusText = "scene aborted (" + reason + ")";
            }
        }

        // ── guest: pull the payload ──────────────────────────────────────────

        private void PumpGuestSceneRequests()
        {
            if (_scene.Buffer == null || Net.IsHost) return;
            float now = UnityEngine.Time.unscaledTime;

            var stale = new List<int>();
            foreach (var kv in _scenePending)
            {
                var req = kv.Value;
                if (now - req.SentAt < SceneWire.RequestTimeoutSeconds) continue;
                if (req.Attempt >= SceneWire.MaxRetries) { stale.Add(kv.Key); continue; }
                req.Attempt++;
                req.SentAt = now;
                SendChunkRequest(req.Offset, req.Length, req.Attempt);
            }
            if (stale.Count > 0)
            {
                SendAbort(SceneAbortReason.Timeout, "block " + stale[0]);
                _scene.Clear();
                _scenePending.Clear();
                return;
            }

            while (_scenePending.Count < SceneWire.WindowSize && _sceneNextBlock < _scene.BlockCount)
            {
                int idx = _sceneNextBlock++;
                int offset = idx * _scene.ChunkSize;
                int len = SceneWire.BlockLength(_scene.TotalBytes, _scene.ChunkSize, idx);
                if (len <= 0) break;
                _scenePending[offset] = new PendingSceneRequest { Offset = offset, Length = len, SentAt = now };
                SendChunkRequest(offset, len, 0);
            }
        }

        private void SendChunkRequest(int offset, int length, byte attempt)
        {
            var w = new NetDataWriter();
            SceneWire.WriteSceneChunkRequest(w, offset, length, attempt);
            Net.SendToServer(w.CopyData());
        }


        // ── guest: scene receive/load ────────────────────────────────────────

        private void OnSceneReceived()
        {
            StatusText = "scene received — loading";
            SceneSync.Payload payload;
            try { payload = SceneSync.Unpack(_scene.Buffer); }
            catch (Exception e)
            {
                LastError = e.Message;
                Emit("scene unpack failed: " + e.Message);
                return;
            }
            // The save was captured at the host's centre tile; the guest must load
            // with the same one or every coordinate would land in the wrong place.
            State = SessionState.LoadingScene;
            _sceneLoadRequested = true;
            _loadWatchStart = UnityEngine.Time.realtimeSinceStartup;
            _loadSettledFor = 0f;
            _loadRoutine = Plugin.Instance.StartCoroutine(SceneSync.LoadPayload(payload));
            Emit("loading scene " + payload.MissionFileName);
        }

        private void WatchGuestSceneLoad()
        {
            if (!_sceneLoadRequested) return;
            bool done = Singleton<SceneCreator>.InstanceExists(false) &&
                        Singleton<SceneCreator>.Instance.IsLoadingDone;
            if (done) _loadSettledFor += UnityEngine.Time.unscaledDeltaTime; else _loadSettledFor = 0f;

            if (_loadSettledFor > 1.5f)
            {
                _sceneLoadRequested = false;
                var w = new NetDataWriter();
                w.PutId(MessageId.SceneReady);
                Net.SendToServer(w.CopyData());
                State = SessionState.Live;
                StatusText = "live";
                Emit("scene loaded — live");
                Sim.Puppet.AdoptGuestWorld();
            }
            else if (UnityEngine.Time.realtimeSinceStartup - _loadWatchStart > 180f)
            {
                _sceneLoadRequested = false;
                LastError = "scene load timed out";
                StatusText = "scene load timed out";
                Emit("scene load timed out");
            }
        }

        // ── host: streams ────────────────────────────────────────────────────

        /// <summary>
        /// Stream unit state as several MTU-sized packets instead of one oversized
        /// one. The cursor rotates so a mission with more units than one tick can
        /// carry still gets every unit refreshed over a few ticks.
        /// </summary>
        private void SendSnapshot()
        {
            Sim.Snapshot.CollectUnits(_snapshotUnits);
            int total = _snapshotUnits.Count;
            if (total == 0) return;

            int cursor = total > 0 ? _snapshotCursor % total : 0;
            int packets = 0;
            int covered = 0;

            while (covered < total && packets < MaxSnapshotPacketsPerTick)
            {
                var w = new NetDataWriter();
                w.PutId(MessageId.Snapshot);
                int n = Sim.Snapshot.CaptureRange(w, _snapshotUnits, cursor, Sim.Snapshot.DefaultPayloadBudget);
                if (n <= 0) break;

                Net.BroadcastToClients(w.CopyData(), DeliveryMethod.Unreliable);

                cursor = (cursor + n) % total;
                covered += n;
                packets++;
            }

            _snapshotCursor = cursor;
        }

        // ── tick ─────────────────────────────────────────────────────────────

        public void Tick()
        {
            switch (State)
            {
                case SessionState.SendingScene:
                    // host: no request for HostStallSeconds means the guest went away
                    if (Net.IsHost && UnityEngine.Time.unscaledTime - _lastSceneProgressAt > SceneWire.HostStallSeconds)
                    {
                        SendAbort(SceneAbortReason.Timeout, "no requests for " + SceneWire.HostStallSeconds + "s");
                        _sceneBytes = null;
                        State = SessionState.Hosting;
                        StatusText = "scene transfer stalled";
                    }
                    break;
                case SessionState.LoadingScene:
                    if (!Net.IsHost) { PumpGuestSceneRequests(); WatchGuestSceneLoad(); }
                    break;
                case SessionState.Live:
                    if (Net.IsHost)
                    {
                        _snapshotAccum += UnityEngine.Time.unscaledDeltaTime;
                        float period = 1f / Mathf.Clamp(Plugin.Instance.CfgSnapshotHz.Value, 2, 30);
                        if (_snapshotAccum >= period)
                        {
                            _snapshotAccum = 0f;
                            SendSnapshot();
                        }

                        _timeAccum += UnityEngine.Time.unscaledDeltaTime;
                        if (_timeAccum >= 0.1f)
                        {
                            _timeAccum = 0f;
                            Time.BroadcastState(Net);
                        }

                        _playerStateAccum += UnityEngine.Time.unscaledDeltaTime;
                        if (_playerStateAccum >= 0.5f)
                        {
                            _playerStateAccum = 0f;
                            Time.BroadcastPlayerState(Net);
                        }
                    }
                    break;
            }
        }

        // ── send helpers ─────────────────────────────────────────────────────

        private void SendWelcome()
        {
            var w = new NetDataWriter();
            w.PutId(MessageId.Welcome);
            w.Put(true);
            w.Put(System.Environment.MachineName + " (host)");
            Net.BroadcastToClients(w.CopyData());
        }

        private void SendRefuse(NetPeer peer, string reason)
        {
            var w = new NetDataWriter();
            w.PutId(MessageId.Welcome);
            w.Put(false);
            w.Put(reason);
            Net.SendTo(peer, w.CopyData());
        }

        public void SendHello()
        {
            var w = new NetDataWriter();
            w.PutId(MessageId.Hello);
            w.Put(Wire.ProtocolVersion);
            w.Put(System.Environment.MachineName);
            Net.SendToServer(w.CopyData());
        }
    }
}