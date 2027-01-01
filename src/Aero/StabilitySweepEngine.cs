using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using VectorAeroLab.Core;

namespace VectorAeroLab.Aero
{
    /// <summary>
    /// Event-driven VAB/SPH Reentry Stability & Control Authority Sweep Engine.
    /// Automatically uses FARRedux's voxelized editor solver when available and ready, or falls back
    /// seamlessly to StockAeroAnalyzer — in both modes adding exact ModuleStarshipFlap 0..90 deg physics
    /// and optional RCS/Reaction Wheel authority. Runs 0.00 ms when idle!
    /// </summary>
    public sealed class StabilitySweepEngine
    {
        public static readonly RegimePreset[] Presets =
        {
            new RegimePreset { ShortName = "HYP",   AltFraction = 0.54, Mach = 18.0, DefaultAoADeg = 45.0 },
            new RegimePreset { ShortName = "PEAK-Q",AltFraction = 0.36, Mach = 11.0, DefaultAoADeg = 45.0 },
            new RegimePreset { ShortName = "TRANS", AltFraction = 0.18, Mach = 1.15, DefaultAoADeg = 25.0 },
            new RegimePreset { ShortName = "SUB",   AltFraction = 0.05, Mach = 0.35, DefaultAoADeg = 70.0 }
        };

        private readonly StockAeroAnalyzer _stock = new StockAeroAnalyzer();
        private readonly StarshipFlapBridge _flaps = new StarshipFlapBridge();
        private readonly FarEditorBridge _far = new FarEditorBridge();
        private readonly Stopwatch _sw = new Stopwatch();

        public FarEditorBridge FarBridge => _far;
        public StarshipFlapBridge FlapBridge => _flaps;
        public AeroSweepOutput Result { get; } = new AeroSweepOutput();

        /// <summary>
        /// Computes realistic Mach scaled to the body's orbital speed (~7.8 km/s on RSS Earth, ~2.3 km/s on Kerbin, ~3.5 km/s on Mars).
        /// </summary>
        public static double GetScaledPresetMach(CelestialBody body, int presetIndex)
        {
            if (presetIndex < 0 || presetIndex >= Presets.Length) return 1.0;
            double baseM = Presets[presetIndex].Mach;
            if (presetIndex >= 2 || body == null) return baseM; // Transonic & Subsonic Mach are universal!

            double vOrb = Math.Sqrt(body.gravParameter / Math.Max(1000.0, body.Radius));
            double atmoRefAlt = body.atmosphere ? body.atmosphereDepth * Presets[presetIndex].AltFraction : 40000.0;
            var s = AtmosphereSample.Sample(body, atmoRefAlt, 1.0);
            double orbMach = vOrb / Math.Max(100.0, s.SpeedOfSoundMs);

            // HYP = ~78% orbital Mach, PEAK-Q = ~50% orbital Mach
            double frac = presetIndex == 0 ? 0.78 : 0.48;
            return Math.Max(2.0, Math.Round(orbMach * frac * 2.0) * 0.5);
        }

        public static double GetPresetAltitude(CelestialBody body, int presetIndex)
        {
            if (body == null || !body.atmosphere || presetIndex < 0 || presetIndex >= Presets.Length)
                return 25000.0;
            return Math.Round((body.atmosphereDepth * Presets[presetIndex].AltFraction) / 500.0) * 500.0;
        }

