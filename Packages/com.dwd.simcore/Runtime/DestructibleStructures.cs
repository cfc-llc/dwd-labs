using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace Dwd.SimCore
{
    public enum DestructScenarioId
    {
        CyberpunkBridge = 0,
        SteampunkSkyscraper = 1,
        MixedTower10Cyber90Steam = 2,
        Mixed50BridgeAndTower = 3,
        FreeBlendSandbox = 4
    }

    public enum StructureArchetype : byte
    {
        Bridge = 0,
        Skyscraper = 1
    }

    public enum StructureStyle : byte
    {
        Steampunk = 0,
        Cyberpunk = 1
    }

    public enum BayRole : byte
    {
        GroundAnchor = 0,
        Pier = 1,
        Column = 2,
        Core = 3,
        Beam = 4,
        Deck = 5,
        Wall = 6,
        Roof = 7,
        Pylon = 8
    }

    public enum BayDamageState : byte
    {
        Intact = 0,
        Damaged = 1,
        Breached = 2,
        Collapsed = 3
    }

    public enum BayPropKind : byte
    {
        None = 0,
        BrassSteamPipe = 1,
        GearCluster = 2,
        WarmLamp = 3,
        ClockDial = 4,
        NeonBillboard = 5,
        OpticConduit = 6,
        HoloArch = 7,
        CableStay = 8,
        RooftopSpire = 9
    }

    public enum DestructEventType : byte
    {
        ArtilleryImpact = 0,
        BayBreached = 1,
        SteamPipeBurst = 2,
        NeonShortCircuit = 3,
        SectionDetached = 4,
        ChunkGroundImpact = 5
    }

    public enum ConvoyMotionState : byte
    {
        Driving = 0,
        StoppedBeforeGap = 1,
        ReroutedAroundRubble = 2,
        Finished = 3
    }

    public struct DestructEvent
    {
        public DestructEventType Type;
        public int PosXMm;
        public int PosYMm;
        public int PosZMm;
        public int ScaleMm;
        public StructureStyle Style;
    }

    public struct StructureBay
    {
        public int Gx;
        public int Gy;
        public int Gz;
        public int CenterXMm;
        public int CenterYMm;
        public int CenterZMm;
        public int HalfXMm;
        public int HalfYMm;
        public int HalfZMm;
        public short Hp;
        public short MaxHp;
        public BayRole Role;
        public BayDamageState Damage;
        public StructureStyle PrimaryStyle;
        public StructureStyle PropStyle;
        public BayPropKind Prop;
        public bool Supported;
        public byte ScorchPermille;
        public uint VariantSeed;
    }

    public struct ChunkBayLocal
    {
        public int RelXMm;
        public int RelYMm;
        public int RelZMm;
        public int HalfXMm;
        public int HalfYMm;
        public int HalfZMm;
        public BayRole Role;
        public StructureStyle PrimaryStyle;
        public StructureStyle PropStyle;
        public BayPropKind Prop;
        public byte ScorchPermille;
    }

    public sealed class FallingChunkState
    {
        public int ChunkId;
        public int OriginStructId;
        public int PosXMm;
        public int PosYMm;
        public int PosZMm;
        public int VelXMmPerSec;
        public int VelYMmPerSec;
        public int VelZMmPerSec;
        public int TiltAxisXPermille;
        public int TiltAxisZPermille;
        public int TiltDegTenths;
        public int TiltRateDegTenthsPerSec;
        public int FloorYMm;
        public bool Landed;
        public readonly List<ChunkBayLocal> Bays = new List<ChunkBayLocal>(32);
    }

    public struct RubbleMound
    {
        public int PosXMm;
        public int PosYMm;
        public int PosZMm;
        public int RadiusMm;
        public int HeightMm;
        public StructureStyle DominantStyle;
        public uint Seed;
    }

    public struct DestructConvoyUnit
    {
        public int UnitId;
        public int PosXMm;
        public int PosYMm;
        public int PosZMm;
        public int DirXMm; // normalized * 1000
        public int DirZMm;
        public int SpeedMmPerSec;
        public int TargetXMm;
        public int TargetZMm;
        public int WaypointZOffsetMm;
        public bool IsBridgeRunner;
        public int BridgeId;
        public ConvoyMotionState State;
    }

    public sealed class DestructibleStructure
    {
        public int Id;
        public StructureArchetype Archetype;
        public int OriginXMm;
        public int BaseYMm;
        public int OriginZMm;
        public int GridW;
        public int GridH;
        public int GridD;
        public int CellSizeMm;
        public int CyberMixPermille; // 0 = 100% Steampunk, 1000 = 100% Cyberpunk
        public uint Seed;
        public StructureStyle MacroSilhouetteStyle;
        public StructureStyle UpperCrownStyle;
        public int Revision;
        public StructureBay[] Bays;
        public int[] Lookup; // gx + gridW * (gz + gridD * gy) -> bay index or -1

        public int IntactCount { get; private set; }
        public int DamagedCount { get; private set; }
        public int BreachedCount { get; private set; }
        public int CollapsedCount { get; private set; }
        public int CyberBayCount { get; private set; }
        public int SteamBayCount { get; private set; }
        public int CyberPropCount { get; private set; }
        public int SteamPropCount { get; private set; }

        public int GetBayIndex(int gx, int gy, int gz)
        {
            if (gx < 0 || gx >= GridW || gy < 0 || gy >= GridH || gz < 0 || gz >= GridD)
                return -1;
            return Lookup[(gy * GridD + gz) * GridW + gx];
        }

        public void RecountStats()
        {
            int intact = 0, damaged = 0, breached = 0, collapsed = 0;
            int cb = 0, sb = 0, cp = 0, sp = 0;
            for (int i = 0; i < Bays.Length; i++)
            {
                ref readonly var b = ref Bays[i];
                switch (b.Damage)
                {
                    case BayDamageState.Intact: intact++; break;
                    case BayDamageState.Damaged: damaged++; break;
                    case BayDamageState.Breached: breached++; break;
                    default: collapsed++; break;
                }
                if (b.PrimaryStyle == StructureStyle.Cyberpunk) cb++; else sb++;
                if (b.Prop != BayPropKind.None)
                {
                    if (b.PropStyle == StructureStyle.Cyberpunk) cp++; else sp++;
                }
            }
            IntactCount = intact;
            DamagedCount = damaged;
            BreachedCount = breached;
            CollapsedCount = collapsed;
            CyberBayCount = cb;
            SteamBayCount = sb;
            CyberPropCount = cp;
            SteamPropCount = sp;
        }
    }

    public sealed class DestructibleWorld
    {
        public const int TickMs = 50; // 20 Hz
        public const int PathGridW = 48;
        public const int PathGridH = 36;
        public const int PathCellMm = 3000;
        public const int PathOriginXMm = -72000;
        public const int PathOriginZMm = -54000;

        public DestructScenarioId Scenario { get; private set; }
        public int CurrentTick { get; private set; }
        public ulong LastStateHash { get; private set; }
        public uint Seed { get; private set; }
        public bool HasBridgeRiver { get; private set; }
        public int RiverMinXMm { get; private set; }
        public int RiverMaxXMm { get; private set; }
        public int RiverFloorYMm { get; private set; }

        public readonly List<DestructibleStructure> Structures = new List<DestructibleStructure>(16);
        public readonly List<FallingChunkState> FallingChunks = new List<FallingChunkState>(32);
        public readonly List<RubbleMound> RubbleMounds = new List<RubbleMound>(64);
        public readonly List<DestructConvoyUnit> Convoys = new List<DestructConvoyUnit>(16);
        public readonly byte[] PathBlocked = new byte[PathGridW * PathGridH];
        readonly List<DestructEvent> pendingEvents = new List<DestructEvent>(128);
        int nextChunkId = 1;

        static uint HashU(uint x)
        {
            x ^= x >> 16;
            x *= 0x7feb352du;
            x ^= x >> 15;
            x *= 0x846ca68bu;
            x ^= x >> 16;
            return x;
        }

        static int HashRange(uint seed, int a, int b, int c, int salt, int maxExcl)
        {
            if (maxExcl <= 1) return 0;
            uint h = HashU(seed ^ (uint)(a * 73856093) ^ (uint)(b * 19349663) ^ (uint)(c * 83492791) ^ (uint)(salt * 1442695041));
            return (int)(h % (uint)maxExcl);
        }

        public DestructibleWorld(DestructScenarioId scenario, uint seed = 14001u, int sandboxCyberMixPermille = 100, StructureArchetype sandboxArch = StructureArchetype.Skyscraper)
        {
            Scenario = scenario;
            Seed = seed;
            SetupScenario(scenario, seed, sandboxCyberMixPermille, sandboxArch);
            LastStateHash = ComputeStateHash();
        }

        public void DrainEvents(List<DestructEvent> target)
        {
            target.Clear();
            target.AddRange(pendingEvents);
            pendingEvents.Clear();
        }

        void SetupScenario(DestructScenarioId id, uint seed, int sandboxMixPermille, StructureArchetype sandboxArch)
        {
            Structures.Clear();
            FallingChunks.Clear();
            RubbleMounds.Clear();
            Convoys.Clear();
            pendingEvents.Clear();
            Array.Clear(PathBlocked, 0, PathBlocked.Length);
            CurrentTick = 0;
            nextChunkId = 1;

            switch (id)
            {
                case DestructScenarioId.CyberpunkBridge:
                    HasBridgeRiver = true;
                    RiverMinXMm = -22000;
                    RiverMaxXMm = 22000;
                    RiverFloorYMm = -6000;
                    AddBridge(0, 0, 0, 1000, seed + 11u);
                    SpawnBridgeConvoy(0, -24000, -1800, 1, 24000);
                    SpawnBridgeConvoy(1, 24000, 1800, -1, -24000);
                    break;

                case DestructScenarioId.SteampunkSkyscraper:
                    HasBridgeRiver = false;
                    RiverFloorYMm = 0;
                    AddSkyscraper(0, 0, 0, 0, seed + 29u);
                    SpawnPlazaConvoy(0, -22000, -8000, 24000);
                    SpawnPlazaConvoy(1, -24000, 13000, 24000);
                    break;

                case DestructScenarioId.MixedTower10Cyber90Steam:
                    HasBridgeRiver = false;
                    RiverFloorYMm = 0;
                    AddSkyscraper(0, -12000, 0, 100, seed + 47u); // Hero 10% Cyber + 90% Steampunk!
                    AddSkyscraper(1, 14000, -3000, 900, seed + 59u); // Reference 90% Cyber + 10% Steam wingman
                    SpawnPlazaConvoy(0, -32000, -12000, 34000);
                    break;

                case DestructScenarioId.Mixed50BridgeAndTower:
                    HasBridgeRiver = true;
                    RiverMinXMm = -22000;
                    RiverMaxXMm = 22000;
                    RiverFloorYMm = -6000;
                    AddBridge(0, -10000, 0, 500, seed + 71u);
                    AddSkyscraper(1, 28000, -16000, 500, seed + 83u);
                    SpawnBridgeConvoy(0, -34000, -1800, 1, 16000);
                    break;

                default: // FreeBlendSandbox
                    if (sandboxArch == StructureArchetype.Bridge)
                    {
                        HasBridgeRiver = true;
                        RiverMinXMm = -22000;
                        RiverMaxXMm = 22000;
                        RiverFloorYMm = -6000;
                        AddBridge(0, 0, 0, sandboxMixPermille, seed + 101u);
                        SpawnBridgeConvoy(0, -24000, -1800, 1, 24000);
                    }
                    else
                    {
                        HasBridgeRiver = false;
                        RiverFloorYMm = 0;
                        AddSkyscraper(0, 0, 0, sandboxMixPermille, seed + 101u);
                        SpawnPlazaConvoy(0, -22000, -8000, 24000);
                    }
                    break;
            }
        }

        void SpawnBridgeConvoy(int uid, int startXMm, int zMm, int dirX, int targetXMm)
        {
            Convoys.Add(new DestructConvoyUnit
            {
                UnitId = uid,
                PosXMm = startXMm,
                PosYMm = RiverFloorYMm + 8670, // Flush on bridge deck top (+2.67m)
                PosZMm = zMm,
                DirXMm = dirX * 1000,
                DirZMm = 0,
                SpeedMmPerSec = 5200,
                TargetXMm = targetXMm,
                TargetZMm = zMm,
                IsBridgeRunner = true,
                BridgeId = 0,
                State = ConvoyMotionState.Driving
            });
        }

        void SpawnPlazaConvoy(int uid, int startXMm, int zMm, int targetXMm)
        {
            Convoys.Add(new DestructConvoyUnit
            {
                UnitId = uid,
                PosXMm = startXMm,
                PosYMm = 0,
                PosZMm = zMm,
                DirXMm = 1000,
                DirZMm = 0,
                SpeedMmPerSec = 5600,
                TargetXMm = targetXMm,
                TargetZMm = zMm,
                WaypointZOffsetMm = zMm > 0 ? 15000 : -15000,
                IsBridgeRunner = false,
                BridgeId = -1,
                State = ConvoyMotionState.Driving
            });
        }

        /// <summary>
        /// 4-Layer Penetration Mixing:
        /// L1 Macro Silhouette: preserves dominant style outline (<350 Steam, 350..650 lower-old/upper-new, >650 Cyber).
        /// L2 Structural Bay Style: coherent floor/zone assignment (no per-bay confetti).
        /// L3 Add-on Props: retrofits (small % Cyber injects neon signs & optic conduits onto Steampunk masonry/pipes).
        /// L4 Per-Bay Damage & FX: routed by bay's active PrimaryStyle/PropStyle.
        /// </summary>
        public static void Resolve4LayerStyle(
            int cyberMixPermille,
            bool isUpperCrown,
            bool isCantileverAccent,
            int gy,
            int maxGy,
            int propRankPermille,
            out StructureStyle macroStyle,
            out StructureStyle crownStyle,
            out StructureStyle bayStyle,
            out StructureStyle propStyle)
        {
            int mix = Clamp(cyberMixPermille, 0, 1000);
            macroStyle = mix >= 550 ? StructureStyle.Cyberpunk : StructureStyle.Steampunk;
            crownStyle = mix >= 450 ? StructureStyle.Cyberpunk : StructureStyle.Steampunk;

            // L2 Structural Bay coherence (zone/story-driven, zero salt-and-pepper noise!)
            if (mix == 0)
            {
                bayStyle = StructureStyle.Steampunk;
            }
            else if (mix == 1000)
            {
                bayStyle = StructureStyle.Cyberpunk;
            }
            else if (mix < 350)
            {
                // e.g. 10% Cyber + 90% Steam: macro & structural shell stay Steampunk, except optional top mezzanine accent if mix >= 200
                bayStyle = (mix >= 200 && isCantileverAccent && gy >= maxGy - 2)
                    ? StructureStyle.Cyberpunk
                    : StructureStyle.Steampunk;
            }
            else if (mix <= 650)
            {
                // 50/50 Historic core below, Cyber upper floors/span above
                int cutoffGy = (maxGy * (1000 - mix) + 500) / 1000;
                bayStyle = gy >= cutoffGy ? StructureStyle.Cyberpunk : StructureStyle.Steampunk;
            }
            else
            {
                // >650 Cyber dominant with grounded lower Steampunk reinforcement
                int oldCutoffGy = (maxGy * (1000 - mix) + 250) / 1000;
                bayStyle = gy < oldCutoffGy && !isUpperCrown ? StructureStyle.Steampunk : StructureStyle.Cyberpunk;
            }

            // L3 Add-on Props absorb small-percentage retrofits (so 10% Cyber visibly shows as neon signs & optic cables!)
            if (mix == 0) propStyle = StructureStyle.Steampunk;
            else if (mix == 1000) propStyle = StructureStyle.Cyberpunk;
            else propStyle = propRankPermille < mix ? StructureStyle.Cyberpunk : StructureStyle.Steampunk;
        }

        public DestructibleStructure AddBridge(int id, int originXMm, int originZMm, int cyberMixPermille, uint seed)
        {
            const int gw = 13, gh = 6, gd = 2;
            const int cell = 3800; // 3.8m structural bay -> ~49.4m bridge length
            var s = new DestructibleStructure
            {
                Id = id,
                Archetype = StructureArchetype.Bridge,
                OriginXMm = originXMm,
                BaseYMm = 0,
                OriginZMm = originZMm,
                GridW = gw,
                GridH = gh,
                GridD = gd,
                CellSizeMm = cell,
                CyberMixPermille = Clamp(cyberMixPermille, 0, 1000),
                Seed = seed,
                Lookup = new int[gw * gh * gd]
            };
            for (int i = 0; i < s.Lookup.Length; i++) s.Lookup[i] = -1;

            var list = new List<StructureBay>(64);
            float halfTotalX = (gw - 1) * 0.5f;
            float halfTotalZ = (gd - 1) * 0.5f;

            for (int gy = 0; gy < gh; gy++)
            {
                for (int gx = 0; gx < gw; gx++)
                {
                    bool isAbutment = gx == 0 || gx == gw - 1;
                    bool isPier = gx == 4 || gx == 8;
                    bool isDeckLayer = gy == 2;
                    bool isSupportLayer = gy < 2 && (isAbutment || isPier);
                    bool isPylonTower = gy >= 3 && (gx == 4 || gx == 8);
                    bool hasBeamBrace = gy == 1 && (gx == 3 || gx == 5 || gx == 7 || gx == 9);
                    bool isTopArch = gy == 5 && (gx == 4 || gx == 8);

                    if (!isDeckLayer && !isSupportLayer && !isPylonTower && !hasBeamBrace && !isTopArch)
                        continue;

                    for (int gz = 0; gz < gd; gz++)
                    {
                        BayRole role;
                        short maxHp;
                        if (isAbutment && gy == 0) { role = BayRole.GroundAnchor; maxHp = 900; }
                        else if (isPier && gy <= 1) { role = gy == 0 ? BayRole.GroundAnchor : BayRole.Pier; maxHp = 460; }
                        else if (isAbutment && gy == 1) { role = BayRole.Pier; maxHp = 560; }
                        else if (hasBeamBrace) { role = BayRole.Beam; maxHp = 220; }
                        else if (isDeckLayer) { role = BayRole.Deck; maxHp = isAbutment ? (short)420 : (short)230; }
                        else if (gy == 5) { role = BayRole.Roof; maxHp = 210; }
                        else { role = BayRole.Pylon; maxHp = 280; }

                        int propRank = ((gx * 37 + gy * 19 + gz * 53) % 10) * 100 + 50;
                        Resolve4LayerStyle(
                            s.CyberMixPermille,
                            gy >= 3,
                            gx == 6,
                            gy,
                            gh - 1,
                            propRank,
                            out var macroSt,
                            out var crownSt,
                            out var baySt,
                            out var propSt);
                        s.MacroSilhouetteStyle = macroSt;
                        s.UpperCrownStyle = crownSt;

                        BayPropKind prop = BayPropKind.None;
                        if (role == BayRole.Deck)
                        {
                            prop = propSt == StructureStyle.Cyberpunk
                                ? ((gx % 3 == 0) ? BayPropKind.NeonBillboard : BayPropKind.OpticConduit)
                                : ((gx % 2 == 0) ? BayPropKind.WarmLamp : BayPropKind.BrassSteamPipe);
                        }
                        else if (role == BayRole.Pylon)
                        {
                            prop = propSt == StructureStyle.Cyberpunk ? BayPropKind.CableStay : BayPropKind.GearCluster;
                        }
                        else if (role == BayRole.Roof)
                        {
                            prop = crownSt == StructureStyle.Cyberpunk ? BayPropKind.HoloArch : BayPropKind.GearCluster;
                        }

                        int wx = originXMm + (int)Math.Round((gx - halfTotalX) * cell);
                        int wy = RiverFloorYMm + gy * 3400 + 1700;
                        int wz = originZMm + (int)Math.Round((gz - halfTotalZ) * cell);

                        int idx = list.Count;
                        s.Lookup[(gy * gd + gz) * gw + gx] = idx;
                        list.Add(new StructureBay
                        {
                            Gx = gx, Gy = gy, Gz = gz,
                            CenterXMm = wx, CenterYMm = wy, CenterZMm = wz,
                            HalfXMm = cell / 2, HalfYMm = 1700, HalfZMm = cell / 2,
                            Hp = maxHp, MaxHp = maxHp,
                            Role = role,
                            Damage = BayDamageState.Intact,
                            PrimaryStyle = baySt,
                            PropStyle = propSt,
                            Prop = prop,
                            Supported = true,
                            VariantSeed = HashU(seed + (uint)idx * 17u)
                        });
                    }
                }
            }

            s.Bays = list.ToArray();
            RecalcSupportConnectivity(s, emitCollapseEvents: false);
            Structures.Add(s);
            return s;
        }

        public DestructibleStructure AddSkyscraper(int id, int originXMm, int originZMm, int cyberMixPermille, uint seed)
        {
            const int gw = 4, gh = 9, gd = 4;
            const int cell = 3800; // 15.2m footprint x ~30.6m tall
            var s = new DestructibleStructure
            {
                Id = id,
                Archetype = StructureArchetype.Skyscraper,
                OriginXMm = originXMm,
                BaseYMm = 0,
                OriginZMm = originZMm,
                GridW = gw,
                GridH = gh,
                GridD = gd,
                CellSizeMm = cell,
                CyberMixPermille = Clamp(cyberMixPermille, 0, 1000),
                Seed = seed,
                Lookup = new int[gw * gh * gd]
            };
            for (int i = 0; i < s.Lookup.Length; i++) s.Lookup[i] = -1;

            var list = new List<StructureBay>(144);
            float halfXZ = (gw - 1) * 0.5f;

            for (int gy = 0; gy < gh; gy++)
            {
                for (int gz = 0; gz < gd; gz++)
                {
                    for (int gx = 0; gx < gw; gx++)
                    {
                        bool isCorner = (gx == 0 || gx == gw - 1) && (gz == 0 || gz == gd - 1);
                        bool isCore = (gx == 1 || gx == 2) && (gz == 1 || gz == 2);
                        bool isEdge = gx == 0 || gx == gw - 1 || gz == 0 || gz == gd - 1;

                        // L1 silhouette tapering on crown floor (gy == gh - 1)
                        if (gy == gh - 1 && !isCore && s.CyberMixPermille < 650) continue; // Steampunk stepped crown + dome
                        if (gy >= gh - 2 && gx == gw - 1 && gz == gd - 1 && s.CyberMixPermille >= 650) continue; // Cyber asymmetric setback

                        BayRole role;
                        short maxHp;
                        if (gy == 0 && (isCorner || isCore)) { role = BayRole.GroundAnchor; maxHp = 700; }
                        else if (gy == gh - 1) { role = BayRole.Roof; maxHp = 210; }
                        else if (isCorner) { role = BayRole.Column; maxHp = 460; }
                        else if (isCore) { role = BayRole.Core; maxHp = 500; }
                        else { role = BayRole.Wall; maxHp = 210; }

                        int propRank = ((gx * 41 + gy * 29 + gz * 67 + (int)(seed % 11)) % 10) * 100 + 50;
                        bool isAccentZone = isEdge && (gx == 0 || gz == 0);
                        Resolve4LayerStyle(
                            s.CyberMixPermille,
                            gy >= gh - 2,
                            isAccentZone,
                            gy,
                            gh - 1,
                            propRank,
                            out var macroSt,
                            out var crownSt,
                            out var baySt,
                            out var propSt);
                        s.MacroSilhouetteStyle = macroSt;
                        s.UpperCrownStyle = crownSt;

                        BayPropKind prop = BayPropKind.None;
                        if (role == BayRole.Roof)
                        {
                            prop = crownSt == StructureStyle.Cyberpunk ? BayPropKind.RooftopSpire : BayPropKind.ClockDial;
                        }
                        else if (isEdge && gy >= 1)
                        {
                            if (propSt == StructureStyle.Cyberpunk)
                                prop = ((gy + gx + gz) % 2 == 0) ? BayPropKind.NeonBillboard : BayPropKind.OpticConduit;
                            else
                                prop = ((gy % 3 == 1 && isCorner) ? BayPropKind.BrassSteamPipe : ((gy == 3 && (gx == 1 || gz == 1)) ? BayPropKind.GearCluster : BayPropKind.WarmLamp));
                        }

                        int wx = originXMm + (int)Math.Round((gx - halfXZ) * cell);
                        int wy = gy * 3400 + 1700;
                        int wz = originZMm + (int)Math.Round((gz - halfXZ) * cell);

                        int idx = list.Count;
                        s.Lookup[(gy * gd + gz) * gw + gx] = idx;
                        list.Add(new StructureBay
                        {
                            Gx = gx, Gy = gy, Gz = gz,
                            CenterXMm = wx, CenterYMm = wy, CenterZMm = wz,
                            HalfXMm = cell / 2, HalfYMm = 1700, HalfZMm = cell / 2,
                            Hp = maxHp, MaxHp = maxHp,
                            Role = role,
                            Damage = BayDamageState.Intact,
                            PrimaryStyle = baySt,
                            PropStyle = propSt,
                            Prop = prop,
                            Supported = true,
                            VariantSeed = HashU(seed + (uint)idx * 23u)
                        });
                    }
                }
            }

            s.Bays = list.ToArray();
            RecalcSupportConnectivity(s, emitCollapseEvents: false);
            Structures.Add(s);
            return s;
        }

        public void FireArtillery(int hitXMm, int hitYMm, int hitZMm, int blastRadiusMm, int kineticDmg, int thermalDmg)
        {
            pendingEvents.Add(new DestructEvent
            {
                Type = DestructEventType.ArtilleryImpact,
                PosXMm = hitXMm,
                PosYMm = hitYMm,
                PosZMm = hitZMm,
                ScaleMm = blastRadiusMm
            });

            int totalDmg = kineticDmg + (thermalDmg / 2);
            for (int si = 0; si < Structures.Count; si++)
            {
                var st = Structures[si];
                bool dirty = false;
                for (int bi = 0; bi < st.Bays.Length; bi++)
                {
                    ref var bay = ref st.Bays[bi];
                    if (bay.Damage == BayDamageState.Collapsed) continue;

                    long dx = Math.Max(0, Math.Abs(hitXMm - bay.CenterXMm) - bay.HalfXMm);
                    long dy = Math.Max(0, Math.Abs(hitYMm - bay.CenterYMm) - bay.HalfYMm);
                    long dz = Math.Max(0, Math.Abs(hitZMm - bay.CenterZMm) - bay.HalfZMm);
                    long distSq = dx * dx + dy * dy + dz * dz;
                    long rad = blastRadiusMm;
                    if (distSq > rad * rad) continue;

                    int distMm = (int)Math.Sqrt(distSq);
                    int falloffPermille = 1000 - (distMm * 720) / Math.Max(1, blastRadiusMm);
                    int applied = Math.Max(30, (totalDmg * falloffPermille) / 1000);
                    int oldHp = bay.Hp;
                    bay.Hp = (short)Math.Max(0, bay.Hp - applied);
                    bay.ScorchPermille = (byte)Math.Min(255, bay.ScorchPermille + 120);

                    if (bay.Hp != oldHp) dirty = true;

                    BayDamageState prev = bay.Damage;
                    if (bay.Hp <= 0)
                    {
                        // Direct breach of structural piers/columns/anchors removes load-bearing support!
                        if (bay.Role == BayRole.Pier || bay.Role == BayRole.Column || bay.Role == BayRole.Core || bay.Role == BayRole.GroundAnchor)
                            bay.Damage = BayDamageState.Collapsed;
                        else
                            bay.Damage = BayDamageState.Breached;
                    }
                    else if (bay.Hp <= bay.MaxHp * 45 / 100)
                    {
                        bay.Damage = BayDamageState.Breached;
                    }
                    else if (bay.Hp <= bay.MaxHp * 85 / 100 && bay.Damage == BayDamageState.Intact)
                    {
                        bay.Damage = BayDamageState.Damaged;
                    }

                    if (bay.Damage != prev && (bay.Damage == BayDamageState.Breached || bay.Damage == BayDamageState.Collapsed))
                    {
                        var evStyle = bay.Prop != BayPropKind.None ? bay.PropStyle : bay.PrimaryStyle;
                        pendingEvents.Add(new DestructEvent
                        {
                            Type = evStyle == StructureStyle.Cyberpunk ? DestructEventType.NeonShortCircuit : DestructEventType.SteamPipeBurst,
                            PosXMm = bay.CenterXMm,
                            PosYMm = bay.CenterYMm,
                            PosZMm = bay.CenterZMm,
                            ScaleMm = bay.HalfXMm * 2,
                            Style = evStyle
                        });
                    }
                }

                if (dirty)
                {
                    st.Revision++;
                    RecalcSupportConnectivity(st, emitCollapseEvents: true);
                }
            }
        }

        void RecalcSupportConnectivity(DestructibleStructure st, bool emitCollapseEvents)
        {
            int n = st.Bays.Length;
            int[] cantDist = new int[n];
            for (int i = 0; i < n; i++)
            {
                st.Bays[i].Supported = false;
                cantDist[i] = 9999;
            }

            var q = new Queue<int>(n);
            for (int i = 0; i < n; i++)
            {
                ref var b = ref st.Bays[i];
                if (b.Damage == BayDamageState.Collapsed) continue;
                bool isRoot = b.Role == BayRole.GroundAnchor || (b.Gy == 0 && (b.Role == BayRole.Pier || b.Role == BayRole.Column || b.Role == BayRole.Core));
                if (isRoot)
                {
                    b.Supported = true;
                    cantDist[i] = 0;
                    q.Enqueue(i);
                }
            }

            int maxHorizCantilever = st.Archetype == StructureArchetype.Bridge ? 2 : 1;
            int[] dx = { 1, -1, 0, 0, 0, 0 };
            int[] dy = { 0, 0, 1, -1, 0, 0 };
            int[] dz = { 0, 0, 0, 0, 1, -1 };

            while (q.Count > 0)
            {
                int cur = q.Dequeue();
                ref readonly var cb = ref st.Bays[cur];
                int curCant = cantDist[cur];

                for (int d = 0; d < 6; d++)
                {
                    int nbIdx = st.GetBayIndex(cb.Gx + dx[d], cb.Gy + dy[d], cb.Gz + dz[d]);
                    if (nbIdx < 0) continue;
                    ref var nb = ref st.Bays[nbIdx];
                    if (nb.Damage == BayDamageState.Collapsed) continue;

                    int nextCant;
                    if (dy[d] > 0)
                    {
                        bool verticalBase = cb.Role == BayRole.GroundAnchor || cb.Role == BayRole.Pier || cb.Role == BayRole.Column || cb.Role == BayRole.Core || cb.Role == BayRole.Pylon;
                        if (verticalBase)
                            nextCant = curCant;
                        else
                            nextCant = curCant + (nb.Role == BayRole.Wall || nb.Role == BayRole.Deck ? 0 : 1);
                    }
                    else if (dy[d] < 0)
                    {
                        nextCant = curCant + 1;
                    }
                    else
                    {
                        nextCant = curCant + 1;
                    }

                    // Horizontal cantilever only allowed from structurally vertical-supported columns/piers/cores or <= maxHorizCantilever
                    if (nextCant > maxHorizCantilever) continue;
                    // Breached walls still carry partial load only if within 0 horizontal span
                    if (cb.Damage == BayDamageState.Breached && dx[d] == 0 && dz[d] == 0 && dy[d] > 0 && cb.Role == BayRole.Wall && curCant > 0)
                        continue;

                    if (nextCant < cantDist[nbIdx])
                    {
                        cantDist[nbIdx] = nextCant;
                        nb.Supported = true;
                        q.Enqueue(nbIdx);
                    }
                }
            }

            if (emitCollapseEvents)
            {
                // Partition newly unsupported bays into spatial FallingChunks
                bool[] queued = new bool[n];
                for (int i = 0; i < n; i++)
                {
                    if (st.Bays[i].Damage == BayDamageState.Collapsed || st.Bays[i].Supported || queued[i])
                        continue;

                    var group = new List<int>(32);
                    var cq = new Queue<int>(32);
                    queued[i] = true;
                    cq.Enqueue(i);
                    while (cq.Count > 0)
                    {
                        int ci = cq.Dequeue();
                        group.Add(ci);
                        ref readonly var gb = ref st.Bays[ci];
                        for (int d = 0; d < 6; d++)
                        {
                            int nb = st.GetBayIndex(gb.Gx + dx[d], gb.Gy + dy[d], gb.Gz + dz[d]);
                            if (nb >= 0 && !queued[nb] && st.Bays[nb].Damage != BayDamageState.Collapsed && !st.Bays[nb].Supported)
                            {
                                queued[nb] = true;
                                cq.Enqueue(nb);
                            }
                        }
                    }

                    long sumX = 0, sumY = 0, sumZ = 0;
                    for (int k = 0; k < group.Count; k++)
                    {
                        sumX += st.Bays[group[k]].CenterXMm;
                        sumY += st.Bays[group[k]].CenterYMm;
                        sumZ += st.Bays[group[k]].CenterZMm;
                    }
                    int cx = (int)(sumX / group.Count);
                    int cy = (int)(sumY / group.Count);
                    int cz = (int)(sumZ / group.Count);

                    // Compute tilt bias away from remaining structure center
                    int offX = cx - st.OriginXMm;
                    int offZ = cz - st.OriginZMm;
                    int mag = Math.Max(100, (int)Math.Sqrt((long)offX * offX + (long)offZ * offZ));

                    var chunk = new FallingChunkState
                    {
                        ChunkId = nextChunkId++,
                        OriginStructId = st.Id,
                        PosXMm = cx,
                        PosYMm = cy,
                        PosZMm = cz,
                        VelXMmPerSec = (offX * 1400) / mag,
                        VelYMmPerSec = -1800,
                        VelZMmPerSec = (offZ * 1400) / mag,
                        TiltAxisXPermille = -(offZ * 1000) / mag,
                        TiltAxisZPermille = (offX * 1000) / mag,
                        TiltRateDegTenthsPerSec = 260,
                        FloorYMm = st.Archetype == StructureArchetype.Bridge ? RiverFloorYMm : 0
                    };

                    for (int k = 0; k < group.Count; k++)
                    {
                        int bi = group[k];
                        ref var b = ref st.Bays[bi];
                        b.Damage = BayDamageState.Collapsed;
                        chunk.Bays.Add(new ChunkBayLocal
                        {
                            RelXMm = b.CenterXMm - cx,
                            RelYMm = b.CenterYMm - cy,
                            RelZMm = b.CenterZMm - cz,
                            HalfXMm = b.HalfXMm,
                            HalfYMm = b.HalfYMm,
                            HalfZMm = b.HalfZMm,
                            Role = b.Role,
                            PrimaryStyle = b.PrimaryStyle,
                            PropStyle = b.PropStyle,
                            Prop = b.Prop,
                            ScorchPermille = b.ScorchPermille
                        });
                    }

                    FallingChunks.Add(chunk);
                    pendingEvents.Add(new DestructEvent
                    {
                        Type = DestructEventType.SectionDetached,
                        PosXMm = cx,
                        PosYMm = cy,
                        PosZMm = cz,
                        ScaleMm = group.Count * 1500,
                        Style = st.MacroSilhouetteStyle
                    });
                }
            }

            st.RecountStats();
        }

        public bool IsPathBlockedAtMm(int xMm, int zMm)
        {
            int gx = (xMm - PathOriginXMm) / PathCellMm;
            int gz = (zMm - PathOriginZMm) / PathCellMm;
            if (gx < 0 || gx >= PathGridW || gz < 0 || gz >= PathGridH) return false;
            return PathBlocked[gz * PathGridW + gx] != 0;
        }

        void MarkRubbleBlocked(int cxMm, int czMm, int radMm)
        {
            int minGx = Math.Max(0, (cxMm - radMm - PathOriginXMm) / PathCellMm);
            int maxGx = Math.Min(PathGridW - 1, (cxMm + radMm - PathOriginXMm) / PathCellMm);
            int minGz = Math.Max(0, (czMm - radMm - PathOriginZMm) / PathCellMm);
            int maxGz = Math.Min(PathGridH - 1, (czMm + radMm - PathOriginZMm) / PathCellMm);
            for (int gz = minGz; gz <= maxGz; gz++)
                for (int gx = minGx; gx <= maxGx; gx++)
                    PathBlocked[gz * PathGridW + gx] = 1;
        }

        bool IsBridgeDeckIntactAt(int bridgeId, int xMm)
        {
            if (bridgeId < 0 || bridgeId >= Structures.Count) return false;
            var br = Structures[bridgeId];
            int localGx = (int)Math.Round((xMm - br.OriginXMm) / (double)br.CellSizeMm + (br.GridW - 1) * 0.5);
            if (localGx < 0 || localGx >= br.GridW) return true;
            for (int gz = 0; gz < br.GridD; gz++)
            {
                int idx = br.GetBayIndex(localGx, 2, gz);
                if (idx >= 0 && br.Bays[idx].Damage != BayDamageState.Collapsed)
                    return true;
            }
            return false;
        }

        public void Step()
        {
            CurrentTick++;

            // 1. Step falling structural chunks -> spawn Low-Poly rubble + block road grid on landing
            for (int i = FallingChunks.Count - 1; i >= 0; i--)
            {
                var ch = FallingChunks[i];
                ch.VelYMmPerSec -= 490; // 9.8 m/s^2 * 0.05s
                ch.PosXMm += (ch.VelXMmPerSec * TickMs) / 1000;
                ch.PosYMm += (ch.VelYMmPerSec * TickMs) / 1000;
                ch.PosZMm += (ch.VelZMmPerSec * TickMs) / 1000;
                ch.TiltDegTenths = Math.Min(780, ch.TiltDegTenths + (ch.TiltRateDegTenthsPerSec * TickMs) / 1000);

                if (ch.PosYMm <= ch.FloorYMm + 1400)
                {
                    ch.Landed = true;
                    int steamCnt = 0, cyberCnt = 0;
                    for (int k = 0; k < ch.Bays.Count; k++)
                    {
                        var b = ch.Bays[k];
                        if (b.PrimaryStyle == StructureStyle.Cyberpunk) cyberCnt++; else steamCnt++;
                        if (k % 2 == 0 || ch.Bays.Count <= 4)
                        {
                            int rx = ch.PosXMm + b.RelXMm;
                            int rz = ch.PosZMm + b.RelZMm;
                            int rad = 2400 + (k % 3) * 600;
                            RubbleMounds.Add(new RubbleMound
                            {
                                PosXMm = rx,
                                PosYMm = ch.FloorYMm,
                                PosZMm = rz,
                                RadiusMm = rad,
                                HeightMm = 1400 + ((k * 37) % 1100),
                                DominantStyle = b.PrimaryStyle,
                                Seed = (uint)(ch.ChunkId * 131 + k)
                            });
                            MarkRubbleBlocked(rx, rz, rad);
                        }
                    }

                    pendingEvents.Add(new DestructEvent
                    {
                        Type = DestructEventType.ChunkGroundImpact,
                        PosXMm = ch.PosXMm,
                        PosYMm = ch.FloorYMm,
                        PosZMm = ch.PosZMm,
                        ScaleMm = 4500,
                        Style = cyberCnt >= steamCnt ? StructureStyle.Cyberpunk : StructureStyle.Steampunk
                    });
                    FallingChunks.RemoveAt(i);
                }
            }

            // 2. Step convoy vehicles (stop before missing bridge span or reroute around plaza rubble!)
            for (int i = 0; i < Convoys.Count; i++)
            {
                var u = Convoys[i];
                if (u.State == ConvoyMotionState.Finished) continue;

                int stepDist = (u.SpeedMmPerSec * TickMs) / 1000;
                int signX = u.TargetXMm >= u.PosXMm ? 1 : -1;
                if (u.IsBridgeRunner)
                {
                    int probeX = u.PosXMm + signX * 4200;
                    if (!IsBridgeDeckIntactAt(u.BridgeId, probeX))
                    {
                        u.State = ConvoyMotionState.StoppedBeforeGap;
                        Convoys[i] = u;
                        continue;
                    }
                    u.State = ConvoyMotionState.Driving;
                    u.PosXMm += signX * stepDist;
                    u.DirXMm = signX * 1000;
                    u.DirZMm = 0;
                    if (Math.Abs(u.TargetXMm - u.PosXMm) < 1200)
                        u.TargetXMm = u.TargetXMm > 0 ? -24000 : 24000;
                }
                else
                {
                    // Plaza ground vehicle checks rubble ahead and detours to outer Z corridor!
                    int nextX = u.PosXMm + signX * stepDist;
                    if (IsPathBlockedAtMm(u.PosXMm + signX * 4500, u.PosZMm) || IsPathBlockedAtMm(u.PosXMm + signX * 7500, u.PosZMm))
                    {
                        u.State = ConvoyMotionState.ReroutedAroundRubble;
                        int detourZ = u.WaypointZOffsetMm;
                        if (Math.Abs(u.PosZMm - detourZ) > 600)
                        {
                            int signZ = detourZ > u.PosZMm ? 1 : -1;
                            u.PosZMm += signZ * stepDist;
                            u.DirXMm = 0;
                            u.DirZMm = signZ * 1000;
                            Convoys[i] = u;
                            continue;
                        }
                    }
                    else if (u.State != ConvoyMotionState.ReroutedAroundRubble)
                    {
                        u.State = ConvoyMotionState.Driving;
                    }
                    u.PosXMm = nextX;
                    u.DirXMm = signX * 1000;
                    u.DirZMm = 0;
                    if (Math.Abs(u.TargetXMm - u.PosXMm) < 1500)
                        u.TargetXMm = u.TargetXMm > 0 ? -24000 : 24000;
                }
                Convoys[i] = u;
            }

            LastStateHash = ComputeStateHash();
        }

        public ulong ComputeStateHash()
        {
            ulong h = 14695981039346656037UL;
            h = (h ^ (ulong)CurrentTick) * 1099511628211UL;
            h = (h ^ (ulong)Structures.Count) * 1099511628211UL;
            for (int i = 0; i < Structures.Count; i++)
            {
                var st = Structures[i];
                h = (h ^ (ulong)st.Revision) * 1099511628211UL;
                for (int b = 0; b < st.Bays.Length; b++)
                {
                    ref readonly var bay = ref st.Bays[b];
                    h = (h ^ (ulong)bay.Hp) * 1099511628211UL;
                    h = (h ^ (ulong)bay.Damage) * 1099511628211UL;
                    h = (h ^ (ulong)bay.PrimaryStyle) * 1099511628211UL;
                }
            }
            for (int i = 0; i < FallingChunks.Count; i++)
            {
                var c = FallingChunks[i];
                h = (h ^ (ulong)c.PosXMm) * 1099511628211UL;
                h = (h ^ (ulong)c.PosYMm) * 1099511628211UL;
                h = (h ^ (ulong)c.TiltDegTenths) * 1099511628211UL;
            }
            h = (h ^ (ulong)RubbleMounds.Count) * 1099511628211UL;
            for (int i = 0; i < Convoys.Count; i++)
            {
                var u = Convoys[i];
                h = (h ^ (ulong)u.PosXMm) * 1099511628211UL;
                h = (h ^ (ulong)u.PosZMm) * 1099511628211UL;
                h = (h ^ (ulong)u.State) * 1099511628211UL;
            }
            return h;
        }

        public byte[] SerializeDeflate()
        {
            using var ms = new MemoryStream(1024);
            using (var ds = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            using (var bw = new BinaryWriter(ds))
            {
                bw.Write((int)Scenario);
                bw.Write(CurrentTick);
                bw.Write(Seed);
                bw.Write(HasBridgeRiver);
                bw.Write(RiverMinXMm);
                bw.Write(RiverMaxXMm);
                bw.Write(RiverFloorYMm);
                bw.Write(nextChunkId);

                bw.Write(Structures.Count);
                foreach (var st in Structures)
                {
                    bw.Write(st.Id);
                    bw.Write((byte)st.Archetype);
                    bw.Write(st.OriginXMm);
                    bw.Write(st.BaseYMm);
                    bw.Write(st.OriginZMm);
                    bw.Write(st.GridW);
                    bw.Write(st.GridH);
                    bw.Write(st.GridD);
                    bw.Write(st.CellSizeMm);
                    bw.Write(st.CyberMixPermille);
                    bw.Write(st.Seed);
                    bw.Write((byte)st.MacroSilhouetteStyle);
                    bw.Write((byte)st.UpperCrownStyle);
                    bw.Write(st.Revision);
                    bw.Write(st.Bays.Length);
                    for (int b = 0; b < st.Bays.Length; b++)
                    {
                        ref readonly var bay = ref st.Bays[b];
                        bw.Write(bay.Gx); bw.Write(bay.Gy); bw.Write(bay.Gz);
                        bw.Write(bay.CenterXMm); bw.Write(bay.CenterYMm); bw.Write(bay.CenterZMm);
                        bw.Write(bay.HalfXMm); bw.Write(bay.HalfYMm); bw.Write(bay.HalfZMm);
                        bw.Write(bay.Hp); bw.Write(bay.MaxHp);
                        bw.Write((byte)bay.Role);
                        bw.Write((byte)bay.Damage);
                        bw.Write((byte)bay.PrimaryStyle);
                        bw.Write((byte)bay.PropStyle);
                        bw.Write((byte)bay.Prop);
                        bw.Write(bay.Supported);
                        bw.Write(bay.ScorchPermille);
                        bw.Write(bay.VariantSeed);
                    }
                }

                bw.Write(FallingChunks.Count);
                foreach (var ch in FallingChunks)
                {
                    bw.Write(ch.ChunkId); bw.Write(ch.OriginStructId);
                    bw.Write(ch.PosXMm); bw.Write(ch.PosYMm); bw.Write(ch.PosZMm);
                    bw.Write(ch.VelXMmPerSec); bw.Write(ch.VelYMmPerSec); bw.Write(ch.VelZMmPerSec);
                    bw.Write(ch.TiltAxisXPermille); bw.Write(ch.TiltAxisZPermille);
                    bw.Write(ch.TiltDegTenths); bw.Write(ch.TiltRateDegTenthsPerSec);
                    bw.Write(ch.FloorYMm); bw.Write(ch.Landed);
                    bw.Write(ch.Bays.Count);
                    foreach (var lb in ch.Bays)
                    {
                        bw.Write(lb.RelXMm); bw.Write(lb.RelYMm); bw.Write(lb.RelZMm);
                        bw.Write(lb.HalfXMm); bw.Write(lb.HalfYMm); bw.Write(lb.HalfZMm);
                        bw.Write((byte)lb.Role);
                        bw.Write((byte)lb.PrimaryStyle);
                        bw.Write((byte)lb.PropStyle);
                        bw.Write((byte)lb.Prop);
                        bw.Write(lb.ScorchPermille);
                    }
                }

                bw.Write(RubbleMounds.Count);
                foreach (var rb in RubbleMounds)
                {
                    bw.Write(rb.PosXMm); bw.Write(rb.PosYMm); bw.Write(rb.PosZMm);
                    bw.Write(rb.RadiusMm); bw.Write(rb.HeightMm);
                    bw.Write((byte)rb.DominantStyle);
                    bw.Write(rb.Seed);
                }

                bw.Write(Convoys.Count);
                foreach (var u in Convoys)
                {
                    bw.Write(u.UnitId); bw.Write(u.PosXMm); bw.Write(u.PosYMm); bw.Write(u.PosZMm);
                    bw.Write(u.DirXMm); bw.Write(u.DirZMm); bw.Write(u.SpeedMmPerSec);
                    bw.Write(u.TargetXMm); bw.Write(u.TargetZMm); bw.Write(u.WaypointZOffsetMm);
                    bw.Write(u.IsBridgeRunner); bw.Write(u.BridgeId); bw.Write((byte)u.State);
                }

                bw.Write(PathBlocked.Length);
                bw.Write(PathBlocked);
            }
            return ms.ToArray();
        }

        public static DestructibleWorld DeserializeDeflate(byte[] bytes)
        {
            using var ms = new MemoryStream(bytes);
            using var ds = new DeflateStream(ms, CompressionMode.Decompress);
            using var br = new BinaryReader(ds);

            var scenario = (DestructScenarioId)br.ReadInt32();
            var w = new DestructibleWorld(scenario, 1u);
            w.Structures.Clear();
            w.FallingChunks.Clear();
            w.RubbleMounds.Clear();
            w.Convoys.Clear();
            w.pendingEvents.Clear();

            w.CurrentTick = br.ReadInt32();
            w.Seed = br.ReadUInt32();
            w.HasBridgeRiver = br.ReadBoolean();
            w.RiverMinXMm = br.ReadInt32();
            w.RiverMaxXMm = br.ReadInt32();
            w.RiverFloorYMm = br.ReadInt32();
            w.nextChunkId = br.ReadInt32();

            int sc = br.ReadInt32();
            for (int si = 0; si < sc; si++)
            {
                var st = new DestructibleStructure
                {
                    Id = br.ReadInt32(),
                    Archetype = (StructureArchetype)br.ReadByte(),
                    OriginXMm = br.ReadInt32(),
                    BaseYMm = br.ReadInt32(),
                    OriginZMm = br.ReadInt32(),
                    GridW = br.ReadInt32(),
                    GridH = br.ReadInt32(),
                    GridD = br.ReadInt32(),
                    CellSizeMm = br.ReadInt32(),
                    CyberMixPermille = br.ReadInt32(),
                    Seed = br.ReadUInt32(),
                    MacroSilhouetteStyle = (StructureStyle)br.ReadByte(),
                    UpperCrownStyle = (StructureStyle)br.ReadByte(),
                    Revision = br.ReadInt32()
                };
                st.Lookup = new int[st.GridW * st.GridH * st.GridD];
                for (int i = 0; i < st.Lookup.Length; i++) st.Lookup[i] = -1;
                int bc = br.ReadInt32();
                st.Bays = new StructureBay[bc];
                for (int bi = 0; bi < bc; bi++)
                {
                    var bay = new StructureBay
                    {
                        Gx = br.ReadInt32(), Gy = br.ReadInt32(), Gz = br.ReadInt32(),
                        CenterXMm = br.ReadInt32(), CenterYMm = br.ReadInt32(), CenterZMm = br.ReadInt32(),
                        HalfXMm = br.ReadInt32(), HalfYMm = br.ReadInt32(), HalfZMm = br.ReadInt32(),
                        Hp = br.ReadInt16(), MaxHp = br.ReadInt16(),
                        Role = (BayRole)br.ReadByte(),
                        Damage = (BayDamageState)br.ReadByte(),
                        PrimaryStyle = (StructureStyle)br.ReadByte(),
                        PropStyle = (StructureStyle)br.ReadByte(),
                        Prop = (BayPropKind)br.ReadByte(),
                        Supported = br.ReadBoolean(),
                        ScorchPermille = br.ReadByte(),
                        VariantSeed = br.ReadUInt32()
                    };
                    st.Bays[bi] = bay;
                    st.Lookup[(bay.Gy * st.GridD + bay.Gz) * st.GridW + bay.Gx] = bi;
                }
                st.RecountStats();
                w.Structures.Add(st);
            }

            int fc = br.ReadInt32();
            for (int fi = 0; fi < fc; fi++)
            {
                var ch = new FallingChunkState
                {
                    ChunkId = br.ReadInt32(), OriginStructId = br.ReadInt32(),
                    PosXMm = br.ReadInt32(), PosYMm = br.ReadInt32(), PosZMm = br.ReadInt32(),
                    VelXMmPerSec = br.ReadInt32(), VelYMmPerSec = br.ReadInt32(), VelZMmPerSec = br.ReadInt32(),
                    TiltAxisXPermille = br.ReadInt32(), TiltAxisZPermille = br.ReadInt32(),
                    TiltDegTenths = br.ReadInt32(), TiltRateDegTenthsPerSec = br.ReadInt32(),
                    FloorYMm = br.ReadInt32(), Landed = br.ReadBoolean()
                };
                int lc = br.ReadInt32();
                for (int li = 0; li < lc; li++)
                {
                    ch.Bays.Add(new ChunkBayLocal
                    {
                        RelXMm = br.ReadInt32(), RelYMm = br.ReadInt32(), RelZMm = br.ReadInt32(),
                        HalfXMm = br.ReadInt32(), HalfYMm = br.ReadInt32(), HalfZMm = br.ReadInt32(),
                        Role = (BayRole)br.ReadByte(),
                        PrimaryStyle = (StructureStyle)br.ReadByte(),
                        PropStyle = (StructureStyle)br.ReadByte(),
                        Prop = (BayPropKind)br.ReadByte(),
                        ScorchPermille = br.ReadByte()
                    });
                }
                w.FallingChunks.Add(ch);
            }

            int rc = br.ReadInt32();
            for (int ri = 0; ri < rc; ri++)
            {
                w.RubbleMounds.Add(new RubbleMound
                {
                    PosXMm = br.ReadInt32(), PosYMm = br.ReadInt32(), PosZMm = br.ReadInt32(),
                    RadiusMm = br.ReadInt32(), HeightMm = br.ReadInt32(),
                    DominantStyle = (StructureStyle)br.ReadByte(),
                    Seed = br.ReadUInt32()
                });
            }

            int cc = br.ReadInt32();
            for (int ci = 0; ci < cc; ci++)
            {
                w.Convoys.Add(new DestructConvoyUnit
                {
                    UnitId = br.ReadInt32(), PosXMm = br.ReadInt32(), PosYMm = br.ReadInt32(), PosZMm = br.ReadInt32(),
                    DirXMm = br.ReadInt32(), DirZMm = br.ReadInt32(), SpeedMmPerSec = br.ReadInt32(),
                    TargetXMm = br.ReadInt32(), TargetZMm = br.ReadInt32(), WaypointZOffsetMm = br.ReadInt32(),
                    IsBridgeRunner = br.ReadBoolean(), BridgeId = br.ReadInt32(), State = (ConvoyMotionState)br.ReadByte()
                });
            }

            int plen = br.ReadInt32();
            byte[] pb = br.ReadBytes(plen);
            Buffer.BlockCopy(pb, 0, w.PathBlocked, 0, Math.Min(plen, w.PathBlocked.Length));
            w.LastStateHash = w.ComputeStateHash();
            return w;
        }

        static int Clamp(int v, int min, int max) => v < min ? min : (v > max ? max : v);
    }
}
