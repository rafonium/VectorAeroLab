using System;
using System.Collections.Generic;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using VectorAeroLab.Aero;
using VectorAeroLab.Core;

namespace VectorAeroLab.UI
{
    /// <summary>
    /// Matte Tactile pure-vector VAB/SPH Reentry Stability Analyzer window (484x404, header-draggable).
    /// Zero IMGUI blur, zero layout jitter, work-first spatial priority centered on the Pitch Authority Curve.
    /// </summary>
    public sealed class AeroLabWindow : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
    {
        public bool IsOpen => gameObject.activeSelf;

        public event Action OnParametersChanged;
        public event Action OnRecalcRequested;
        public event Action<float, float> OnApplyStarshipTrim;
        public event Action OnClosed;

        // Live control state
        public CelestialBody SelectedBody => _bodies.Count > 0 ? _bodies[_bodyIdx] : FlightGlobals.GetHomeBody();
        public double AltitudeM { get; private set; } = 50000.0;
        public double Mach { get; private set; } = 12.0;
        public double TargetAoADeg { get; private set; } = 35.0;
        public double BetaDeg => _sideslipOn ? 5.0 : 0.0;
        public MassConfigMode MassMode { get; private set; } = MassConfigMode.Reentry10Pct;
        public bool IncludeRcs { get; private set; } = true;
        public bool Show3DOverlay { get; private set; } = true;
        public bool PreferFar { get; private set; } = false;
        public bool PlaneZoomMode { get; private set; } = true;
        public float CurveMinAoA => PlaneZoomMode ? -5f : -15f;
        public float CurveMaxAoA => PlaneZoomMode ? 55f : 90f;

        private readonly List<CelestialBody> _bodies = new List<CelestialBody>(12);
        private int _bodyIdx;
        private int _activePreset = 1; // Default PEAK-Q
        private bool _sideslipOn;
        private bool _suppressSlider;
        private bool _posInit;
        private bool _pointerInside;
        private float _lastRecFwd, _lastRecAft;
        private bool _hasRecTrim;

        private RectTransform _rootRt;
        private AeroLabPanelGraphic _frameBg;

        // Header
        private AeroLabPanelGraphic _engBg, _btnRangeBg, _btn3dBg, _btnRcsBg, _btnBetaBg;
        private TextMeshProUGUI _engLbl, _btnRangeLbl, _btn3dLbl, _btnRcsLbl, _btnBetaLbl;

        // Condition controls
        private TextMeshProUGUI _bodyLbl, _altValLbl, _machValLbl, _aoaValLbl;
        private readonly AeroLabPanelGraphic[] _preBgs = new AeroLabPanelGraphic[4];
        private readonly TextMeshProUGUI[] _preLbls = new TextMeshProUGUI[4];
        private readonly AeroLabPanelGraphic[] _massBgs = new AeroLabPanelGraphic[3];
        private readonly TextMeshProUGUI[] _massLbls = new TextMeshProUGUI[3];
        private Slider _slAlt, _slMach, _slAoA;

        // 4-Regime Strip
        private readonly AeroLabPanelGraphic[] _regBgs = new AeroLabPanelGraphic[4];
        private readonly AeroLabPanelGraphic[] _regDots = new AeroLabPanelGraphic[4];
        private readonly TextMeshProUGUI[] _regTitles = new TextMeshProUGUI[4];
        private readonly TextMeshProUGUI[] _regStats = new TextMeshProUGUI[4];

        // Hero Curve
        private TorqueCurveGraphic _curve;
        private TextMeshProUGUI _curveScaleLbl, _curveCursorLbl;
        private readonly TextMeshProUGUI[] _xTickLbls = new TextMeshProUGUI[8];

        // Metrics row
        private TextMeshProUGUI _mTrimVal, _mStaticVal, _mLdVal, _mVtermVal, _mLatVal;

        // Context bar (StarshipFlaps Auto-Trim OR Shuttle Force/CoM Summary)
        private TextMeshProUGUI _ctxLbl;
        private AeroLabPanelGraphic _applyTrimBg;
        private TextMeshProUGUI _applyTrimLbl;

        // Footer
        private AeroLabPanelGraphic _statusDot;
        private TextMeshProUGUI _statusLbl, _solveMsLbl;

        private const string LockId = "VectorAeroLab_EditorLock";

        public static AeroLabWindow Create(Transform canvasRoot)
        {
            var go = AeroLabResources.CreateUIObject("VectorAeroLabWindow", canvasRoot);
            var w = go.AddComponent<AeroLabWindow>();
            w.Initialize();
            go.SetActive(false);
            return w;
        }

        private void Initialize()
        {
            PopulateBodies();
            ApplyPresetInternal(1, notify: false); // Realistic PEAK-Q reentry on home body

            _rootRt = GetComponent<RectTransform>();
            AeroLabResources.SetTopLeft(_rootRt, 90f, 80f, 484f, 404f);

            _frameBg = AeroLabResources.CreatePanel("Frame", transform, AeroLabResources.PanelBg, AeroLabResources.LineStrong, 1f, true);
            AeroLabResources.Stretch(_frameBg.rectTransform);

            BuildHeader();
            BuildConditionBar();
            BuildRegimeStrip();
            BuildHeroGraph();
            BuildMetricsRow();
            BuildContextBar();
            BuildFooter();
            RefreshControlStyles();
        }

