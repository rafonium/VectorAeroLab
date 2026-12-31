<div align="center">

<h1>VectorAeroLab</h1>

<p>Editor-only multi-planet reentry aerodynamic stability, pitch authority, and trim analyzer for Kerbal Space Program 1.12.5 with dual Stock Aero and FARRedux voxel evaluation, native StarshipFlaps auto-trim, interactive torque curves, and a 3D True CoP overlay.</p>

<p>
  <img src="https://img.shields.io/badge/KSP-1.12.5-0f172a?style=flat-square" alt="KSP 1.12.5">
  <img src="https://img.shields.io/badge/version-0.1.0-0284c7?style=flat-square" alt="Version 0.1.0">
  <img src="https://img.shields.io/badge/.NET-4.7.2-1e293b?style=flat-square" alt=".NET 4.7.2">
  <img src="https://img.shields.io/badge/dependencies-none-15803d?style=flat-square" alt="Zero hard dependencies">
  <img src="https://img.shields.io/badge/Flight%20overhead-0.00%20ms-15803d?style=flat-square" alt="0.00 ms in Flight">
  <img src="https://img.shields.io/badge/license-MIT-15803d?style=flat-square" alt="License MIT">
</p>

<p>
  <a href="#overview">Overview</a> |
  <a href="#dual-aerodynamic-engine">Aero engine</a> |
  <a href="#multi-planet-regimes-and-stability-metrics">Regimes and metrics</a> |
  <a href="#interactive-ui-and-3d-editor-overlay">UI and 3D overlay</a> |
  <a href="#installation">Installation</a> |
  <a href="#building-from-source">Build</a>
</p>

</div>

## Overview

Designing a spaceplane or belly-flop Starship in the VAB or SPH normally requires repeated orbital test flights to discover whether the vehicle pitches nose-up at `Mach 18`, saturates its elevons during peak dynamic pressure, or flips backwards once propellant drains to dry mass.

VectorAeroLab runs strictly as `[KSPAddon(KSPAddon.Startup.EditorAny, false)]` for `0.00 ms` CPU and `0 B` RAM overhead in Flight, and remains strictly event-driven at `0.00 ms` when idle in the editor. It sweeps `-15 deg` to `+90 deg` angle of attack across `29` points in `3.75 deg` steps, classifies pitch stability and control saturation across four auto-scaled atmospheric regimes on any atmospheric planet, overlays RCS and reaction-wheel torque authority, checks `beta = +5 deg` lateral stability, renders a 3D True CoP and force overlay in the editor, and solves optimal Forward and Aft `StarshipFlaps` trim with one-click application.

| Property | Value |
|---|---|
| Target game | Kerbal Space Program 1.12.5 on `.NET Framework 4.7.2` |
| Hard dependencies | None. Zero Harmony, FAR, StarshipFlaps, or VectorHUD compile dependencies |
| Soft-optional integrations | `FARRedux` `TryEvaluateEditorAero`, `StarshipFlaps` (`ModuleStarshipFlap` and `ModuleStarshipWingFlap`), `OPTAeroProfile` |
| Flight scene cost | `0.00 ms` CPU and `0 B` RAM because the addon loads only in VAB and SPH |
| Editor sweep resolution | `29` AoA points from `-15 deg` to `+90 deg` (`3.75 deg` steps), up to `64` control surface diagnostics |
| Coordinate awareness | Auto-adapts `CraftBasis` for VAB (`Forward = +Y, Up = -Z`) and SPH (`Forward = +Z, Up = +Y`) |

## Dual aerodynamic engine

