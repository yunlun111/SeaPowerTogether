using System.Diagnostics;
using System.Security.Cryptography;
using LiteNetLib;
using LiteNetLib.Utils;

namespace SptProbe;

/// <summary>
/// Wire constants for the Sea Power Together scene handshake.
///
/// Deliberately duplicated from <c>src/Net/Messages.cs</c> (SceneWire) rather than
/// shared: this tool is a contract test, and an independent implementation is what
/// catches a field order or a constant that drifted between the two sides. If the
/// plugin changes the wire, this file has to follow or the probe fails against the
/// real host - which is the point.
/// </summary>
internal static class Wire
{
    public const string ConnectKey = "SeaPowerTogether/1";

    /// <summary>
    /// Bumped to 2 together with the pull-driven transfer (SceneInfo carries a block
    /// size and a payload hash). The host refuses a mismatch at Hello, so this has to
    /// track src/Net/Messages.cs or the probe is refused before anything runs.
    /// </summary>
    public const byte ProtocolVersion = 2;

    public const byte IdHello = 1;
    public const byte IdWelcome = 2;
    public const byte IdSceneInfo = 3;
    public const byte IdSceneChunk = 4;
    public const byte IdSceneReady = 5;
    public const byte IdSceneChunkRequest = 14;
    public const byte IdSceneAbort = 15;

    public const int ChunkSize = 1200;
    public const byte Channel = 1;
    public const int WindowSize = 32;
    public const int RequestTimeoutMs = 2000;
    public const int MaxRetries = 3;
    public const int HostStallMs = 30000;
    public const int MaxTotalBytes = 64 * 1024 * 1024;

    /// <summary>Deterministic filler so a round trip can verify content, not just length.</summary>
    public static byte PatternByte(int i) => (byte)((i * 31 + 7) & 0xFF);

    public static byte[] MakePayload(int size)
    {
        var data = new byte[size];
        for (int i = 0; i < size; i++) data[i] = PatternByte(i);
        return data;
    }

    public static ulong HashOf(byte[] data)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToUInt64(sha.ComputeHash(data), 0);
    }

    public static int BlockCount(int total) => total <= 0 ? 0 : (total + ChunkSize - 1) / ChunkSize;

    public static int BlockLength(int total, int index) => Math.Min(ChunkSize, total - index * ChunkSize);

    public static string Reason(byte r) => r switch
    {
        1 => "Timeout",
        2 => "TooLarge",
        3 => "HashMismatch",
        4 => "BadRequest",
        5 => "NoMission",
        _ => "None",
    };
}

/// <summary>
/// Mock host: owns a synthetic payload and answers block requests. Lets the guest
/// half of the protocol be exercised with no game running and no second machine.
/// </summary>
internal sealed class MockHost : IDisposable
{
    private readonly NetManager _net;
    private readonly EventBasedNetListener _listener = new();
    private readonly byte[] _payload;
    private readonly ulong _hash;
    private readonly int _port;
    private readonly int _dropEvery;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private NetPeer _guest;
    private long _lastRequestAt;
    private int _requestCounter;

    public bool Done { get; private set; }
    public bool Failed { get; private set; }
    public string Result { get; private set; } = "";
    public int RequestsServed { get; private set; }
    public int ChunksSent { get; private set; }
    public int ChunksDropped { get; private set; }

    public MockHost(int port, int payloadSize, int dropEvery)
    {
        _payload = Wire.MakePayload(payloadSize);
        _hash = Wire.HashOf(_payload);
        _port = port;
        _dropEvery = dropEvery;

        _listener.ConnectionRequestEvent += r => r.AcceptIfKey(Wire.ConnectKey);
        _listener.PeerConnectedEvent += OnConnected;
        _listener.PeerDisconnectedEvent += (p, info) =>
        {
            if (!Done && !Failed) Fail("guest disconnected: " + info.Reason);
        };
        _listener.NetworkReceiveEvent += OnReceive;

        _net = new NetManager(_listener)
        {
            AutoRecycle = true,
            DisconnectTimeout = 20000,
            PingInterval = 1000,
            ChannelsCount = 2,      // required: the payload rides on channel 1
        };
    }

