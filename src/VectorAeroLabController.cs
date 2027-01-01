using System;
using KSP.UI.Screens;
using UnityEngine;
using UnityEngine.UI;
using VectorAeroLab.Aero;
using VectorAeroLab.Rendering;
using VectorAeroLab.UI;

namespace VectorAeroLab
{
    /// <summary>
    /// Editor-only VAB/SPH controller (0.00 ms CPU / 0 B RAM in Flight!).
    /// Strictly event-driven: recalculates only when open and craft geometry, FAR voxel version,
    /// or user AoA/Mach/Altitude/Planet/Mass parameters change.
    /// </summary>
    [KSPAddon(KSPAddon.Startup.EditorAny, false)]
    public sealed class VectorAeroLabController : MonoBehaviour
    {
        private StabilitySweepEngine _engine;
        private AeroLabWindow _window;
        private AeroLab3DOverlay _overlay;
        private GameObject _canvasGo;
        private ApplicationLauncherButton _appBtn;
        private Texture2D _iconTex;

        private bool _dirty = true;
        private float _nextSolveTime;
        private int _lastFarVoxelVer = -1;
        private bool _lastFarReady;

        private void Start()
        {
            _engine = new StabilitySweepEngine();

            // Standalone ScreenSpaceOverlay canvas
            _canvasGo = new GameObject("VectorAeroLab_Canvas");
            var canvas = _canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 60;
            _canvasGo.AddComponent<GraphicRaycaster>();

            _window = AeroLabWindow.Create(_canvasGo.transform);
            _window.OnParametersChanged += () => MarkDirty(0.02f);
            _window.OnRecalcRequested += () => MarkDirty(0f);
            _window.OnApplyStarshipTrim += OnApplyStarshipTrim;
            _window.OnClosed += () =>
            {
                if (_overlay != null) _overlay.Visible = false;
                _appBtn?.SetFalse(false);
            };

            Camera edCam = EditorLogic.fetch != null ? EditorLogic.fetch.editorCamera : Camera.main;
            if (edCam != null)
                _overlay = edCam.gameObject.AddComponent<AeroLab3DOverlay>();

            GameEvents.onEditorShipModified.Add(OnShipChanged);
            GameEvents.onEditorLoad.Add(OnShipLoaded);
            GameEvents.onEditorUndo.Add(OnShipChanged);
            GameEvents.onEditorRedo.Add(OnShipChanged);
            GameEvents.onEditorPartEvent.Add(OnPartEvent);
            GameEvents.onGUIApplicationLauncherReady.Add(AddToolbarButton);
            if (ApplicationLauncher.Ready) AddToolbarButton();

            Debug.Log($"[VectorAeroLab] Initialized (Editor) | FAR={_engine.FarBridge.IsFarInstalled} FarEditorAPI={_engine.FarBridge.HasEditorApi} StarshipFlaps={_engine.FlapBridge.IsInstalled}");
        }

        private void OnDestroy()
        {
            GameEvents.onEditorShipModified.Remove(OnShipChanged);
            GameEvents.onEditorLoad.Remove(OnShipLoaded);
            GameEvents.onEditorUndo.Remove(OnShipChanged);
            GameEvents.onEditorRedo.Remove(OnShipChanged);
            GameEvents.onEditorPartEvent.Remove(OnPartEvent);
            GameEvents.onGUIApplicationLauncherReady.Remove(AddToolbarButton);

            if (_appBtn != null && ApplicationLauncher.Instance != null)
            {
                ApplicationLauncher.Instance.RemoveModApplication(_appBtn);
                _appBtn = null;
            }
            if (_overlay != null) Destroy(_overlay);
            if (_canvasGo != null) Destroy(_canvasGo);
            if (_iconTex != null) Destroy(_iconTex);
        }

        private void Update()
        {
            if (_window == null || !_window.IsOpen)
            {
                if (_overlay != null && _overlay.Visible) _overlay.Visible = false;
                return;
            }

            // Detect completed FARRedux editor re-voxelizations automatically
            if (_engine.FarBridge.IsFarInstalled && _engine.FarBridge.HasEditorApi)
            {
                bool farReady = _engine.FarBridge.IsReady;
                int voxVer = _engine.FarBridge.VoxelVersion;
                if (farReady != _lastFarReady || voxVer != _lastFarVoxelVer)
                {
                    _lastFarReady = farReady;
                    _lastFarVoxelVer = voxVer;
                    _dirty = true;
                }
            }

            if (_dirty && Time.unscaledTime >= _nextSolveTime)
            {
                _dirty = false;
                RunAndRender();
            }

            if (_overlay != null)
            {
                _overlay.Visible = _window.Show3DOverlay && _engine.Result.Valid;
                _overlay.Data = _engine.Result;
                _overlay.TargetAoADeg = _window.TargetAoADeg;
                _overlay.BetaDeg = _window.BetaDeg;
            }
        }

