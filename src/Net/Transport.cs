using System;
using System.Collections.Generic;
using LiteNetLib;
using LiteNetLib.Utils;

namespace SeaPowerTogether.Net
{
    /// <summary>
    /// Thin LiteNetLib wrapper: one host, any number of guests. The transport
    /// stays policy-free; session rules live in CoopSession.
    /// </summary>
    public sealed class Transport : IDisposable
    {
        public const string ConnectKey = "SeaPowerTogether/1";

        private readonly EventBasedNetListener _listener = new EventBasedNetListener();
        private readonly Dictionary<int, NetPeer> _guests = new Dictionary<int, NetPeer>();
        private NetManager _net;
        private NetPeer _serverPeer;

        public bool IsHost { get; private set; }
        public bool IsRunning => _net != null;
        public int GuestCount => _guests.Count;
        public int LatencyMs => _serverPeer?.Ping ?? 0;
        public bool IsConnectedToHost => _serverPeer != null && _serverPeer.ConnectionState == ConnectionState.Connected;

        /// <summary>Host-side: true while at least one guest is connected.</summary>
        public bool HasGuests => IsHost && _guests.Count > 0;

        public event Action<NetPeer> PeerConnected;
        public event Action<NetPeer> PeerDisconnected;
        public event Action<NetPeer, NetDataReader> MessageReceived;

        public Transport()
        {
            _listener.NetworkReceiveEvent += (peer, reader, channel, method) =>
            {
                try { MessageReceived?.Invoke(peer, reader); }
                catch (Exception e) { Plugin.Log.LogError("[Net] receive handler: " + e); }
            };
            _listener.PeerConnectedEvent += peer =>
            {
                if (IsHost) _guests[peer.Id] = peer;
                else _serverPeer = peer;
                Plugin.Log.LogInfo("[Net] peer connected: " + peer.Address + ":" + peer.Port);
                try { PeerConnected?.Invoke(peer); } catch (Exception e) { Plugin.Log.LogError(e.ToString()); }
            };
            _listener.PeerDisconnectedEvent += (peer, info) =>
            {
                _guests.Remove(peer.Id);
                if (!IsHost && _serverPeer != null && _serverPeer.Id == peer.Id) _serverPeer = null;
                Plugin.Log.LogInfo("[Net] peer disconnected: " + peer.Address + " (" + info.Reason + ")");
                try { PeerDisconnected?.Invoke(peer); } catch (Exception e) { Plugin.Log.LogError(e.ToString()); }
            };
            _listener.ConnectionRequestEvent += request => request.AcceptIfKey(ConnectKey);
        }

        private NetManager CreateManager()
        {
            var m = new NetManager(_listener)
            {
                AutoRecycle = true,
                ReuseAddress = true,
                DisconnectTimeout = 20000,
                PingInterval = 1000,
                EnableStatistics = true,
                ChannelsCount = 2,   // 0 = control/state, 1 = scene payload (SceneWire.Channel)
            };
            return m;
        }

        public bool StartHost(int port)
        {
            Stop();
            IsHost = true;
            _net = CreateManager();
            if (!_net.Start(port))
            {
                _net = null;
                return false;
            }
            Plugin.Log.LogInfo("[Net] hosting UDP " + port);
            return true;
        }

        public void StartClient(string address, int port)
        {
            Stop();
            IsHost = false;
            _net = CreateManager();
            _net.Start();
            _serverPeer = _net.Connect(address, port, ConnectKey);
            Plugin.Log.LogInfo("[Net] connecting " + address + ":" + port);
        }

        public void Stop()
        {
            try { _net?.Stop(); } catch { }
            _net = null;
            _serverPeer = null;
            _guests.Clear();
        }

        public void Poll()
        {
            _net?.PollEvents();
        }

        public void SendToServer(byte[] data, DeliveryMethod delivery = DeliveryMethod.ReliableOrdered)
        {
            _serverPeer?.Send(data, delivery);
        }

        public void BroadcastToClients(byte[] data, DeliveryMethod delivery = DeliveryMethod.ReliableOrdered)
        {
            foreach (var p in _guests.Values) p.Send(data, delivery);
        }

        /// <summary>
        /// Send on an explicit channel. Requires NetManager.ChannelsCount &gt;= channel + 1;
        /// the default is 1, and sending on a channel that does not exist is dropped silently.
        /// </summary>
        public void BroadcastToClients(byte[] data, DeliveryMethod delivery, byte channel)
        {
            foreach (var p in _guests.Values) p.Send(data, channel, delivery);
        }

        public void SendToServer(byte[] data, DeliveryMethod delivery, byte channel)
        {
            _serverPeer?.Send(data, channel, delivery);
        }

        public void SendTo(NetPeer peer, byte[] data, DeliveryMethod delivery = DeliveryMethod.ReliableOrdered)
        {
            peer?.Send(data, delivery);
        }

        public byte[] Build(Action<NetDataWriter> write)
        {
            var w = new NetDataWriter();
            write(w);
            return w.CopyData();
        }

        public void Dispose() => Stop();
    }
}
