using System;
using System.Collections.Generic;
using UnityEngine;
using VectorAeroLab.Core;

namespace VectorAeroLab.Aero
{
    /// <summary>
    /// Faithful KSP 1.12.5 Stock Aerodynamics evaluator for VAB/SPH editor craft:
    /// - Evaluates non-mutating Part.DragCubes via DragCubeList.AddSurfaceDragDirection (exact Tip/Surface/Tail/Cd curves)
    ///   plus Stock BodyLiftCurve (automatically reflects OPTAeroProfile & part drag-cube tuning).
    /// - Evaluates ModuleLiftingSurface & ModuleControlSurface neutral + min/max pitch/yaw/roll control authority.
    /// - Respects ModuleCargoBay closed-bay shielding and Part.DragModel.NONE (no double-counting with ModuleStarshipFlap).
    /// </summary>
    public sealed class StockAeroAnalyzer
    {
        private struct LiftModEntry
        {
            public Part Part;
            public ModuleLiftingSurface Lifting;
            public ModuleControlSurface Control;
            public Transform LiftTransform;
            public Vector3 LiftAxisLocal;
            public FloatCurve LiftCurve;
            public FloatCurve LiftMachCurve;
            public FloatCurve DragCurve;
            public FloatCurve DragMachCurve;
            public Vector3 LiftPointLocal;
        }

        private readonly List<Part> _dragParts = new List<Part>(128);
        private readonly List<LiftModEntry> _liftMods = new List<LiftModEntry>(32);
        private readonly HashSet<Part> _disableBodyLiftParts = new HashSet<Part>();
        private readonly HashSet<Part> _shieldedParts = new HashSet<Part>();

        public int ControlSurfaceCount { get; private set; }

        public void CaptureShip(List<Part> parts, StarshipFlapBridge flapBridge)
        {
            _dragParts.Clear();
            _liftMods.Clear();
            _disableBodyLiftParts.Clear();
            _shieldedParts.Clear();
            ControlSurfaceCount = 0;

            if (parts == null || parts.Count == 0) return;

            // 1. Detect parts shielded inside closed cargo bays / fairings
            var bayBounds = new List<Bounds>(4);
            for (int i = 0; i < parts.Count; i++)
            {
                Part p = parts[i];
                if (p == null || p.Modules == null) continue;
                for (int m = 0; m < p.Modules.Count; m++)
                {
                    if (p.Modules[m] is ModuleCargoBay bay && bay.ClosedAndLocked())
                    {
                        Vector3 center = p.partTransform.TransformPoint(bay.lookupCenter);
                        float rad = Mathf.Max(0.2f, bay.lookupRadius);
                        bayBounds.Add(new Bounds(center, Vector3.one * (rad * 2f)));
                    }
                }
            }

            if (bayBounds.Count > 0)
            {
                for (int i = 0; i < parts.Count; i++)
                {
                    Part p = parts[i];
                    if (p == null || p.partTransform == null) continue;
                    // Skip the bay part itself
                    bool isBay = p.FindModuleImplementing<ModuleCargoBay>() != null;
                    if (isBay) continue;
                    Vector3 pos = p.partTransform.TransformPoint(p.CoMOffset);
                    for (int b = 0; b < bayBounds.Count; b++)
                    {
                        if (bayBounds[b].Contains(pos))
                        {
                            _shieldedParts.Add(p);
                            break;
                        }
                    }
                }
            }

            // 2. Collect lifting/control surfaces and drag-cube parts
            for (int i = 0; i < parts.Count; i++)
            {
                Part p = parts[i];
                if (p == null || p.partTransform == null || _shieldedParts.Contains(p)) continue;

                // StarshipFlap parts use dragModelType=none and are evaluated directly by StarshipFlapBridge
                if (flapBridge != null && flapBridge.IsStarshipFlapPart(p))
                {
                    _disableBodyLiftParts.Add(p);
                    continue;
                }

                if (p.Modules != null)
                {
                    for (int m = 0; m < p.Modules.Count; m++)
                    {
                        if (p.Modules[m] is ModuleLiftingSurface mls)
                        {
                            if (mls.disableBodyLift) _disableBodyLiftParts.Add(p);

                            Transform lt = !string.IsNullOrEmpty(mls.transformName)
                                ? (p.FindModelTransform(mls.transformName) ?? p.partTransform)
                                : p.partTransform;

                            Vector3 axis;
                            switch (mls.transformDir)
                            {
                                case ModuleLiftingSurface.TransformDir.X: axis = Vector3.right; break;
                                case ModuleLiftingSurface.TransformDir.Y: axis = Vector3.up; break;
                                default: axis = Vector3.forward; break;
                            }
                            axis *= mls.transformSign;

                            var curveSet = PhysicsGlobals.GetLiftingSurfaceCurve(
                                string.IsNullOrEmpty(mls.liftingSurfaceCurve) ? "Default" : mls.liftingSurfaceCurve)
                                ?? PhysicsGlobals.GetLiftingSurfaceCurve("Default");

                            var ctrl = mls as ModuleControlSurface;
                            if (ctrl != null) ControlSurfaceCount++;

                            _liftMods.Add(new LiftModEntry
                            {
                                Part = p,
                                Lifting = mls,
                                Control = ctrl,
                                LiftTransform = lt,
                                LiftAxisLocal = axis,
                                LiftCurve = mls.liftCurve != null && mls.liftCurve.Curve.length > 0 ? mls.liftCurve : curveSet?.liftCurve,
                                LiftMachCurve = mls.liftMachCurve != null && mls.liftMachCurve.Curve.length > 0 ? mls.liftMachCurve : curveSet?.liftMachCurve,
                                DragCurve = mls.dragCurve != null && mls.dragCurve.Curve.length > 0 ? mls.dragCurve : curveSet?.dragCurve,
                                DragMachCurve = mls.dragMachCurve != null && mls.dragMachCurve.Curve.length > 0 ? mls.dragMachCurve : curveSet?.dragMachCurve,
                                LiftPointLocal = p.CoLOffset
                            });
                        }
                    }
                }

                if (p.dragModel != Part.DragModel.NONE && p.DragCubes != null && !p.DragCubes.None)
                {
                    // Ensure weighted cube arrays are initialized in Editor
                    try { p.DragCubes.SetDragWeights(); } catch { }
                    _dragParts.Add(p);
                }
            }
        }