        public void RunSweep(
            CelestialBody body,
            double altitudeM,
            double mach,
            double targetAoADeg,
            double betaDeg,
            MassConfigMode massMode,
            bool includeRcs,
            bool preferFar,
            float sweepMinAoA = AeroSweepOutput.SweepMinAoA,
            float sweepMaxAoA = AeroSweepOutput.SweepMaxAoA)
        {
            _sw.Restart();
            Result.Valid = false;
            Result.SurfaceDiagCount = 0;
            Result.CurveMinAoA = sweepMinAoA;
            Result.CurveMaxAoA = Math.Max(sweepMinAoA + 10f, sweepMaxAoA);

            List<Part> parts = EditorLogic.fetch != null ? EditorLogic.SortedShipList : null;
            if (parts == null || parts.Count == 0 || body == null)
            {
                Result.Status = StabilityStatus.NoCraft;
                return;
            }

            CraftBasis basis = CraftBasis.ForCurrentEditor();
            if (!CraftMassCalculator.Compute(
                parts, basis, massMode,
                out Vector3 activeCoM, out float activeMass,
                out Vector3 curCoM, out Vector3 dryCoM, out float craftLen,
                out float rcsPitch, out float rcsYaw, out float rcsRoll))
            {
                Result.Status = StabilityStatus.NoCraft;
                return;
            }

            Result.ActiveMassTonnes = activeMass;
            Result.ActiveCoMWorld = activeCoM;
            Result.CurrentCoMWorld = curCoM;
            Result.DryCoMWorld = dryCoM;
            Result.CraftLengthM = craftLen;
            Result.RcsPitchTorqueKNm = rcsPitch;
            Result.RcsYawTorqueKNm = rcsYaw;
            Result.RcsRollTorqueKNm = rcsRoll;

            _flaps.CaptureShipFlaps(parts, activeCoM, basis);
            Result.HasStarshipFlaps = _flaps.Flaps.Count > 0;
            int fwdCnt = 0, aftCnt = 0;
            for (int i = 0; i < _flaps.Flaps.Count; i++)
            {
                if (_flaps.Flaps[i].IsForward) fwdCnt++;
                else aftCnt++;
            }
            Result.ForwardFlapCount = fwdCnt;
            Result.AftFlapCount = aftCnt;

            bool useFar = preferFar && _far.IsFarInstalled && _far.HasEditorApi && _far.IsReady;
            if (!useFar)
                _stock.CaptureShip(parts, _flaps, activeCoM, in basis);

            Result.EngineName = useFar
                ? (Result.HasStarshipFlaps ? "FAR·REDUX + FLAPS" : "FAR·REDUX")
                : (Result.HasStarshipFlaps ? "STOCK 1:1 + FLAPS" : "STOCK 1:1");

            AtmosphereSample atmo = AtmosphereSample.Sample(body, altitudeM, mach);
            float rcsAuth = includeRcs ? rcsPitch : 0f;

            // 1. 29-point AoA Sweep across active range (PLANE -5..+55 deg OR FULL -15..+90 deg)
            for (int i = 0; i < AeroSweepOutput.SweepSamples; i++)
            {
                float aoa = Result.CurveMinAoA +
                    (Result.CurveMaxAoA - Result.CurveMinAoA) * (i / (float)(AeroSweepOutput.SweepSamples - 1));
                Result.Curve[i] = EvaluatePoint(
                    body, in atmo, in basis, activeCoM, aoa, betaDeg, rcsPitch, useFar, collectDiags: false);
            }

            // 2. Exact evaluation at Target AoA + finite-difference static slope (+/- 2 deg)
            Result.Target = EvaluatePoint(
                body, in atmo, in basis, activeCoM, targetAoADeg, betaDeg, rcsPitch, useFar, collectDiags: true);

            double aLo = Math.Max(-20.0, targetAoADeg - 2.0);
            double aHi = Math.Min(95.0, targetAoADeg + 2.0);
            var pLo = EvaluatePoint(body, in atmo, in basis, activeCoM, aLo, betaDeg, rcsPitch, useFar, false);
            var pHi = EvaluatePoint(body, in atmo, in basis, activeCoM, aHi, betaDeg, rcsPitch, useFar, false);
            Result.StaticSlopeKNmPerDeg = (float)((pHi.PitchTorqueNeutral - pLo.PitchTorqueNeutral) / Math.Max(0.5, aHi - aLo));

            Result.CoPOffsetForwardM = Result.Target.HasValidCoP
                ? Vector3.Dot(Result.Target.CoPWorld - activeCoM, basis.Forward)
                : 0f;

            ComputeTrimAndStatus(
                in Result.Target, Result.StaticSlopeKNmPerDeg, includeRcs,
                out Result.TrimRequiredFrac, out Result.TrimRequiredPct, out Result.Status);

            // Populate per-surface saturation ratio for 3D visual coloring
            float satRatio = Mathf.Abs(Result.TrimRequiredFrac);
            for (int i = 0; i < Result.SurfaceDiagCount; i++)
                Result.SurfaceDiags[i].Saturation = satRatio;

            // Equilibrium terminal velocity for Starship belly-flop / descent sizing: v_t = sqrt(2 m g / (rho * CdA))
            float dragKN = Math.Max(1e-4f, Result.Target.DragKN);
            double weightKN = activeMass * atmo.GravityMs2; // tonnes * m/s^2 = kN
            if (atmo.DynamicPressureKpa > 1e-6 && dragKN > 1e-4f)
            {
                double cdA = dragKN / atmo.DynamicPressureKpa; // m^2
                Result.TerminalVelMs = (float)Math.Sqrt(2.0 * weightKN * 1000.0 / Math.Max(1e-6, atmo.DensityKgM3 * cdA));
            }
            else
            {
                Result.TerminalVelMs = 0f;
            }

            // 3. Lateral stability check at beta = +5 deg (Yaw weathercock & Roll dihedral!)
            var lat0 = EvaluatePoint(body, in atmo, in basis, activeCoM, targetAoADeg, 0.0, rcsPitch, useFar, false);
            var lat5 = EvaluatePoint(body, in atmo, in basis, activeCoM, targetAoADeg, 5.0, rcsPitch, useFar, false);
            Result.YawBetaSlope = (lat5.YawTorque - lat0.YawTorque) / 5.0f;
            Result.RollBetaSlope = (lat5.RollTorque - lat0.RollTorque) / 5.0f;
            Result.YawStable = Result.YawBetaSlope >= -0.02f;
            Result.RollStable = Result.RollBetaSlope <= 0.02f;

            // 4. StarshipFlaps optimal FWD/AFT skydiver trim solver
            if (Result.HasStarshipFlaps && fwdCnt > 0 && aftCnt > 0 && atmo.DynamicPressurePa > 1.0)
            {
                basis.ComputeFlowFrame(targetAoADeg, 0.0, out Vector3 velDir, out Vector3 liftDown, out Vector3 sideways);
                // Extract body-only torque (without StarshipFlaps) so the 2D trim solver finds exact FWD/AFT fold angles
                float bodyPitch = EvaluateBodyOnlyPitchTorque(body, in atmo, in basis, activeCoM, targetAoADeg, useFar);
                Result.HasTrimRecommendation = _flaps.SolveOptimalSkydiverTrim(
                    bodyPitch, activeCoM, velDir, liftDown, sideways, atmo.DynamicPressurePa, (float)atmo.Mach,
                    out Result.RecommendedFwdTrimDeg, out Result.RecommendedAftTrimDeg);
            }
            else
            {
                Result.HasTrimRecommendation = false;
            }

            // 5. 4-Regime Strip Summary (HYP | PEAK-Q | TRANS | SUB) at user's Target AoA!
            for (int r = 0; r < 4; r++)
            {
                double rAlt = GetPresetAltitude(body, r);
                double rMach = GetScaledPresetMach(body, r);
                AtmosphereSample rAtmo = AtmosphereSample.Sample(body, rAlt, rMach);
                var pt = EvaluatePoint(body, in rAtmo, in basis, activeCoM, targetAoADeg, 0.0, rcsPitch, useFar, false);
                var ptUp = EvaluatePoint(body, in rAtmo, in basis, activeCoM, Math.Min(90.0, targetAoADeg + 2.0), 0.0, rcsPitch, useFar, false);
                float slope = (ptUp.PitchTorqueNeutral - pt.PitchTorqueNeutral) * 0.5f;
                ComputeTrimAndStatus(in pt, slope, includeRcs, out _, out float trimPct, out StabilityStatus st);

                float rTerm = 0f;
                if (rAtmo.DynamicPressureKpa > 1e-6 && pt.DragKN > 1e-4f)
                {
                    double cdA = pt.DragKN / rAtmo.DynamicPressureKpa;
                    rTerm = (float)Math.Sqrt(2.0 * (activeMass * rAtmo.GravityMs2) * 1000.0 / Math.Max(1e-6, rAtmo.DensityKgM3 * cdA));
                }

                Result.Regimes[r] = new RegimeHealth
                {
                    Label = Presets[r].ShortName,
                    AltitudeM = rAlt,
                    Mach = rMach,
                    DynPresKpa = rAtmo.DynamicPressureKpa,
                    TrimPercent = trimPct,
                    StaticSlopeKNmPerDeg = slope,
                    LD = pt.LD,
                    TerminalVelMs = rTerm,
                    Status = st
                };
            }

            // Reset FAR control surfaces back to neutral (0 deg) so editor elevons/rudders don't stay visually deflected!
            if (useFar)
            {
                _far.TryEvaluate(body, altitudeM, mach, 0.0, 0.0, 0.0, 0.0, 0.0,
                    activeCoM, true, out _, out _, out _, out _, out _, out _, out _, out _, out _, out _);
            }

            _sw.Stop();
            Result.SolveMs = _sw.Elapsed.TotalMilliseconds;
            Result.Valid = true;
        }

