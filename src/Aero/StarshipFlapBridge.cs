using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using VectorAeroLab.Core;

namespace VectorAeroLab.Aero
{
    /// <summary>
    /// Soft-reflection bridge to ModuleStarshipFlap (zero hard DLL dependency on StarshipFlaps.dll).
    /// Replicates ModuleStarshipFlap.EvaluateAeroForces 1:1 for exact 0..90 deg belly-flop lift,
    /// broadside drag, shifting CoP, 2-branch control authority, and Forward/Aft skydiverTrim solver.
    /// </summary>
    public sealed class StarshipFlapBridge
    {
        private const float AreaToLiftCoeff = 1f / 3.52f;

        public sealed class FlapSnapshot
        {
            public Part Part;
            public PartModule Module;
            public Transform PartTransform;
            public bool IsForward;
            public bool IsMirrored;
            public bool EnablePitch;
            public bool EnableRoll;
            public bool EnableYaw;
            public float MinFold;
            public float MaxFold;
            public float SkydiverTrim;
            public float ControlAuthority;
            public float LiftMult;
            public float DragMult;
            public float AeroStrength;
            public float EffectiveAreaM2;
            public float LiveScale;
            public Vector3 HingeLocalPos;
            public Quaternion HingeNeutralRot;
            public Vector3 ActiveBladeCopLocal;
            public float BaseFoldForEval;
        }

        private Type _tFlap;
        private FieldInfo _fIsFwd, _fIsMirrored, _fMinFold, _fMaxFold, _fSkyTrim, _fAuth;
        private FieldInfo _fLiftMult, _fDragMult, _fAeroStrength, _fEnPitch, _fEnRoll, _fEnYaw, _fEditorPreview;
        private FieldInfo _fActiveArea, _fActiveCop, _fHingePos, _fHingeRot, _fFlapArea, _fBladeCop;
        private MethodInfo _mGetLiveScale;
        private bool _resolved;

        private FloatCurve _liftCurve, _liftMachCurve, _dragCurve, _dragMachCurve;
        private readonly List<FlapSnapshot> _flaps = new List<FlapSnapshot>(8);

        public IReadOnlyList<FlapSnapshot> Flaps => _flaps;
        public bool IsInstalled => _tFlap != null;

        public StarshipFlapBridge()
        {
            ResolveOnce();
            EnsureCurves();
        }

        private void ResolveOnce()
        {
            if (_resolved) return;
            _resolved = true;
            try
            {
                foreach (var la in AssemblyLoader.loadedAssemblies)
                {
                    if (la.assembly == null) continue;
                    Type t = la.assembly.GetType("StarshipFlaps.ModuleStarshipFlap");
                    if (t != null) { _tFlap = t; break; }
                }
                if (_tFlap == null) return;

                const BindingFlags pub = BindingFlags.Public | BindingFlags.Instance;
                const BindingFlags priv = BindingFlags.NonPublic | BindingFlags.Instance;

                _fIsFwd = _tFlap.GetField("isForwardFlap", pub);
                _fIsMirrored = _tFlap.GetField("isMirrored", pub);
                _fMinFold = _tFlap.GetField("minFoldAngle", pub);
                _fMaxFold = _tFlap.GetField("maxFoldAngle", pub);
                _fSkyTrim = _tFlap.GetField("skydiverTrim", pub);
                _fAuth = _tFlap.GetField("controlAuthority", pub);
                _fLiftMult = _tFlap.GetField("liftMultiplier", pub);
                _fDragMult = _tFlap.GetField("dragMultiplier", pub);
                _fAeroStrength = _tFlap.GetField("aeroStrength", pub);
                _fEnPitch = _tFlap.GetField("enablePitch", pub);
                _fEnRoll = _tFlap.GetField("enableRoll", pub);
                _fEnYaw = _tFlap.GetField("enableYaw", pub);
                _fEditorPreview = _tFlap.GetField("editorPreviewFold", pub);
                _fFlapArea = _tFlap.GetField("flapArea", pub);
                _fBladeCop = _tFlap.GetField("bladeCopLocal", pub);

                _fActiveArea = _tFlap.GetField("_activeFlapArea", priv);
                _fActiveCop = _tFlap.GetField("_activeBladeCopLocal", priv);
                _fHingePos = _tFlap.GetField("_hingeLocalPos", priv);
                _fHingeRot = _tFlap.GetField("_hingeNeutralRot", priv);
                _mGetLiveScale = _tFlap.GetMethod("GetLiveLinearScale", priv);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[VectorAeroLab] StarshipFlapBridge resolve warning: " + ex.Message);
                _tFlap = null;
            }
        }