        private void PopulateBodies()
        {
            _bodies.Clear();
            CelestialBody home = FlightGlobals.GetHomeBody();
            if (home != null && home.atmosphere) _bodies.Add(home);

            if (FlightGlobals.Bodies != null)
            {
                for (int i = 0; i < FlightGlobals.Bodies.Count; i++)
                {
                    CelestialBody b = FlightGlobals.Bodies[i];
                    if (b == null || !b.atmosphere || b.atmosphereDepth <= 100.0 || b == home) continue;
                    if (b.isStar) continue;
                    _bodies.Add(b);
                }
            }
            _bodyIdx = 0;
        }

        private void BuildHeader()
        {
            var hdr = AeroLabResources.CreatePanel("Header", transform, AeroLabResources.Surface1, AeroLabResources.Line, 1f, true);
            hdr.BorderTop = hdr.BorderLeft = hdr.BorderRight = false;
            AeroLabResources.SetTopLeft(hdr.rectTransform, 0f, 0f, 484f, 26f);

            var drag = hdr.gameObject.AddComponent<HeaderDragHandler>();
            drag.Owner = this;

            var title = AeroLabResources.CreateText("Title", hdr.transform, "AERO LAB", 8.8f, AeroLabResources.Fg, TextAlignmentOptions.Left, FontStyles.Bold);
            AeroLabResources.SetTopLeft(title.rectTransform, 8f, 5f, 70f, 16f);

            AeroLabResources.CreateButton("EngBtn", hdr.transform, "STOCK 1:1", 7.2f, () =>
            {
                PreferFar = !PreferFar;
                RefreshControlStyles();
                OnParametersChanged?.Invoke();
            }, out _engBg, out _engLbl);
            AeroLabResources.SetTopLeft(_engBg.rectTransform, 82f, 4f, 118f, 18f);

            AeroLabResources.CreateButton("BtnRange", hdr.transform, "0..55°", 7.2f, () =>
            {
                PlaneZoomMode = !PlaneZoomMode;
                if (TargetAoADeg < CurveMinAoA || TargetAoADeg > CurveMaxAoA)
                    TargetAoADeg = Math.Max(CurveMinAoA, Math.Min(CurveMaxAoA, TargetAoADeg));
                SyncAoARangeControls();
                SyncSlidersQuiet();
                RefreshControlStyles();
                OnParametersChanged?.Invoke();
            }, out _btnRangeBg, out _btnRangeLbl);
            AeroLabResources.SetTopLeft(_btnRangeBg.rectTransform, 256f, 4f, 62f, 18f);

            AeroLabResources.CreateButton("Btn3D", hdr.transform, "3D", 7.4f, () =>
            {
                Show3DOverlay = !Show3DOverlay;
                RefreshControlStyles();
                OnParametersChanged?.Invoke();
            }, out _btn3dBg, out _btn3dLbl);
            AeroLabResources.SetTopLeft(_btn3dBg.rectTransform, 322f, 4f, 34f, 18f);

            AeroLabResources.CreateButton("BtnRcs", hdr.transform, "RCS", 7.4f, () =>
            {
                IncludeRcs = !IncludeRcs;
                RefreshControlStyles();
                OnParametersChanged?.Invoke();
            }, out _btnRcsBg, out _btnRcsLbl);
            AeroLabResources.SetTopLeft(_btnRcsBg.rectTransform, 360f, 4f, 40f, 18f);

            AeroLabResources.CreateButton("BtnBeta", hdr.transform, "β+5°", 7.4f, () =>
            {
                _sideslipOn = !_sideslipOn;
                RefreshControlStyles();
                OnParametersChanged?.Invoke();
            }, out _btnBetaBg, out _btnBetaLbl);
            AeroLabResources.SetTopLeft(_btnBetaBg.rectTransform, 404f, 4f, 46f, 18f);

            AeroLabResources.CreateButton("Close", hdr.transform, "×", 12.5f, Hide, out var cBg, out var cLbl);
            AeroLabResources.SetButtonStyle(cBg, cLbl, Color.clear, Color.clear, AeroLabResources.FgMuted);
            AeroLabResources.SetTopLeft(cBg.rectTransform, 456f, 3f, 22f, 20f);
        }

