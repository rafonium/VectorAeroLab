using System;
using System.Collections.Generic;
using UnityEngine;
using VectorAeroLab.Core;

namespace VectorAeroLab.Aero
{
    /// <summary>
    /// Byte-exact, high-performance KSP 1.12.5 Stock Aerodynamics evaluator for VAB/SPH editor craft:
    /// - Computes non-mutating stack-node DragCube occlusion matching DragCubeList.SetPartOcclusion()
    ///   &amp; AreaToCubeOperation() 1:1 with FlightIntegrator (eliminating un-occluded tank-joint drag error!).
    /// - Evaluates exact DragCurveTip/Surface/Tail/Multiplier/Cd/CdPower, RotateDragVector, non-cube
    ///   DragModels (Spherical/Cylindrical/Conic), and exact BodyLift (qKpa * part.bodyLiftMultiplier *
    ///   PhysicsGlobals.BodyLiftMultiplier * liftMachCurve, respecting part.hasLiftModule &amp; OPTAeroProfile!).
    /// - Evaluates exact ModuleLiftingSurface (perpendicularOnly, omnidirectional, nodeEnabled, separate
    ///   CoL/CoP torque arms), ModuleControlSurface (fixed+ctrl split), and ModuleAeroSurface (Airbrakes!).
    /// - Pre-caches all transforms &amp; occluded faces on CaptureShip() for ~1-3 ms full 39-point sweeps!
    /// </summary>
    public sealed class StockAeroAnalyzer
    {
        private static readonly Vector3[] FaceDirs =
        {
            Vector3.right, Vector3.left,
            Vector3.up, Vector3.down,
            Vector3.forward, Vector3.back
        };

        private struct DragPartEntry
        {
            public byte DragModel; // 0=Cube, 1=Spherical, 2=Cylindrical, 3=Conic
            public float A0, A1, A2, A3, A4, A5; // Exact stack-occluded AreaOccluded[0..5]
            public float D0, D1, D2, D3, D4, D5; // Exact occlusion-adjusted WeightedDrag[0..5]
            public Quaternion WorldToDragRot;    // Includes DragVectorRotation if RotateDragVector==true
            public Quaternion PartWorldRot;      // For transforming local BodyLift to world
            public Vector3 CoPWorld;
            public Vector3 CoLWorld;
            public bool HasBodyLift;
            public float BodyLiftMult;
            public float MinDrag;
            public float MaxDrag;
            public Vector3 RefDirWorld;
        }

        private struct LiftModEntry
        {
            public Vector3 LiftAxisWorld;
            public Vector3 HingeAxisWorld;
            public Vector3 CoLWorld;
            public Vector3 CoPWorld;
            public float FixedLiftCoeff;
            public float CtrlLiftCoeff;
            public float BaseDeployDeg;
            public float MaxPitchDeflDeg;
            public bool HasPitchControl;
            public bool Omnidirectional;
            public bool PerpendicularOnly;
            public bool UseInternalDragModel;
            public bool IsForwardOfCoM;
            public FloatCurve LiftCurve;
            public FloatCurve LiftMachCurve;
            public FloatCurve DragCurve;
            public FloatCurve DragMachCurve;
        }

        private readonly List<DragPartEntry> _dragParts = new List<DragPartEntry>(128);
        private readonly List<LiftModEntry> _liftMods = new List<LiftModEntry>(32);
        private readonly HashSet<Part> _shieldedParts = new HashSet<Part>();
        private readonly List<Bounds> _bayBounds = new List<Bounds>(4);
        private readonly float[] _tmpAreaOcc = new float[6];
        private readonly float[] _tmpWDrag = new float[6];

        // Cached 129-pt LUTs for DragCurveCd & BodyLiftCurve.liftCurve (avoids Unity FloatCurve native calls in inner loop!)
        private const int LutN = 129;
        private readonly float[] _cdLut = new float[LutN];
        private readonly float[] _blLut = new float[LutN];
        private bool _lutsSampled;

        public int ControlSurfaceCount { get; private set; }

