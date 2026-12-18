using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using LiteNetLib.Utils;

namespace SeaPowerTogether.Net
{
    /// <summary>
    /// Wire protocol. Every message starts with a one-byte MessageId so the
    /// receiver can dispatch without a registry.
    ///
    /// The session is deliberately one-directional in authority: the host owns the
    /// simulation, the guest owns nothing but its camera and its orders.
    /// Anything a guest wants to happen travels to the host as a Command and
    /// comes back as part of the Snapshot stream.
    /// </summary>
    public enum MessageId : byte
    {
        Hello             = 1,   // guest -> host: name, protocol version
        Welcome           = 2,   // host -> guest: accepted/refused + host name
        SceneInfo         = 3,   // host -> guest: name, size, block size, payload hash
        SceneChunk        = 4,   // host -> guest: one block of the scene payload
        SceneReady        = 5,   // guest -> host: scene loaded, waiting for first snapshot
        Snapshot          = 6,   // host -> guest: unit state batch
        Command           = 7,   // guest -> host: an order the guest issued
        TimeState         = 8,   // host -> guest: authoritative clock state
        TimeRequest       = 9,   // guest -> host: this guest asked for a speed / pause
        PlayerState       = 10,  // host -> guest: roster with each player's request
        Ping              = 11,  // both: round-trip probe
        Pong              = 12,  // both: reply to Ping
        Chat              = 13,  // both: short text line for the HUD log
        SceneChunkRequest = 14,  // guest -> host: please send one block
        SceneAbort        = 15,  // either -> either: transfer stopped, reason attached
    }

    public enum CommandKind : byte
    {
        MoveTo           = 1,  // unitId, lat, lon
        AttackUnit       = 2,  // unitId, targetId
        SetSpeed         = 3,  // unitId, speedKnots
        ClearWaypoints   = 4,  // unitId
        SetWeaponPosture = 5,  // unitId, posture
        AiTask           = 6,  // taskKind, unitId, subjectId, centre, radius, standoff, bearing
    }

    /// <summary>Why a scene transfer stopped before the guest held a complete payload.</summary>
    public enum SceneAbortReason : byte
    {
        None         = 0,
        Timeout      = 1,  // host: no request arrived for HostStallSeconds while sending
        TooLarge     = 2,  // host: payload larger than SceneWire.MaxTotalBytes
        HashMismatch = 3,  // guest: assembled payload does not hash to SceneInfo.PayloadHash
        BadRequest   = 4,  // host: offset/length outside the payload
        NoMission    = 5,  // host: capture failed (no mission loaded / SaveGame produced nothing)
    }

    internal static class Wire
    {
        /// <summary>
        /// Still 1: the pull-driven transfer is only *available* right now, not wired
        /// in, so the bytes on the wire have not changed yet. Bump this to 2 in the same
        /// change that switches SceneInfo to WriteSceneInfo/ReadSceneInfo and replaces
        /// the pump - a version number that runs ahead of the format is worse than none,
        /// because a mismatched pair then connects and parses garbage instead of being
        /// refused at Hello.
        /// </summary>
        public const byte ProtocolVersion = 2;

        public static void PutId(this NetDataWriter w, MessageId id) => w.Put((byte)id);

        /// <summary>Chunked string for scene payloads; empty string encodes as 0 bytes.</summary>
        public static void PutBytesBlob(this NetDataWriter w, byte[] data)
        {
            w.Put(data == null ? 0 : data.Length);
            if (data != null && data.Length > 0) w.Put(data);
        }
    }