    public void Start()
    {
        if (!_net.Start(_port)) throw new Exception("host could not bind UDP " + _port);
        Console.WriteLine($"[host] listening udp {_port}  payload={_payload.Length}B  hash={_hash:x16}  dropEvery={_dropEvery}");
    }

    private void OnConnected(NetPeer peer)
    {
        _guest = peer;
        var w = new NetDataWriter();
        w.Put(Wire.IdWelcome);
        w.Put(true);
        w.Put("PROBE-HOST");
        peer.Send(w, DeliveryMethod.ReliableOrdered);
        Console.WriteLine($"[host] guest {peer.Address}:{peer.Port} connected, Welcome sent");
    }

    private void OnReceive(NetPeer peer, NetPacketReader reader, byte channel, DeliveryMethod method)
    {
        byte id = reader.GetByte();

        switch (id)
        {
            case Wire.IdHello:
            {
                byte version = reader.GetByte();
                string name = reader.GetString(64);
                Console.WriteLine($"[host] Hello from '{name}' (protocol v{version})");

                var w = new NetDataWriter();
                w.Put(Wire.IdSceneInfo);
                w.Put("SPT_PROBE.ini");
                w.Put(_payload.Length);
                w.Put((ushort)Wire.ChunkSize);
                w.Put(_hash);
                peer.Send(w, DeliveryMethod.ReliableOrdered);

                _lastRequestAt = _clock.ElapsedMilliseconds;
                Console.WriteLine($"[host] SceneInfo sent  total={_payload.Length}  chunk={Wire.ChunkSize}  blocks={Wire.BlockCount(_payload.Length)}");
                break;
            }

            case Wire.IdSceneChunkRequest:
            {
                int offset = reader.GetInt();
                int length = reader.GetUShort();
                byte attempt = reader.GetByte();
                RequestsServed++;
                _lastRequestAt = _clock.ElapsedMilliseconds;

                bool valid = offset >= 0 && length > 0
                             && offset % Wire.ChunkSize == 0
                             && offset + length <= _payload.Length
                             && length == Wire.BlockLength(_payload.Length, offset / Wire.ChunkSize);
                if (!valid)
                {
                    Abort(peer, 4, $"bad request offset={offset} len={length}");
                    break;
                }

                _requestCounter++;
                if (_dropEvery > 0 && _requestCounter % _dropEvery == 0)
                {
                    ChunksDropped++;
                    Console.WriteLine($"[host] DROPPING offset={offset} (attempt={attempt}) to exercise retry");
                    break;
                }

                var w = new NetDataWriter();
                w.Put(Wire.IdSceneChunk);
                w.Put(offset);
                w.Put((ushort)length);
                w.Put(_payload, offset, length);
                peer.Send(w, Wire.Channel, DeliveryMethod.ReliableOrdered);
                ChunksSent++;
                break;
            }

            case Wire.IdSceneReady:
                Done = true;
                Result = $"guest ready after {RequestsServed} requests, {ChunksSent} chunks sent, {ChunksDropped} dropped";
                Console.WriteLine("[host] SceneReady received - transfer complete");
                break;

            case Wire.IdSceneAbort:
            {
                byte reason = reader.GetByte();
                string detail = reader.GetString(160);
                Fail($"guest aborted: {Wire.Reason(reason)} ({detail})");
                break;
            }

            default:
                Console.WriteLine($"[host] unexpected message id {id}");
                break;
        }
    }

    private void Abort(NetPeer peer, byte reason, string detail)
    {
        var w = new NetDataWriter();
        w.Put(Wire.IdSceneAbort);
        w.Put(reason);
        w.Put(detail);
        peer.Send(w, DeliveryMethod.ReliableOrdered);
        Fail($"host aborted: {Wire.Reason(reason)} ({detail})");
    }

    private void Fail(string why)
    {
        Failed = true;
        Result = why;
        Console.WriteLine("[host] FAIL " + why);
    }