        /// <summary>
        /// Evaluates full Stock Aero forces (kN) and stability moments (kN*m) at a single flow condition.
        /// Note: StarshipFlaps are accumulated separately so both Stock and FARRedux paths share identical flap math!
        /// </summary>
        public void Evaluate(
            Vector3 comWorld,
            Vector3 velDir,
            Vector3 liftDown,
            Vector3 sideways,
            in AtmosphereSample atmo,
            out Vector3 totalForceKN,
            out Vector3 totalLiftKN,
            out Vector3 totalDragKN,
            out float pitchNeutral,
            out float pitchMinDelta,
            out float pitchMaxDelta,
            out float yawTorque,
            out float rollTorque,
            ControlSurfaceDiag[] diagOut,
            ref int diagCount)
        {
            totalForceKN = Vector3.zero;
            totalLiftKN = Vector3.zero;
            totalDragKN = Vector3.zero;
            pitchNeutral = 0f;
            pitchMinDelta = 0f;
            pitchMaxDelta = 0f;
            yawTorque = 0f;
            rollTorque = 0f;

            double qPa = atmo.DynamicPressurePa;
            double qKpa = atmo.DynamicPressureKpa;
            if (qPa < 1e-4) return;

            float mach = (float)atmo.Mach;
            float pseudoRe = PhysicsGlobals.DragCurvePseudoReynolds != null
                ? Mathf.Clamp(PhysicsGlobals.DragCurvePseudoReynolds.Evaluate((float)(atmo.DensityKgM3 * atmo.SpeedMs)), 0.5f, 4.0f)
                : 1.0f;
            float dragScaleKpa = (float)(qKpa * PhysicsGlobals.DragMultiplier * PhysicsGlobals.DragCubeMultiplier * pseudoRe);

            var bodyLiftCurveSet = PhysicsGlobals.BodyLiftCurve;
            float bodyLiftMach = bodyLiftCurveSet?.liftMachCurve != null ? bodyLiftCurveSet.liftMachCurve.Evaluate(mach) : 0.1f;
            float bodyLiftScale = (float)(qKpa * PhysicsGlobals.BodyLiftMultiplier * PhysicsGlobals.LiftMultiplier * bodyLiftMach);

            // 1. Part Drag Cubes (Fuselage drag + Body Lift)
            for (int i = 0; i < _dragParts.Count; i++)
            {
                Part p = _dragParts[i];
                if (p == null || p.partTransform == null) continue;

                Vector3 localVel = p.partTransform.InverseTransformDirection(velDir);
                DragCubeList.CubeData cd = default;
                try
                {
                    p.DragCubes.AddSurfaceDragDirection(localVel, mach, ref cd);
                }
                catch { continue; }

                Vector3 copW = p.partTransform.TransformPoint(p.CoPOffset);
                Vector3 fDrag = -velDir * (cd.areaDrag * dragScaleKpa);
                Vector3 fLift = Vector3.zero;

                if (!_disableBodyLiftParts.Contains(p) && p.bodyLiftMultiplier > 1e-4f && cd.liftForce.sqrMagnitude > 1e-8f)
                {
                    Vector3 rawBodyLiftW = p.partTransform.TransformDirection(cd.liftForce);
                    fLift = Vector3.ProjectOnPlane(rawBodyLiftW, velDir) * (bodyLiftScale * p.bodyLiftMultiplier);
                }

                Vector3 fPart = fDrag + fLift;
                totalDragKN += fDrag;
                totalLiftKN += fLift;
                totalForceKN += fPart;

                Vector3 tau = -Vector3.Cross(copW - comWorld, fPart);
                pitchNeutral += Vector3.Dot(tau, sideways);
                yawTorque += Vector3.Dot(tau, liftDown);
                rollTorque += Vector3.Dot(tau, velDir);
            }

            // 2. Stock ModuleLiftingSurface & ModuleControlSurface (neutral + min/max pitch authority!)
            for (int i = 0; i < _liftMods.Count; i++)
            {
                LiftModEntry e = _liftMods[i];
                if (e.Part == null || e.LiftTransform == null) continue;

                Vector3 nBase = e.LiftTransform.TransformDirection(e.LiftAxisLocal).normalized;
                Vector3 copW = e.Part.partTransform.TransformPoint(e.LiftPointLocal);

                if (e.Control == null)
                {
                    EvaluateLiftingSurface(in e, nBase, velDir, qPa, mach, e.Lifting.deflectionLiftCoeff, out Vector3 lVec, out Vector3 dVec);
                    Vector3 fNet = lVec + dVec;
                    totalLiftKN += lVec;
                    totalDragKN += dVec;
                    totalForceKN += fNet;

                    Vector3 tau = -Vector3.Cross(copW - comWorld, fNet);
                    pitchNeutral += Vector3.Dot(tau, sideways);
                    yawTorque += Vector3.Dot(tau, liftDown);
                    rollTorque += Vector3.Dot(tau, velDir);
                }
                else
                {
                    ModuleControlSurface cs = e.Control;
                    float ctrlFrac = Mathf.Clamp01(cs.ctrlSurfaceArea);
                    float fixedCoeff = cs.deflectionLiftCoeff * (1f - ctrlFrac);
                    float ctrlCoeff = cs.deflectionLiftCoeff * ctrlFrac;

                    // Fixed wing portion (never deflects)
                    Vector3 fFixed = Vector3.zero, lFixed = Vector3.zero, dFixed = Vector3.zero;
                    if (fixedCoeff > 1e-5f)
                    {
                        EvaluateLiftingSurface(in e, nBase, velDir, qPa, mach, fixedCoeff, out lFixed, out dFixed);
                        fFixed = lFixed + dFixed;
                    }

                    // Movable elevon/rudder/canard portion at neutral (0 deg), -maxDefl, and +maxDefl
                    float baseDeploy = cs.deploy ? (cs.deployAngle * (cs.deployInvert ? -1f : 1f)) : 0f;
                    Vector3 hingeAxisW = e.LiftTransform.right;
                    Vector3 nNeutral = (Quaternion.AngleAxis(baseDeploy, hingeAxisW) * nBase).normalized;

                    EvaluateLiftingSurface(in e, nNeutral, velDir, qPa, mach, ctrlCoeff, out Vector3 lMid, out Vector3 dMid);
                    Vector3 fMid = fFixed + lMid + dMid;

                    totalLiftKN += lFixed + lMid;
                    totalDragKN += dFixed + dMid;
                    totalForceKN += fMid;

                    Vector3 r = copW - comWorld;
                    Vector3 tauMid = -Vector3.Cross(r, fMid);
                    float pMid = Vector3.Dot(tauMid, sideways);
                    pitchNeutral += pMid;
                    yawTorque += Vector3.Dot(tauMid, liftDown);
                    rollTorque += Vector3.Dot(tauMid, velDir);

                    if (!cs.ignorePitch && ctrlCoeff > 1e-5f)
                    {
                        float maxDefl = cs.ctrlSurfaceRange * (cs.authorityLimiter * 0.01f);
                        if (maxDefl > 0.2f)
                        {
                            Vector3 nPos = (Quaternion.AngleAxis(baseDeploy + maxDefl, hingeAxisW) * nBase).normalized;
                            EvaluateLiftingSurface(in e, nPos, velDir, qPa, mach, ctrlCoeff, out Vector3 lP, out Vector3 dP);
                            float pPos = Vector3.Dot(-Vector3.Cross(r, fFixed + lP + dP), sideways);

                            Vector3 nNeg = (Quaternion.AngleAxis(baseDeploy - maxDefl, hingeAxisW) * nBase).normalized;
                            EvaluateLiftingSurface(in e, nNeg, velDir, qPa, mach, ctrlCoeff, out Vector3 lN, out Vector3 dN);
                            float pNeg = Vector3.Dot(-Vector3.Cross(r, fFixed + lN + dN), sideways);

                            pitchMinDelta += Mathf.Min(pMid, Mathf.Min(pPos, pNeg)) - pMid;
                            pitchMaxDelta += Mathf.Max(pMid, Mathf.Max(pPos, pNeg)) - pMid;

                            if (diagOut != null && diagCount < diagOut.Length)
                            {
                                diagOut[diagCount++] = new ControlSurfaceDiag
                                {
                                    WorldPos = copW,
                                    Saturation = 0f, // Filled after vessel trim frac is known
                                    IsStarshipFlap = false,
                                    IsForward = Vector3.Dot(r, CraftBasis.ForCurrentEditor().Forward) > 0f
                                };
                            }
                        }
                    }
                }
            }
        }