        private void BuildConditionBar()
        {
            var well = AeroLabResources.CreatePanel("CondWell", transform, AeroLabResources.WellBg, AeroLabResources.Line, 1f);
            AeroLabResources.SetTopLeft(well.rectTransform, 8f, 32f, 468f, 56f);

            // Row 1 (y=5): Planet selector | 4 Presets | Mass Mode
            AeroLabResources.CreateButton("BPrev", well.transform, "<", 8.5f, () => CycleBody(-1), out var bpBg, out _);
            AeroLabResources.SetTopLeft(bpBg.rectTransform, 5f, 5f, 18f, 19f);

            _bodyLbl = AeroLabResources.CreateText("BLbl", well.transform, "EARTH", 8.0f, AeroLabResources.Fg, TextAlignmentOptions.Center, FontStyles.Bold, true);
            AeroLabResources.SetTopLeft(_bodyLbl.rectTransform, 25f, 5f, 64f, 19f);

            AeroLabResources.CreateButton("BNext", well.transform, ">", 8.5f, () => CycleBody(+1), out var bnBg, out _);
            AeroLabResources.SetTopLeft(bnBg.rectTransform, 91f, 5f, 18f, 19f);

            string[] preNames = { "HYP", "PEAK-Q", "TRANS", "SUB" };
            float[] preW = { 42f, 54f, 48f, 40f };
            float px = 117f;
            for (int i = 0; i < 4; i++)
            {
                int idx = i;
                AeroLabResources.CreateButton("Pre_" + i, well.transform, preNames[i], 7.2f, () => ApplyPresetInternal(idx, true), out _preBgs[i], out _preLbls[i]);
                AeroLabResources.SetTopLeft(_preBgs[i].rectTransform, px, 5f, preW[i], 19f);
                px += preW[i] + 3f;
            }

            string[] mNames = { "CUR", "10%", "DRY" };
            for (int i = 0; i < 3; i++)
            {
                MassConfigMode mm = (MassConfigMode)i;
                AeroLabResources.CreateButton("Mass_" + i, well.transform, mNames[i], 7.2f, () =>
                {
                    MassMode = mm;
                    RefreshControlStyles();
                    OnParametersChanged?.Invoke();
                }, out _massBgs[i], out _massLbls[i]);
                AeroLabResources.SetTopLeft(_massBgs[i].rectTransform, 344f + i * 40f, 5f, 38f, 19f);
            }

            // Row 2 (y=29): Compact ALT | MACH | AoA sliders with crisp tabular readouts
            _altValLbl = AeroLabResources.CreateText("AltV", well.transform, "ALT 50 km", 7.0f, AeroLabResources.Fg2, TextAlignmentOptions.Left, FontStyles.Bold);
            AeroLabResources.SetTopLeft(_altValLbl.rectTransform, 6f, 27f, 148f, 12f);
            _slAlt = AeroLabResources.CreateSlider("SlAlt", well.transform, 0f, 1f, 0.36f, v =>
            {
                if (_suppressSlider) return;
                _activePreset = -1;
                double maxAlt = SelectedBody != null && SelectedBody.atmosphere ? SelectedBody.atmosphereDepth * 0.92 : 90000.0;
                AltitudeM = Math.Round((v * maxAlt) / 250.0) * 250.0;
                RefreshControlStyles();
                OnParametersChanged?.Invoke();
            }, out var slAltRt);
            AeroLabResources.SetTopLeft(slAltRt, 6f, 39f, 148f, 14f);

            _machValLbl = AeroLabResources.CreateText("MachV", well.transform, "MACH 12.0", 7.0f, AeroLabResources.Fg2, TextAlignmentOptions.Left, FontStyles.Bold);
            AeroLabResources.SetTopLeft(_machValLbl.rectTransform, 162f, 27f, 144f, 12f);
            _slMach = AeroLabResources.CreateSlider("SlMach", well.transform, 0.2f, 30f, 12f, v =>
            {
                if (_suppressSlider) return;
                _activePreset = -1;
                Mach = v < 2.0f ? Math.Round(v * 20.0) * 0.05 : Math.Round(v * 2.0) * 0.5;
                RefreshControlStyles();
                OnParametersChanged?.Invoke();
            }, out var slMachRt);
            AeroLabResources.SetTopLeft(slMachRt, 162f, 39f, 144f, 14f);

            _aoaValLbl = AeroLabResources.CreateText("AoaV", well.transform, "AoA +45.0°", 7.0f, AeroLabResources.Accent, TextAlignmentOptions.Left, FontStyles.Bold);
            AeroLabResources.SetTopLeft(_aoaValLbl.rectTransform, 314f, 27f, 148f, 12f);
            _slAoA = AeroLabResources.CreateSlider("SlAoa", well.transform, -15f, 90f, 45f, v =>
            {
                if (_suppressSlider) return;
                TargetAoADeg = Math.Round(v * 2.0) * 0.5;
                RefreshControlStyles();
                OnParametersChanged?.Invoke();
            }, out var slAoaRt);
            AeroLabResources.SetTopLeft(slAoaRt, 314f, 39f, 148f, 14f);
        }

        private void BuildRegimeStrip()
        {
            for (int i = 0; i < 4; i++)
            {
                int idx = i;
                float x = 8f + i * 118f;
                AeroLabResources.CreateButton("Reg_" + i, transform, "", 7.0f, () => ApplyPresetInternal(idx, true), out _regBgs[i], out _);
                AeroLabResources.SetTopLeft(_regBgs[i].rectTransform, x, 93f, 114f, 38f);

                _regDots[i] = AeroLabResources.CreatePanel("RDot_" + i, _regBgs[i].transform, AeroLabResources.FgDim, Color.clear, 0f);
                AeroLabResources.SetTopLeft(_regDots[i].rectTransform, 6f, 7f, 6f, 6f);

                _regTitles[i] = AeroLabResources.CreateText("RT_" + i, _regBgs[i].transform, "--", 7.4f, AeroLabResources.Fg, TextAlignmentOptions.Left, FontStyles.Bold);
                AeroLabResources.SetTopLeft(_regTitles[i].rectTransform, 16f, 3f, 94f, 14f);

                _regStats[i] = AeroLabResources.CreateText("RS_" + i, _regBgs[i].transform, "--", 7.2f, AeroLabResources.Fg2, TextAlignmentOptions.Left, FontStyles.Bold);
                AeroLabResources.SetTopLeft(_regStats[i].rectTransform, 6f, 20f, 102f, 14f);
            }
        }