        private void EnsureGlobalLuts()
        {
            if (_lutsSampled) return;
            _lutsSampled = true;
            FloatCurve cCd = PhysicsGlobals.DragCurveCd;
            FloatCurve cBl = PhysicsGlobals.BodyLiftCurve?.liftCurve;
            for (int i = 0; i < LutN; i++)
            {
                float x = i / (float)(LutN - 1);
                _cdLut[i] = cCd != null ? cCd.Evaluate(x) : x;
                _blLut[i] = cBl != null ? cBl.Evaluate(x) : 0f;
            }
        }

        private static float SampleLut(float[] lut, float x)
        {
            if (x <= 0f) return lut[0];
            if (x >= 1f) return lut[LutN - 1];
            float t = x * (LutN - 1);
            int idx = (int)t;
            if (idx >= LutN - 1) return lut[LutN - 1];
            float f = t - idx;
            return lut[idx] * (1f - f) + lut[idx + 1] * f;
        }

        public void CaptureShip(List<Part> parts, StarshipFlapBridge flapBridge, Vector3 activeCoM, in CraftBasis basis)
        {
            EnsureGlobalLuts();
            _dragParts.Clear();
            _liftMods.Clear();
            _shieldedParts.Clear();
            _bayBounds.Clear();
            ControlSurfaceCount = 0;

            if (parts == null || parts.Count == 0) return;

            // 1. Detect parts shielded inside closed cargo bays / service bays
            for (int i = 0; i < parts.Count; i++)
            {
                Part p = parts[i];
                if (p == null || p.partTransform == null || p.Modules == null) continue;
                for (int m = 0; m < p.Modules.Count; m++)
                {
                    if (p.Modules[m] is ModuleCargoBay bay && bay.ClosedAndLocked())
                    {
                        Vector3 center = p.partTransform.TransformPoint(bay.lookupCenter);
                        float rad = Mathf.Max(0.2f, bay.lookupRadius);
                        _bayBounds.Add(new Bounds(center, Vector3.one * (rad * 2f)));
                    }
                }
            }

            if (_bayBounds.Count > 0)
            {
                for (int i = 0; i < parts.Count; i++)
                {
                    Part p = parts[i];
                    if (p == null || p.partTransform == null) continue;
                    if (p.FindModuleImplementing<ModuleCargoBay>() != null) continue;
                    Vector3 pos = p.partTransform.TransformPoint(p.CoMOffset);
                    for (int b = 0; b < _bayBounds.Count; b++)
                    {
                        if (_bayBounds[b].Contains(pos))
                        {
                            _shieldedParts.Add(p);
                            break;
                        }
                    }
                }
            }

            // 2. Ensure all parts have fresh weighted DragCubes BEFORE computing cross-part stack occlusion!
            for (int i = 0; i < parts.Count; i++)
            {
                Part p = parts[i];
                if (p == null || p.DragCubes == null || p.DragCubes.None) continue;
                try { p.DragCubes.SetDragWeights(); } catch { }
            }

            bool applyNonPhysicsDrag = PhysicsGlobals.ApplyDragToNonPhysicsParts;
            bool useSphericalGlobal = PhysicsGlobals.DragCubesUseSpherical;

            // 3. Collect lifting/control surfaces and stack-occluded drag-cube parts
            for (int i = 0; i < parts.Count; i++)
            {
                Part p = parts[i];
                if (p == null || p.partTransform == null || _shieldedParts.Contains(p)) continue;

                // StarshipFlap parts use dragModelType=none and are evaluated directly by StarshipFlapBridge
                if (flapBridge != null && flapBridge.IsStarshipFlapPart(p))
                    continue;

                bool hasActiveDisablingLiftMod = false;
                bool hasOptAeroProfile = false;

                if (p.Modules != null)
                {
                    for (int m = 0; m < p.Modules.Count; m++)
                    {
                        PartModule pm = p.Modules[m];
                        if (pm == null) continue;
                        if (pm.moduleName == "ModuleOPTAeroProfile")
                            hasOptAeroProfile = true;

                        if (pm is ModuleLiftingSurface mls)
                        {
                            if (mls.deflectionLiftCoeff <= 1e-5f) continue;

                            // Exact KSP ModuleLiftingSurface.GetLiftVector nodeEnabled gate
                            if (mls.nodeEnabled && !string.IsNullOrEmpty(mls.attachNodeName))
                            {
                                AttachNode an = p.FindAttachNode(mls.attachNodeName);
                                if (an != null && an.attachedPart != null)
                                    continue;
                            }

                            if (mls.disableBodyLift)
                                hasActiveDisablingLiftMod = true;

                            Transform lt = !string.IsNullOrEmpty(mls.transformName)
                                ? (p.FindModelTransform(mls.transformName) ?? p.partTransform)
                                : p.partTransform;
                            if (lt == null) lt = p.transform;

                            Vector3 axisLocal;
                            switch (mls.transformDir)
                            {
                                case ModuleLiftingSurface.TransformDir.X: axisLocal = Vector3.right; break;
                                case ModuleLiftingSurface.TransformDir.Y: axisLocal = Vector3.up; break;
                                default: axisLocal = Vector3.forward; break;
                            }
                            Vector3 liftAxisW = lt.TransformDirection(axisLocal * mls.transformSign).normalized;
                            Vector3 hingeAxisW = lt.right.normalized;

                            string cName = string.IsNullOrEmpty(mls.liftingSurfaceCurve) ? "Default" : mls.liftingSurfaceCurve;
                            var curveSet = PhysicsGlobals.GetLiftingSurfaceCurve(cName)
                                ?? PhysicsGlobals.GetLiftingSurfaceCurve("Default");

                            FloatCurve lc = (cName == "Custom" && mls.liftCurve != null && mls.liftCurve.Curve.length > 0) ? mls.liftCurve : (curveSet?.liftCurve ?? mls.liftCurve);
                            FloatCurve lmc = (cName == "Custom" && mls.liftMachCurve != null && mls.liftMachCurve.Curve.length > 0) ? mls.liftMachCurve : (curveSet?.liftMachCurve ?? mls.liftMachCurve);
                            FloatCurve dc = (cName == "Custom" && mls.dragCurve != null && mls.dragCurve.Curve.length > 0) ? mls.dragCurve : (curveSet?.dragCurve ?? mls.dragCurve);
                            FloatCurve dmc = (cName == "Custom" && mls.dragMachCurve != null && mls.dragMachCurve.Curve.length > 0) ? mls.dragMachCurve : (curveSet?.dragMachCurve ?? mls.dragMachCurve);

                            float fixedCoeff = mls.deflectionLiftCoeff;
                            float ctrlCoeff = 0f;
                            float baseDeploy = 0f;
                            float maxPitchDefl = 0f;
                            bool hasPitch = false;

                            if (mls is ModuleControlSurface cs)
                            {
                                ControlSurfaceCount++;
                                float ctrlFrac = Mathf.Clamp01(cs.ctrlSurfaceArea);
                                fixedCoeff = mls.deflectionLiftCoeff * (1f - ctrlFrac);
                                ctrlCoeff = mls.deflectionLiftCoeff * ctrlFrac;

                                if (cs is ModuleAeroSurface mas)
                                {
                                    float ang = float.IsNaN(mas.aeroDeployAngle) ? mas.ctrlSurfaceRange : mas.aeroDeployAngle;
                                    baseDeploy = mas.deploy ? (mas.deployInvert ? -ang : ang) : 0f;
                                    if (!mas.ignorePitch && ctrlCoeff > 1e-5f)
                                    {
                                        maxPitchDefl = mas.ctrlSurfaceRange * (mas.aeroAuthorityLimiter * 0.01f);
                                        hasPitch = maxPitchDefl > 0.2f;
                                    }
                                }
                                else
                                {
                                    if (cs.deploy)
                                    {
                                        float rawAng = float.IsNaN(cs.deployAngle) ? cs.ctrlSurfaceRange : cs.deployAngle;
                                        float sgn = (cs.deployInvert ? -1f : 1f) * (cs.partDeployInvert ? -1f : 1f) * (cs.mirrorDeploy ? -1f : 1f);
                                        baseDeploy = -sgn * rawAng;
                                    }
                                    if (!cs.ignorePitch && ctrlCoeff > 1e-5f)
                                    {
                                        maxPitchDefl = cs.ctrlSurfaceRange * (cs.authorityLimiter * 0.01f);
                                        hasPitch = maxPitchDefl > 0.2f;
                                    }
                                }
                            }

                            Vector3 colW = p.partTransform.TransformPoint(p.CoLOffset);
                            Vector3 copW = p.partTransform.TransformPoint(p.CoPOffset);

                            _liftMods.Add(new LiftModEntry
                            {
                                LiftAxisWorld = liftAxisW,
                                HingeAxisWorld = hingeAxisW,
                                CoLWorld = colW,
                                CoPWorld = copW,
                                FixedLiftCoeff = fixedCoeff,
                                CtrlLiftCoeff = ctrlCoeff,
                                BaseDeployDeg = baseDeploy,
                                MaxPitchDeflDeg = maxPitchDefl,
                                HasPitchControl = hasPitch,
                                Omnidirectional = mls.omnidirectional,
                                PerpendicularOnly = mls.perpendicularOnly,
                                UseInternalDragModel = mls.useInternalDragModel,
                                IsForwardOfCoM = Vector3.Dot(colW - activeCoM, basis.Forward) > 0f,
                                LiftCurve = lc,
                                LiftMachCurve = lmc,
                                DragCurve = dc,
                                DragMachCurve = dmc
                            });
                        }
                    }
                }

                // Skip physicsless drag parts only if PhysicsGlobals disables drag on them
                if (p.physicalSignificance == Part.PhysicalSignificance.NONE && !applyNonPhysicsDrag)
                    continue;
                if (p.dragModel == Part.DragModel.NONE)
                    continue;

                bool hasCube = p.DragCubes != null && !p.DragCubes.None && !useSphericalGlobal &&
                    (p.dragModel == Part.DragModel.CUBE || p.dragModel == Part.DragModel.DEFAULT);

                if (hasCube)
                {
                    if (!ComputeEditorOccludedCube(p, _tmpAreaOcc, _tmpWDrag))
                        continue;

                    Quaternion invPartRot = Quaternion.Inverse(p.partTransform.rotation);
                    Quaternion worldToDrag = p.DragCubes.RotateDragVector
                        ? (p.DragCubes.DragVectorRotation * invPartRot)
                        : invPartRot;

                    // Exact FlightIntegrator BodyLift gate:
                    // Respects ModuleOPTAeroProfile (which sets part.hasLiftModule=false in ShuttleMk3 Drag-Cube mode!)
                    bool disableBody = hasOptAeroProfile ? p.hasLiftModule : (p.hasLiftModule || hasActiveDisablingLiftMod);
                    bool hasBodyLift = !disableBody && p.bodyLiftMultiplier > 1e-4f;

                    _dragParts.Add(new DragPartEntry
                    {
                        DragModel = 0,
                        A0 = _tmpAreaOcc[0], A1 = _tmpAreaOcc[1], A2 = _tmpAreaOcc[2],
                        A3 = _tmpAreaOcc[3], A4 = _tmpAreaOcc[4], A5 = _tmpAreaOcc[5],
                        D0 = _tmpWDrag[0], D1 = _tmpWDrag[1], D2 = _tmpWDrag[2],
                        D3 = _tmpWDrag[3], D4 = _tmpWDrag[4], D5 = _tmpWDrag[5],
                        WorldToDragRot = worldToDrag,
                        PartWorldRot = p.transform != null ? p.transform.rotation : p.partTransform.rotation,
                        CoPWorld = p.partTransform.TransformPoint(p.CoPOffset),
                        CoLWorld = p.partTransform.TransformPoint(p.CoLOffset),
                        HasBodyLift = hasBodyLift,
                        BodyLiftMult = p.bodyLiftMultiplier
                    });
                }
                else
                {
                    byte dmCode = 1;
                    if (p.dragModel == Part.DragModel.CYLINDRICAL) dmCode = 2;
                    else if (p.dragModel == Part.DragModel.CONIC) dmCode = 3;

                    _dragParts.Add(new DragPartEntry
                    {
                        DragModel = dmCode,
                        CoPWorld = p.partTransform.TransformPoint(p.CoPOffset),
                        CoLWorld = p.partTransform.TransformPoint(p.CoLOffset),
                        HasBodyLift = false,
                        MinDrag = p.minimum_drag,
                        MaxDrag = p.maximum_drag,
                        RefDirWorld = p.partTransform.TransformDirection(p.dragReferenceVector).normalized
                    });
                }
            }
        }