    /// <summary>
    /// Scene payload transport: the guest drives, the host answers.
    ///
    /// A pull design was chosen over the old "pump N blocks every frame" loop for two
    /// reasons. Throughput becomes bounded by RTT instead of by whatever the frame
    /// rate lets us push into the reliable channel, and losing a block costs one
    /// block instead of stalling the whole transfer. It also removes the background
    /// pump state entirely, which is where the session used to wedge in SendingScene
    /// with a null payload and no way back.
    ///
    /// Rules both sides must keep to stay compatible:
    ///   * the host slices on <see cref="ChunkSize"/> boundaries; the final block is
    ///     whatever is left (use <see cref="BlockLength"/>)
    ///   * blocks travel on <see cref="Channel"/>, which requires
    ///     <c>NetManager.ChannelsCount &gt;= 2</c> - the default is 1 and sending on a
    ///     channel that does not exist is silently dropped
    ///   * blocks are <see cref="DeliveryMethod.ReliableOrdered"/>; the guest may hold
    ///     up to <see cref="WindowSize"/> requests in flight
    ///   * a request that gets no answer within <see cref="RequestTimeoutSeconds"/> is
    ///     re-sent with an incremented attempt, at most <see cref="MaxRetries"/> times,
    ///     then the guest aborts
    ///   * the guest verifies <see cref="SceneInfo.PayloadHash"/> before loading; a
    ///     mismatch is aborted, never loaded
    ///
    /// NOTE: SceneInfo changed shape in protocol 2. Whatever sends it and whatever
    /// parses it must both move to <see cref="WriteSceneInfo"/> /
    /// <see cref="ReadSceneInfo"/> in the same change, or the guest reads garbage.
    /// </summary>
    public static class SceneWire
    {
        /// <summary>Bytes per block. Kept well under a 1500 byte MTU so one block is one datagram.</summary>
        public const int ChunkSize = 1200;

        /// <summary>Dedicated LiteNetLib channel for the payload (requires ChannelsCount >= 2).</summary>
        public const byte Channel = 1;

        /// <summary>Refuse anything larger than this; a save is a few MB, not a few hundred.</summary>
        public const int MaxTotalBytes = 64 * 1024 * 1024;

        /// <summary>
        /// Requests the guest may keep in flight. Throughput is window * ChunkSize / RTT,
        /// so this is the single most effective knob: tools/probe measured 157 KB/s at 8,
        /// 605 KB/s at 32 and 1149 KB/s at 64 on loopback, saturating there. At a 200 ms
        /// RTT that extrapolates to roughly 48 / 192 / 375 KB/s - i.e. a 2 MB save lands
        /// in ~42 s, ~11 s or ~6 s. 32 is the conservative middle; raise to 64 on a LAN
        /// or a virtual overlay that can take the burst.
        /// </summary>
        public const int WindowSize = 32;

        /// <summary>
        /// Per-request liveness check, NOT loss recovery: blocks ride a reliable ordered
        /// channel, so real packet loss is retransmitted below us and a block that has
        /// not arrived means the host stalled. A long timeout therefore only makes a
        /// stall longer - measured, a 6% drop rate cost 85 s instead of 13 s with 5 s.
        /// Keep it just above a couple of RTTs.
        /// </summary>
        public const float RequestTimeoutSeconds = 2f;
        public const int MaxRetries = 3;
        public const float HostStallSeconds = 30f;
        public const int MaxMissionNameLength = 260;
        public const int MaxDetailLength = 160;

        /// <summary>SHA-256 of the whole payload, first 8 bytes.</summary>
        public static ulong HashOf(byte[] data)
        {
            if (data == null) return 0UL;
            using (var sha = SHA256.Create())
            {
                var digest = sha.ComputeHash(data);
                return BitConverter.ToUInt64(digest, 0);
            }
        }

        public static string HashText(ulong hash) => hash.ToString("x16");

        public static int BlockCount(int totalBytes, int chunkSize)
        {
            if (totalBytes <= 0 || chunkSize <= 0) return 0;
            return (totalBytes + chunkSize - 1) / chunkSize;
        }

        /// <summary>Length of block <paramref name="index"/>; the tail block is shorter.</summary>
        public static int BlockLength(int totalBytes, int chunkSize, int index)
        {
            if (totalBytes <= 0 || chunkSize <= 0) return 0;
            int offset = index * chunkSize;
            if (offset < 0 || offset >= totalBytes) return 0;
            return Math.Min(chunkSize, totalBytes - offset);
        }

        // ── SceneInfo ────────────────────────────────────────────────────────

        public static void WriteSceneInfo(NetDataWriter w, string missionFileName, int totalBytes, int chunkSize, ulong payloadHash)
        {
            w.Put((byte)MessageId.SceneInfo);
            w.Put(missionFileName ?? "");
            w.Put(totalBytes);
            w.Put((ushort)chunkSize);
            w.Put(payloadHash);
        }

        public static void ReadSceneInfo(NetDataReader r, out string missionFileName, out int totalBytes, out int chunkSize, out ulong payloadHash)
        {
            missionFileName = r.GetString(MaxMissionNameLength);
            totalBytes = r.GetInt();
            chunkSize = r.GetUShort();
            payloadHash = r.GetULong();
        }