        private void BuildHeroGraph()
        {
            var go = AeroLabResources.CreateUIObject("TorqueCurve", transform);
            AeroLabResources.SetTopLeft(go.GetComponent<RectTransform>(), 8f, 136f, 468f, 154f);
            _curve = go.AddComponent<TorqueCurveGraphic>();
            _curve.raycastTarget = true;
            _curve.OnAoAScrubbed = aoa =>
            {
                TargetAoADeg = aoa;
                SyncSlidersQuiet();
                RefreshControlStyles();
                OnParametersChanged?.Invoke();
            };

            // Minimal axis labels tucked cleanly into margins (never obscuring data!)
            var lblUp = AeroLabResources.CreateText("LUp", go.transform, "+PITCH UP", 6.4f, AeroLabResources.FgMuted, TextAlignmentOptions.Left, FontStyles.Bold);
            AeroLabResources.SetTopLeft(lblUp.rectTransform, 10f, 2f, 68f, 11f);

            var lblDn = AeroLabResources.CreateText("LDn", go.transform, "-NOSE DN", 6.4f, AeroLabResources.FgMuted, TextAlignmentOptions.Left, FontStyles.Bold);
            AeroLabResources.SetTopLeft(lblDn.rectTransform, 10f, 127f, 68f, 11f);

            _curveScaleLbl = AeroLabResources.CreateText("LSc", go.transform, "±10 kN·m", 6.6f, AeroLabResources.Fg2, TextAlignmentOptions.Right, FontStyles.Bold);
            AeroLabResources.SetTopLeft(_curveScaleLbl.rectTransform, 352f, 2f, 108f, 11f);

            _curveCursorLbl = AeroLabResources.CreateText("LCur", go.transform, "DRAG GRAPH TO SCRUB AoA", 6.5f, AeroLabResources.FgMuted, TextAlignmentOptions.Center, FontStyles.Bold);
            AeroLabResources.SetTopLeft(_curveCursorLbl.rectTransform, 86f, 2f, 260f, 11f);

            for (int i = 0; i < _xTickLbls.Length; i++)
            {
                _xTickLbls[i] = AeroLabResources.CreateText("XT_" + i, go.transform, "", 6.4f, AeroLabResources.FgMuted, TextAlignmentOptions.Center);
                AeroLabResources.SetTopLeft(_xTickLbls[i].rectTransform, 0f, 141f, 28f, 11f);
            }
            SyncAoARangeControls();
        }

        private static readonly float[] PlaneTickDegs = { -5f, 0f, 10f, 20f, 30f, 40f, 50f, 55f };
        private static readonly float[] FullTickDegs = { -15f, 0f, 15f, 30f, 45f, 60f, 75f, 90f };

        private void SyncAoARangeControls()
        {
            if (_slAoA != null)
            {
                _suppressSlider = true;
                _slAoA.minValue = CurveMinAoA;
                _slAoA.maxValue = CurveMaxAoA;
                _slAoA.value = Mathf.Clamp((float)TargetAoADeg, CurveMinAoA, CurveMaxAoA);
                _suppressSlider = false;
            }

            if (_xTickLbls[0] == null) return;
            float[] degs = PlaneZoomMode ? PlaneTickDegs : FullTickDegs;
            float span = Mathf.Max(1f, CurveMaxAoA - CurveMinAoA);
            for (int i = 0; i < _xTickLbls.Length; i++)
            {
                float d = degs[i];
                float frac = (d - CurveMinAoA) / span;
                float tx = 8f + frac * 452f - 14f;
                AeroLabResources.SetTopLeft(_xTickLbls[i].rectTransform, tx, 141f, 28f, 11f);
                _xTickLbls[i].text = string.Format(CultureInfo.InvariantCulture, "{0:0}°", d);
            }
        }

        private void BuildMetricsRow()
        {
            var well = AeroLabResources.CreatePanel("MetricsWell", transform, AeroLabResources.WellBg, AeroLabResources.Line, 1f);
            AeroLabResources.SetTopLeft(well.rectTransform, 8f, 295f, 468f, 40f);

            BuildMetricCell(well.transform, "TRIM DEFLECT", 6f,   90f, out _mTrimVal);
            BuildMetricCell(well.transform, "STATIC / CoP", 100f, 106f, out _mStaticVal);
            BuildMetricCell(well.transform, "L / D",        210f, 62f, out _mLdVal);
            BuildMetricCell(well.transform, "V-TERM",       276f, 78f, out _mVtermVal);
            BuildMetricCell(well.transform, "LATERAL β+5°", 358f, 104f, out _mLatVal);
        }