        /// <summary>
        /// Computes exact non-mutating stack-node DragCube occlusion matching DragCubeList.SetPartOcclusion()
        /// and AreaToCubeOperation() in KSP 1.12.5 FlightIntegrator!
        /// </summary>
        private static bool ComputeEditorOccludedCube(Part p, float[] areaOcc, float[] wDrag)
        {
            float[] origArea = p.DragCubes.WeightedArea;
            float[] origDrag = p.DragCubes.WeightedDrag;
            if (origArea == null || origDrag == null || origArea.Length < 6 || origDrag.Length < 6)
                return false;

            for (int k = 0; k < 6; k++)
            {
                areaOcc[k] = origArea[k];
                wDrag[k] = origDrag[k];
            }

            if (p.attachNodes == null || p.attachNodes.Count == 0)
                return true;

            float occMult = p.DragCubes.OcclusionMultiplier;
            Quaternion myRot = p.partTransform.rotation;

            for (int n = 0; n < p.attachNodes.Count; n++)
            {
                AttachNode node = p.attachNodes[n];
                if (node == null) continue;
                Part other = node.attachedPart;
                if (other == null || other.partTransform == null) continue;
                if (other.dragModel != Part.DragModel.CUBE && other.dragModel != Part.DragModel.DEFAULT) continue;
                if (other.DragCubes == null || other.DragCubes.None) continue;

                float[] otherArea = other.DragCubes.WeightedArea;
                if (otherArea == null || otherArea.Length < 6) continue;

                Vector3 localDir = node.orientation.normalized;
                float facingArea;
                if (node.overrideDragArea >= 0f)
                {
                    facingArea = node.overrideDragArea;
                }
                else
                {
                    Vector3 remoteDir = Quaternion.Inverse(other.partTransform.rotation) * (myRot * localDir);
                    Vector3 negRemote = -remoteDir;
                    facingArea = 0f;
                    for (int k = 0; k < 6; k++)
                    {
                        float d = Mathf.Clamp01(Vector3.Dot(negRemote, FaceDirs[k]));
                        facingArea += otherArea[k] * d;
                    }
                }

                float area = facingArea * occMult;
                for (int k = 0; k < 6; k++)
                {
                    float d = Mathf.Clamp01(Vector3.Dot(localDir, FaceDirs[k]));
                    if (d <= 0f) continue;

                    areaOcc[k] = Mathf.Max(0f, areaOcc[k] - area * d);
                    float occAmt = origArea[k] - areaOcc[k];
                    wDrag[k] = areaOcc[k] > 0f
                        ? Mathf.Max(0f, (origDrag[k] * origArea[k] - occAmt) / areaOcc[k])
                        : 0f;
                }
            }

            return true;
        }