        private void EnsureCurves()
        {
            if (_liftCurve != null) return;
            var curve = PhysicsGlobals.GetLiftingSurfaceCurve("Default");
            if (curve != null)
            {
                _liftCurve = curve.liftCurve;
                _liftMachCurve = curve.liftMachCurve;
                _dragCurve = curve.dragCurve;
                _dragMachCurve = curve.dragMachCurve;
            }
        }

        public void CaptureShipFlaps(List<Part> parts, Vector3 comWorld, CraftBasis basis)
        {
            _flaps.Clear();
            if (_tFlap == null || parts == null) return;

            for (int i = 0; i < parts.Count; i++)
            {
                Part p = parts[i];
                if (p == null || p.Modules == null || p.partTransform == null) continue;
                for (int m = 0; m < p.Modules.Count; m++)
                {
                    PartModule pm = p.Modules[m];
                    if (pm == null || !_tFlap.IsInstanceOfType(pm)) continue;
                    try
                    {
                        float liveScale = _mGetLiveScale != null ? (float)_mGetLiveScale.Invoke(pm, null) : 1f;
                        if (liveScale <= 1e-4f) liveScale = 1f;

                        float area = _fActiveArea != null ? (float)_fActiveArea.GetValue(pm) : 0f;
                        if (area <= 1e-4f && _fFlapArea != null) area = (float)_fFlapArea.GetValue(pm);

                        Vector3 bladeCop = _fActiveCop != null ? (Vector3)_fActiveCop.GetValue(pm) : Vector3.zero;
                        if (bladeCop.sqrMagnitude < 1e-6f && _fBladeCop != null) bladeCop = (Vector3)_fBladeCop.GetValue(pm);

                        Vector3 hingePos = _fHingePos != null ? (Vector3)_fHingePos.GetValue(pm) : new Vector3(-0.18f, 0f, 0f);
                        Quaternion hingeRot = _fHingeRot != null ? (Quaternion)_fHingeRot.GetValue(pm) : Quaternion.identity;

                        float minF = _fMinFold != null ? (float)_fMinFold.GetValue(pm) : 0f;
                        float maxF = _fMaxFold != null ? (float)_fMaxFold.GetValue(pm) : 88f;
                        float skyT = _fSkyTrim != null ? (float)_fSkyTrim.GetValue(pm) : 45f;
                        float auth = _fAuth != null ? (float)_fAuth.GetValue(pm) : 30f;

                        Vector3 approxPos = p.partTransform.TransformPoint((hingePos + bladeCop) * liveScale);
                        float longOff = Vector3.Dot(approxPos - comWorld, basis.Forward);
                        bool cfgFwd = _fIsFwd != null && (bool)_fIsFwd.GetValue(pm);
                        bool isFwd = Mathf.Abs(longOff) > 0.25f ? (longOff > 0f) : cfgFwd;

                        _flaps.Add(new FlapSnapshot
                        {
                            Part = p,
                            Module = pm,
                            PartTransform = p.partTransform,
                            IsForward = isFwd,
                            IsMirrored = _fIsMirrored != null && (bool)_fIsMirrored.GetValue(pm),
                            EnablePitch = _fEnPitch == null || (bool)_fEnPitch.GetValue(pm),
                            EnableRoll = _fEnRoll == null || (bool)_fEnRoll.GetValue(pm),
                            EnableYaw = _fEnYaw == null || (bool)_fEnYaw.GetValue(pm),
                            MinFold = minF,
                            MaxFold = maxF,
                            SkydiverTrim = Mathf.Clamp(skyT, minF, maxF),
                            ControlAuthority = Mathf.Clamp(auth, 0f, 45f),
                            LiftMult = _fLiftMult != null ? (float)_fLiftMult.GetValue(pm) : 1.0f,
                            DragMult = _fDragMult != null ? (float)_fDragMult.GetValue(pm) : 1.15f,
                            AeroStrength = _fAeroStrength != null ? Mathf.Clamp((float)_fAeroStrength.GetValue(pm), 0.25f, 3.0f) : 1.0f,
                            EffectiveAreaM2 = area * liveScale * liveScale,
                            LiveScale = liveScale,
                            HingeLocalPos = hingePos,
                            HingeNeutralRot = hingeRot,
                            ActiveBladeCopLocal = bladeCop,
                            BaseFoldForEval = Mathf.Clamp(skyT, minF, maxF)
                        });
                    }
                    catch { }
                }
            }
        }

        public bool IsStarshipFlapPart(Part p)
        {
            if (_tFlap == null || p == null || p.Modules == null) return false;
            for (int i = 0; i < p.Modules.Count; i++)
                if (p.Modules[i] != null && _tFlap.IsInstanceOfType(p.Modules[i]))
                    return true;
            return false;
        }

