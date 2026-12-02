using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Dwd.SimCore
{
    public enum AudioOrdnanceKind : byte
    {
        Autocannon30mm = 0,
        TankApfsds125mm = 1,
        Howitzer155mm = 2,
        FuelDepotCookOff = 3
    }

    public enum AudioSurfaceMaterial : byte
    {
        Steel = 0,
        Concrete = 1,
        Sand = 2,
        Water = 3
    }

    public enum RadioEmotionState : byte
    {
        Calm = 0,
        Alert = 1,
        Panic = 2,
        Desperate = 3,
        Victory = 4
    }

    public struct AcousticPropagationEvent
    {
        public int EventId;
        public AudioOrdnanceKind Ordnance;
        public AudioSurfaceMaterial Material;
        public int OriginXMm;
        public int OriginZMm;
        public int DistanceMm;
        public int TntGrams;
        public int TriggerTick;
        public int ArrivalTick;
        public int LowPassCutoffHz;
        public int GainPermille;
        public int OverpressureKpa;
        public int DuckingPermille;
        public int CrackWeightPermille;
        public int SubBassWeightPermille;
        public int RoarWeightPermille;
        public int DebrisWeightPermille;
        public int ReverbTailMs;
        public uint Seed;
    }

    public struct RadioDispatchItem
    {
        public int SeqId;
        public int RoleId;
        public RadioEmotionState Emotion;
        public int Priority;
        public int EnqueuedTick;
        public int InterferencePermille;
        public string Text;
        public string PromptInstruct;
    }

    /// <summary>
    /// Pure integer deterministic battlefield acoustics & radio channel scheduler (20 Hz).
    /// Handles 343 m/s speed-of-sound propagation delay, atmospheric high-frequency attenuation,
    /// near-field blast overpressure ducking, barrage voice-stealing cap, and single-channel
    /// priority radio queuing with interference scaling.
    /// </summary>
    public sealed class AcousticPhysicsWorld
    {
        public const int SpeedOfSoundMmPerSec = 343000;
        public const int MaxActiveBlastsPerTick = 6;
        public const int StaleLowPriorityAgeTicks = 160; // 8 seconds @ 20 Hz

        public bool SpeedOfSoundEnabled = true;
        public int ListenerXMm = 0;
        public int ListenerZMm = 0;

        public int CurrentTick { get; private set; }
        public ulong LastStateHash { get; private set; }
        public int ActiveRadioRemainingTicks { get; private set; }
        public int ActiveRadioRoleId { get; private set; } = -1;

        public int TotalBlastsFired { get; private set; }
        public int TotalBlastsArrived { get; private set; }
        public int TotalBlastsCulledByVoiceLimit { get; private set; }
        public int TotalRadioDroppedStale { get; private set; }
        public long TotalRadioQueued { get; private set; }
        public long TotalRadioTransmitted { get; private set; }
        public int CurrentDuckingPermille { get; private set; }
        public int RecentBlastCountWindow { get; private set; }

        public readonly List<AcousticPropagationEvent> PendingArrivals = new List<AcousticPropagationEvent>(64);
        public readonly List<AcousticPropagationEvent> ArrivedThisTick = new List<AcousticPropagationEvent>(16);
        public readonly List<RadioDispatchItem> RadioQueue = new List<RadioDispatchItem>(32);

        private int nextEventId = 1;
        private int nextRadioSeq = 1;
        private int recentBlastDecayTicks;

        public AcousticPhysicsWorld()
        {
            LastStateHash = ComputeStateHash();
        }

        public static int ComputeTntGrams(AudioOrdnanceKind ord)
        {
            switch (ord)
            {
                case AudioOrdnanceKind.Autocannon30mm: return 180;
                case AudioOrdnanceKind.TankApfsds125mm: return 2400;
                case AudioOrdnanceKind.Howitzer155mm: return 7200;
                case AudioOrdnanceKind.FuelDepotCookOff: return 28000;
                default: return 2400;
            }
        }

        public static int ComputeDelayTicks(int distanceMm, bool speedOfSoundEnabled)
        {
            if (!speedOfSoundEnabled || distanceMm <= 8000) return 0;
            // 20 ticks/sec -> delayTicks = (distanceMm * 20) / 343000
            return (int)(((long)distanceMm * 20L) / SpeedOfSoundMmPerSec);
        }

        public static int ComputeAtmosphericCutoffHz(int distanceMm)
        {
            int distM = Math.Max(5, distanceMm / 1000);
            if (distM <= 20) return 16000;
            if (distM <= 85)
            {
                // Smooth linear drop 16000 -> 4200 across 20m..85m
                return 16000 - (distM - 20) * (16000 - 4200) / (85 - 20);
            }
            if (distM <= 180)
            {
                // 4200 -> 1550 across 85m..180m
                return 4200 - (distM - 85) * (4200 - 1550) / (180 - 85);
            }
            if (distM <= 280)
            {
                // 1550 -> 820 across 180m..280m
                return 1550 - (distM - 180) * (1550 - 820) / (280 - 180);
            }
            return Math.Max(550, 820 - (distM - 280));
        }

        public AcousticPropagationEvent TriggerBlast(
            AudioOrdnanceKind ord,
            AudioSurfaceMaterial mat,
            int originXMm,
            int originZMm,
            uint seed = 0u)
        {
            int dx = originXMm - ListenerXMm;
            int dz = originZMm - ListenerZMm;
            int distMm = Math.Max(5000, (int)IntSqrt((ulong)((long)dx * dx + (long)dz * dz)));
            int distM = distMm / 1000;

            int tntGrams = ComputeTntGrams(ord);
            int delayTicks = ComputeDelayTicks(distMm, SpeedOfSoundEnabled);
            int cutoffHz = ComputeAtmosphericCutoffHz(distMm);

            // Inverse-distance perceptual curve + explosive charge scaling (100..1000 permille)
            int baseRefM = ord == AudioOrdnanceKind.Autocannon30mm ? 16 :
                           ord == AudioOrdnanceKind.TankApfsds125mm ? 26 :
                           ord == AudioOrdnanceKind.Howitzer155mm ? 38 : 54;
            int gain = Math.Min(1000, Math.Max(140, baseRefM * 1000 / Math.Max(12, distM + 10)));

            // Near-field overpressure in kPa & ducking
            int overpressureKpa = Math.Max(1, (int)((long)tntGrams * 24L / Math.Max(400L, (long)distM * distM)));
            int ducking = distM <= 32 && overpressureKpa >= 18
                ? Math.Min(650, overpressureKpa * 8)
                : 0;

            // Layer mix weights (Crack drops quickly with distance; SubBass & Roar travel far)
            int crackW = distM <= 45 ? 950 : Math.Max(120, 950 - (distM - 45) * 4);
            int subW = Math.Min(1000, 420 + (int)IntSqrt((ulong)tntGrams) * 3);
            int roarW = ord == AudioOrdnanceKind.FuelDepotCookOff ? 1000 : (ord == AudioOrdnanceKind.Howitzer155mm ? 880 : 650);
            int debrisW = mat == AudioSurfaceMaterial.Steel ? 850 : (mat == AudioSurfaceMaterial.Concrete ? 920 : (mat == AudioSurfaceMaterial.Water ? 880 : 620));
            int reverbMs = 240 + Math.Min(1400, distM * 4 + tntGrams / 35);

            var ev = new AcousticPropagationEvent
            {
                EventId = nextEventId++,
                Ordnance = ord,
                Material = mat,
                OriginXMm = originXMm,
                OriginZMm = originZMm,
                DistanceMm = distMm,
                TntGrams = tntGrams,
                TriggerTick = CurrentTick,
                ArrivalTick = CurrentTick + delayTicks,
                LowPassCutoffHz = cutoffHz,
                GainPermille = gain,
                OverpressureKpa = overpressureKpa,
                DuckingPermille = ducking,
                CrackWeightPermille = crackW,
                SubBassWeightPermille = subW,
                RoarWeightPermille = roarW,
                DebrisWeightPermille = debrisW,
                ReverbTailMs = reverbMs,
                Seed = seed != 0u ? seed : (uint)(0x9E3779B9u ^ (uint)(nextEventId * 2654435761u))
            };

            PendingArrivals.Add(ev);
            TotalBlastsFired++;
            RecentBlastCountWindow = Math.Min(20, RecentBlastCountWindow + 1);
            recentBlastDecayTicks = 40;
            LastStateHash = ComputeStateHash();
            return ev;
        }

        public static int GetEmotionPriority(RadioEmotionState emo)
        {
            switch (emo)
            {
                case RadioEmotionState.Panic:
                case RadioEmotionState.Desperate:
                    return 3;
                case RadioEmotionState.Alert:
                    return 2;
                case RadioEmotionState.Victory:
                    return 1;
                default:
                    return 0;
            }
        }

        public void EnqueueRadioReport(int roleId, RadioEmotionState emo, string text, string instruct)
        {
            int pri = GetEmotionPriority(emo);
            int interf = Math.Min(850, 120 + RecentBlastCountWindow * 75 + (emo == RadioEmotionState.Panic || emo == RadioEmotionState.Desperate ? 160 : 0));
            RadioQueue.Add(new RadioDispatchItem
            {
                SeqId = nextRadioSeq++,
                RoleId = roleId,
                Emotion = emo,
                Priority = pri,
                EnqueuedTick = CurrentTick,
                InterferencePermille = interf,
                Text = text ?? "",
                PromptInstruct = instruct ?? ""
            });
            TotalRadioQueued++;
            LastStateHash = ComputeStateHash();
        }

        public bool TryPopNextTransmission(int txDurationTicks, out RadioDispatchItem item)
        {
            item = default;
            if (ActiveRadioRemainingTicks > 0 || RadioQueue.Count == 0)
                return false;

            // Highest Priority first, then oldest SeqId FIFO within identical priority
            int bestIdx = 0;
            for (int i = 1; i < RadioQueue.Count; i++)
            {
                var cur = RadioQueue[i];
                var best = RadioQueue[bestIdx];
                if (cur.Priority > best.Priority || (cur.Priority == best.Priority && cur.SeqId < best.SeqId))
                    bestIdx = i;
            }

            item = RadioQueue[bestIdx];
            RadioQueue.RemoveAt(bestIdx);
            ActiveRadioRemainingTicks = Math.Max(10, txDurationTicks);
            ActiveRadioRoleId = item.RoleId;
            TotalRadioTransmitted++;
            LastStateHash = ComputeStateHash();
            return true;
        }

        public void Step()
        {
            CurrentTick++;
            ArrivedThisTick.Clear();

            // Decay recent blast counter & overpressure ducking
            if (recentBlastDecayTicks > 0)
            {
                recentBlastDecayTicks--;
                if (recentBlastDecayTicks == 0) RecentBlastCountWindow = 0;
            }
            if (CurrentDuckingPermille > 0)
                CurrentDuckingPermille = Math.Max(0, CurrentDuckingPermille - 28);

            // Collect blasts arriving on this tick
            var ready = new List<AcousticPropagationEvent>(16);
            for (int i = PendingArrivals.Count - 1; i >= 0; i--)
            {
                if (PendingArrivals[i].ArrivalTick <= CurrentTick)
                {
                    ready.Add(PendingArrivals[i]);
                    PendingArrivals.RemoveAt(i);
                }
            }

            if (ready.Count > 0)
            {
                // Sort descending by energy * proximity, break ties by EventId for bit-exact determinism
                ready.Sort((a, b) =>
                {
                    long scoreA = (long)a.GainPermille * Math.Max(1, a.OverpressureKpa);
                    long scoreB = (long)b.GainPermille * Math.Max(1, b.OverpressureKpa);
                    int cmp = scoreB.CompareTo(scoreA);
                    return cmp != 0 ? cmp : a.EventId.CompareTo(b.EventId);
                });

                int take = Math.Min(MaxActiveBlastsPerTick, ready.Count);
                for (int i = 0; i < take; i++)
                {
                    ArrivedThisTick.Add(ready[i]);
                    TotalBlastsArrived++;
                    if (ready[i].DuckingPermille > CurrentDuckingPermille)
                        CurrentDuckingPermille = ready[i].DuckingPermille;
                }
                if (ready.Count > take)
                    TotalBlastsCulledByVoiceLimit += (ready.Count - take);
            }

            // Radio channel tick & stale low-priority drop
            if (ActiveRadioRemainingTicks > 0)
            {
                ActiveRadioRemainingTicks--;
                if (ActiveRadioRemainingTicks == 0)
                    ActiveRadioRoleId = -1;
            }

            for (int i = RadioQueue.Count - 1; i >= 0; i--)
            {
                if (RadioQueue[i].Priority == 0 && CurrentTick - RadioQueue[i].EnqueuedTick > StaleLowPriorityAgeTicks)
                {
                    RadioQueue.RemoveAt(i);
                    TotalRadioDroppedStale++;
                }
            }

            LastStateHash = ComputeStateHash();
        }

        public ulong ComputeStateHash()
        {
            ulong h = 14695981039346656037UL;
            void Feed(long v)
            {
                unchecked
                {
                    ulong u = (ulong)v;
                    for (int b = 0; b < 8; b++) { h ^= (byte)(u & 0xFF); h *= 1099511628211UL; u >>= 8; }
                }
            }
            Feed(CurrentTick);
            Feed(SpeedOfSoundEnabled ? 1 : 0);
            Feed(ListenerXMm);
            Feed(ListenerZMm);
            Feed(TotalBlastsFired);
            Feed(TotalBlastsArrived);
            Feed(TotalBlastsCulledByVoiceLimit);
            Feed(CurrentDuckingPermille);
            Feed(ActiveRadioRemainingTicks);
            Feed(ActiveRadioRoleId);
            Feed(TotalRadioQueued);
            Feed(TotalRadioTransmitted);
            Feed(PendingArrivals.Count);
            for (int i = 0; i < PendingArrivals.Count; i++)
            {
                Feed(PendingArrivals[i].EventId);
                Feed(PendingArrivals[i].ArrivalTick);
                Feed(PendingArrivals[i].LowPassCutoffHz);
            }
            Feed(ArrivedThisTick.Count);
            for (int i = 0; i < ArrivedThisTick.Count; i++)
                Feed(ArrivedThisTick[i].EventId);
            Feed(RadioQueue.Count);
            for (int i = 0; i < RadioQueue.Count; i++)
                Feed(RadioQueue[i].SeqId);
            return h;
        }

        public byte[] SerializeDeflate()
        {
            using (var ms = new MemoryStream())
            {
                using (var ds = new DeflateStream(ms, CompressionLevel.Fastest, leaveOpen: true))
                using (var bw = new BinaryWriter(ds, Encoding.UTF8, leaveOpen: true))
                {
                    bw.Write(0x41554436); // "AUD6"
                    bw.Write(SpeedOfSoundEnabled);
                    bw.Write(ListenerXMm);
                    bw.Write(ListenerZMm);
                    bw.Write(CurrentTick);
                    bw.Write(ActiveRadioRemainingTicks);
                    bw.Write(ActiveRadioRoleId);
                    bw.Write(TotalBlastsFired);
                    bw.Write(TotalBlastsArrived);
                    bw.Write(TotalBlastsCulledByVoiceLimit);
                    bw.Write(TotalRadioDroppedStale);
                    bw.Write(TotalRadioQueued);
                    bw.Write(TotalRadioTransmitted);
                    bw.Write(CurrentDuckingPermille);
                    bw.Write(RecentBlastCountWindow);
                    bw.Write(recentBlastDecayTicks);
                    bw.Write(nextEventId);
                    bw.Write(nextRadioSeq);

                    bw.Write(PendingArrivals.Count);
                    for (int i = 0; i < PendingArrivals.Count; i++)
                    {
                        var e = PendingArrivals[i];
                        bw.Write(e.EventId);
                        bw.Write((byte)e.Ordnance);
                        bw.Write((byte)e.Material);
                        bw.Write(e.OriginXMm);
                        bw.Write(e.OriginZMm);
                        bw.Write(e.DistanceMm);
                        bw.Write(e.TntGrams);
                        bw.Write(e.TriggerTick);
                        bw.Write(e.ArrivalTick);
                        bw.Write(e.LowPassCutoffHz);
                        bw.Write(e.GainPermille);
                        bw.Write(e.OverpressureKpa);
                        bw.Write(e.DuckingPermille);
                        bw.Write(e.CrackWeightPermille);
                        bw.Write(e.SubBassWeightPermille);
                        bw.Write(e.RoarWeightPermille);
                        bw.Write(e.DebrisWeightPermille);
                        bw.Write(e.ReverbTailMs);
                        bw.Write(e.Seed);
                    }

                    bw.Write(RadioQueue.Count);
                    for (int i = 0; i < RadioQueue.Count; i++)
                    {
                        var r = RadioQueue[i];
                        bw.Write(r.SeqId);
                        bw.Write(r.RoleId);
                        bw.Write((byte)r.Emotion);
                        bw.Write(r.Priority);
                        bw.Write(r.EnqueuedTick);
                        bw.Write(r.InterferencePermille);
                        bw.Write(r.Text ?? "");
                        bw.Write(r.PromptInstruct ?? "");
                    }
                }
                return ms.ToArray();
            }
        }

        public static AcousticPhysicsWorld DeserializeDeflate(byte[] bytes)
        {
            var w = new AcousticPhysicsWorld();
            using (var ms = new MemoryStream(bytes))
            using (var ds = new DeflateStream(ms, CompressionMode.Decompress))
            using (var br = new BinaryReader(ds, Encoding.UTF8))
            {
                if (br.ReadInt32() != 0x41554436) throw new InvalidDataException("Bad AcousticPhysicsWorld magic");
                w.SpeedOfSoundEnabled = br.ReadBoolean();
                w.ListenerXMm = br.ReadInt32();
                w.ListenerZMm = br.ReadInt32();
                w.CurrentTick = br.ReadInt32();
                w.ActiveRadioRemainingTicks = br.ReadInt32();
                w.ActiveRadioRoleId = br.ReadInt32();
                w.TotalBlastsFired = br.ReadInt32();
                w.TotalBlastsArrived = br.ReadInt32();
                w.TotalBlastsCulledByVoiceLimit = br.ReadInt32();
                w.TotalRadioDroppedStale = br.ReadInt32();
                w.TotalRadioQueued = br.ReadInt64();
                w.TotalRadioTransmitted = br.ReadInt64();
                w.CurrentDuckingPermille = br.ReadInt32();
                w.RecentBlastCountWindow = br.ReadInt32();
                w.recentBlastDecayTicks = br.ReadInt32();
                w.nextEventId = br.ReadInt32();
                w.nextRadioSeq = br.ReadInt32();

                int pCnt = br.ReadInt32();
                w.PendingArrivals.Clear();
                for (int i = 0; i < pCnt; i++)
                {
                    w.PendingArrivals.Add(new AcousticPropagationEvent
                    {
                        EventId = br.ReadInt32(),
                        Ordnance = (AudioOrdnanceKind)br.ReadByte(),
                        Material = (AudioSurfaceMaterial)br.ReadByte(),
                        OriginXMm = br.ReadInt32(),
                        OriginZMm = br.ReadInt32(),
                        DistanceMm = br.ReadInt32(),
                        TntGrams = br.ReadInt32(),
                        TriggerTick = br.ReadInt32(),
                        ArrivalTick = br.ReadInt32(),
                        LowPassCutoffHz = br.ReadInt32(),
                        GainPermille = br.ReadInt32(),
                        OverpressureKpa = br.ReadInt32(),
                        DuckingPermille = br.ReadInt32(),
                        CrackWeightPermille = br.ReadInt32(),
                        SubBassWeightPermille = br.ReadInt32(),
                        RoarWeightPermille = br.ReadInt32(),
                        DebrisWeightPermille = br.ReadInt32(),
                        ReverbTailMs = br.ReadInt32(),
                        Seed = br.ReadUInt32()
                    });
                }

                int rCnt = br.ReadInt32();
                w.RadioQueue.Clear();
                for (int i = 0; i < rCnt; i++)
                {
                    w.RadioQueue.Add(new RadioDispatchItem
                    {
                        SeqId = br.ReadInt32(),
                        RoleId = br.ReadInt32(),
                        Emotion = (RadioEmotionState)br.ReadByte(),
                        Priority = br.ReadInt32(),
                        EnqueuedTick = br.ReadInt32(),
                        InterferencePermille = br.ReadInt32(),
                        Text = br.ReadString(),
                        PromptInstruct = br.ReadString()
                    });
                }
            }
            w.LastStateHash = w.ComputeStateHash();
            return w;
        }

        private static uint IntSqrt(ulong n)
        {
            if (n == 0) return 0;
            ulong x = n, y = (x + 1) >> 1;
            while (y < x) { x = y; y = (x + n / x) >> 1; }
            return (uint)x;
        }
    }
}