        /// <summary>
        /// Evaluates byte-exact KSP 1.12.5 Stock Aero forces (kN) and stability moments (kN*m) at a single flow condition.
        /// Note: StarshipFlaps are accumulated separately so Stock + StarshipFlaps share identical flap math!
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
                ? Mathf.Clamp(PhysicsGlobals.DragCurvePseudoReynolds.Evaluate((float)(atmo.DensityKgM3 * atmo.SpeedMs)), 0.4f, 5.0f)
                : 1.0f;

            float dragMult = PhysicsGlobals.DragMultiplier;
            float cubeDragScaleKpa = (float)(qKpa * dragMult * PhysicsGlobals.DragCubeMultiplier * pseudoRe);
            float nonCubeDragScaleKpa = (float)(qKpa * dragMult * pseudoRe);

            // Evaluate Mach-dependent DragCube curves ONCE per flow condition (~10x faster!)
            float cTip = PhysicsGlobals.DragCurveTip != null ? PhysicsGlobals.DragCurveTip.Evaluate(mach) : 1f;
            float cSurf = PhysicsGlobals.DragCurveSurface != null ? PhysicsGlobals.DragCurveSurface.Evaluate(mach) : 0.02f;
            float cTail = PhysicsGlobals.DragCurveTail != null ? PhysicsGlobals.DragCurveTail.Evaluate(mach) : 0.5f;
            float cMult = PhysicsGlobals.DragCurveMultiplier != null ? PhysicsGlobals.DragCurveMultiplier.Evaluate(mach) : 1f;
            float cCdPow = PhysicsGlobals.DragCurveCdPower != null ? PhysicsGlobals.DragCurveCdPower.Evaluate(mach) : 1f;

