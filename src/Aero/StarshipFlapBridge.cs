using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using VectorAeroLab.Core;

namespace VectorAeroLab.Aero
{
    /// <summary>
    /// Soft-reflection bridge to both ModuleStarshipFlap and dual-axis ModuleStarshipWingFlap
    /// (zero hard DLL dependency on StarshipFlaps.dll).
    /// Replicates ModuleStarshipFlap.EvaluateAeroForces and ModuleStarshipWingFlap.EvaluateHybridSurface 1:1
    /// for exact -15..+90 deg glide, feather, and belly-flop lift, drag, shifting CoP, dual-axis pitch
    /// authority (wing fold + recessed elevon), and Forward/Aft skydiverTrim solving.
    /// </summary>
    public sealed class StarshipFlapBridge
    {
        // ModuleStarshipWingFlap flight mode constants
        private const int WingModeAscent = 0;
        private const int WingModeGlide = 1;
        private const int WingModeFeather = 2;
        private const int WingModeSkydiver = 3;
        private const int WingModeFlip = 4;
        private const int WingModeFolded = 5;
        private const int WingModeManual = 6;

        public sealed class FlapSnapshot
        {
            public Part Part;
            public PartModule Module;
            public Transform PartTransform;
            public bool IsHybridWing;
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

            // Dual-axis ModuleStarshipWingFlap extras
            public int FlightMode;
            public float AscentFold;
            public float GlideFold;
            public float FeatherFold;
            public float ManualFold;
            public float ManualElevon;
            public float EffectiveElevonAreaM2;
            public float AspectRatio;
            public Vector3 ElevonPivotRelHinge;
            public Quaternion ElevonNeutralRot;
            public Vector3 ElevonCopInPivot;
            public float MaxElevonAngle;
            public float ElevonAuthority;
            public int SkydiverElevonMode;
            public bool DeployElevon;
            public float DeployElevonAngle;
            public bool ElevonPitch;
            public bool ElevonRoll;
            public bool ElevonYaw;
        }

        // Reflection cache: ModuleStarshipFlap
        private Type _tFlap;
        private FieldInfo _fIsFwd, _fIsMirrored, _fMinFold, _fMaxFold, _fSkyTrim, _fAuth;
        private FieldInfo _fLiftMult, _fDragMult, _fAeroStrength, _fEnPitch, _fEnRoll, _fEnYaw, _fEditorPreview;
        private FieldInfo _fActiveArea, _fActiveCop, _fHingePos, _fHingeRot, _fFlapArea, _fBladeCop, _fFlightMode, _fAscentFold, _fManualFold;
        private MethodInfo _mGetLiveScale;

        // Reflection cache: ModuleStarshipWingFlap
        private Type _tWing;
        private FieldInfo _wIsFwd, _wIsMirrored, _wMinFold, _wMaxFold, _wSkyTrim, _wAuth;
        private FieldInfo _wLiftMult, _wDragMult, _wAeroStrength, _wEnPitch, _wEnRoll, _wEnYaw, _wEditorPreview;
        private FieldInfo _wFlightMode, _wAscentFold, _wGlideFold, _wFeatherFold, _wManualFold, _wManualElevon;
        private FieldInfo _wMaxElevon, _wElevAuth, _wSkyElevMode, _wDeployElev, _wDeployAngle;
        private FieldInfo _wEvPitch, _wEvRoll, _wEvYaw;
        private FieldInfo _wActiveWingArea, _wActiveElevArea, _wActiveAspect, _wActiveWingCop;
        private FieldInfo _wElevPivRel, _wElevNeutralRot, _wElevCopInPiv, _wHingePos, _wFlapArea;
        private MethodInfo _wGetLiveScale;

        private bool _resolved;
        private readonly List<FlapSnapshot> _flaps = new List<FlapSnapshot>(12);

        public IReadOnlyList<FlapSnapshot> Flaps => _flaps;
        public bool IsInstalled => _tFlap != null || _tWing != null;

        public StarshipFlapBridge()
        {
            ResolveOnce();
        }