        private float EvaluateBodyOnlyPitchTorque(
            CelestialBody body, in AtmosphereSample atmo, in CraftBasis basis,
            Vector3 comWorld, double aoaDeg, bool useFar)
        {
            if (useFar)
            {
                if (_far.TryEvaluate(body, atmo.AltitudeM, atmo.Mach, aoaDeg, 0.0, 0.0, 0.0, 0.0,
                    comWorld, true, out _, out Vector3 tau, out _, out _, out _, out _, out _, out _, out _, out _))
                    return tau.x;
            }
            basis.ComputeFlowFrame(aoaDeg, 0.0, out Vector3 velDir, out Vector3 liftDown, out Vector3 sideways);
            int dummy = 0;
            _stock.Evaluate(comWorld, velDir, liftDown, sideways, in atmo,
                out _, out _, out _, out float pNeutral, out _, out _, out _, out _, null, ref dummy);
            return pNeutral;
        }

        private AeroPointResult EvaluatePoint(
            CelestialBody body,
            in AtmosphereSample atmo,
            in CraftBasis basis,
            Vector3 comWorld,
            double aoaDeg,
            double betaDeg,
            float rcsPitchKNm,
            bool useFar,
            bool collectDiags)
        {
            basis.ComputeFlowFrame(aoaDeg, betaDeg, out Vector3 velDir, out Vector3 liftDown, out Vector3 sideways);
            Vector3 liftUp = -liftDown;

            Vector3 totalForce = Vector3.zero;
            Vector3 totalLift = Vector3.zero;
            Vector3 totalDrag = Vector3.zero;
            float pitchNeutral = 0f;
            float pitchMinDelta = 0f;
            float pitchMaxDelta = 0f;
            float yawTorque = 0f;
            float rollTorque = 0f;

            bool farOk = false;
            if (useFar)
            {
                if (_far.TryEvaluate(body, atmo.AltitudeM, atmo.Mach, aoaDeg, betaDeg, 0.0, 0.0, 0.0,
                    comWorld, true, out Vector3 f0, out Vector3 t0,
                    out _, out _, out _, out _, out _, out _, out _, out _))
                {
                    farOk = true;
                    totalForce = f0;
                    pitchNeutral = t0.x;
                    yawTorque = t0.y;
                    rollTorque = t0.z;

                    // Decompose total FAR force into drag (along -velDir) and lift (along liftUp)
                    float dMag = Mathf.Max(0f, Vector3.Dot(f0, -velDir));
                    float lMag = Vector3.Dot(f0, liftUp);
                    totalDrag = -velDir * dMag;
                    totalLift = liftUp * lMag;

                    // Query FAR control surface authority at pitchInput = +1 and -1
                    float pLo = t0.x, pHi = t0.x;
                    if (_far.TryEvaluate(body, atmo.AltitudeM, atmo.Mach, aoaDeg, betaDeg, 1.0, 0.0, 0.0,
                        comWorld, true, out _, out Vector3 tPos, out _, out _, out _, out _, out _, out _, out _, out _))
                    {
                        pLo = Mathf.Min(pLo, tPos.x);
                        pHi = Mathf.Max(pHi, tPos.x);
                    }
                    if (_far.TryEvaluate(body, atmo.AltitudeM, atmo.Mach, aoaDeg, betaDeg, -1.0, 0.0, 0.0,
                        comWorld, true, out _, out Vector3 tNeg, out _, out _, out _, out _, out _, out _, out _, out _))
                    {
                        pLo = Mathf.Min(pLo, tNeg.x);
                        pHi = Mathf.Max(pHi, tNeg.x);
                    }
                    pitchMinDelta = pLo - t0.x;
                    pitchMaxDelta = pHi - t0.x;
                }
            }

            if (!farOk)
            {
                int diagCount = collectDiags ? Result.SurfaceDiagCount : 0;
                _stock.Evaluate(
                    comWorld, velDir, liftDown, sideways, in atmo,
                    out totalForce, out totalLift, out totalDrag,
                    out pitchNeutral, out pitchMinDelta, out pitchMaxDelta,
                    out yawTorque, out rollTorque,
                    collectDiags ? Result.SurfaceDiags : null, ref diagCount);
                if (collectDiags) Result.SurfaceDiagCount = diagCount;
            }

            // Always accumulate native ModuleStarshipFlap physics (dragModelType=none in Stock, blade ignored in FAR!)
            if (_flaps.Flaps.Count > 0)
            {
                _flaps.AccumulateAllFlaps(
                    comWorld, velDir, liftDown, sideways, atmo.DynamicPressurePa, (float)atmo.Mach,
                    ref totalForce, ref totalLift, ref totalDrag,
                    ref pitchNeutral, ref pitchMinDelta, ref pitchMaxDelta,
                    ref yawTorque, ref rollTorque);

                if (collectDiags)
                {
                    for (int i = 0; i < _flaps.Flaps.Count && Result.SurfaceDiagCount < Result.SurfaceDiags.Length; i++)
                    {
                        var f = _flaps.Flaps[i];
                        _flaps.EvaluateFlap(f, f.BaseFoldForEval, velDir, atmo.DynamicPressurePa, (float)atmo.Mach, out _, out _, out Vector3 fCop);
                        Result.SurfaceDiags[Result.SurfaceDiagCount++] = new ControlSurfaceDiag
                        {
                            WorldPos = fCop,
                            Saturation = 0f,
                            IsStarshipFlap = true,
                            IsForward = f.IsForward
                        };
                    }
                }
            }

            float liftKN = Vector3.Dot(totalForce, liftUp);
            float dragKN = Mathf.Max(0f, Vector3.Dot(totalForce, -velDir));
            float sideKN = Vector3.Dot(totalForce, sideways);
            float ld = dragKN > 1e-4f ? (liftKN / dragKN) : 0f;

            // Compute exact True Center of Pressure (minimum-norm line-of-action point closest to CoM)
            Vector3 tauWorld = sideways * pitchNeutral + liftDown * yawTorque + velDir * rollTorque;
            float fSq = totalForce.sqrMagnitude;
            bool hasCop = fSq > 1e-4f;
            Vector3 copW = comWorld;
            if (hasCop)
            {
                Vector3 rCop = Vector3.Cross(tauWorld, totalForce) / fSq;
                float maxR = Mathf.Max(Result.CraftLengthM * 1.25f, 18f);
                if (rCop.magnitude > maxR) rCop = rCop.normalized * maxR;
                copW = comWorld + rCop;
            }

            float minAuth = pitchNeutral + pitchMinDelta;
            float maxAuth = pitchNeutral + pitchMaxDelta;

            return new AeroPointResult
            {
                AoADeg = (float)aoaDeg,
                PitchTorqueNeutral = pitchNeutral,
                PitchTorqueMinAuth = minAuth,
                PitchTorqueMaxAuth = maxAuth,
                PitchTorqueMinWithRcs = minAuth - rcsPitchKNm,
                PitchTorqueMaxWithRcs = maxAuth + rcsPitchKNm,
                YawTorque = yawTorque,
                RollTorque = rollTorque,
                LiftKN = liftKN,
                DragKN = dragKN,
                SideKN = sideKN,
                LD = ld,
                TotalForceWorldKN = totalForce,
                LiftVecWorldKN = liftUp * liftKN,
                DragVecWorldKN = -velDir * dragKN,
                CoPWorld = copW,
                HasValidCoP = hasCop
            };
        }