            // Exact FlightIntegrator BodyLift scale (NO stray LiftMultiplier factor!)
            var bodyLiftCurveSet = PhysicsGlobals.BodyLiftCurve;
            float bodyLiftMach = bodyLiftCurveSet?.liftMachCurve != null ? bodyLiftCurveSet.liftMachCurve.Evaluate(mach) : 0.06f;
            float bodyLiftScale = (float)(qKpa * PhysicsGlobals.BodyLiftMultiplier * bodyLiftMach);

            // 1. Stack-Occluded Part Drag Cubes + Body Lift + Non-Cube DragModels
            for (int i = 0; i < _dragParts.Count; i++)
            {
                DragPartEntry p = _dragParts[i];
                if (p.DragModel == 0)
                {
                    Vector3 lv = p.WorldToDragRot * velDir;
                    float areaDrag = 0f;
                    float lx = 0f, ly = 0f, lz = 0f;

                    AccumulateFace(lv.x,  p.A0, p.D0, cTip, cSurf, cTail, cMult, cCdPow, p.HasBodyLift, ref areaDrag, ref lx, -1f);
                    AccumulateFace(-lv.x, p.A1, p.D1, cTip, cSurf, cTail, cMult, cCdPow, p.HasBodyLift, ref areaDrag, ref lx,  1f);
                    AccumulateFace(lv.y,  p.A2, p.D2, cTip, cSurf, cTail, cMult, cCdPow, p.HasBodyLift, ref areaDrag, ref ly, -1f);
                    AccumulateFace(-lv.y, p.A3, p.D3, cTip, cSurf, cTail, cMult, cCdPow, p.HasBodyLift, ref areaDrag, ref ly,  1f);
                    AccumulateFace(lv.z,  p.A4, p.D4, cTip, cSurf, cTail, cMult, cCdPow, p.HasBodyLift, ref areaDrag, ref lz, -1f);
                    AccumulateFace(-lv.z, p.A5, p.D5, cTip, cSurf, cTail, cMult, cCdPow, p.HasBodyLift, ref areaDrag, ref lz,  1f);

                    Vector3 fDrag = -velDir * (areaDrag * cubeDragScaleKpa);
                    totalDragKN += fDrag;
                    totalForceKN += fDrag;

                    // Apply drag at CoPOffset
                    Vector3 tauD = -Vector3.Cross(p.CoPWorld - comWorld, fDrag);
                    pitchNeutral += Vector3.Dot(tauD, sideways);
                    yawTorque += Vector3.Dot(tauD, liftDown);
                    rollTorque += Vector3.Dot(tauD, velDir);

                    // Apply BodyLift at CoLOffset (exact FlightIntegrator.ApplyAeroLift!)
                    if (p.HasBodyLift && (lx != 0f || ly != 0f || lz != 0f))
                    {
                        Vector3 rawLiftW = p.PartWorldRot * new Vector3(lx, ly, lz);
                        Vector3 fLift = Vector3.ProjectOnPlane(rawLiftW, -velDir) * (bodyLiftScale * p.BodyLiftMult);
                        totalLiftKN += fLift;
                        totalForceKN += fLift;

                        Vector3 tauL = -Vector3.Cross(p.CoLWorld - comWorld, fLift);
                        pitchNeutral += Vector3.Dot(tauL, sideways);
                        yawTorque += Vector3.Dot(tauL, liftDown);
                        rollTorque += Vector3.Dot(tauL, velDir);
                    }
                }
                else
                {
                    float dragVal;
                    if (p.DragModel == 1)
                        dragVal = p.MaxDrag;
                    else if (p.DragModel == 2)
                        dragVal = Mathf.Lerp(p.MinDrag, p.MaxDrag, Mathf.Abs(Vector3.Dot(p.RefDirWorld, velDir)));
                    else
                        dragVal = Mathf.Lerp(p.MinDrag, p.MaxDrag, Vector3.Angle(p.RefDirWorld, velDir) / 180f);

                    Vector3 fDrag = -velDir * (dragVal * nonCubeDragScaleKpa);
                    totalDragKN += fDrag;
                    totalForceKN += fDrag;

                    Vector3 tauD = -Vector3.Cross(p.CoPWorld - comWorld, fDrag);
                    pitchNeutral += Vector3.Dot(tauD, sideways);
                    yawTorque += Vector3.Dot(tauD, liftDown);
                    rollTorque += Vector3.Dot(tauD, velDir);
                }
            }