        private void ResolveOnce()
        {
            if (_resolved) return;
            _resolved = true;
            try
            {
                Assembly sfAsm = null;
                foreach (var la in AssemblyLoader.loadedAssemblies)
                {
                    if (la.assembly == null) continue;
                    Type tf = la.assembly.GetType("StarshipFlaps.ModuleStarshipFlap");
                    if (tf != null) { sfAsm = la.assembly; _tFlap = tf; break; }
                }
                if (sfAsm == null) return;

                const BindingFlags pub = BindingFlags.Public | BindingFlags.Instance;
                const BindingFlags priv = BindingFlags.NonPublic | BindingFlags.Instance;

                if (_tFlap != null)
                {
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
                    _fFlightMode = _tFlap.GetField("flightMode", pub);
                    _fAscentFold = _tFlap.GetField("ascentFoldAngle", pub);
                    _fManualFold = _tFlap.GetField("manualFoldAngle", pub);

                    _fActiveArea = _tFlap.GetField("_activeFlapArea", priv);
                    _fActiveCop = _tFlap.GetField("_activeBladeCopLocal", priv);
                    _fHingePos = _tFlap.GetField("_hingeLocalPos", priv);
                    _fHingeRot = _tFlap.GetField("_hingeNeutralRot", priv);
                    _mGetLiveScale = _tFlap.GetMethod("GetLiveLinearScale", priv);
                }

                _tWing = sfAsm.GetType("StarshipFlaps.ModuleStarshipWingFlap");
                if (_tWing != null)
                {
                    _wIsFwd = _tWing.GetField("isForwardFlap", pub);
                    _wIsMirrored = _tWing.GetField("isMirrored", pub);
                    _wMinFold = _tWing.GetField("minFoldAngle", pub);
                    _wMaxFold = _tWing.GetField("maxFoldAngle", pub);
                    _wSkyTrim = _tWing.GetField("skydiverTrim", pub);
                    _wAuth = _tWing.GetField("controlAuthority", pub);
                    _wLiftMult = _tWing.GetField("liftMultiplier", pub);
                    _wDragMult = _tWing.GetField("dragMultiplier", pub);
                    _wAeroStrength = _tWing.GetField("aeroStrength", pub);
                    _wEnPitch = _tWing.GetField("enablePitch", pub);
                    _wEnRoll = _tWing.GetField("enableRoll", pub);
                    _wEnYaw = _tWing.GetField("enableYaw", pub);
                    _wEditorPreview = _tWing.GetField("editorPreviewFold", pub);
                    _wFlapArea = _tWing.GetField("flapArea", pub);

                    _wFlightMode = _tWing.GetField("flightMode", pub);
                    _wAscentFold = _tWing.GetField("ascentFoldAngle", pub);
                    _wGlideFold = _tWing.GetField("glideFoldAngle", pub);
                    _wFeatherFold = _tWing.GetField("featherFoldAngle", pub);
                    _wManualFold = _tWing.GetField("manualFoldAngle", pub);
                    _wManualElevon = _tWing.GetField("manualElevonAngle", pub);
                    _wMaxElevon = _tWing.GetField("maxElevonAngle", pub);
                    _wElevAuth = _tWing.GetField("elevonAuthority", pub);
                    _wSkyElevMode = _tWing.GetField("skydiverElevonMode", pub);
                    _wDeployElev = _tWing.GetField("deployElevon", pub);
                    _wDeployAngle = _tWing.GetField("deployElevonAngle", pub);
                    _wEvPitch = _tWing.GetField("elevonPitch", pub);
                    _wEvRoll = _tWing.GetField("elevonRoll", pub);
                    _wEvYaw = _tWing.GetField("elevonYaw", pub);

                    _wActiveWingArea = _tWing.GetField("_activeWingArea", priv);
                    _wActiveElevArea = _tWing.GetField("_activeElevonArea", priv);
                    _wActiveAspect = _tWing.GetField("_activeAspectRatio", priv);
                    _wActiveWingCop = _tWing.GetField("_activeWingCopLocal", priv);
                    _wElevPivRel = _tWing.GetField("_activeElevonPivotRelHinge", priv);
                    _wElevNeutralRot = _tWing.GetField("_activeElevonNeutralRot", priv);
                    _wElevCopInPiv = _tWing.GetField("_activeElevonCopInPivot", priv);
                    _wHingePos = _tWing.GetField("_hingeLocalPos", priv);
                    _wGetLiveScale = _tWing.GetMethod("GetLiveLinearScale", priv);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[VectorAeroLab] StarshipFlapBridge resolve warning: " + ex.Message);
                _tFlap = null;
                _tWing = null;
            }
        }

        public void CaptureShipFlaps(List<Part> parts, Vector3 comWorld, CraftBasis basis)
        {
            _flaps.Clear();
            if (!IsInstalled || parts == null) return;

            for (int i = 0; i < parts.Count; i++)
            {
                Part p = parts[i];
                if (p == null || p.Modules == null || p.partTransform == null) continue;
                for (int m = 0; m < p.Modules.Count; m++)
                {
                    PartModule pm = p.Modules[m];
                    if (pm == null) continue;

                    if (_tFlap != null && _tFlap.IsInstanceOfType(pm))
                    {
                        CaptureClassicFlap(p, pm, comWorld, basis);
                    }
                    else if (_tWing != null && _tWing.IsInstanceOfType(pm))
                    {
                        CaptureHybridWing(p, pm, comWorld, basis);
                    }
                }
            }
        }

        private void CaptureClassicFlap(Part p, PartModule pm, Vector3 comWorld, CraftBasis basis)
        {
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
                float skyT = _fSkyTrim != null ? (float)_fSkyTrim.GetValue(pm) : 40f;
                float auth = _fAuth != null ? (float)_fAuth.GetValue(pm) : 42f;

                Vector3 approxPos = p.partTransform.TransformPoint((hingePos + bladeCop) * liveScale);
                float longOff = Vector3.Dot(approxPos - comWorld, basis.Forward);
                bool cfgFwd = _fIsFwd != null && (bool)_fIsFwd.GetValue(pm);
                bool isFwd = Mathf.Abs(longOff) > 0.25f ? (longOff > 0f) : cfgFwd;

                _flaps.Add(new FlapSnapshot
                {
                    Part = p,
                    Module = pm,
                    PartTransform = p.partTransform,
                    IsHybridWing = false,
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
                    BaseFoldForEval = Mathf.Clamp(skyT, minF, maxF),
                    FlightMode = _fFlightMode != null ? (int)_fFlightMode.GetValue(pm) : 1,
                    AscentFold = _fAscentFold != null ? (float)_fAscentFold.GetValue(pm) : 0f,
                    ManualFold = _fManualFold != null ? (float)_fManualFold.GetValue(pm) : 45f
                });
            }
            catch { }
        }

