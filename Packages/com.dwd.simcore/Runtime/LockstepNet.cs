using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace Dwd.SimCore
{
    public sealed class LockstepConfig
    {
        public int TickRate = 20;
        public int TurnLengthTicks = 3;      // 150 ms per turn
        public int DelayTurns = 2;           // 300 ms input buffer (~2 turns ahead)
        public int DefaultPort = 27015;
    }

    public sealed class LockstepHello
    {
        public int ProtocolVersion = 1;
        public uint WorldSeed;
        public uint MapStaticHash;
        public int StartingTickets = 500;
        public uint CitySeed;
        public int CityBuildings;
        public int UnitCount;
        public bool EnableParallel = true;
        public bool EnableOutpostMode = true;
        public byte[] StaticFlagsRle = Array.Empty<byte>();
        public byte[] HeightMilliBytes = Array.Empty<byte>();

        public byte[] Serialize()
        {
            byte[] compressedHeight = DeflateCompress(HeightMilliBytes);
            using (var ms = new MemoryStream(128 + StaticFlagsRle.Length + compressedHeight.Length))
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write(ProtocolVersion);
                bw.Write(WorldSeed);
                bw.Write(MapStaticHash);
                bw.Write(StartingTickets);
                bw.Write(CitySeed);
                bw.Write(CityBuildings);
                bw.Write(UnitCount);
                bw.Write(EnableParallel);
                bw.Write(EnableOutpostMode);
                bw.Write(StaticFlagsRle.Length);
                if (StaticFlagsRle.Length > 0) bw.Write(StaticFlagsRle);
                bw.Write(compressedHeight.Length);
                if (compressedHeight.Length > 0) bw.Write(compressedHeight);
                bw.Flush();
                return ms.ToArray();
            }
        }

        public static LockstepHello Deserialize(byte[] data)
        {
            using (var ms = new MemoryStream(data))
            using (var br = new BinaryReader(ms))
            {
                var h = new LockstepHello
                {
                    ProtocolVersion = br.ReadInt32(),
                    WorldSeed = br.ReadUInt32(),
                    MapStaticHash = br.ReadUInt32(),
                    StartingTickets = br.ReadInt32(),
                    CitySeed = br.ReadUInt32(),
                    CityBuildings = br.ReadInt32(),
                    UnitCount = br.ReadInt32(),
                    EnableParallel = br.ReadBoolean(),
                    EnableOutpostMode = br.ReadBoolean()
                };
                int rleLen = br.ReadInt32();
                h.StaticFlagsRle = rleLen > 0 ? br.ReadBytes(rleLen) : Array.Empty<byte>();
                int hmLen = br.ReadInt32();
                if (hmLen > 0)
                {
                    byte[] compressed = br.ReadBytes(hmLen);
                    h.HeightMilliBytes = DeflateDecompress(compressed);
                }
                else
                {
                    h.HeightMilliBytes = Array.Empty<byte>();
                }
                return h;
            }
        }

        private static byte[] DeflateCompress(byte[] raw)
        {
            if (raw == null || raw.Length == 0) return Array.Empty<byte>();
            using (var ms = new MemoryStream(Math.Max(64, raw.Length / 4)))
            {
                using (var ds = new DeflateStream(ms, CompressionLevel.Fastest, leaveOpen: true))
                {
                    ds.Write(raw, 0, raw.Length);
                }
                return ms.ToArray();
            }
        }

        private static byte[] DeflateDecompress(byte[] data)
        {
            if (data == null || data.Length == 0) return Array.Empty<byte>();
            using (var src = new MemoryStream(data))
            using (var ds = new DeflateStream(src, CompressionMode.Decompress))
            using (var dst = new MemoryStream(Math.Max(256, data.Length * 4)))
            {
                ds.CopyTo(dst);
                return dst.ToArray();
            }
        }
    }

    public sealed class LockstepTurnBundle
    {
        public int TurnId;
        public int VerifiedTick;
        public ulong VerifiedHash;
        public long SendTicksUtcMs;
        public long EchoSendTicksUtcMs;
        public readonly List<SimCommand> Commands = new List<SimCommand>();

        public byte[] Serialize()
        {
            using (var ms = new MemoryStream(64 + Commands.Count * 40))
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write(TurnId);
                bw.Write(VerifiedTick);
                bw.Write(VerifiedHash);
                bw.Write(SendTicksUtcMs);
                bw.Write(EchoSendTicksUtcMs);
                bw.Write(Commands.Count);
                for (int i = 0; i < Commands.Count; i++)
                {
                    SimCommand c = Commands[i];
                    bw.Write(c.ExecuteTick);
                    bw.Write(c.Seq);
                    bw.Write((byte)c.Type);
                    bw.Write((byte)c.Team);
                    bw.Write(c.TargetPos.X.Raw);
                    bw.Write(c.TargetPos.Z.Raw);
                    bw.Write(c.TargetUnitId);
                    int cnt = c.UnitIds != null ? c.UnitIds.Length : 0;
                    bw.Write(cnt);
                    for (int u = 0; u < cnt; u++)
                        bw.Write(c.UnitIds[u]);
                }
                bw.Flush();
                return ms.ToArray();
            }
        }

        public static LockstepTurnBundle Deserialize(byte[] data)
        {
            using (var ms = new MemoryStream(data))
            using (var br = new BinaryReader(ms))
            {
                var b = new LockstepTurnBundle
                {
                    TurnId = br.ReadInt32(),
                    VerifiedTick = br.ReadInt32(),
                    VerifiedHash = br.ReadUInt64(),
                    SendTicksUtcMs = br.ReadInt64(),
                    EchoSendTicksUtcMs = br.ReadInt64()
                };
                int count = br.ReadInt32();
                for (int i = 0; i < count; i++)
                {
                    var cmd = new SimCommand
                    {
                        ExecuteTick = br.ReadInt32(),
                        Seq = br.ReadInt32(),
                        Type = (CommandType)br.ReadByte(),
                        Team = (Team)br.ReadByte(),
                        TargetPos = new FixVec2(Fix32.FromRaw(br.ReadInt32()), Fix32.FromRaw(br.ReadInt32())),
                        TargetUnitId = br.ReadInt32()
                    };
                    int cnt = br.ReadInt32();
                    if (cnt > 0)
                    {
                        cmd.UnitIds = new int[cnt];
                        for (int u = 0; u < cnt; u++)
                            cmd.UnitIds[u] = br.ReadInt32();
                    }
                    else
                    {
                        cmd.UnitIds = Array.Empty<int>();
                    }
                    b.Commands.Add(cmd);
                }
                return b;
            }
        }
    }

    public sealed class SimulatedNetImpairment
    {
        public int BaseOneWayMs;
        public int JitterMs;
        public int SpikeMs;
        public int SpikeEveryPackets;
        private uint prngState = 0x9D123457u;
        private int packetCounter;

        public int NextDelayMs()
        {
            packetCounter++;
            prngState = prngState * 1664525u + 1013904223u;
            int jit = JitterMs > 0 ? (int)((prngState >> 16) % (uint)(JitterMs + 1)) : 0;
            int spike = (SpikeEveryPackets > 0 && SpikeMs > 0 && (packetCounter % SpikeEveryPackets) == 0) ? SpikeMs : 0;
            return Math.Max(0, BaseOneWayMs + jit + spike);
        }
    }

    public sealed class LockstepStats
    {
        public long BytesSent;
        public long BytesReceived;
        public long HandshakeBytesSent;
        public long HandshakeBytesReceived;
        public long GameplayBytesSent;
        public long GameplayBytesReceived;
        public long PacketsSent;
        public long PacketsReceived;
        public int TurnsExecuted;
        public int CommandsSent;
        public int CommandsReceived;
        public int StallCount;
        public double MaxStallMs;
        public double TotalStallMs;
        public double LastRttMs;
        public double AvgRttMs;
        public double MaxRttMs;
        public int HashesVerified;
    }

    internal enum LockstepMsgType : byte
    {
        Hello = 1,
        TurnBundle = 2,
        DesyncNotice = 3,
        HelloAck = 4
    }

    internal struct IncomingPacket
    {
        public LockstepMsgType Type;
        public byte[] Payload;
    }

    internal struct DelayedOutbound
    {
        public long DeliverAtMs;
        public byte[] Frame;
    }

    internal sealed class LockstepTransport : IDisposable
    {
        private readonly SimulatedNetImpairment impairment;
        private readonly Stopwatch wallClock = Stopwatch.StartNew();
        private readonly ConcurrentQueue<IncomingPacket> inbox = new ConcurrentQueue<IncomingPacket>();
        private readonly Queue<DelayedOutbound> sendQueue = new Queue<DelayedOutbound>();
        private readonly object sendLock = new object();

        private TcpListener listener;
        private TcpClient client;
        private NetworkStream stream;
        private Thread netThread;
        private volatile bool running;
        private volatile bool connected;
        private long bytesSent;
        private long bytesReceived;
        private long packetsSent;
        private long packetsReceived;

        public bool IsConnected => connected;
        public long BytesSent => Interlocked.Read(ref bytesSent);
        public long BytesReceived => Interlocked.Read(ref bytesReceived);
        public long PacketsSent => Interlocked.Read(ref packetsSent);
        public long PacketsReceived => Interlocked.Read(ref packetsReceived);
        public string LastError { get; private set; }

        public LockstepTransport(SimulatedNetImpairment impairment = null)
        {
            this.impairment = impairment;
        }

        public void StartHost(int port)
        {
            running = true;
            listener = new TcpListener(IPAddress.Any, port);
            listener.Start();
            netThread = new Thread(HostLoop) { IsBackground = true, Name = "DwdLockstepHost" };
            netThread.Start();
        }

        public void StartClient(string hostIp, int port)
        {
            running = true;
            netThread = new Thread(() => ClientLoop(hostIp, port)) { IsBackground = true, Name = "DwdLockstepClient" };
            netThread.Start();
        }

        private void ConfigureClient(TcpClient c)
        {
            c.NoDelay = true;
            c.ReceiveBufferSize = 262144;
            c.SendBufferSize = 262144;
            client = c;
            stream = c.GetStream();
            connected = true;
        }

        private void HostLoop()
        {
            try
            {
                TcpClient accepted = listener.AcceptTcpClient();
                try { listener.Stop(); } catch { }
                ConfigureClient(accepted);
                PumpConnection();
            }
            catch (Exception ex)
            {
                if (running) LastError = ex.Message;
            }
            finally
            {
                connected = false;
            }
        }

        private void ClientLoop(string hostIp, int port)
        {
            try
            {
                int attempts = 0;
                while (running)
                {
                    try
                    {
                        var c = new TcpClient();
                        c.Connect(hostIp, port);
                        ConfigureClient(c);
                        break;
                    }
                    catch (Exception ex)
                    {
                        attempts++;
                        if (attempts >= 120 || !running)
                        {
                            LastError = ex.Message;
                            return;
                        }
                        Thread.Sleep(50);
                    }
                }
                PumpConnection();
            }
            catch (Exception ex)
            {
                if (running) LastError = ex.Message;
            }
            finally
            {
                connected = false;
            }
        }

        public void Send(LockstepMsgType type, byte[] payload)
        {
            int payLen = payload != null ? payload.Length : 0;
            byte[] frame = new byte[5 + payLen];
            int total = 1 + payLen;
            frame[0] = (byte)(total & 0xFF);
            frame[1] = (byte)((total >> 8) & 0xFF);
            frame[2] = (byte)((total >> 16) & 0xFF);
            frame[3] = (byte)((total >> 24) & 0xFF);
            frame[4] = (byte)type;
            if (payLen > 0) Buffer.BlockCopy(payload, 0, frame, 5, payLen);

            long delay = impairment != null ? impairment.NextDelayMs() : 0L;
            long deliverAt = wallClock.ElapsedMilliseconds + delay;
            lock (sendLock)
            {
                sendQueue.Enqueue(new DelayedOutbound { DeliverAtMs = deliverAt, Frame = frame });
            }
        }

        public bool TryDequeue(out IncomingPacket pkt) => inbox.TryDequeue(out pkt);

        private void PumpConnection()
        {
            byte[] header = new byte[4];
            var sendThread = new Thread(SendLoop) { IsBackground = true, Name = "DwdLockstepSend" };
            sendThread.Start();

            try
            {
                while (running && connected)
                {
                    if (!ReadExact(stream, header, 4)) break;
                    int len = header[0] | (header[1] << 8) | (header[2] << 16) | (header[3] << 24);
                    if (len <= 0 || len > 16 * 1024 * 1024)
                    {
                        LastError = $"Invalid frame len={len}";
                        break;
                    }
                    byte[] body = new byte[len];
                    if (!ReadExact(stream, body, len)) break;
                    Interlocked.Add(ref bytesReceived, 4 + len);
                    Interlocked.Increment(ref packetsReceived);

                    var msgType = (LockstepMsgType)body[0];
                    byte[] payload = new byte[len - 1];
                    if (len > 1) Buffer.BlockCopy(body, 1, payload, 0, len - 1);
                    inbox.Enqueue(new IncomingPacket { Type = msgType, Payload = payload });
                }
            }
            catch (Exception ex)
            {
                if (running) LastError = ex.Message;
            }
        }

        private void SendLoop()
        {
            try
            {
                while (running && connected)
                {
                    DelayedOutbound? ready = null;
                    lock (sendLock)
                    {
                        if (sendQueue.Count > 0 && sendQueue.Peek().DeliverAtMs <= wallClock.ElapsedMilliseconds)
                            ready = sendQueue.Dequeue();
                    }
                    if (ready.HasValue)
                    {
                        byte[] f = ready.Value.Frame;
                        stream.Write(f, 0, f.Length);
                        Interlocked.Add(ref bytesSent, f.Length);
                        Interlocked.Increment(ref packetsSent);
                    }
                    else
                    {
                        Thread.Sleep(1);
                    }
                }
            }
            catch (Exception ex)
            {
                if (running) LastError = ex.Message;
            }
        }

        private static bool ReadExact(NetworkStream s, byte[] buf, int count)
        {
            int off = 0;
            while (off < count)
            {
                int r = s.Read(buf, off, count - off);
                if (r <= 0) return false;
                off += r;
            }
            return true;
        }

        public void Dispose()
        {
            running = false;
            connected = false;
            try { listener?.Stop(); } catch { }
            try { stream?.Close(); } catch { }
            try { client?.Close(); } catch { }
        }
    }

    public sealed class LockstepSession : IDisposable
    {
        public readonly LockstepConfig Config;
        public readonly bool IsHost;
        public readonly Team LocalTeam;

        private readonly LockstepTransport transport;
        private readonly Dictionary<int, LockstepTurnBundle> localTurns = new Dictionary<int, LockstepTurnBundle>();
        private readonly Dictionary<int, LockstepTurnBundle> remoteTurns = new Dictionary<int, LockstepTurnBundle>();
        private readonly Dictionary<int, ulong> tickHashes = new Dictionary<int, ulong>();
        private readonly List<SimCommand> pendingLocalCmds = new List<SimCommand>();
        private readonly List<SimCommand> recordedCommands = new List<SimCommand>();
        private readonly Stopwatch sessionClock = Stopwatch.StartNew();

        private LockstepHello localHello;
        private LockstepHello remoteHello;
        private bool sentInitialTurns;
        private bool currentTurnApplied;
        private int nextExecuteTurn;
        private int nextLocalSendTurn;
        private int localCmdSubSeq = 1;
        private int currentTurnSubTick;
        private double simAccumSec;
        private long lastRemoteSendEchoMs;
        private int stallActiveSinceMs = -1;
        private double rttAccumMs;
        private int rttSamples;

        public bool IsConnected => transport.IsConnected;
        public bool HandshakeCompleted => localHello != null && remoteHello != null;
        public LockstepHello RemoteHello => remoteHello;
        public bool DesyncDetected { get; private set; }
        public int DesyncTick { get; private set; } = -1;
        public ulong DesyncLocalHash { get; private set; }
        public ulong DesyncRemoteHash { get; private set; }
        public string DesyncDiagnostic { get; private set; } = "";
        public int CurrentTurn => nextExecuteTurn;
        public IReadOnlyList<SimCommand> RecordedCommands => recordedCommands;
        public string TransportError => transport.LastError ?? "";
        public double CurrentStallMs => stallActiveSinceMs >= 0
            ? Math.Max(0.0, sessionClock.ElapsedMilliseconds - stallActiveSinceMs)
            : 0.0;

        public LockstepSession(bool isHost, LockstepConfig config = null, SimulatedNetImpairment impairment = null)
        {
            IsHost = isHost;
            LocalTeam = isHost ? Team.Blue : Team.Red;
            Config = config ?? new LockstepConfig();
            transport = new LockstepTransport(impairment);
        }

        public void StartHost(int port, LockstepHello hostHello)
        {
            localHello = hostHello ?? throw new ArgumentNullException(nameof(hostHello));
            transport.StartHost(port);
        }

        public void StartClient(string hostIp, int port)
        {
            transport.StartClient(hostIp, port);
        }

        public void SubmitLocalCommand(SimCommand cmd)
        {
            cmd.Team = LocalTeam;
            cmd.Seq = localCmdSubSeq++;
            pendingLocalCmds.Add(cmd);
        }

        public LockstepStats GetStats()
        {
            long totalSent = transport.BytesSent;
            long totalRecv = transport.BytesReceived;
            return new LockstepStats
            {
                BytesSent = totalSent,
                BytesReceived = totalRecv,
                HandshakeBytesSent = _handshakeBytesSent,
                HandshakeBytesReceived = _handshakeBytesReceived,
                GameplayBytesSent = Math.Max(0L, totalSent - _handshakeBytesSent),
                GameplayBytesReceived = Math.Max(0L, totalRecv - _handshakeBytesReceived),
                PacketsSent = transport.PacketsSent,
                PacketsReceived = transport.PacketsReceived,
                TurnsExecuted = nextExecuteTurn,
                CommandsSent = pendingLocalCmds.Count + CountCmds(localTurns),
                CommandsReceived = CountCmds(remoteTurns),
                StallCount = _stallCount,
                MaxStallMs = _maxStallMs,
                TotalStallMs = _totalStallMs,
                LastRttMs = _lastRttMs,
                AvgRttMs = rttSamples > 0 ? rttAccumMs / rttSamples : 0.0,
                MaxRttMs = _maxRttMs,
                HashesVerified = _hashesVerified
            };
        }

        private int _stallCount;
        private double _maxStallMs;
        private double _totalStallMs;
        private double _lastRttMs;
        private double _maxRttMs;
        private int _hashesVerified;
        private long _handshakeBytesSent;
        private long _handshakeBytesReceived;

        private static int CountCmds(Dictionary<int, LockstepTurnBundle> map)
        {
            int sum = 0;
            foreach (var kv in map) sum += kv.Value.Commands.Count;
            return sum;
        }

        public void PumpNetworkOnly(SimWorld world = null)
        {
            if (IsHost && IsConnected && !sentInitialTurns && localHello != null)
            {
                // Host sends Hello immediately upon TCP connect
                if (!_hostHelloSent)
                {
                    _hostHelloSent = true;
                    byte[] pay = localHello.Serialize();
                    _handshakeBytesSent += 5 + pay.Length;
                    transport.Send(LockstepMsgType.Hello, pay);
                }
            }

            while (transport.TryDequeue(out IncomingPacket pkt))
            {
                if (pkt.Type == LockstepMsgType.Hello)
                {
                    _handshakeBytesReceived += 5 + pkt.Payload.Length;
                    var h = LockstepHello.Deserialize(pkt.Payload);
                    if (!IsHost)
                    {
                        remoteHello = h;
                        localHello = h;
                        byte[] ack = new byte[8];
                        Buffer.BlockCopy(BitConverter.GetBytes(h.ProtocolVersion), 0, ack, 0, 4);
                        Buffer.BlockCopy(BitConverter.GetBytes(h.MapStaticHash), 0, ack, 4, 4);
                        _handshakeBytesSent += 5 + ack.Length;
                        transport.Send(LockstepMsgType.HelloAck, ack);
                        SendInitialEmptyTurns();
                    }
                    else
                    {
                        remoteHello = h;
                        SendInitialEmptyTurns();
                    }
                }
                else if (pkt.Type == LockstepMsgType.HelloAck)
                {
                    _handshakeBytesReceived += 5 + pkt.Payload.Length;
                    if (IsHost && localHello != null)
                    {
                        if (pkt.Payload.Length >= 8)
                        {
                            int ackVer = BitConverter.ToInt32(pkt.Payload, 0);
                            uint ackHash = BitConverter.ToUInt32(pkt.Payload, 4);
                            if (ackVer == localHello.ProtocolVersion && ackHash == localHello.MapStaticHash)
                            {
                                remoteHello = localHello;
                                SendInitialEmptyTurns();
                            }
                            else
                            {
                                TriggerDesync(0, localHello.MapStaticHash, ackHash, world, sendNotice: true);
                            }
                        }
                        else
                        {
                            TriggerDesync(0, localHello.MapStaticHash, 0UL, world, sendNotice: true);
                        }
                    }
                }
                else if (pkt.Type == LockstepMsgType.TurnBundle)
                {
                    var b = LockstepTurnBundle.Deserialize(pkt.Payload);
                    remoteTurns[b.TurnId] = b;
                    lastRemoteSendEchoMs = b.SendTicksUtcMs;

                    if (b.EchoSendTicksUtcMs > 0)
                    {
                        double rtt = Math.Max(0.0, sessionClock.ElapsedMilliseconds - b.EchoSendTicksUtcMs);
                        _lastRttMs = rtt;
                        if (rtt > _maxRttMs) _maxRttMs = rtt;
                        rttAccumMs += rtt;
                        rttSamples++;
                    }

                    if (b.VerifiedTick >= 0 && tickHashes.TryGetValue(b.VerifiedTick, out ulong localH))
                    {
                        if (localH != b.VerifiedHash)
                        {
                            TriggerDesync(b.VerifiedTick, localH, b.VerifiedHash, world);
                        }
                        else
                        {
                            _hashesVerified++;
                        }
                    }
                }
                else if (pkt.Type == LockstepMsgType.DesyncNotice)
                {
                    if (pkt.Payload.Length >= 20)
                    {
                        int dt = BitConverter.ToInt32(pkt.Payload, 0);
                        ulong lh = BitConverter.ToUInt64(pkt.Payload, 4);
                        ulong rh = BitConverter.ToUInt64(pkt.Payload, 12);
                        TriggerDesync(dt, rh, lh, world, sendNotice: false);
                    }
                }
            }
        }

        private bool _hostHelloSent;

        private void SendInitialEmptyTurns()
        {
            if (sentInitialTurns) return;
            sentInitialTurns = true;
            for (int t = 0; t < Config.DelayTurns; t++)
            {
                EmitLocalTurnBundle(t, verifiedTick: -1, verifiedHash: 0UL);
            }
            nextLocalSendTurn = Config.DelayTurns;
        }

        private void EmitLocalTurnBundle(int turnId, int verifiedTick, ulong verifiedHash)
        {
            var b = new LockstepTurnBundle
            {
                TurnId = turnId,
                VerifiedTick = verifiedTick,
                VerifiedHash = verifiedHash,
                SendTicksUtcMs = sessionClock.ElapsedMilliseconds,
                EchoSendTicksUtcMs = lastRemoteSendEchoMs
            };
            if (turnId >= Config.DelayTurns && pendingLocalCmds.Count > 0)
            {
                b.Commands.AddRange(pendingLocalCmds);
                pendingLocalCmds.Clear();
            }
            localTurns[turnId] = b;
            transport.Send(LockstepMsgType.TurnBundle, b.Serialize());
        }

        private void TriggerDesync(int tick, ulong localH, ulong remoteH, SimWorld world, bool sendNotice = true)
        {
            if (DesyncDetected) return;
            DesyncDetected = true;
            DesyncTick = tick;
            DesyncLocalHash = localH;
            DesyncRemoteHash = remoteH;
            DesyncDiagnostic = world != null ? world.DumpDesyncDiagnostic() : $"Desync at tick={tick} local=0x{localH:X16} remote=0x{remoteH:X16}";
            if (sendNotice && IsConnected)
            {
                byte[] msg = new byte[20];
                Buffer.BlockCopy(BitConverter.GetBytes(tick), 0, msg, 0, 4);
                Buffer.BlockCopy(BitConverter.GetBytes(localH), 0, msg, 4, 8);
                Buffer.BlockCopy(BitConverter.GetBytes(remoteH), 0, msg, 12, 8);
                transport.Send(LockstepMsgType.DesyncNotice, msg);
            }
        }

        /// <summary>
        /// Advances lockstep simulation using wall clock; returns number of SimWorld ticks stepped.
        /// </summary>
        public int PollAndAdvance(SimWorld world, double wallDeltaSec, out float interpAlpha, int maxTargetTick = int.MaxValue)
        {
            interpAlpha = 0f;
            if (world == null) return 0;

            tickHashes[world.CurrentTick] = world.LastStateHash;
            PumpNetworkOnly(world);

            if (!HandshakeCompleted || !sentInitialTurns || DesyncDetected)
                return 0;

            double fixedDt = 1.0 / Math.Max(1, Config.TickRate);
            simAccumSec += Math.Min(Math.Max(0.0, wallDeltaSec), 0.25);

            int stepped = 0;
            int safetyMaxSteps = Config.TurnLengthTicks * 3;
            while (simAccumSec >= fixedDt && stepped < safetyMaxSteps && world.CurrentTick < maxTargetTick && !DesyncDetected)
            {
                if (!StepOneLockstepTick(world))
                {
                    simAccumSec = Math.Min(simAccumSec, fixedDt * 0.99);
                    break;
                }
                simAccumSec -= fixedDt;
                stepped++;
            }

            interpAlpha = (float)Math.Max(0.0, Math.Min(1.0, simAccumSec / fixedDt));
            return stepped;
        }

        public bool StepOneLockstepTick(SimWorld world)
        {
            tickHashes[world.CurrentTick] = world.LastStateHash;
            PumpNetworkOnly(world);
            if (!HandshakeCompleted || !sentInitialTurns || DesyncDetected) return false;

            if (!localTurns.TryGetValue(nextExecuteTurn, out LockstepTurnBundle lb) ||
                !remoteTurns.TryGetValue(nextExecuteTurn, out LockstepTurnBundle rb))
            {
                int nowMs = (int)sessionClock.ElapsedMilliseconds;
                if (stallActiveSinceMs < 0)
                {
                    stallActiveSinceMs = nowMs;
                    _stallCount++;
                }
                return false;
            }

            if (stallActiveSinceMs >= 0)
            {
                double stalled = sessionClock.ElapsedMilliseconds - stallActiveSinceMs;
                _totalStallMs += stalled;
                if (stalled > _maxStallMs) _maxStallMs = stalled;
                stallActiveSinceMs = -1;
            }

            if (!currentTurnApplied)
            {
                currentTurnApplied = true;
                int execTick = nextExecuteTurn * Config.TurnLengthTicks;

                LockstepTurnBundle blueBundle = IsHost ? lb : rb;
                LockstepTurnBundle redBundle = IsHost ? rb : lb;

                // Canonical deterministic ordering: Blue commands first, then Red commands
                ApplyBundleSide(world, blueBundle, Team.Blue, execTick);
                ApplyBundleSide(world, redBundle, Team.Red, execTick);
            }

            world.Step();
            tickHashes[world.CurrentTick] = world.LastStateHash;
            currentTurnSubTick++;

            if (currentTurnSubTick >= Config.TurnLengthTicks)
            {
                currentTurnSubTick = 0;
                currentTurnApplied = false;
                nextExecuteTurn++;

                EmitLocalTurnBundle(nextLocalSendTurn, world.CurrentTick, world.LastStateHash);
                nextLocalSendTurn++;
            }

            return true;
        }

        private void ApplyBundleSide(SimWorld world, LockstepTurnBundle bundle, Team expectedTeam, int execTick)
        {
            if (bundle.Commands.Count == 0) return;
            for (int i = 0; i < bundle.Commands.Count; i++)
            {
                SimCommand c = bundle.Commands[i];
                c.Team = expectedTeam;
                c.ExecuteTick = execTick;
                world.EnqueueLockedCommand(c);
                recordedCommands.Add(c);
            }
        }

        public string BuildReplayJson(uint worldSeed, uint mapStaticHash, int totalTicks)
        {
            var sb = new StringBuilder(4096);
            sb.AppendLine("{");
            sb.AppendLine($"  \"seed\": {worldSeed},");
            sb.AppendLine($"  \"map_static_hash\": {mapStaticHash},");
            sb.AppendLine($"  \"total_ticks\": {totalTicks},");
            sb.AppendLine("  \"commands\": [");
            for (int i = 0; i < recordedCommands.Count; i++)
            {
                SimCommand c = recordedCommands[i];
                string comma = i + 1 < recordedCommands.Count ? "," : "";
                string ids = c.UnitIds == null ? "" : string.Join(",", c.UnitIds);
                sb.AppendLine($"    {{\"tick\": {c.ExecuteTick}, \"type\": {(int)c.Type}, \"team\": {(int)c.Team}, \"tx_raw\": {c.TargetPos.X.Raw}, \"tz_raw\": {c.TargetPos.Z.Raw}, \"target_id\": {c.TargetUnitId}, \"unit_ids\": [{ids}]}}{comma}");
            }
            sb.AppendLine("  ]");
            sb.AppendLine("}");
            return sb.ToString();
        }

        public void Dispose()
        {
            transport.Dispose();
        }
    }
}
