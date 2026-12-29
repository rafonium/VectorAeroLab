using System;
using System.Collections.Generic;
using UnityEngine;
using VectorAeroLab.Core;

namespace VectorAeroLab.Aero
{
    /// <summary>
    /// Computes accurate Current, Reentry-10%, and Dry CoM + total mass and RCS/ReactionWheel
    /// torque authority directly from EditorLogic.SortedShipList (zero LINQ, zero flight cost).
    /// </summary>
    public static class CraftMassCalculator
    {
        public static bool Compute(
            List<Part> parts,
            CraftBasis basis,
            MassConfigMode mode,
            out Vector3 activeCoM,
            out float activeMassTonnes,
            out Vector3 currentCoM,
            out Vector3 dryCoM,
            out float craftLengthM,
            out float rcsPitchKNm,
            out float rcsYawKNm,
            out float rcsRollKNm)
        {
            activeCoM = currentCoM = dryCoM = Vector3.zero;
            activeMassTonnes = 0f;
            craftLengthM = 10f;
            rcsPitchKNm = rcsYawKNm = rcsRollKNm = 0f;

            if (parts == null || parts.Count == 0)
                return false;

            Vector3d curSum = Vector3d.zero, drySum = Vector3d.zero, reenSum = Vector3d.zero;
            double curMass = 0.0, dryMass = 0.0, reenMass = 0.0;
            float minLong = float.MaxValue, maxLong = float.MinValue;

            for (int i = 0; i < parts.Count; i++)
            {
                Part p = parts[i];
                if (p == null || p.partTransform == null) continue;

                // Track overall craft length along longitudinal axis
                Vector3 posW = p.partTransform.TransformPoint(p.CoMOffset);
                float longCoord = Vector3.Dot(posW, basis.Forward);
                if (longCoord < minLong) minLong = longCoord;
                if (longCoord > maxLong) maxLong = longCoord;

                // Physicsless parts contribute mass at parent CoM in KSP
                Part massTarget = (p.physicalSignificance == Part.PhysicalSignificance.NONE && p.parent != null)
                    ? p.parent
                    : p;
                Vector3 mPos = massTarget.partTransform != null
                    ? massTarget.partTransform.TransformPoint(massTarget.CoMOffset)
                    : posW;

                double dry = Math.Max(0.0, p.mass);
                double resCur = 0.0;
                double resReentry = 0.0;

                if (p.Resources != null)
                {
                    int rc = p.Resources.Count;
                    for (int r = 0; r < rc; r++)
                    {
                        PartResource pr = p.Resources[r];
                        if (pr == null || pr.info == null) continue;
                        double rm = pr.amount * pr.info.density;
                        resCur += rm;

                        // Keep Monopropellant / life support / small header tanks (~10% main propellants) for Reentry mode
                        string rn = pr.resourceName;
                        bool isMainProp = rn == "LiquidFuel" || rn == "Oxidizer" || rn == "LqdHydrogen" ||
                                          rn == "LqdMethane" || rn == "Kerosene" || rn == "LqdOxygen" ||
                                          rn == "SolidFuel" || rn == "Aerozine50" || rn == "NTO" ||
                                          rn == "MMH" || rn == "Hydrazine" || rn == "UDMH";
                        resReentry += isMainProp ? (rm * 0.10) : rm;
                    }
                }

                double mCur = dry + resCur;
                double mReen = dry + resReentry;

                curMass += mCur;
                dryMass += dry;
                reenMass += mReen;

                curSum += (Vector3d)mPos * mCur;
                drySum += (Vector3d)mPos * dry;
                reenSum += (Vector3d)mPos * mReen;
            }

            if (curMass <= 1e-6)
                return false;

            currentCoM = (Vector3)(curSum / curMass);
            dryCoM = dryMass > 1e-6 ? (Vector3)(drySum / dryMass) : currentCoM;
            Vector3 reentryCoM = reenMass > 1e-6 ? (Vector3)(reenSum / reenMass) : dryCoM;

            switch (mode)
            {
                case MassConfigMode.Dry:
                    activeCoM = dryCoM;
                    activeMassTonnes = (float)Math.Max(0.01, dryMass);
                    break;
                case MassConfigMode.Reentry10Pct:
                    activeCoM = reentryCoM;
                    activeMassTonnes = (float)Math.Max(0.01, reenMass);
                    break;
                default:
                    activeCoM = currentCoM;
                    activeMassTonnes = (float)Math.Max(0.01, curMass);
                    break;
            }

            craftLengthM = maxLong > minLong ? Mathf.Max(2.0f, maxLong - minLong) : 10f;

            // Accumulate Reaction Wheel + RCS pitch/yaw/roll torque authority around activeCoM
            double pitchPos = 0.0, pitchNeg = 0.0;
            double yawPos = 0.0, yawNeg = 0.0;
            double rollPos = 0.0, rollNeg = 0.0;

            for (int i = 0; i < parts.Count; i++)
            {
                Part p = parts[i];
                if (p == null || p.Modules == null) continue;

                for (int m = 0; m < p.Modules.Count; m++)
                {
                    PartModule pm = p.Modules[m];
                    if (pm is ModuleReactionWheel rw)
                    {
                        if (rw.wheelState != ModuleReactionWheel.WheelState.Disabled)
                        {
                            pitchPos += rw.PitchTorque;
                            pitchNeg += rw.PitchTorque;
                            yawPos += rw.YawTorque;
                            yawNeg += rw.YawTorque;
                            rollPos += rw.RollTorque;
                            rollNeg += rw.RollTorque;
                        }
                    }
                    else if (pm is ModuleRCS rcs)
                    {
                        if (!rcs.rcsEnabled || rcs.thrusterPower <= 1e-4f || rcs.thrusterTransforms == null)
                            continue;
                        float power = rcs.thrusterPower * (rcs.thrustPercentage * 0.01f);
                        for (int t = 0; t < rcs.thrusterTransforms.Count; t++)
                        {
                            Transform tt = rcs.thrusterTransforms[t];
                            if (tt == null) continue;
                            // KSP ModuleRCS thrust direction is -tt.up (or -tt.forward when useZaxis=true)
                            Vector3 fDir = rcs.useZaxis ? -tt.forward : -tt.up;
                            Vector3 force = fDir * power;
                            Vector3 r = tt.position - activeCoM;
                            Vector3 tau = -Vector3.Cross(r, force);

                            if (rcs.enablePitch)
                            {
                                float tp = Vector3.Dot(tau, basis.Right);
                                if (tp > 0f) pitchPos += tp; else pitchNeg += -tp;
                            }
                            if (rcs.enableYaw)
                            {
                                float ty = Vector3.Dot(tau, -basis.Up);
                                if (ty > 0f) yawPos += ty; else yawNeg += -ty;
                            }
                            if (rcs.enableRoll)
                            {
                                float tr = Vector3.Dot(tau, basis.Forward);
                                if (tr > 0f) rollPos += tr; else rollNeg += -tr;
                            }
                        }
                    }
                }
            }

            rcsPitchKNm = (float)Math.Min(pitchPos, pitchNeg);
            rcsYawKNm = (float)Math.Min(yawPos, yawNeg);
            rcsRollKNm = (float)Math.Min(rollPos, rollNeg);
            return true;
        }
    }
}