        private static void ComputeTrimAndStatus(
            in AeroPointResult pt, float staticSlope, bool includeRcs,
            out float trimFrac, out float trimPct, out StabilityStatus status)
        {
            float neutral = pt.PitchTorqueNeutral;
            float minA = includeRcs ? pt.PitchTorqueMinWithRcs : pt.PitchTorqueMinAuth;
            float maxA = includeRcs ? pt.PitchTorqueMaxWithRcs : pt.PitchTorqueMaxAuth;

            // To trim (make total torque == 0), control must supply -neutral.
            if (Mathf.Abs(neutral) < 1e-3f)
            {
                trimFrac = 0f;
            }
            else if (neutral > 0f)
            {
                // Need negative (nose-down) control delta: available = neutral - minA
                float avail = Mathf.Max(0f, neutral - minA);
                trimFrac = avail > 1e-4f ? -(neutral / avail) : -9.99f;
            }
            else
            {
                // Need positive (nose-up) control delta: available = maxA - neutral
                float avail = Mathf.Max(0f, maxA - neutral);
                trimFrac = avail > 1e-4f ? (-neutral / avail) : 9.99f;
            }

            float absFrac = Mathf.Abs(trimFrac);
            trimPct = Mathf.Min(999f, absFrac * 100f);

            if (absFrac > 1.0f)
                status = StabilityStatus.Saturated;
            else if (absFrac > 0.75f)
                status = StabilityStatus.Marginal;
            else if (staticSlope <= 0.02f)
                status = StabilityStatus.StableTrimmed;
            else
                status = StabilityStatus.ActiveTrimmed;
        }
    }
}
