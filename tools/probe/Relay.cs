using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace SptProbe;

/// <summary>
/// One-way delay / jitter / loss injector, so "跨洋 150-250ms" stops being an
/// assumption you cannot reproduce.
///
/// One UDP socket does both directions: a packet arriving from the configured host
/// endpoint is forwarded to the last client that spoke, anything else is forwarded
/// to the host. That keeps replies coming from the address the client dialled, which
/// is what LiteNetLib (and every other UDP stack) expects.
///
/// Delay is applied per direction, so --delay 100 means roughly 200 ms round trip.
/// </summary>
internal sealed class UdpRelay : IDisposable
{
    private readonly UdpClient _sock;
    private readonly IPEndPoint _host;
    private readonly int _delayMs;
    private readonly int _jitterMs;
    private readonly double _loss;
    private readonly Random _rng = new Random(20261021);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<Queued> _queue = new List<Queued>();

    private IPEndPoint _client;
    private long _fromClient, _fromHost, _dropped, _forwarded, _peakQueue, _resets;

    private struct Queued
    {
        public long Due;
        public IPEndPoint To;
        public byte[] Data;
    }

    public UdpRelay(int listenPort, string host, int hostPort, int delayMs, int jitterMs, double lossPercent)
    {
        _sock = new UdpClient(new IPEndPoint(IPAddress.Any, listenPort));
        _sock.Client.ReceiveBufferSize = 1 << 20;
        _sock.Client.SendBufferSize = 1 << 20;

        _host = new IPEndPoint(Resolve(host), hostPort);
        _delayMs = Math.Max(0, delayMs);
        _jitterMs = Math.Max(0, jitterMs);
        _loss = Math.Clamp(lossPercent, 0, 100) / 100.0;
    }

    private static IPAddress Resolve(string host)
    {
        if (IPAddress.TryParse(host, out var parsed)) return parsed;
        foreach (var a in Dns.GetHostAddresses(host))
            if (a.AddressFamily == AddressFamily.InterNetwork) return a;
        throw new Exception("cannot resolve " + host);
    }

    public void Run(int deadlineSeconds)
    {
        var local = (IPEndPoint)_sock.Client.LocalEndPoint;
        Console.WriteLine($"[relay] listen udp {local.Port} -> {_host}  delay={_delayMs}ms ±{_jitterMs}  loss={_loss * 100:0.##}%  (RTT ~{_delayMs * 2}ms)");

        var deadline = Stopwatch.StartNew();
        long lastReport = -1000;

        while (deadline.Elapsed.TotalSeconds < deadlineSeconds)
        {
            // drain everything the socket holds before scheduling
            int guard = 0;
            while (_sock.Available > 0 && guard++ < 4096)
            {
                IPEndPoint from = new IPEndPoint(IPAddress.Any, 0);
                byte[] data;
                try
                {
                    data = _sock.Receive(ref from);
                }
                catch (SocketException e) when (e.SocketErrorCode == SocketError.ConnectionReset)
                {
                    // 10054 means a previous send reached a closed port and the ICMP
                    // unreachable came back as a receive error. UDP is connectionless:
                    // that is news about an old packet, not a reason to stop relaying.
                    _resets++;
                    continue;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                OnPacket(from, data);
            }

            FlushDue();

            if (deadline.ElapsedMilliseconds - lastReport >= 1000)
            {
                lastReport = deadline.ElapsedMilliseconds;
                Report();
            }

            Thread.Sleep(1);
        }

        Report();
    }

    private void OnPacket(IPEndPoint from, byte[] data)
    {
        bool fromHost = from.Equals(_host);

        if (fromHost) _fromHost++;
        else { _client = from; _fromClient++; }

        if (_loss > 0 && _rng.NextDouble() < _loss)
        {
            _dropped++;
            return;
        }

        IPEndPoint to = fromHost ? _client : _host;
        if (to == null) return;            // host spoke before any client exists

        long due = _clock.ElapsedMilliseconds + _delayMs
                   + (_jitterMs > 0 ? _rng.Next(-_jitterMs, _jitterMs + 1) : 0);

        _queue.Add(new Queued { Due = due, To = to, Data = data });
        if (_queue.Count > _peakQueue) _peakQueue = _queue.Count;
    }

    /// <summary>Send everything that is due, preserving arrival order within a batch.</summary>
    private void FlushDue()
    {
        if (_queue.Count == 0) return;

        long now = _clock.ElapsedMilliseconds;
        List<Queued> keep = null;

        for (int i = 0; i < _queue.Count; i++)
        {
            Queued q = _queue[i];
            if (q.Due > now)
            {
                keep ??= new List<Queued>(_queue.Count);
                keep.Add(q);
                continue;
            }

            try { _sock.Send(q.Data, q.Data.Length, q.To); _forwarded++; }
            catch (SocketException) { }
        }

        _queue.Clear();
        if (keep != null) _queue.AddRange(keep);
    }

    private void Report()
    {
        Console.WriteLine($"[relay] up={_fromClient} down={_fromHost} fwd={_forwarded} dropped={_dropped} icmp_reset={_resets} inflight={_queue.Count} peak={_peakQueue}");
    }

    public void Dispose() => _sock.Close();
}