        private void CaptureHybridWing(Part p, PartModule pm, Vector3 comWorld, CraftBasis basis)
        {
            try
            {
                float liveScale = _wGetLiveScale != null ? (float)_wGetLiveScale.Invoke(pm, null) : 1f;
                if (liveScale <= 1e-4f) liveScale = 1f;
                float s2 = liveScale * liveScale;

                float wingArea = _wActiveWingArea != null ? (float)_wActiveWingArea.GetValue(pm) : 0f;
                float elevArea = _wActiveElevArea != null ? (float)_wActiveElevArea.GetValue(pm) : 0f;
                if (wingArea <= 1e-4f && _wFlapArea != null)
                {
                    float tot = (float)_wFlapArea.GetValue(pm);
                    wingArea = tot * 0.80f;
                    elevArea = tot * 0.20f;
                }

                Vector3 wingCop = _wActiveWingCop != null ? (Vector3)_wActiveWingCop.GetValue(pm) : new Vector3(-1.35f, -0.76f, 0f);
                Vector3 hingePos = _wHingePos != null ? (Vector3)_wHingePos.GetValue(pm) : new Vector3(-0.22f, 0f, 0f);
                Vector3 elevPiv = _wElevPivRel != null ? (Vector3)_wElevPivRel.GetValue(pm) : new Vector3(-1.99f, -2.345f, 0f);
                Quaternion elevNeutral = _wElevNeutralRot != null ? (Quaternion)_wElevNeutralRot.GetValue(pm) : Quaternion.identity;
                Vector3 elevCop = _wElevCopInPiv != null ? (Vector3)_wElevCopInPiv.GetValue(pm) : new Vector3(0f, -0.44f, 0f);
                float ar = _wActiveAspect != null ? (float)_wActiveAspect.GetValue(pm) : 2.8f;

                float minF = _wMinFold != null ? (float)_wMinFold.GetValue(pm) : 0f;
                float maxF = _wMaxFold != null ? (float)_wMaxFold.GetValue(pm) : 88f;
                float skyT = _wSkyTrim != null ? (float)_wSkyTrim.GetValue(pm) : 40f;
                float auth = _wAuth != null ? (float)_wAuth.GetValue(pm) : 40f;
                int mode = _wFlightMode != null ? (int)_wFlightMode.GetValue(pm) : WingModeGlide;
                float ascF = _wAscentFold != null ? (float)_wAscentFold.GetValue(pm) : 0f;
                float gldF = _wGlideFold != null ? (float)_wGlideFold.GetValue(pm) : 0f;
                float fthF = _wFeatherFold != null ? (float)_wFeatherFold.GetValue(pm) : 65f;
                float manF = _wManualFold != null ? (float)_wManualFold.GetValue(pm) : 0f;
                float manE = _wManualElevon != null ? (float)_wManualElevon.GetValue(pm) : 0f;
                float maxE = _wMaxElevon != null ? (float)_wMaxElevon.GetValue(pm) : 35f;
                float evAuth = _wElevAuth != null ? (float)_wElevAuth.GetValue(pm) : 28f;

                Vector3 approxPos = p.partTransform.TransformPoint((hingePos + wingCop) * liveScale);
                float longOff = Vector3.Dot(approxPos - comWorld, basis.Forward);
                bool cfgFwd = _wIsFwd != null && (bool)_wIsFwd.GetValue(pm);
                bool isFwd = Mathf.Abs(longOff) > 0.25f ? (longOff > 0f) : cfgFwd;

                float baseFold = GetHybridWingNominalFold(mode, ascF, gldF, fthF, skyT, manF, minF, maxF);

                _flaps.Add(new FlapSnapshot
                {
                    Part = p,
                    Module = pm,
                    PartTransform = p.partTransform,
                    IsHybridWing = true,
                    IsForward = isFwd,
                    IsMirrored = _wIsMirrored != null && (bool)_wIsMirrored.GetValue(pm),
                    EnablePitch = _wEnPitch == null || (bool)_wEnPitch.GetValue(pm),
                    EnableRoll = _wEnRoll == null || (bool)_wEnRoll.GetValue(pm),
                    EnableYaw = _wEnYaw == null || (bool)_wEnYaw.GetValue(pm),
                    MinFold = minF,
                    MaxFold = maxF,
                    SkydiverTrim = Mathf.Clamp(skyT, minF, maxF),
                    ControlAuthority = Mathf.Clamp(auth, 0f, 45f),
                    LiftMult = _wLiftMult != null ? (float)_wLiftMult.GetValue(pm) : 1.0f,
                    DragMult = _wDragMult != null ? (float)_wDragMult.GetValue(pm) : 1.10f,
                    AeroStrength = _wAeroStrength != null ? Mathf.Clamp((float)_wAeroStrength.GetValue(pm), 0.25f, 3.0f) : 1.0f,
                    EffectiveAreaM2 = wingArea * s2,
                    EffectiveElevonAreaM2 = elevArea * s2,
                    AspectRatio = Mathf.Max(1.2f, ar),
                    LiveScale = liveScale,
                    HingeLocalPos = hingePos,
                    HingeNeutralRot = Quaternion.identity,
                    ActiveBladeCopLocal = wingCop,
                    BaseFoldForEval = baseFold,

                    FlightMode = mode,
                    AscentFold = ascF,
                    GlideFold = gldF,
                    FeatherFold = fthF,
                    ManualFold = manF,
                    ManualElevon = manE,
                    ElevonPivotRelHinge = elevPiv,
                    ElevonNeutralRot = elevNeutral,
                    ElevonCopInPivot = elevCop,
                    MaxElevonAngle = maxE,
                    ElevonAuthority = Mathf.Clamp(evAuth, 0f, maxE),
                    SkydiverElevonMode = _wSkyElevMode != null ? (int)_wSkyElevMode.GetValue(pm) : 0,
                    DeployElevon = _wDeployElev != null && (bool)_wDeployElev.GetValue(pm),
                    DeployElevonAngle = _wDeployAngle != null ? (float)_wDeployAngle.GetValue(pm) : -16f,
                    ElevonPitch = _wEvPitch == null || (bool)_wEvPitch.GetValue(pm),
                    ElevonRoll = _wEvRoll == null || (bool)_wEvRoll.GetValue(pm),
                    ElevonYaw = _wEvYaw != null && (bool)_wEvYaw.GetValue(pm)
                });
            }
            catch { }
        }

