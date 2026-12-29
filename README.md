# VectorAeroLab

Lightweight VAB/SPH multi-planet reentry aerodynamic stability & trim analyzer for **Kerbal Space Program 1.12.5** (`0.00 ms` overhead in Flight).

## Features
- **Dual Aerodynamic Engine (zero hard dependencies):**
  - **Stock Aero:** Exact `DragCubeList.AddSurfaceDragDirection` + `PhysicsGlobals` Mach/body-lift curves + `ModuleLiftingSurface` / `ModuleControlSurface` min-max authority + cargo bay shielding (automatically reflects `OPTAeroProfile` tuning).
  - **FARRedux Integration:** Automatically detects `FARRedux` `FARAPI.TryEvaluateEditorAero` and uses FAR's exact voxelized VAB/SPH solver with real Reynolds/viscous `SimAeroCondition` and custom Dry/Reentry CoM override.
- **Native `StarshipFlaps` Physics & Auto-Trim:** Evaluates `ModuleStarshipFlap` 0°–90° belly-flop lift, broadside drag, shifting CoP, and 2-branch fold authority, plus calculates optimal Forward/Aft `skydiverTrim` angles with 1-click **APPLY TRIM**.
- **Multi-Planet Dynamic Atmospheres:** Automatically discovers all atmospheric bodies from `FlightGlobals.Bodies` (RSS Earth/Mars/Venus/Titan, Stock Kerbin/Duna/Eve/Laythe, etc.) with auto-scaled `HYP` / `PEAK-Q` / `TRANS` / `SUB` presets.
- **Mass & Authority Testing:** Instant `CUR` / `10%` / `DRY` CoM switching, optional `RCS/RW` upper-atmosphere torque overlay, and `β +5°` lateral (Yaw/Roll) stability verification.
- **Pure-Vector Matte UI + 3D Editor Overlay:** Interactive `-15°..+90°` Pitch Torque & Control Authority curve, 4-regime health strip, and live 3D True CoP vs Wet/Dry CoM, airflow arrow, lift/drag vectors, and flap saturation markers.