    public void Poll()
    {
        _net.PollEvents();
        if (_guest != null && !Done && !Failed && _lastRequestAt > 0
            && _clock.ElapsedMilliseconds - _lastRequestAt > Wire.HostStallMs)
            Fail($"no request for {Wire.HostStallMs}ms");
    }

    public void Dispose() => _net.Stop();
}

/// <summary>
/// Probe guest: pulls the payload block by block, keeping a window of requests in
/// flight, retrying timed-out blocks, then verifies the hash before saying ready.
/// </summary>
internal sealed class ProbeGuest : IDisposable
{
    private readonly NetManager _net;
    private readonly EventBasedNetListener _listener = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly string _host;
    private readonly int _port;
    private readonly int _timeoutMs;
    private readonly int _window;
    private readonly bool _checkPattern;

    private NetPeer _peer;
    private byte[] _buffer;
    private ulong _expectedHash;
    private int _total;
    private int _chunkSize = Wire.ChunkSize;
    private int _blockCount;
    private long _infoAt = -1;
    private int _received;

    private readonly HashSet<int> _held = new();
    private readonly Dictionary<int, int> _attempts = new();
    private readonly Dictionary<int, long> _sentAt = new();
    private int _nextBlock;
    private int _requestsSent;
    private int _retries;

    public bool Done { get; private set; }
    public bool Failed { get; private set; }
    public string Result { get; private set; } = "";
    public bool Connected => _peer != null && _peer.ConnectionState == ConnectionState.Connected;

    public ProbeGuest(string host, int port, int timeoutMs, int window, bool checkPattern)
    {
        _window = window > 0 ? window : Wire.WindowSize;
        _host = host;
        _port = port;
        _timeoutMs = timeoutMs;
        _checkPattern = checkPattern;

        _listener.PeerConnectedEvent += p =>
        {
            _peer = p;
            var w = new NetDataWriter();
            w.Put(Wire.IdHello);
            w.Put(Wire.ProtocolVersion);
            w.Put("PROBE-GUEST");
            p.Send(w, DeliveryMethod.ReliableOrdered);
            Console.WriteLine($"[guest] connected to {p.Address}:{p.Port}, Hello sent");
        };
        _listener.PeerDisconnectedEvent += (p, info) =>
        {
            if (!Done && !Failed) Fail("disconnected: " + info.Reason);
        };
        _listener.NetworkErrorEvent += (ep, err) => Console.WriteLine($"[guest] net error {ep} {err}");
        _listener.NetworkReceiveEvent += OnReceive;

        _net = new NetManager(_listener)
        {
            AutoRecycle = true,
            DisconnectTimeout = 20000,
            PingInterval = 1000,
            ChannelsCount = 2,
        };
    }

    public void Start()
    {
        _net.Start();
        _net.Connect(_host, _port, Wire.ConnectKey);
        Console.WriteLine($"[guest] connecting {_host}:{_port}");
    }