        private static float GetHybridWingNominalFold(int mode, float asc, float gld, float fth, float sky, float man, float minF, float maxF)
        {
            switch (mode)
            {
                case WingModeAscent: return Mathf.Clamp(asc, minF, maxF);
                case WingModeGlide: return Mathf.Clamp(gld, minF, maxF);
                case WingModeFeather: return Mathf.Clamp(fth, minF, maxF);
                case WingModeFolded: return maxF;
                case WingModeManual: return Mathf.Clamp(man, minF, maxF);
                default: return Mathf.Clamp(sky, minF, maxF);
            }
        }

        private static float GetHybridWingNominalElevon(FlapSnapshot f)
        {
            if (f.FlightMode == WingModeManual) return Mathf.Clamp(f.ManualElevon, -f.MaxElevonAngle, f.MaxElevonAngle);
            if ((f.FlightMode == WingModeGlide || f.FlightMode == WingModeFeather) && f.DeployElevon)
                return Mathf.Clamp(f.DeployElevonAngle, -f.MaxElevonAngle, f.MaxElevonAngle);
            return 0f;
        }

        public bool IsStarshipFlapPart(Part p)
        {
            if (!IsInstalled || p == null || p.Modules == null) return false;
            for (int i = 0; i < p.Modules.Count; i++)
            {
                PartModule pm = p.Modules[i];
                if (pm == null) continue;
                if ((_tFlap != null && _tFlap.IsInstanceOfType(pm)) ||
                    (_tWing != null && _tWing.IsInstanceOfType(pm)))
                    return true;
            }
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

        private static void EvaluateHybridSurface(
            Vector3 normalWorld, Vector3 velDir, float qKpa, float mach,
            float areaM2, float aspectRatio, float liftMult, float dragMult, float strength,
            out Vector3 liftKN, out Vector3 dragKN)
        {
            float windwardDot = Vector3.Dot(velDir, normalWorld);
            float absSin = Mathf.Abs(windwardDot);
            float signDot = windwardDot >= 0f ? 1f : -1f;

            float aoaRad = Mathf.Asin(Mathf.Clamp01(absSin));
            float stallT = Mathf.Clamp01((aoaRad - 0.297f) / (0.733f - 0.297f));
            float stallEnv = 0.5f * (1f + Mathf.Cos(stallT * Mathf.PI));
            float machAttach = 1f - Mathf.Clamp01((mach - 2.50f) / 2.50f);
            float wAttach = stallEnv * machAttach;
            float wNewton = 1f - wAttach;

            Vector3 fTotal = Vector3.zero;
            if (wAttach > 1e-4f)
            {
                float clSlope;
                if (mach <= 0.85f) clSlope = 4.90f;
                else if (mach <= 1.15f) clSlope = 4.90f + 0.45f * Mathf.Sin(((mach - 0.85f) / 0.30f) * Mathf.PI);
                else clSlope = Mathf.Min(4.90f, 4.00f / Mathf.Sqrt(Mathf.Max(0.45f, mach * mach - 0.55f)));

                float arFactor = aspectRatio / (aspectRatio + 1.85f);
                float clMag = clSlope * arFactor * aoaRad * liftMult;
                float cdInduced = (clMag * clMag) / (Mathf.PI * Mathf.Max(1.2f, aspectRatio) * 0.80f);
                float transonicWave = 0.032f * Mathf.Exp(-((mach - 1.05f) * (mach - 1.05f)) / 0.048f);
                float cdAttach = (0.016f + transonicWave + cdInduced) * dragMult;

                Vector3 liftDir = Vector3.ProjectOnPlane(-normalWorld * signDot, velDir);
                if (liftDir.sqrMagnitude > 1e-6f && clMag > 1e-5f)
                    fTotal += liftDir.normalized * (qKpa * areaM2 * clMag * wAttach * strength);
                fTotal -= velDir * (qKpa * areaM2 * cdAttach * wAttach * strength);
            }

            if (wNewton > 1e-4f)
            {
                float cn = EvaluateNormalCoeff(mach);
                float pExp = Mathf.Lerp(1.35f, 2.00f, Mathf.Clamp01((mach - 0.80f) / 2.20f));
                float sinPow = absSin > 1e-5f ? Mathf.Pow(absSin, pExp) : 0f;
                float normalMagKN = qKpa * areaM2 * cn * sinPow * dragMult * wNewton * strength;
                fTotal += -normalWorld * (signDot * normalMagKN);
                fTotal -= velDir * (qKpa * areaM2 * 0.022f * dragMult * wNewton * strength);
            }

            float dragProj = Vector3.Dot(fTotal, -velDir);
            dragKN = (!float.IsNaN(dragProj) && dragProj > 0f) ? (-velDir * dragProj) : Vector3.zero;
            liftKN = fTotal - dragKN;
            if (float.IsNaN(liftKN.x) || float.IsNaN(liftKN.y) || float.IsNaN(liftKN.z))
                liftKN = Vector3.zero;
        }

        private void EvaluateHybridPanels(
            FlapSnapshot f, float foldDeg, float elevonDeg, Vector3 velDir, double qPa, float mach,
            out Vector3 liftW, out Vector3 dragW, out Vector3 copW,
            out Vector3 liftE, out Vector3 dragE, out Vector3 copE)
        {
            float qKpa = (float)(qPa * 0.001);
            float signedFold = f.IsMirrored ? foldDeg : -foldDeg;
            float signedElev = f.IsMirrored ? -elevonDeg : elevonDeg;
            Quaternion hingeRot = Quaternion.AngleAxis(signedFold, Vector3.up);
            Quaternion elevRot = f.ElevonNeutralRot * Quaternion.AngleAxis(signedElev, Vector3.right);
            Vector3 windwardLocal = f.IsMirrored ? new Vector3(0f, 0f, -1f) : new Vector3(0f, 0f, 1f);

            // Main wing panel
            Vector3 normalW = f.PartTransform.TransformDirection(hingeRot * windwardLocal).normalized;
            copW = f.PartTransform.TransformPoint((f.HingeLocalPos + hingeRot * f.ActiveBladeCopLocal) * f.LiveScale);
            EvaluateHybridSurface(normalW, velDir, qKpa, mach, f.EffectiveAreaM2, f.AspectRatio, f.LiftMult, f.DragMult, f.AeroStrength, out liftW, out dragW);

            // Recessed elevon panel
            Vector3 normalE = f.PartTransform.TransformDirection(hingeRot * elevRot * windwardLocal).normalized;
            copE = f.PartTransform.TransformPoint((f.HingeLocalPos + hingeRot * (f.ElevonPivotRelHinge + elevRot * f.ElevonCopInPivot)) * f.LiveScale);
            EvaluateHybridSurface(normalE, velDir, qKpa, mach, f.EffectiveElevonAreaM2, 3.8f, f.LiftMult, f.DragMult, f.AeroStrength, out liftE, out dragE);
        }

        /// <summary>
        /// Evaluates one flap or hybrid wing at a specific fold angle (1:1 parity with ModuleStarshipFlap
        /// and ModuleStarshipWingFlap). Returns orthogonal lift/drag forces in kN and world CoP.
        /// </summary>
        public void EvaluateFlap(
            FlapSnapshot f, float foldDeg, Vector3 velDir, double qPa, float mach,
            out Vector3 liftKN, out Vector3 dragKN, out Vector3 copWorld)
        {
            if (f.IsHybridWing)
            {
                float elevDeg = GetHybridWingNominalElevon(f);
                EvaluateHybridPanels(f, foldDeg, elevDeg, velDir, qPa, mach,
                    out Vector3 lw, out Vector3 dw, out Vector3 cw,
                    out Vector3 le, out Vector3 de, out Vector3 ce);
                liftKN = lw + le;
                dragKN = dw + de;
                float mw = (lw + dw).magnitude;
                float me = (le + de).magnitude;
                float tot = mw + me;
                copWorld = tot > 1e-5f ? ((cw * mw + ce * me) / tot) : cw;
                return;
            }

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
        /// Accumulates neutral force/torque and min/max pitch authority across all StarshipFlaps and Hybrid Wings.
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
                if (f.IsHybridWing)
                {
                    AccumulateHybridWing(f, comWorld, velDir, liftDown, sideways, qPa, mach,
                        ref totalForceKN, ref totalLiftKN, ref totalDragKN,
                        ref pitchNeutral, ref pitchMinDelta, ref pitchMaxDelta,
                        ref yawTorque, ref rollTorque, overrideFwdFold, overrideAftFold);
                    continue;
                }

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

                    pitchMinDelta += Mathf.Min(pMid, Mathf.Min(p0, p1)) - pMid;
                    pitchMaxDelta += Mathf.Max(pMid, Mathf.Max(p0, p1)) - pMid;
                }
            }
        }