        private static void BuildMetricCell(Transform parent, string label, float x, float w, out TextMeshProUGUI val)
        {
            var k = AeroLabResources.CreateText("K_" + label, parent, label, 6.6f, AeroLabResources.FgMuted, TextAlignmentOptions.Left, FontStyles.Bold);
            AeroLabResources.SetTopLeft(k.rectTransform, x, 4f, w, 11f);
            val = AeroLabResources.CreateText("V_" + label, parent, "--", 8.8f, AeroLabResources.Fg, TextAlignmentOptions.Left, FontStyles.Bold, true);
            AeroLabResources.SetTopLeft(val.rectTransform, x, 17f, w, 18f);
        }

        private void BuildContextBar()
        {
            var bar = AeroLabResources.CreatePanel("CtxBar", transform, AeroLabResources.Surface1, AeroLabResources.Line, 1f);
            AeroLabResources.SetTopLeft(bar.rectTransform, 8f, 340f, 468f, 30f);

            _ctxLbl = AeroLabResources.CreateText("CtxLbl", bar.transform, "--", 7.8f, AeroLabResources.Fg2, TextAlignmentOptions.Left, FontStyles.Bold, true);
            AeroLabResources.SetTopLeft(_ctxLbl.rectTransform, 8f, 6f, 350f, 18f);

            AeroLabResources.CreateButton("ApplyTrim", bar.transform, "APPLY TRIM", 7.6f, () =>
            {
                if (_hasRecTrim) OnApplyStarshipTrim?.Invoke(_lastRecFwd, _lastRecAft);
            }, out _applyTrimBg, out _applyTrimLbl);
            AeroLabResources.SetButtonStyle(_applyTrimBg, _applyTrimLbl, AeroLabResources.AccentFill, AeroLabResources.Accent, AeroLabResources.Accent);
            AeroLabResources.SetTopLeft(_applyTrimBg.rectTransform, 366f, 5f, 96f, 20f);
            _applyTrimBg.gameObject.SetActive(false);
        }

        private void BuildFooter()
        {
            var foot = AeroLabResources.CreatePanel("Footer", transform, AeroLabResources.Surface1, AeroLabResources.Line, 1f, true);
            foot.BorderBottom = foot.BorderLeft = foot.BorderRight = false;
            AeroLabResources.SetTopLeft(foot.rectTransform, 0f, 378f, 484f, 26f);

            _statusDot = AeroLabResources.CreatePanel("SDot", foot.transform, AeroLabResources.FgDim, Color.clear, 0f);
            AeroLabResources.SetTopLeft(_statusDot.rectTransform, 8f, 10f, 6f, 6f);

            _statusLbl = AeroLabResources.CreateText("SLbl", foot.transform, "NO CRAFT", 7.8f, AeroLabResources.Fg2, TextAlignmentOptions.Left, FontStyles.Bold, true);
            AeroLabResources.SetTopLeft(_statusLbl.rectTransform, 19f, 5f, 326f, 16f);

            _solveMsLbl = AeroLabResources.CreateText("SMs", foot.transform, "", 7.2f, AeroLabResources.FgMuted, TextAlignmentOptions.Right);
            AeroLabResources.SetTopLeft(_solveMsLbl.rectTransform, 346f, 5f, 56f, 16f);

            AeroLabResources.CreateButton("Recalc", foot.transform, "RECALC", 7.5f, () => OnRecalcRequested?.Invoke(), out var rBg, out var rLbl);
            AeroLabResources.SetButtonStyle(rBg, rLbl, AeroLabResources.Surface2, AeroLabResources.LineStrong, AeroLabResources.Fg);
            AeroLabResources.SetTopLeft(rBg.rectTransform, 408f, 4f, 68f, 18f);
        }

        private void CycleBody(int delta)
        {
            if (_bodies.Count == 0) return;
            _bodyIdx = ((_bodyIdx + delta) % _bodies.Count + _bodies.Count) % _bodies.Count;
            ApplyPresetInternal(_activePreset >= 0 ? _activePreset : 1, notify: true);
        }

        private void ApplyPresetInternal(int presetIdx, bool notify)
        {
            _activePreset = presetIdx;
            CelestialBody b = SelectedBody;
            AltitudeM = StabilitySweepEngine.GetPresetAltitude(b, presetIdx);
            Mach = StabilitySweepEngine.GetScaledPresetMach(b, presetIdx);
            SyncSlidersQuiet();
            RefreshControlStyles();
            if (notify) OnParametersChanged?.Invoke();
        }

        private void SyncSlidersQuiet()
        {
            _suppressSlider = true;
            if (_slAlt != null)
            {
                double maxAlt = SelectedBody != null && SelectedBody.atmosphere ? SelectedBody.atmosphereDepth * 0.92 : 90000.0;
                _slAlt.value = Mathf.Clamp01((float)(AltitudeM / Math.Max(1000.0, maxAlt)));
            }
            if (_slMach != null) _slMach.value = Mathf.Clamp((float)Mach, _slMach.minValue, _slMach.maxValue);
            if (_slAoA != null) _slAoA.value = Mathf.Clamp((float)TargetAoADeg, _slAoA.minValue, _slAoA.maxValue);
            _suppressSlider = false;
        }