    private void OnReceive(NetPeer peer, NetPacketReader reader, byte channel, DeliveryMethod method)
    {
        byte id = reader.GetByte();

        switch (id)
        {
            case Wire.IdWelcome:
            {
                bool ok = reader.GetBool();
                string msg = reader.GetString(128);
                Console.WriteLine($"[guest] Welcome ok={ok} host='{msg}'");
                if (!ok) Fail("refused: " + msg);
                break;
            }

            case Wire.IdSceneInfo:
            {
                string mission = reader.GetString(260);
                _total = reader.GetInt();
                _chunkSize = reader.GetUShort();
                _expectedHash = reader.GetULong();
                _infoAt = _clock.ElapsedMilliseconds;

                if (_total <= 0 || _total > Wire.MaxTotalBytes)
                {
                    Fail($"SceneInfo total={_total} outside 1..{Wire.MaxTotalBytes}");
                    return;
                }
                if (_chunkSize <= 0 || _chunkSize > 1400)
                {
                    Fail($"SceneInfo chunkSize={_chunkSize} is not MTU safe");
                    return;
                }

                _buffer = new byte[_total];
                _blockCount = (_total + _chunkSize - 1) / _chunkSize;
                _held.Clear(); _attempts.Clear(); _sentAt.Clear();
                _nextBlock = 0; _received = 0;

                Console.WriteLine($"[guest] SceneInfo mission='{mission}' total={_total} chunk={_chunkSize} blocks={_blockCount} hash={_expectedHash:x16}");
                break;
            }

            case Wire.IdSceneChunk:
            {
                int offset = reader.GetInt();
                int length = reader.GetUShort();
                byte[] payload = reader.GetRemainingBytes();

                if (_buffer == null || offset < 0 || length <= 0 || offset + length > _buffer.Length
                    || offset % _chunkSize != 0)
                {
                    Abort(4, $"bad chunk offset={offset} len={length}");
                    return;
                }

                int block = offset / _chunkSize;
                _sentAt.Remove(block);

                if (!_held.Add(block))
                {
                    Console.WriteLine($"[guest] duplicate block {block} ignored");
                    return;
                }

                Array.Copy(payload, 0, _buffer, offset, length);
                _received += length;
                IssueMore();

                if (_held.Count == _blockCount) Complete();
                break;
            }

            case Wire.IdSceneAbort:
            {
                byte reason = reader.GetByte();
                string detail = reader.GetString(160);
                Fail($"host aborted: {Wire.Reason(reason)} ({detail})");
                break;
            }

            default:
                Console.WriteLine($"[guest] unexpected message id {id}");
                break;
        }
    }

    private void IssueMore()
    {
        if (_peer == null || _buffer == null) return;
        while (_sentAt.Count < _window && _nextBlock < _blockCount)
            Request(_nextBlock++);
    }

    private void Request(int block)
    {
        int offset = block * _chunkSize;
        int length = Math.Min(_chunkSize, _total - offset);
        int attempt = _attempts.GetValueOrDefault(block);

        var w = new NetDataWriter();
        w.Put(Wire.IdSceneChunkRequest);
        w.Put(offset);
        w.Put((ushort)length);
        w.Put((byte)attempt);
        _peer.Send(w, DeliveryMethod.ReliableOrdered);

        _requestsSent++;
        _sentAt[block] = _clock.ElapsedMilliseconds;
    }

    private void Complete()
    {
        long now = _clock.ElapsedMilliseconds;
        if (Wire.HashOf(_buffer) != _expectedHash)
        {
            Abort(3, $"hash mismatch (got {Wire.HashOf(_buffer):x16}, want {_expectedHash:x16})");
            return;
        }
        if (_checkPattern)
        {
            for (int i = 0; i < _buffer.Length; i++)
            {
                if (_buffer[i] != Wire.PatternByte(i))
                {
                    Abort(3, $"pattern mismatch at byte {i}");
                    return;
                }
            }
        }

        var w = new NetDataWriter();
        w.Put(Wire.IdSceneReady);
        _peer.Send(w, DeliveryMethod.ReliableOrdered);

        Done = true;
        double secs = Math.Max(0.001, (now - _infoAt) / 1000.0);
        Result = $"{_buffer.Length}B in {now - _infoAt}ms ({_buffer.Length / 1024.0 / secs:F0} KB/s), "
               + $"{_held.Count} blocks, {_requestsSent} requests, {_retries} retries";
        Console.WriteLine("[guest] hash verified, SceneReady sent");
    }

    private void CheckTimeouts()
    {
        if (_sentAt.Count == 0) return;
        long now = _clock.ElapsedMilliseconds;

        foreach (int block in _sentAt.Keys.ToList())
        {
            if (now - _sentAt[block] < _timeoutMs) continue;

            int attempts = _attempts.GetValueOrDefault(block) + 1;
            _attempts[block] = attempts;

            if (attempts >= Wire.MaxRetries)
            {
                Console.WriteLine($"[guest] block {block} gave up after {attempts} attempts");
                Abort(1, $"block {block} timed out");
                return;
            }

            _retries++;
            Console.WriteLine($"[guest] block {block} timed out, retry {attempts}/{Wire.MaxRetries - 1}");
            Request(block);
        }
    }