        private void RunAndRender()
        {
            _engine.RunSweep(
                _window.SelectedBody,
                _window.AltitudeM,
                _window.Mach,
                _window.TargetAoADeg,
                _window.BetaDeg,
                _window.MassMode,
                _window.IncludeRcs,
                _window.PreferFar,
                _window.CurveMinAoA,
                _window.CurveMaxAoA);

            _window.RenderResult(
                _engine.Result,
                _engine.FarBridge.IsFarInstalled && _engine.FarBridge.HasEditorApi,
                _engine.FarBridge.IsReady);
        }

        private void OnApplyStarshipTrim(float fwdDeg, float aftDeg)
        {
            _engine.FlapBridge.ApplyTrimToEditorParts(fwdDeg, aftDeg);
            MarkDirty(0.02f);
        }

        private void MarkDirty(float debounceSec)
        {
            _dirty = true;
            _nextSolveTime = Time.unscaledTime + debounceSec;
        }

        private void OnShipChanged(ShipConstruct _) => MarkDirty(0.12f);
        private void OnShipLoaded(ShipConstruct _, CraftBrowserDialog.LoadType __) => MarkDirty(0.18f);

        private void OnPartEvent(ConstructionEventType type, Part _)
        {
            if (type == ConstructionEventType.PartAttached ||
                type == ConstructionEventType.PartDetached ||
                type == ConstructionEventType.PartRotated ||
                type == ConstructionEventType.PartOffset ||
                type == ConstructionEventType.PartTweaked ||
                type == ConstructionEventType.PartRootSelected)
            {
                MarkDirty(0.12f);
            }
        }

        private void AddToolbarButton()
        {
            if (_appBtn != null || ApplicationLauncher.Instance == null) return;
            _iconTex = CreateProceduralToolbarIcon();
            _appBtn = ApplicationLauncher.Instance.AddModApplication(
                onTrue: () => { _window.Show(); MarkDirty(0f); },
                onFalse: () => _window.Hide(),
                onHover: null, onHoverOut: null, onEnable: null, onDisable: null,
                visibleInScenes: ApplicationLauncher.AppScenes.VAB | ApplicationLauncher.AppScenes.SPH,
                texture: _iconTex);
        }

        /// <summary>
        /// Generates a crisp 38x38 matte aerospace airfoil + AoA stability curve toolbar icon (zero external PNG).
        /// </summary>
        private static Texture2D CreateProceduralToolbarIcon()
        {
            const int S = 38;
            var tex = new Texture2D(S, S, TextureFormat.RGBA32, false);
            var bg = new Color32(14, 18, 25, 255);
            var border = new Color32(62, 74, 92, 255);
            var grid = new Color32(34, 42, 56, 255);
            var cyan = new Color32(56, 189, 248, 255);
            var green = new Color32(34, 197, 94, 210);
            var amber = new Color32(245, 158, 11, 255);

            var px = new Color32[S * S];
            for (int y = 0; y < S; y++)
            {
                for (int x = 0; x < S; x++)
                {
                    bool isBorder = x == 1 || x == S - 2 || y == 1 || y == S - 2;
                    bool isOuter = x == 0 || x == S - 1 || y == 0 || y == S - 1;
                    if (isOuter) { px[y * S + x] = new Color32(0, 0, 0, 0); continue; }
                    if (isBorder) { px[y * S + x] = border; continue; }
                    if (y == S / 2 || x == S / 2) { px[y * S + x] = grid; continue; }
                    px[y * S + x] = bg;
                }
            }

            // Draw stable downward-sloping pitch stability curve + green authority band
            for (int x = 5; x <= S - 6; x++)
            {
                float t = (x - 5f) / (S - 11f);
                int yMid = Mathf.RoundToInt(Mathf.Lerp(28f, 9f, t) + Mathf.Sin(t * Mathf.PI) * 2.5f);
                for (int dy = -5; dy <= 5; dy++)
                {
                    int yy = Mathf.Clamp(yMid + dy, 3, S - 4);
                    if (Mathf.Abs(dy) >= 1)
                        px[yy * S + x] = new Color32(20, 62, 42, 255);
                }
                for (int dy = -1; dy <= 1; dy++)
                {
                    int yy = Mathf.Clamp(yMid + dy, 3, S - 4);
                    px[yy * S + x] = dy == 0 ? amber : new Color32(160, 102, 12, 255);
                }
            }

            // Cyan AoA cursor + green equilibrium trim dot
            for (int y = 4; y <= S - 5; y++)
                px[y * S + 21] = cyan;
            for (int dy = -2; dy <= 2; dy++)
                for (int dx = -2; dx <= 2; dx++)
                    if (dx * dx + dy * dy <= 5)
                        px[(19 + dy) * S + (19 + dx)] = green;

            tex.SetPixels32(px);
            tex.Apply(false, false);
            return tex;
        }
    }
}