```mermaid
flowchart LR
    Craft[EditorLogic.SortedShipList\nCUR / 10% Reentry / DRY CoM + RCS/RW] --> Engine{Active Aero Engine}
    Engine -->|Stock Aero| Stock[StockAeroAnalyzer\nDragCubes + BodyLift + Lifting/Control Surfaces + Cargo Bay Shielding]
    Engine -->|FARRedux Ready| FAR[FarEditorBridge\nFARAPI.TryEvaluateEditorAero + CoMOverride]
    Craft --> Flaps[StarshipFlapBridge\nModuleStarshipFlap + ModuleStarshipWingFlap + 2D Trim Solver]
    Stock --> Sweep[StabilitySweepEngine\n29-pt AoA sweep, 4 regimes, beta +5 deg, True CoP]
    FAR --> Sweep
    Flaps --> Sweep
    Sweep --> UI[AeroLabWindow 484x404\nInteractive TorqueCurveGraphic + 4-Regime Strip]
    Sweep --> GL[AeroLab3DOverlay\nCoM, Dry CoM, True CoP, Lift/Drag, Flap Markers]
```

- **Stock Aero (`StockAeroAnalyzer`).** Calls non-mutating `Part.DragCubes.AddSurfaceDragDirection` with `PhysicsGlobals.DragCurvePseudoReynolds` clamped from `0.5` to `4.0`, `BodyLiftCurve`, `ModuleLiftingSurface`, and `ModuleControlSurface` splitting fixed and movable `ctrlSurfaceArea` across neutral and `±maxDefl` using `ctrlSurfaceRange`, `authorityLimiter`, and `deployAngle`. Respects `ModuleCargoBay.ClosedAndLocked()` shielding, automatically reflects `OPTAeroProfile` physics curves, and skips `ModuleStarshipFlap` parts to prevent double-counting.
- **FARRedux Voxel Bridge (`FarEditorBridge`).** Binds via compiled delegates to `FARAPI.IsEditorAeroReady`, `FARAPI.EditorVoxelVersion`, and `FARAPI.TryEvaluateEditorAero`, evaluating neutral and `pitchInput = ±1.0` with `CoMOverride` so `10%` Reentry and `DRY` CoM states evaluate against FAR's exact voxelized solver without emptying craft tanks.
- **Native `StarshipFlaps` Physics and Auto-Trim (`StarshipFlapBridge`).** Replicates `ModuleStarshipFlap` and dual-axis `ModuleStarshipWingFlap` C1-blended attached-airfoil and Modified Newtonian blade/elevon forces with shifting hinge CoP. Runs a 2D grid search in `SolveOptimalSkydiverTrim` from `12 deg` to `78 deg` in `3 deg` steps to compute optimal Forward and Aft `skydiverTrim` angles and applies them directly to editor parts via one-click `APPLY TRIM`.

## Multi-planet regimes and stability metrics

### Dynamic planet discovery and mass modes

VectorAeroLab lists `FlightGlobals.GetHomeBody()` first followed by every non-star body in `FlightGlobals.Bodies` with `atmosphereDepth > 100 m`, automatically supporting RSS Earth, Mars, Venus, and Titan as well as Stock Kerbin, Duna, Eve, and Laythe.

- **`CUR` / `10%` / `DRY` mass calculator (`CraftMassCalculator`).** Zero-LINQ traversal of `EditorLogic.SortedShipList` placing physicsless parts at their parent CoM. `10%` Reentry reduces `12` main propellants `LiquidFuel`, `Oxidizer`, `LqdHydrogen`, `LqdMethane`, `Kerosene`, `LqdOxygen`, `SolidFuel`, `Aerozine50`, `NTO`, `MMH`, `Hydrazine`, and `UDMH` to `10%` while preserving MonoPropellant, life support, and header tanks at `100%`. Also sums symmetric minimum `ModuleReactionWheel` and `ModuleRCS` pitch, yaw, and roll authority around the active CoM.

### Auto-scaled reentry regime presets

| Preset | Altitude fraction | Mach scaling | Purpose |
|---|---:|---|---|
| `HYP` | `54%` of `atmoDepth` | `78%` of orbital Mach, min `2.0` | Upper-atmosphere hypersonic entry and RCS-assisted pitch hold. |
| `PEAK-Q` | `36%` of `atmoDepth` | `48%` of orbital Mach | Default preset testing peak dynamic pressure and peak aerodynamic torque. |
| `TRANS` | `18%` of `atmoDepth` | Fixed `Mach 1.15` | Transonic CoP shift and tuck check. |
| `SUB` | `5%` of `atmoDepth` | Fixed `Mach 0.35` | Subsonic runway flare and landing approach trim. |