        private void RefreshControlStyles()
        {
            if (_bodyLbl != null && SelectedBody != null)
                _bodyLbl.text = SelectedBody.bodyName.ToUpperInvariant();

            AtmosphereSample atmo = AtmosphereSample.Sample(SelectedBody, AltitudeM, Mach);
            if (_altValLbl != null)
                _altValLbl.text = string.Format(CultureInfo.InvariantCulture, "ALT {0:0.0} km · {1:0.##} kPa", AltitudeM / 1000.0, atmo.DynamicPressureKpa);
            if (_machValLbl != null)
                _machValLbl.text = string.Format(CultureInfo.InvariantCulture, "MACH {0:0.00} ({1:0} m/s)", Mach, atmo.SpeedMs);
            if (_aoaValLbl != null)
                _aoaValLbl.text = string.Format(CultureInfo.InvariantCulture, "AoA {0:+0.0;-0.0;0.0}°", TargetAoADeg);

            if (_btnRangeBg != null && _btnRangeLbl != null)
            {
                _btnRangeLbl.text = PlaneZoomMode ? "0..55°" : "-15..90°";
                AeroLabResources.SetButtonStyle(_btnRangeBg, _btnRangeLbl,
                    PlaneZoomMode ? AeroLabResources.AccentFill : AeroLabResources.Surface1,
                    PlaneZoomMode ? AeroLabResources.Accent : AeroLabResources.Line,
                    PlaneZoomMode ? AeroLabResources.Accent : AeroLabResources.Fg2);
            }

            AeroLabResources.SetButtonStyle(_btn3dBg, _btn3dLbl,
                Show3DOverlay ? AeroLabResources.AccentFill : AeroLabResources.WellBg,
                Show3DOverlay ? AeroLabResources.Accent : AeroLabResources.Line,
                Show3DOverlay ? AeroLabResources.Accent : AeroLabResources.FgMuted);

            AeroLabResources.SetButtonStyle(_btnRcsBg, _btnRcsLbl,
                IncludeRcs ? AeroLabResources.OkFill : AeroLabResources.WellBg,
                IncludeRcs ? AeroLabResources.Ok : AeroLabResources.Line,
                IncludeRcs ? AeroLabResources.Ok : AeroLabResources.FgMuted);

            AeroLabResources.SetButtonStyle(_btnBetaBg, _btnBetaLbl,
                _sideslipOn ? AeroLabResources.AmberFill : AeroLabResources.WellBg,
                _sideslipOn ? AeroLabResources.Amber : AeroLabResources.Line,
                _sideslipOn ? AeroLabResources.Amber : AeroLabResources.FgMuted);

            for (int i = 0; i < 4; i++)
            {
                bool on = i == _activePreset;
                AeroLabResources.SetButtonStyle(_preBgs[i], _preLbls[i],
                    on ? AeroLabResources.AccentFill : AeroLabResources.Surface1,
                    on ? AeroLabResources.Accent : AeroLabResources.Line,
                    on ? AeroLabResources.Accent : AeroLabResources.Fg2);
            }

            for (int i = 0; i < 3; i++)
            {
                bool on = (int)MassMode == i;
                AeroLabResources.SetButtonStyle(_massBgs[i], _massLbls[i],
                    on ? AeroLabResources.AmberFill : AeroLabResources.Surface1,
                    on ? AeroLabResources.Amber : AeroLabResources.Line,
                    on ? AeroLabResources.Amber : AeroLabResources.FgMuted);
            }
        }