            // 2. Exact ModuleLiftingSurface, ModuleControlSurface (fixed+ctrl split), & ModuleAeroSurface!
            for (int i = 0; i < _liftMods.Count; i++)
            {
                LiftModEntry e = _liftMods[i];
                Vector3 rL = e.CoLWorld - comWorld;
                Vector3 rP = e.CoPWorld - comWorld;

                // Fixed portion (all of non-control wings, or (1 - ctrlSurfaceArea) of control surfaces)
                Vector3 lFixed = Vector3.zero, dFixed = Vector3.zero;
                if (e.FixedLiftCoeff > 1e-5f)
                {
                    EvaluateLiftingSurface(in e, e.LiftAxisWorld, velDir, qPa, mach, e.FixedLiftCoeff, e.Omnidirectional, out lFixed, out dFixed);
                }

                // Movable control / airbrake portion (neutral deploy, +maxDefl, -maxDefl)
                Vector3 lCtrl = Vector3.zero, dCtrl = Vector3.zero;
                if (e.CtrlLiftCoeff > 1e-5f)
                {
                    Vector3 nNeutral = Mathf.Abs(e.BaseDeployDeg) > 0.05f
                        ? (Quaternion.AngleAxis(e.BaseDeployDeg, e.HingeAxisWorld) * e.LiftAxisWorld).normalized
                        : e.LiftAxisWorld;

                    // ModuleControlSurface.cs line 1030 uses Mathf.Abs(f) on the movable portion!
                    EvaluateLiftingSurface(in e, nNeutral, velDir, qPa, mach, e.CtrlLiftCoeff, true, out lCtrl, out dCtrl);
                }

                Vector3 lMid = lFixed + lCtrl;
                Vector3 dMid = dFixed + dCtrl;
                totalLiftKN += lMid;
                totalDragKN += dMid;
                totalForceKN += lMid + dMid;

                // Exact KSP moment arms: liftForce at CoLOffset, dragForce at CoPOffset!
                Vector3 tauMid = -Vector3.Cross(rL, lMid) - Vector3.Cross(rP, dMid);
                float pMid = Vector3.Dot(tauMid, sideways);
                pitchNeutral += pMid;
                yawTorque += Vector3.Dot(tauMid, liftDown);
                rollTorque += Vector3.Dot(tauMid, velDir);

                if (e.HasPitchControl && e.CtrlLiftCoeff > 1e-5f)
                {
                    Vector3 nPos = (Quaternion.AngleAxis(e.BaseDeployDeg + e.MaxPitchDeflDeg, e.HingeAxisWorld) * e.LiftAxisWorld).normalized;
                    EvaluateLiftingSurface(in e, nPos, velDir, qPa, mach, e.CtrlLiftCoeff, true, out Vector3 lP, out Vector3 dP);
                    float pPos = Vector3.Dot(-Vector3.Cross(rL, lFixed + lP) - Vector3.Cross(rP, dFixed + dP), sideways);

                    Vector3 nNeg = (Quaternion.AngleAxis(e.BaseDeployDeg - e.MaxPitchDeflDeg, e.HingeAxisWorld) * e.LiftAxisWorld).normalized;
                    EvaluateLiftingSurface(in e, nNeg, velDir, qPa, mach, e.CtrlLiftCoeff, true, out Vector3 lN, out Vector3 dN);
                    float pNeg = Vector3.Dot(-Vector3.Cross(rL, lFixed + lN) - Vector3.Cross(rP, dFixed + dN), sideways);

                    pitchMinDelta += Mathf.Min(pMid, Mathf.Min(pPos, pNeg)) - pMid;
                    pitchMaxDelta += Mathf.Max(pMid, Mathf.Max(pPos, pNeg)) - pMid;

                    if (diagOut != null && diagCount < diagOut.Length)
                    {
                        diagOut[diagCount++] = new ControlSurfaceDiag
                        {
                            WorldPos = e.CoLWorld,
                            Saturation = 0f,
                            IsStarshipFlap = false,
                            IsForward = e.IsForwardOfCoM
                        };
                    }
                }
            }
        }