### Classification thresholds

| Status | Condition | Meaning |
|---|---|---|
| `StableTrimmed` | `\|trimFrac\| <= 0.75` and `StaticSlope <= 0.02 kN*m/deg` | Statically stable and trimmable with at least `25%` control margin. |
| `ActiveTrimmed` | `\|trimFrac\| <= 0.75` and `StaticSlope > 0.02 kN*m/deg` | Statically unstable but controllable by SAS, MechJeb, or Flap GNC. |
| `Marginal` | `0.75 < \|trimFrac\| <= 1.0` | Trimmable only at `75%` to `100%` control deflection. |
| `Saturated` | `\|trimFrac\| > 1.0` | Insufficient aerodynamic and RCS/RW authority to hold target AoA. |

Lateral stability evaluates at `beta = +5 deg`, marking `YawStable` for `YawBetaSlope >= -0.02` and `RollStable` for `RollBetaSlope <= 0.02`. True CoP resolves via `rCop = Cross(tau, F) / |F|^2`, and terminal velocity resolves via `sqrt(2 m g / (rho * CdA))`.

## Interactive UI and 3D editor overlay

Click the VAB or SPH toolbar icon to toggle the `484 x 404` Stepped Matte Tactical Aerospace uGUI window matching VectorHUD. Debounced recalculation triggers automatically `0.12 s` after ship edits or Undo/Redo, `0.18 s` after craft load, `0.02 s` after slider changes, and automatically when `FARAPI.EditorVoxelVersion` increments.

- **Header and condition bar.** Includes the engine toggle badge for `FARRedux`, `STOCK AERO`, and `+ FLAPS`, `3D`, `RCS`, and `beta+5 deg` toggles, planet selector, `HYP` / `PEAK-Q` / `TRANS` / `SUB` presets, `CUR` / `10%` / `DRY` mass buttons, plus `ALT` from `0` to `92%` `atmoDepth` in `250 m` steps, `MACH` from `0.2` to `30.0`, and `AoA` from `-15` to `+90 deg` in `0.5 deg` steps.
- **4-regime health strip and interactive torque graph.** Four clickable regime cards show Mach, trim saturation, `L/D`, and status dot. Clicking or dragging the `468 x 154` `TorqueCurveGraphic` scrubs target AoA in `0.5 deg` steps, plotting the outer cyan RCS/RW envelope, emerald aerodynamic control-authority envelope, amber neutral pitch torque curve, natural trim zero-crossings with solid green stable or red ring unstable markers, and auto-scaled `1/2/5 x 10^n` axes.
- **5-cell metrics, context bar, and 3D overlay.** Displays `TRIM DEFLECT`, `STATIC / CoP` forward offset, `L / D`, `V-TERM`, and `LATERAL beta+5 deg`, paired with either the StarshipFlaps `APPLY TRIM` bar or mass/force/CoM shift summary. `AeroLab3DOverlay` draws a zero-GC `GL.LINES` overlay showing gold Active CoM, amber Dry CoM ghost and shift vector, color-coded True CoP and lever arm, log-scaled emerald Lift and orange-red Drag vectors, incoming airflow arrow, and flap saturation markers.

## Installation

1. Download the latest release archive from [GitHub Releases](https://github.com/rafonium/VectorAeroLab/releases).
2. Extract `VectorAeroLab` into `GameData/`.
3. Open the VAB or SPH and click the VectorAeroLab toolbar button.

```text
GameData/
└── VectorAeroLab/
    ├── Plugins/
    │   └── VectorAeroLab.dll
    └── VectorAeroLab.version
```

## Building from source

Targets `.NET Framework 4.7.2` against KSP 1.12.5 core assemblies with zero external DLL dependencies.

From the `ksp-mod-dev` workspace root:

```powershell
.\ksp-dev.cmd build VectorAeroLab -Configuration Release
```

## License

Released under the [MIT License](LICENSE). Copyright 2026 rafonium.