        public void RenderResult(AeroSweepOutput data, bool farInstalled, bool farReady)
        {
            RefreshControlStyles();

            // Engine badge
            if (farInstalled)
            {
                bool usingFar = PreferFar && farReady;
                _engLbl.text = usingFar ? data.EngineName : (PreferFar ? "FAR VOXELIZING.." : "STOCK (FAR OFF)");
                AeroLabResources.SetButtonStyle(_engBg, _engLbl,
                    usingFar ? AeroLabResources.OkFill : AeroLabResources.AmberFill,
                    usingFar ? AeroLabResources.Ok : AeroLabResources.Amber,
                    usingFar ? AeroLabResources.Ok : AeroLabResources.Amber);
            }
            else
            {
                _engLbl.text = data != null ? data.EngineName : "STOCK 1:1";
                AeroLabResources.SetButtonStyle(_engBg, _engLbl, AeroLabResources.OkFill, AeroLabResources.Ok, AeroLabResources.Ok);
            }

            _curve.Refresh(data, (float)TargetAoADeg, IncludeRcs, CurveMinAoA, CurveMaxAoA);
            _curveScaleLbl.text = string.Format(CultureInfo.InvariantCulture, "±{0:0.#} kN·m", _curve.ScaleMaxTorqueKNm);

            if (data == null || !data.Valid)
            {
                _mTrimVal.text = _mStaticVal.text = _mLdVal.text = _mVtermVal.text = _mLatVal.text = "--";
                _ctxLbl.text = "Build or load a craft in VAB/SPH to evaluate reentry stability.";
                _applyTrimBg.gameObject.SetActive(false);
                SetStatus(AeroLabResources.FgDim, "NO CRAFT", AeroLabResources.FgMuted);
                _solveMsLbl.text = "";
                return;
            }

            // 4-Regime Strip
            for (int i = 0; i < 4; i++)
            {
                var rg = data.Regimes[i];
                Color sc = StatusColor(rg.Status);
                if (_regDots[i].FillColor != sc) { _regDots[i].FillColor = sc; _regDots[i].SetVerticesDirty(); }
                _regTitles[i].text = string.Format(CultureInfo.InvariantCulture, "{0} · M{1:0.#}", rg.Label, rg.Mach);
                string trimStr = rg.TrimPercent > 100f ? "SAT!" : string.Format(CultureInfo.InvariantCulture, "{0:0}%", rg.TrimPercent);
                _regStats[i].text = string.Format(CultureInfo.InvariantCulture, "TRM {0} · L/D {1:0.00}", trimStr, rg.LD);
                _regStats[i].color = sc;
                bool sel = i == _activePreset;
                AeroLabResources.SetButtonStyle(_regBgs[i], null,
                    sel ? AeroLabResources.Surface2 : AeroLabResources.Surface1,
                    sel ? AeroLabResources.Accent : AeroLabResources.Line,
                    AeroLabResources.Fg);
            }

            // Cursor readout above curve
            _curveCursorLbl.text = string.Format(CultureInfo.InvariantCulture,
                "τ₀ {0:+0.0;-0.0;0.0}  ·  BAND [{1:+0.0;-0.0;0.0} .. {2:+0.0;-0.0;0.0}] kN·m",
                data.Target.PitchTorqueNeutral,
                IncludeRcs ? data.Target.PitchTorqueMinWithRcs : data.Target.PitchTorqueMinAuth,
                IncludeRcs ? data.Target.PitchTorqueMaxWithRcs : data.Target.PitchTorqueMaxAuth);

            // Metrics row
            Color stCol = StatusColor(data.Status);
            _mTrimVal.text = data.TrimRequiredPct > 100f
                ? string.Format(CultureInfo.InvariantCulture, "SAT ({0:0}%)", data.TrimRequiredPct)
                : string.Format(CultureInfo.InvariantCulture, "{0:0}% ({1})", data.TrimRequiredPct, data.TrimRequiredFrac >= 0f ? "UP" : "DN");
            _mTrimVal.color = stCol;

            bool statOk = data.StaticSlopeKNmPerDeg <= 0.02f;
            _mStaticVal.text = string.Format(CultureInfo.InvariantCulture, "{0} {1:+0.00;-0.00}m",
                statOk ? "STAB" : "UNST", data.CoPOffsetForwardM);
            _mStaticVal.color = statOk ? AeroLabResources.Ok : AeroLabResources.Amber;

            _mLdVal.text = string.Format(CultureInfo.InvariantCulture, "{0:+0.00;-0.00;0.00}", data.Target.LD);
            _mLdVal.color = AeroLabResources.Fg;

            _mVtermVal.text = data.TerminalVelMs > 1f
                ? string.Format(CultureInfo.InvariantCulture, "{0:0} m/s", data.TerminalVelMs)
                : "--";
            _mVtermVal.color = AeroLabResources.Fg2;

            bool latOk = data.YawStable && data.RollStable;
            _mLatVal.text = string.Format(CultureInfo.InvariantCulture, "Y:{0}  R:{1}",
                data.YawStable ? "OK" : "UNST", data.RollStable ? "OK" : "UNST");
            _mLatVal.color = latOk ? AeroLabResources.Ok : AeroLabResources.Danger;

            // Context Bar: StarshipFlaps Auto-Trim vs General Shuttle/Craft Force + Dry CoM Shift
            _hasRecTrim = data.HasStarshipFlaps && data.HasTrimRecommendation;
            if (data.HasStarshipFlaps)
            {
                if (_hasRecTrim)
                {
                    _lastRecFwd = data.RecommendedFwdTrimDeg;
                    _lastRecAft = data.RecommendedAftTrimDeg;
                    _ctxLbl.text = string.Format(CultureInfo.InvariantCulture,
                        "STARSHIP FLAPS ({0}F/{1}A) · REC TRIM: FWD {2:0}° / AFT {3:0}°",
                        data.ForwardFlapCount, data.AftFlapCount, _lastRecFwd, _lastRecAft);
                    _ctxLbl.color = AeroLabResources.Fg;
                    _applyTrimBg.gameObject.SetActive(true);
                }
                else
                {
                    _ctxLbl.text = string.Format(CultureInfo.InvariantCulture,
                        "STARSHIP FLAPS ({0}F/{1}A) · LIFT {2:0.0} kN · DRAG {3:0.0} kN",
                        data.ForwardFlapCount, data.AftFlapCount, data.Target.LiftKN, data.Target.DragKN);
                    _ctxLbl.color = AeroLabResources.Fg2;
                    _applyTrimBg.gameObject.SetActive(false);
                }
            }
            else
            {
                float dryShift = Vector3.Dot(data.DryCoMWorld - data.CurrentCoMWorld, CraftBasis.ForCurrentEditor().Forward);
                _ctxLbl.text = string.Format(CultureInfo.InvariantCulture,
                    "MASS {0:0.1}t · LIFT {1:0.0} kN · DRAG {2:0.0} kN · DRY CoM {3:+0.00;-0.00;0.00}m",
                    data.ActiveMassTonnes, data.Target.LiftKN, data.Target.DragKN, dryShift);
                _ctxLbl.color = AeroLabResources.Fg2;
                _applyTrimBg.gameObject.SetActive(false);
            }

            // Actionable footer diagnosis
            float marginPct = Mathf.Max(0f, 100f - data.TrimRequiredPct);
            string verdict;
            switch (data.Status)
            {
                case StabilityStatus.StableTrimmed:
                    verdict = string.Format(CultureInfo.InvariantCulture, "STABLE & TRIMMED · {0:0}% AUTHORITY MARGIN", marginPct);
                    break;
                case StabilityStatus.ActiveTrimmed:
                    verdict = string.Format(CultureInfo.InvariantCulture, "ACTIVELY TRIMMED (UNSTABLE STATIC) · {0:0}% MARGIN", marginPct);
                    break;
                case StabilityStatus.Marginal:
                    verdict = string.Format(CultureInfo.InvariantCulture, "LOW AUTHORITY · {0:0}% DEFLECTION (MOVE CoM OR TRIM)", data.TrimRequiredPct);
                    break;
                default:
                    verdict = data.Target.PitchTorqueNeutral > 0f
                        ? "SATURATED NOSE-UP · SHIFT CoM FORWARD OR ADD AFT AREA"
                        : "SATURATED NOSE-DN · SHIFT CoM AFT OR ADD FWD LIFT/FLAP";
                    break;
            }
            SetStatus(stCol, verdict, stCol);
            _solveMsLbl.text = string.Format(CultureInfo.InvariantCulture, "{0:0.0} ms", data.SolveMs);
        }