        private static void EvaluateLiftingSurface(
            in LiftModEntry e, Vector3 liftNormalW, Vector3 velDir, double qPa, float mach, float liftCoeff,
            out Vector3 liftKN, out Vector3 dragKN)
        {
            float dot = Vector3.Dot(velDir, liftNormalW);
            float absDot = Mathf.Abs(dot);

            float lCurve = e.LiftCurve != null ? e.LiftCurve.Evaluate(absDot) : 0f;
            float lMach = e.LiftMachCurve != null ? e.LiftMachCurve.Evaluate(mach) : 0.1f;
            float cl = Mathf.Sign(dot) * lCurve * lMach * liftCoeff;
            float liftMag = (float)(qPa * (double)(PhysicsGlobals.LiftMultiplier * cl));

            // Stock KSP projects wing lift perpendicular to airflow velocity
            Vector3 liftDir = Vector3.ProjectOnPlane(-liftNormalW * Mathf.Sign(dot), velDir);
            if (liftDir.sqrMagnitude > 1e-6f) liftDir.Normalize();
            else liftDir = Vector3.zero;
            liftKN = liftDir * Mathf.Abs(liftMag);

            if (e.Lifting.useInternalDragModel)
            {
                float dCurve = e.DragCurve != null ? e.DragCurve.Evaluate(absDot) : 0f;
                float dMach = e.DragMachCurve != null ? e.DragMachCurve.Evaluate(mach) : 0.3f;
                float dragMag = (float)(qPa * (double)(PhysicsGlobals.LiftDragMultiplier * dCurve * dMach * liftCoeff));
                dragKN = -velDir * Mathf.Abs(dragMag);
            }
            else
            {
                dragKN = Vector3.zero;
            }
        }
    }
}