        // ── SceneChunk ───────────────────────────────────────────────────────

        public static void WriteSceneChunk(NetDataWriter w, byte[] buffer, int offset, int length)
        {
            w.Put((byte)MessageId.SceneChunk);
            w.Put(offset);
            w.Put((ushort)length);
            w.Put(buffer, offset, length);
        }

        /// <summary>Reads a block; <paramref name="payload"/> is a fresh copy the caller keeps.</summary>
        public static bool ReadSceneChunk(NetDataReader r, out int offset, out int length, out byte[] payload)
        {
            offset = r.GetInt();
            length = r.GetUShort();
            payload = r.GetRemainingBytes();
            return payload != null && payload.Length >= length;
        }

        // ── SceneChunkRequest ────────────────────────────────────────────────

        public static void WriteSceneChunkRequest(NetDataWriter w, int offset, int length, byte attempt)
        {
            w.Put((byte)MessageId.SceneChunkRequest);
            w.Put(offset);
            w.Put((ushort)length);
            w.Put(attempt);
        }

        public static void ReadSceneChunkRequest(NetDataReader r, out int offset, out int length, out byte attempt)
        {
            offset = r.GetInt();
            length = r.GetUShort();
            attempt = r.GetByte();
        }

        // ── SceneAbort ───────────────────────────────────────────────────────

        public static void WriteSceneAbort(NetDataWriter w, SceneAbortReason reason, string detail)
        {
            w.Put((byte)MessageId.SceneAbort);
            w.Put((byte)reason);
            w.Put(detail ?? "");
        }

        public static void ReadSceneAbort(NetDataReader r, out SceneAbortReason reason, out string detail)
        {
            reason = (SceneAbortReason)r.GetByte();
            detail = r.GetString(MaxDetailLength);
        }
    }

    /// <summary>
    /// Scene payload split into blocks, reassembled on the guest.
    ///
    /// Accept is idempotent per offset: a retried request can deliver the same block
    /// twice, and counting it twice would let <see cref="Complete"/> fire with holes
    /// in the buffer - the hash check then fails and the whole transfer restarts, which
    /// reads in the log like a random timeout rather than a bookkeeping bug.
    /// </summary>
    public sealed class SceneTransfer
    {
        public string MissionFileName = "";
        public int TotalBytes;
        public int ChunkSize = SceneWire.ChunkSize;
        public ulong PayloadHash;
        public byte[] Buffer;

        /// <summary>Bytes held, counting each offset once.</summary>
        public int Received;

        private readonly Dictionary<int, int> _blocks = new Dictionary<int, int>();

        public bool Complete => Buffer != null && TotalBytes > 0 && Received >= TotalBytes;
        public int BlocksHeld => _blocks.Count;
        public int BlockCount => SceneWire.BlockCount(TotalBytes, ChunkSize);

        public void Begin(string missionFileName, int totalBytes)
            => Begin(missionFileName, totalBytes, SceneWire.ChunkSize, 0UL);

        public void Begin(string missionFileName, int totalBytes, int chunkSize, ulong payloadHash)
        {
            MissionFileName = missionFileName ?? "";
            TotalBytes = totalBytes;
            ChunkSize = chunkSize > 0 ? chunkSize : SceneWire.ChunkSize;
            PayloadHash = payloadHash;
            Buffer = totalBytes > 0 ? new byte[totalBytes] : null;
            Received = 0;
            _blocks.Clear();
        }

        /// <summary>Copy one block in. Returns false when it is out of range or already held.</summary>
        public bool Accept(int offset, byte[] chunk, int length)
        {
            if (Buffer == null || chunk == null) return false;
            if (offset < 0 || length <= 0 || offset + length > Buffer.Length) return false;
            if (_blocks.ContainsKey(offset)) return false;

            Array.Copy(chunk, 0, Buffer, offset, length);
            _blocks[offset] = length;
            Received += length;
            return true;
        }

        /// <summary>True when the assembled payload matches SceneInfo's hash (or no hash was supplied).</summary>
        public bool VerifyHash()
            => PayloadHash == 0UL || (Buffer != null && SceneWire.HashOf(Buffer) == PayloadHash);

        public void Clear()
        {
            Buffer = null;
            TotalBytes = 0;
            Received = 0;
            _blocks.Clear();
        }
    }
}