        private void AccumulateHybridWing(
            FlapSnapshot f,
            Vector3 comWorld, Vector3 velDir, Vector3 liftDown, Vector3 sideways,
            double qPa, float mach,
            ref Vector3 totalForceKN, ref Vector3 totalLiftKN, ref Vector3 totalDragKN,
            ref float pitchNeutral, ref float pitchMinDelta, ref float pitchMaxDelta,
            ref float yawTorque, ref float rollTorque,
            float? overrideFwdFold, float? overrideAftFold)
        {
            bool hasOverride = overrideFwdFold.HasValue || overrideAftFold.HasValue;
            float baseFold = hasOverride
                ? (f.IsForward ? (overrideFwdFold ?? f.SkydiverTrim) : (overrideAftFold ?? f.SkydiverTrim))
                : f.BaseFoldForEval;
            baseFold = Mathf.Clamp(baseFold, f.MinFold, f.MaxFold);

            float baseElev = hasOverride ? 0f : GetHybridWingNominalElevon(f);

            EvaluateHybridPanels(f, baseFold, baseElev, velDir, qPa, mach,
                out Vector3 lw0, out Vector3 dw0, out Vector3 cw0,
                out Vector3 le0, out Vector3 de0, out Vector3 ce0);

            Vector3 fw0 = lw0 + dw0;
            Vector3 fe0 = le0 + de0;
            totalForceKN += fw0 + fe0;
            totalLiftKN += lw0 + le0;
            totalDragKN += dw0 + de0;

            Vector3 tauW0 = -Vector3.Cross(cw0 - comWorld, fw0);
            Vector3 tauE0 = -Vector3.Cross(ce0 - comWorld, fe0);
            Vector3 tauMid = tauW0 + tauE0;
            float pMid = Vector3.Dot(tauMid, sideways);
            pitchNeutral += pMid;
            yawTorque += Vector3.Dot(tauMid, liftDown);
            rollTorque += Vector3.Dot(tauMid, velDir);

            // Pitch authority from Axis 1 (Main Wing Fold — active in Skydiver mode or trim solve)
            bool wingPitchActive = (hasOverride || f.FlightMode == WingModeSkydiver) && f.EnablePitch && f.ControlAuthority > 0.1f;
            if (wingPitchActive)
            {
                float fMin = Mathf.Clamp(baseFold - f.ControlAuthority, f.MinFold, f.MaxFold);
                float fMax = Mathf.Clamp(baseFold + f.ControlAuthority, f.MinFold, f.MaxFold);

                EvaluateHybridPanels(f, fMin, baseElev, velDir, qPa, mach,
                    out Vector3 lwA, out Vector3 dwA, out Vector3 cwA,
                    out Vector3 leA, out Vector3 deA, out Vector3 ceA);
                float pA = Vector3.Dot(-Vector3.Cross(cwA - comWorld, lwA + dwA) - Vector3.Cross(ceA - comWorld, leA + deA), sideways);

                EvaluateHybridPanels(f, fMax, baseElev, velDir, qPa, mach,
                    out Vector3 lwB, out Vector3 dwB, out Vector3 cwB,
                    out Vector3 leB, out Vector3 deB, out Vector3 ceB);
                float pB = Vector3.Dot(-Vector3.Cross(cwB - comWorld, lwB + dwB) - Vector3.Cross(ceB - comWorld, leB + deB), sideways);

                pitchMinDelta += Mathf.Min(pMid, Mathf.Min(pA, pB)) - pMid;
                pitchMaxDelta += Mathf.Max(pMid, Mathf.Max(pA, pB)) - pMid;
            }

            // Pitch authority from Axis 2 (Recessed Elevon — active in Glide, Feather, Flip, or Skydiver Assist/Full)
            float activeElevAuth = 0f;
            if (!hasOverride && f.ElevonPitch && f.ElevonAuthority > 0.1f)
            {
                if (f.FlightMode == WingModeGlide || f.FlightMode == WingModeFeather || f.FlightMode == WingModeFlip)
                    activeElevAuth = f.ElevonAuthority;
                else if (f.FlightMode == WingModeSkydiver && f.SkydiverElevonMode == 1)
                    activeElevAuth = f.ElevonAuthority * 0.50f;
                else if (f.FlightMode == WingModeSkydiver && f.SkydiverElevonMode == 2)
                    activeElevAuth = f.ElevonAuthority;
            }

            if (activeElevAuth > 0.1f)
            {
                float pE0 = Vector3.Dot(tauE0, sideways);
                float eMin = Mathf.Clamp(baseElev - activeElevAuth, -f.MaxElevonAngle, f.MaxElevonAngle);
                float eMax = Mathf.Clamp(baseElev + activeElevAuth, -f.MaxElevonAngle, f.MaxElevonAngle);

                EvaluateHybridPanels(f, baseFold, eMin, velDir, qPa, mach,
                    out _, out _, out _, out Vector3 leA, out Vector3 deA, out Vector3 ceA);
                float pEA = Vector3.Dot(-Vector3.Cross(ceA - comWorld, leA + deA), sideways);

                EvaluateHybridPanels(f, baseFold, eMax, velDir, qPa, mach,
                    out _, out _, out _, out Vector3 leB, out Vector3 deB, out Vector3 ceB);
                float pEB = Vector3.Dot(-Vector3.Cross(ceB - comWorld, leB + deB), sideways);

                pitchMinDelta += Mathf.Min(pE0, Mathf.Min(pEA, pEB)) - pE0;
                pitchMaxDelta += Mathf.Max(pE0, Mathf.Max(pEA, pEB)) - pE0;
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
            for (float fwd = 12f; fwd <= 78f; fwd += 3f)
            {
                for (float aft = 12f; aft <= 78f; aft += 3f)
                {
                    Vector3 tf = Vector3.zero, tl = Vector3.zero, td = Vector3.zero;
                    float pn = bodyOnlyPitchTorqueKNm, pMin = 0f, pMax = 0f, yt = 0f, rt = 0f;
                    AccumulateAllFlaps(comWorld, velDir, liftDown, sideways, qPa, mach,
                        ref tf, ref tl, ref td, ref pn, ref pMin, ref pMax, ref yt, ref rt, fwd, aft);

                    float err = Mathf.Abs(pn);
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
        /// ModuleStarshipFlap and ModuleStarshipWingFlap parts in the VAB/SPH (1-click Apply Trim!).
        /// </summary>
        public void ApplyTrimToEditorParts(float fwdDeg, float aftDeg)
        {
            for (int i = 0; i < _flaps.Count; i++)
            {
                var f = _flaps[i];
                if (f.Module == null) continue;
                float target = Mathf.Clamp(f.IsForward ? fwdDeg : aftDeg, f.MinFold, f.MaxFold);
                try
                {
                    if (f.IsHybridWing)
                    {
                        _wSkyTrim?.SetValue(f.Module, target);
                        _wEditorPreview?.SetValue(f.Module, target);
                    }
                    else
                    {
                        _fSkyTrim?.SetValue(f.Module, target);
                        _fEditorPreview?.SetValue(f.Module, target);
                    }
                    f.SkydiverTrim = target;
                    f.BaseFoldForEval = target;
                }
                catch { }
            }
        }
    }
}