    private void Abort(byte reason, string detail)
    {
        if (_peer != null)
        {
            var w = new NetDataWriter();
            w.Put(Wire.IdSceneAbort);
            w.Put(reason);
            w.Put(detail);
            _peer.Send(w, DeliveryMethod.ReliableOrdered);
        }
        Fail($"aborting: {Wire.Reason(reason)} ({detail})");
    }

    private void Fail(string why)
    {
        Failed = true;
        Result = why;
        Console.WriteLine("[guest] FAIL " + why);
    }

    public void Poll()
    {
        _net.PollEvents();
        if (Done || Failed) return;
        IssueMore();
        CheckTimeouts();
    }

    public void Dispose() => _net.Stop();
}

internal sealed class Options
{
    public int Port = 17877;
    public int Size = 2 * 1024 * 1024;
    public int DropEvery = 0;
    public int TimeoutMs = Wire.RequestTimeoutMs;
    public int Window = Wire.WindowSize;
    public int DeadlineSeconds = 120;
    public bool Pattern = true;
    public string Host = "127.0.0.1";

    public int ListenPort = 7878;
    public string To = "127.0.0.1:7877";
    public int DelayMs = 100;
    public int JitterMs = 0;
    public double LossPercent = 0;

    public static Options Parse(string[] args)
    {
        var o = new Options();
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--port": o.Port = int.Parse(args[++i]); break;
                case "--size": o.Size = int.Parse(args[++i]); break;
                case "--drop-every": o.DropEvery = int.Parse(args[++i]); break;
                case "--timeout-ms": o.TimeoutMs = int.Parse(args[++i]); break;
                case "--window": o.Window = int.Parse(args[++i]); break;
                case "--deadline": o.DeadlineSeconds = int.Parse(args[++i]); break;
                case "--no-pattern": o.Pattern = false; break;
                case "--host": o.Host = args[++i]; break;
                case "--listen": o.ListenPort = int.Parse(args[++i]); break;
                case "--to": o.To = args[++i]; break;
                case "--delay": o.DelayMs = int.Parse(args[++i]); break;
                case "--jitter": o.JitterMs = int.Parse(args[++i]); break;
                case "--loss": o.LossPercent = double.Parse(args[++i]); break;
                default: throw new ArgumentException("unknown option " + args[i]);
            }
        }
        return o;
    }
}

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help") { Usage(); return 2; }

        string mode = args[0];
        Options o;
        try { o = Options.Parse(args.Skip(1).ToArray()); }
        catch (Exception e) { Console.WriteLine("bad arguments: " + e.Message); Usage(); return 2; }

        return mode switch
        {
            "roundtrip" => RoundTrip(o),
            "serve" => Serve(o),
            "pull" => Pull(o),
            "relay" => RelayMode(o),
            _ => Unknown(mode),
        };
    }

    private static int Unknown(string mode)
    {
        Console.WriteLine("unknown mode " + mode);
        Usage();
        return 2;
    }

    private static void Usage()
    {
        Console.WriteLine("spt-probe - Sea Power Together scene transfer probe");
        Console.WriteLine();
        Console.WriteLine("  roundtrip           mock host + guest in one process, no game needed");
        Console.WriteLine("  serve               run the mock host and wait for a guest");
        Console.WriteLine("  pull                act as the guest against a real (or mock) host");
        Console.WriteLine("  relay               forward listen -> to with delay / jitter / loss");
        Console.WriteLine();
        Console.WriteLine("  --port N            udp port (default 17877, the game uses 7877)");
        Console.WriteLine("  --size N            payload bytes for serve/roundtrip (default 2097152)");
        Console.WriteLine("  --drop-every N      host drops every Nth chunk to exercise retries");
        Console.WriteLine("  --timeout-ms N      per-request liveness check (default 2000)");
        Console.WriteLine("  --window N          requests kept in flight (default 32)");
        Console.WriteLine("  --deadline N        give up after N seconds (default 120)");
        Console.WriteLine("  --no-pattern        guest skips the content check (use against the game)");
        Console.WriteLine("  --host H            host address for pull (default 127.0.0.1)");
        Console.WriteLine();
        Console.WriteLine("  relay options:");
        Console.WriteLine("  --listen N          relay listen port (default 7878)");
        Console.WriteLine("  --to H:P            relay target (default 127.0.0.1:7877)");
        Console.WriteLine("  --delay N           one-way delay ms (default 100, so RTT ~200)");
        Console.WriteLine("  --jitter N          +/- jitter ms (default 0)");
        Console.WriteLine("  --loss N            drop probability percent (default 0)");
    }

    private static int RoundTrip(Options o)
    {
        Console.WriteLine($"=== roundtrip: payload={o.Size}B window={o.Window} dropEvery={o.DropEvery} port={o.Port} ===");
        using var host = new MockHost(o.Port, o.Size, o.DropEvery);
        host.Start();

        using var guest = new ProbeGuest("127.0.0.1", o.Port, o.TimeoutMs, o.Window, o.Pattern);
        guest.Start();

        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed.TotalSeconds < o.DeadlineSeconds)
        {
            host.Poll();
            guest.Poll();
            if (guest.Done || guest.Failed || host.Failed) break;
            Thread.Sleep(2);
        }

        // the guest marks itself done the instant it sends SceneReady; give the host a
        // moment to receive it, otherwise the summary reads "host: idle" on a pass
        if (guest.Done)
        {
            var settle = Stopwatch.StartNew();
            while (!host.Done && !host.Failed && settle.ElapsedMilliseconds < 1500)
            {
                host.Poll();
                Thread.Sleep(5);
            }
        }

        host.Poll();
        guest.Poll();

        bool pass = guest.Done && !guest.Failed && !host.Failed;
        Console.WriteLine();
        Console.WriteLine("host : " + (host.Done ? "OK  " : host.Failed ? "FAIL " : "idle ") + host.Result);
        Console.WriteLine("guest: " + (guest.Done ? "OK  " : guest.Failed ? "FAIL " : "idle ") + guest.Result);
        Console.WriteLine("PROBE RESULT: " + (pass ? "PASS" : "FAIL"));
        return pass ? 0 : 1;
    }

    private static int Serve(Options o)
    {
        using var host = new MockHost(o.Port, o.Size, o.DropEvery);
        host.Start();
        Console.WriteLine("[host] waiting for a guest (ctrl-c to stop)");

        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed.TotalSeconds < o.DeadlineSeconds && !host.Done && !host.Failed)
        {
            host.Poll();
            Thread.Sleep(5);
        }

        Console.WriteLine("host: " + (host.Done ? "OK" : "FAIL/idle") + " " + host.Result);
        Console.WriteLine("PROBE RESULT: " + (host.Done ? "PASS" : "FAIL"));
        return host.Done ? 0 : 1;
    }

    private static int Pull(Options o)
    {
        using var guest = new ProbeGuest(o.Host, o.Port, o.TimeoutMs, o.Window, o.Pattern);
        guest.Start();

        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed.TotalSeconds < o.DeadlineSeconds && !guest.Done && !guest.Failed)
        {
            guest.Poll();
            Thread.Sleep(2);
        }

        Console.WriteLine("guest: " + (guest.Done ? "OK" : "FAIL/idle") + " " + guest.Result);
        Console.WriteLine("PROBE RESULT: " + (guest.Done ? "PASS" : "FAIL"));
        return guest.Done ? 0 : 1;
    }

    private static int RelayMode(Options o)
    {
        string host = o.To;
        int port = 7877;
        int colon = o.To.LastIndexOf(':');
        if (colon > 0)
        {
            host = o.To.Substring(0, colon);
            port = int.Parse(o.To.Substring(colon + 1));
        }

        using var relay = new UdpRelay(o.ListenPort, host, port, o.DelayMs, o.JitterMs, o.LossPercent);
        relay.Run(o.DeadlineSeconds);
        return 0;
    }
}