        private void SetStatus(Color dot, string text, Color textCol)
        {
            if (_statusDot.FillColor != dot) { _statusDot.FillColor = dot; _statusDot.SetVerticesDirty(); }
            _statusLbl.text = text;
            _statusLbl.color = textCol;
        }

        private static Color StatusColor(StabilityStatus st)
        {
            switch (st)
            {
                case StabilityStatus.StableTrimmed: return AeroLabResources.Ok;
                case StabilityStatus.ActiveTrimmed: return AeroLabResources.Accent;
                case StabilityStatus.Marginal:      return AeroLabResources.Amber;
                case StabilityStatus.Saturated:     return AeroLabResources.Danger;
                default:                            return AeroLabResources.FgMuted;
            }
        }

        public void Show()
        {
            gameObject.SetActive(true);
            if (!_posInit)
            {
                float x = Mathf.Clamp(Screen.width - _rootRt.sizeDelta.x - 64f, 12f, Mathf.Max(12f, Screen.width - _rootRt.sizeDelta.x));
                AeroLabResources.SetTopLeft(_rootRt, x, 72f, _rootRt.sizeDelta.x, _rootRt.sizeDelta.y);
                _posInit = true;
            }
            Clamp();
            SyncSlidersQuiet();
        }

        public void Hide()
        {
            ClearLock();
            if (gameObject.activeSelf)
            {
                gameObject.SetActive(false);
                OnClosed?.Invoke();
            }
        }

        public void Toggle()
        {
            if (IsOpen) Hide(); else Show();
        }

        internal void DragBy(Vector2 delta)
        {
            _rootRt.anchoredPosition += delta;
            Clamp();
        }

        internal void SetDragBorder(bool dragging)
        {
            _frameBg.BorderColor = dragging ? AeroLabResources.Accent : AeroLabResources.LineStrong;
            _frameBg.SetVerticesDirty();
        }

        private void Clamp()
        {
            float maxX = Mathf.Max(0f, Screen.width - _rootRt.sizeDelta.x);
            float maxY = Mathf.Max(0f, Screen.height - _rootRt.sizeDelta.y);
            float x = Mathf.Clamp(_rootRt.anchoredPosition.x, 0f, maxX);
            float y = Mathf.Clamp(-_rootRt.anchoredPosition.y, 0f, maxY);
            _rootRt.anchoredPosition = new Vector2(Mathf.Round(x), -Mathf.Round(y));
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            _pointerInside = true;
            InputLockManager.SetControlLock(ControlTypes.CAMERACONTROLS | ControlTypes.EDITOR_PAD_PICK_PLACE, LockId);
        }

        public void OnPointerExit(PointerEventData eventData) => ClearLock();
        private void OnDisable() => ClearLock();
        private void OnDestroy() => ClearLock();

        private void ClearLock()
        {
            if (_pointerInside)
            {
                _pointerInside = false;
                InputLockManager.RemoveControlLock(LockId);
            }
        }

        private sealed class HeaderDragHandler : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
        {
            public AeroLabWindow Owner;
            private bool _dragging;

            public void OnBeginDrag(PointerEventData e)
            {
                if (e.pointerCurrentRaycast.gameObject != gameObject) return;
                _dragging = true;
                Owner.SetDragBorder(true);
            }

            public void OnDrag(PointerEventData e)
            {
                if (_dragging) Owner.DragBy(e.delta);
            }

            public void OnEndDrag(PointerEventData e)
            {
                if (_dragging)
                {
                    _dragging = false;
                    Owner.SetDragBorder(false);
                }
            }
        }
    }
}
