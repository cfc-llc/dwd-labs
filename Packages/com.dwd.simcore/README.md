# Dwd.SimCore (`com.dwd.simcore`)

Engine-independent, deterministic, Q16.16 fixed-point RTS simulation core for DWD 9A.

## Design Guarantees
- **Zero engine dependencies**: `noEngineReferences: true`; no `UnityEngine` / `UnityEditor` references.
- **Zero floating-point in rules**: all positions, velocities, angles, health, ranges, and ballistic steps use `Fix32` (Q16.16 `int` with `long` intermediates).
- **Deterministic math & containers**: LUT + interpolation `Sin`/`Cos`/`Atan2`, 64-bit integer `Sqrt`, `XorShift32` PRNG, ID-ordered flat struct arrays (Burst-ready), and zero unordered `Dictionary`/`HashSet` iteration.
- **Command-in / Snapshot-out**:
  - Live orders are queued for `ExecuteTick = CurrentTick + 2` (100 ms lockstep buffer at 20 Hz).
  - Presentation pulls `PrevTanks`/`CurrTanks` and `PrevProjectiles`/`CurrProjectiles` snapshots for smooth frame interpolation, and drains lightweight `SimEvent` items for VFX/audio.
  - Every tick computes a 64-bit FNV-1a `LastStateHash` across tick, PRNG state, all unit/projectile states, and dynamic obstacle state.

## Package Layout
- `Runtime/`: `Fix32.cs`, `SimRng.cs`, `SimMapGrid.cs`, `FlowField.cs`, `SpatialGrid.cs`, `SimTypes.cs`, `SimWorld.cs`, `CommandTape.cs`
- `Tests~/`: standalone .NET console test & `--replay` CLI runner (`dotnet run --project Packages/com.dwd.simcore/Tests~ -- --test`)
- `Tools/`: `build_and_test.ps1`
