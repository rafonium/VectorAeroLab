using System;
using UnityEngine;

namespace VectorAeroLab.Core
{
    public enum MassConfigMode
    {
        Current = 0,
        Reentry10Pct = 1,
        Dry = 2
    }

    public enum StabilityStatus
    {
        NoCraft = 0,
        StableTrimmed = 1,   // Statically stable (dTau/dAoA < 0) & trimmed with >25% control margin
        ActiveTrimmed = 2,   // Statically unstable/neutral, but controllable with >25% control margin
        Marginal = 3,        // Trimmable, but control deflection >75% (low authority margin)
        Saturated = 4        // Cannot hold target AoA even at 100% control deflection!
    }

    public struct CraftBasis
    {
        public Vector3 Forward;
        public Vector3 Up;
        public Vector3 Right;

        public static CraftBasis ForCurrentEditor()
        {
            if (EditorDriver.editorFacility == EditorFacility.VAB)
            {
                return new CraftBasis
                {
                    Forward = Vector3.up,
                    Up = -Vector3.forward,
                    Right = Vector3.right
                };
            }
            return new CraftBasis
            {
                Forward = Vector3.forward,
                Up = Vector3.up,
                Right = Vector3.right
            };
        }

        public void ComputeFlowFrame(double alphaDeg, double betaDeg, out Vector3 velDir, out Vector3 liftDown, out Vector3 sideways)
        {
            float a = (float)(alphaDeg * Math.PI / 180.0);
            float b = (float)(betaDeg * Math.PI / 180.0);
            float sa = Mathf.Sin(a), ca = Mathf.Cos(a);
            float sb = Mathf.Sin(b), cb = Mathf.Cos(b);

            velDir = (Forward * (ca * cb) + Right * sb - Up * (sa * cb)).normalized;
            liftDown = (-Forward * sa - Up * ca).normalized;
            sideways = Vector3.Cross(velDir, liftDown).normalized;
        }
    }

    public struct AtmosphereSample
    {
        public double AltitudeM;
        public double DensityKgM3;
        public double PressureKpa;
        public double TemperatureK;
        public double SpeedOfSoundMs;
        public double Mach;
        public double SpeedMs;
        public double DynamicPressurePa;
        public double DynamicPressureKpa;
        public double GravityMs2;

        public static AtmosphereSample Sample(CelestialBody body, double altitudeM, double mach)
        {
            var s = new AtmosphereSample
            {
                AltitudeM = Math.Max(0.0, altitudeM),
                Mach = Math.Max(0.05, mach)
            };

            if (body == null)
            {
                s.DensityKgM3 = 1.225;
                s.PressureKpa = 101.325;
                s.TemperatureK = 288.0;
                s.SpeedOfSoundMs = 340.0;
                s.GravityMs2 = 9.81;
            }
            else
            {
                double alt = Math.Max(0.0, Math.Min(altitudeM, body.atmosphere ? body.atmosphereDepth : 100000.0));
                s.AltitudeM = alt;
                s.PressureKpa = body.GetPressure(alt);
                s.TemperatureK = Math.Max(4.0, body.GetTemperature(alt));
                s.DensityKgM3 = Math.Max(0.0, body.GetDensity(s.PressureKpa, s.TemperatureK));
                double sos = body.GetSpeedOfSound(s.PressureKpa, s.DensityKgM3);
                s.SpeedOfSoundMs = sos > 40.0 ? sos : 300.0;
                double r = body.Radius + alt;
                s.GravityMs2 = body.gravParameter / Math.Max(1.0, r * r);
            }

            s.SpeedMs = s.Mach * s.SpeedOfSoundMs;
            s.DynamicPressurePa = 0.5 * s.DensityKgM3 * s.SpeedMs * s.SpeedMs;
            s.DynamicPressureKpa = s.DynamicPressurePa * 0.001;
            return s;
        }
    }

    public struct RegimePreset
    {
        public string ShortName;
        public double AltFraction; // Fraction of body.atmosphereDepth
        public double Mach;
        public double DefaultAoADeg;
    }

    public struct AeroPointResult
    {
        public float AoADeg;
        public float PitchTorqueNeutral;  // kN*m (+ = nose up, - = nose down)
        public float PitchTorqueMinAuth;  // kN*m (full nose-down aero control)
        public float PitchTorqueMaxAuth;  // kN*m (full nose-up aero control)
        public float PitchTorqueMinWithRcs;
        public float PitchTorqueMaxWithRcs;
        public float YawTorque;           // kN*m (+ = weathercock stabilizing at +beta)
        public float RollTorque;          // kN*m (- = dihedral stabilizing at +beta)
        public float LiftKN;
        public float DragKN;
        public float SideKN;
        public float LD;
        public Vector3 TotalForceWorldKN;
        public Vector3 LiftVecWorldKN;
        public Vector3 DragVecWorldKN;
        public Vector3 CoPWorld;
        public bool HasValidCoP;
    }

    public struct RegimeHealth
    {
        public string Label;
        public double AltitudeM;
        public double Mach;
        public double DynPresKpa;
        public float TrimPercent;         // 0..100+ (>100 = saturated)
        public float StaticSlopeKNmPerDeg;// < 0 = statically stable
        public float LD;
        public float TerminalVelMs;
        public StabilityStatus Status;
    }

    public struct ControlSurfaceDiag
    {
        public Vector3 WorldPos;
        public float Saturation;          // 0..1+ (for 3D green/amber/red indicator)
        public bool IsStarshipFlap;
        public bool IsForward;
    }

    public sealed class AeroSweepOutput
    {
        public const int SweepSamples = 29;
        public const float SweepMinAoA = -15f;
        public const float SweepMaxAoA = 90f;

        public float CurveMinAoA = -15f;
        public float CurveMaxAoA = 90f;

        public readonly AeroPointResult[] Curve = new AeroPointResult[SweepSamples];
        public readonly RegimeHealth[] Regimes = new RegimeHealth[4];
        public readonly ControlSurfaceDiag[] SurfaceDiags = new ControlSurfaceDiag[64];
        public int SurfaceDiagCount;

        public bool Valid;
        public string EngineName = "STOCK";
        public double SolveMs;

        // Mass & CoM diagnostics
        public float ActiveMassTonnes;
        public Vector3 ActiveCoMWorld;
        public Vector3 CurrentCoMWorld;
        public Vector3 DryCoMWorld;
        public float CraftLengthM;
        public float RcsPitchTorqueKNm;
        public float RcsYawTorqueKNm;
        public float RcsRollTorqueKNm;

        // Target AoA evaluation
        public AeroPointResult Target;
        public float StaticSlopeKNmPerDeg;
        public float CoPOffsetForwardM;   // Negative = CoP behind CoM
        public float TrimRequiredFrac;    // -1..+1 (>1 magnitude = saturated)
        public float TrimRequiredPct;     // 0..200%
        public float TerminalVelMs;
        public StabilityStatus Status;

        // Lateral stability evaluated at beta = +5 deg (always computed!)
        public float YawBetaSlope;        // kN*m/deg (> 0 = weathercock stable)
        public float RollBetaSlope;       // kN*m/deg (< 0 = dihedral stable)
        public bool YawStable;
        public bool RollStable;

        // StarshipFlaps auto-trim advisor (active only if vessel has ModuleStarshipFlap)
        public bool HasStarshipFlaps;
        public int ForwardFlapCount;
        public int AftFlapCount;
        public float RecommendedFwdTrimDeg;
        public float RecommendedAftTrimDeg;
        public bool HasTrimRecommendation;
    }
}