        private static float EvaluateNormalCoeff(float mach)
        {
            if (mach <= 0.60f) return 1.28f;
            if (mach <= 1.15f) return 1.28f + 0.37f * ((mach - 0.60f) / 0.55f);
            if (mach <= 3.00f) return 1.65f + 0.13f * ((mach - 1.15f) / 1.85f);
            if (mach <= 10.0f) return 1.78f + 0.06f * ((mach - 3.00f) / 7.00f);
            return 1.84f;
        }

        /// <summary>
        /// Evaluates one flap at a specific fold angle (1:1 parity with upgraded Newtonian + Flat-Plate
        /// ModuleStarshipFlap.EvaluateAeroForces). Returns orthogonal lift/drag forces in kN and world CoP.
        /// </summary>
        public void EvaluateFlap(
            FlapSnapshot f, float foldDeg, Vector3 velDir, double qPa, float mach,
            out Vector3 liftKN, out Vector3 dragKN, out Vector3 copWorld)
        {
            float signedAngle = f.IsMirrored ? foldDeg : -foldDeg;
            Quaternion hingeRot = f.HingeNeutralRot * Quaternion.AngleAxis(signedAngle, Vector3.up);
            Vector3 windwardLocal = f.IsMirrored ? new Vector3(0f, 0f, -1f) : new Vector3(0f, 0f, 1f);
            Vector3 normalWorld = f.PartTransform.TransformDirection(hingeRot * windwardLocal).normalized;

            copWorld = f.PartTransform.TransformPoint((f.HingeLocalPos + hingeRot * f.ActiveBladeCopLocal) * f.LiveScale);

            float dot = Vector3.Dot(velDir, normalWorld);
            float absDot = Mathf.Abs(dot);
            float signDot = dot >= 0f ? 1f : -1f;
            float qKpa = (float)(qPa * 0.001);
            float strength = f.AeroStrength;

            float cn = EvaluateNormalCoeff(mach);
            float pExp = Mathf.Lerp(1.35f, 2.00f, Mathf.Clamp01((mach - 0.80f) / 2.20f));
            float sinPow = absDot > 1e-5f ? Mathf.Pow(absDot, pExp) : 0f;

            float normalMagKN = qKpa * f.EffectiveAreaM2 * cn * sinPow * f.DragMult * strength;
            Vector3 fTotal = -normalWorld * (signDot * normalMagKN)
                             - velDir * (qKpa * f.EffectiveAreaM2 * 0.025f * f.DragMult * strength);

            if (absDot > 1e-4f && absDot < 0.55f && mach < 2.0f)
            {
                float subFactor = 1f - Mathf.Clamp01((mach - 0.60f) / 1.40f);
                float aoaFade = 1f - (absDot / 0.55f);
                float attachedKN = qKpa * f.EffectiveAreaM2 * 0.55f * subFactor * aoaFade * absDot * f.LiftMult * strength;
                Vector3 perpDir = Vector3.ProjectOnPlane(-normalWorld * signDot, velDir);
                if (perpDir.sqrMagnitude > 1e-6f)
                    fTotal += perpDir.normalized * attachedKN;
            }

            float dragProj = Vector3.Dot(fTotal, -velDir);
            dragKN = (!float.IsNaN(dragProj) && dragProj > 0f) ? (-velDir * dragProj) : Vector3.zero;
            liftKN = fTotal - dragKN;
            if (float.IsNaN(liftKN.x) || float.IsNaN(liftKN.y) || float.IsNaN(liftKN.z))
                liftKN = Vector3.zero;
        }