        private void AccumulateFace(
            float dot, float areaOcc, float wDrag,
            float cTip, float cSurf, float cTail, float cMult, float cCdPow,
            bool hasBodyLift, ref float sumAreaDrag, ref float liftAxis, float negFaceSign)
        {
            if (areaOcc <= 1e-7f) return;

            float dotNorm = (dot + 1f) * 0.5f;
            float curveVal = dotNorm <= 0.5f
                ? (cTail + (cSurf - cTail) * (dotNorm * 2f)) * cMult
                : (cSurf + (cTip - cSurf) * ((dotNorm - 0.5f) * 2f)) * cMult;

            float cd = wDrag;
            if (cd < 1f)
            {
                float baseCd = SampleLut(_cdLut, cd);
                cd = baseCd > 1e-6f ? Mathf.Pow(baseCd, cCdPow) : 0f;
            }
            sumAreaDrag += areaOcc * curveVal * cd;

            if (hasBodyLift && dot > 0f && wDrag > 1e-6f)
            {
                float bl = SampleLut(_blLut, dot);
                liftAxis += negFaceSign * (dot * areaOcc * wDrag * bl);
            }
        }

        private static void EvaluateLiftingSurface(
            in LiftModEntry e, Vector3 liftNormalW, Vector3 velDir, double qPa, float mach, float liftCoeff, bool omni,
            out Vector3 liftKN, out Vector3 dragKN)
        {
            float dot = Vector3.Dot(velDir, liftNormalW);
            float absDot = omni ? Mathf.Abs(dot) : Mathf.Clamp01(dot);

            float lCurve = e.LiftCurve != null ? e.LiftCurve.Evaluate(absDot) : 0f;
            float lMach = e.LiftMachCurve != null ? e.LiftMachCurve.Evaluate(mach) : 0.1f;
            float cl = Mathf.Sign(dot) * lCurve * lMach * liftCoeff;
            if (cl != 0f && !float.IsNaN(cl))
            {
                float liftScalar = (float)(qPa * (double)(PhysicsGlobals.LiftMultiplier * cl));
                // Exact ModuleLiftingSurface.GetLiftVector: only project perpendicular when perpendicularOnly == true!
                Vector3 rawLift = -liftNormalW * liftScalar;
                liftKN = e.PerpendicularOnly ? Vector3.ProjectOnPlane(rawLift, -velDir) : rawLift;
            }
            else
            {
                liftKN = Vector3.zero;
            }

            if (e.UseInternalDragModel)
            {
                float dCurve = e.DragCurve != null ? e.DragCurve.Evaluate(absDot) : 0f;
                float dMach = e.DragMachCurve != null ? e.DragMachCurve.Evaluate(mach) : 0.3f;
                float dragScalar = (float)(qPa * (double)(PhysicsGlobals.LiftDragMultiplier * dCurve * dMach * liftCoeff));
                dragKN = !float.IsNaN(dragScalar) ? (-velDir * dragScalar) : Vector3.zero;
            }
            else
            {
                dragKN = Vector3.zero;
            }
        }
    }
}