        /// <summary>
        /// Accumulates neutral force/torque and min/max pitch authority across all StarshipFlaps on the craft.
        /// </summary>
        public void AccumulateAllFlaps(
            Vector3 comWorld, Vector3 velDir, Vector3 liftDown, Vector3 sideways,
            double qPa, float mach,
            ref Vector3 totalForceKN, ref Vector3 totalLiftKN, ref Vector3 totalDragKN,
            ref float pitchNeutral, ref float pitchMinDelta, ref float pitchMaxDelta,
            ref float yawTorque, ref float rollTorque,
            float? overrideFwdFold = null, float? overrideAftFold = null)
        {
            for (int i = 0; i < _flaps.Count; i++)
            {
                FlapSnapshot f = _flaps[i];
                float baseFold = f.IsForward
                    ? (overrideFwdFold ?? f.SkydiverTrim)
                    : (overrideAftFold ?? f.SkydiverTrim);
                baseFold = Mathf.Clamp(baseFold, f.MinFold, f.MaxFold);

                EvaluateFlap(f, baseFold, velDir, qPa, mach, out Vector3 lMid, out Vector3 dMid, out Vector3 copMid);
                Vector3 fMid = lMid + dMid;
                totalForceKN += fMid;
                totalLiftKN += lMid;
                totalDragKN += dMid;

                Vector3 tauMid = -Vector3.Cross(copMid - comWorld, fMid);
                float pMid = Vector3.Dot(tauMid, sideways);
                pitchNeutral += pMid;
                yawTorque += Vector3.Dot(tauMid, liftDown);
                rollTorque += Vector3.Dot(tauMid, velDir);

                if (f.EnablePitch && f.ControlAuthority > 0.1f)
                {
                    float fMin = Mathf.Clamp(baseFold - f.ControlAuthority, f.MinFold, f.MaxFold);
                    float fMax = Mathf.Clamp(baseFold + f.ControlAuthority, f.MinFold, f.MaxFold);

                    EvaluateFlap(f, fMin, velDir, qPa, mach, out Vector3 l0, out Vector3 d0, out Vector3 cop0);
                    float p0 = Vector3.Dot(-Vector3.Cross(cop0 - comWorld, l0 + d0), sideways);

                    EvaluateFlap(f, fMax, velDir, qPa, mach, out Vector3 l1, out Vector3 d1, out Vector3 cop1);
                    float p1 = Vector3.Dot(-Vector3.Cross(cop1 - comWorld, l1 + d1), sideways);

                    float lo = Mathf.Min(pMid, Mathf.Min(p0, p1)) - pMid;
                    float hi = Mathf.Max(pMid, Mathf.Max(p0, p1)) - pMid;
                    pitchMinDelta += lo;
                    pitchMaxDelta += hi;
                }
            }
        }

        /// <summary>
        /// Computes balanced Forward & Aft skydiverTrim fold angles that zero out body+flap pitch torque
        /// at the selected AoA/Mach while maximizing symmetric authority headroom!
        /// </summary>
        public bool SolveOptimalSkydiverTrim(
            float bodyOnlyPitchTorqueKNm,
            Vector3 comWorld, Vector3 velDir, Vector3 liftDown, Vector3 sideways,
            double qPa, float mach,
            out float bestFwdDeg, out float bestAftDeg)
        {
            bestFwdDeg = 45f;
            bestAftDeg = 45f;

            bool hasFwd = false, hasAft = false;
            for (int i = 0; i < _flaps.Count; i++)
            {
                if (_flaps[i].IsForward) hasFwd = true;
                else hasAft = true;
            }
            if (!hasFwd || !hasAft || qPa < 1.0) return false;

            float bestScore = float.MaxValue;
            // Fast 1D paired sweep centered around 45 deg nominal skydiver fold (fwd = 45 + d, aft = 45 - d)
            // plus wide sweep if heavily imbalanced.
            for (float fwd = 12f; fwd <= 78f; fwd += 3f)
            {
                for (float aft = 12f; aft <= 78f; aft += 3f)
                {
                    Vector3 tf = Vector3.zero, tl = Vector3.zero, td = Vector3.zero;
                    float pn = bodyOnlyPitchTorqueKNm, pMin = 0f, pMax = 0f, yt = 0f, rt = 0f;
                    AccumulateAllFlaps(comWorld, velDir, liftDown, sideways, qPa, mach,
                        ref tf, ref tl, ref td, ref pn, ref pMin, ref pMax, ref yt, ref rt, fwd, aft);

                    float err = Mathf.Abs(pn);
                    // Prefer angles near 45 deg so both fold & extend directions preserve high authority
                    float centerPenalty = (Mathf.Abs(fwd - 45f) + Mathf.Abs(aft - 45f)) * 0.015f;
                    float score = err + centerPenalty * Mathf.Max(1f, Mathf.Abs(bodyOnlyPitchTorqueKNm) * 0.05f);
                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestFwdDeg = fwd;
                        bestAftDeg = aft;
                    }
                }
            }
            return true;
        }

        /// <summary>
        /// Writes recommended Forward/Aft skydiverTrim & editorPreviewFold directly onto the vessel's
        /// ModuleStarshipFlap parts in the VAB/SPH (1-click Apply Trim!).
        /// </summary>
        public void ApplyTrimToEditorParts(float fwdDeg, float aftDeg)
        {
            if (_fSkyTrim == null) return;
            for (int i = 0; i < _flaps.Count; i++)
            {
                var f = _flaps[i];
                if (f.Module == null) continue;
                float target = Mathf.Clamp(f.IsForward ? fwdDeg : aftDeg, f.MinFold, f.MaxFold);
                try
                {
                    _fSkyTrim.SetValue(f.Module, target);
                    _fEditorPreview?.SetValue(f.Module, target);
                    f.SkydiverTrim = target;
                }
                catch { }
            }
        }
    }
}
