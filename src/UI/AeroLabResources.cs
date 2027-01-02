using System;
using System.Reflection;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace VectorAeroLab.UI
{
    /// <summary>
    /// Borderless Stepped Matte Tactical Aerospace palette & clean uGUI builder helpers
    /// (matching VectorHUD visual design language with zero hard dependency).
    /// </summary>
    public static class AeroLabResources
    {
        public static readonly Color PanelBg    = new Color(0.055f, 0.071f, 0.094f, 0.97f); // #0E1218 (floating matte window)
        public static readonly Color Surface1   = new Color(0.075f, 0.094f, 0.133f, 1.00f); // #131822
        public static readonly Color Surface2   = new Color(0.110f, 0.141f, 0.196f, 1.00f); // #1C2432
        public static readonly Color WellBg     = new Color(0.020f, 0.027f, 0.039f, 1.00f); // #05070A

        public static readonly Color Line       = new Color(1.00f, 1.00f, 1.00f, 0.13f);
        public static readonly Color LineSoft   = new Color(1.00f, 1.00f, 1.00f, 0.06f);
        public static readonly Color LineStrong = new Color(1.00f, 1.00f, 1.00f, 0.25f);

        public static readonly Color Fg         = new Color(0.957f, 0.969f, 0.980f, 1.00f); // #F4F7FA
        public static readonly Color Fg2        = new Color(0.722f, 0.761f, 0.816f, 1.00f); // #B8C2D0
        public static readonly Color FgMuted    = new Color(0.455f, 0.502f, 0.575f, 1.00f); // #748093
        public static readonly Color FgDim      = new Color(0.285f, 0.324f, 0.385f, 1.00f);

        public static readonly Color Accent     = new Color(0.220f, 0.741f, 0.973f, 1.00f); // #38BDF8
        public static readonly Color AccentFill = new Color(0.220f, 0.741f, 0.973f, 0.19f);
        public static readonly Color Ok         = new Color(0.133f, 0.773f, 0.369f, 1.00f); // #22C55E
        public static readonly Color OkFill     = new Color(0.133f, 0.773f, 0.369f, 0.19f);
        public static readonly Color Amber      = new Color(0.961f, 0.620f, 0.043f, 1.00f); // #F59E0B
        public static readonly Color AmberFill  = new Color(0.961f, 0.620f, 0.043f, 0.19f);
        public static readonly Color Danger     = new Color(0.937f, 0.267f, 0.267f, 1.00f); // #EF4444
        public static readonly Color DangerFill = new Color(0.937f, 0.267f, 0.267f, 0.20f);

        public const float FontScale = 1.24f;

        private static TMP_FontAsset _font;
        private static readonly FieldInfo FAlignConverted =
            typeof(TMP_Text).GetField("m_isAlignmentEnumConverted", BindingFlags.NonPublic | BindingFlags.Instance);

        public static TMP_FontAsset Font
        {
            get
            {
                if (_font == null)
                {
                    _font = UISkinManager.TMPFont;
                    if (_font == null)
                        _font = Resources.Load<TMP_FontAsset>("Fonts & Materials/LiberationSans SDF");
                }
                return _font;
            }
        }

        public static GameObject CreateUIObject(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = 5;
            go.transform.SetParent(parent, false);
            return go;
        }

        public static AeroLabPanelGraphic CreatePanel(
            string name, Transform parent, Color fill, Color border, float borderWidth = 1f, bool raycast = false)
        {
            var go = CreateUIObject(name, parent);
            var g = go.AddComponent<AeroLabPanelGraphic>();
            g.FillColor = fill;
            g.BorderColor = border;
            g.BorderThickness = borderWidth;
            g.raycastTarget = raycast;
            return g;
        }

        public static TextMeshProUGUI CreateText(
            string name, Transform parent, string text, float size, Color color,
            TextAlignmentOptions align = TextAlignmentOptions.Left, FontStyles style = FontStyles.Normal,
            bool useEllipsis = false)
        {
            var go = CreateUIObject(name, parent);
            var tmp = go.AddComponent<TextMeshProUGUI>();
            FAlignConverted?.SetValue(tmp, true);
            if (Font != null) tmp.font = Font;
            tmp.text = text;
            tmp.fontSize = size * FontScale;
            tmp.color = color;
            tmp.alignment = align;
            tmp.fontStyle = style;
            tmp.enableWordWrapping = false;
            tmp.overflowMode = useEllipsis ? TextOverflowModes.Ellipsis : TextOverflowModes.Overflow;
            tmp.margin = Vector4.zero;
            tmp.raycastTarget = false;
            return tmp;
        }

        public static Button CreateButton(
            string name, Transform parent, string label, float fontSize,
            Action onClick, out AeroLabPanelGraphic bg, out TextMeshProUGUI lbl)
        {
            var go = CreateUIObject(name, parent);
            bg = go.AddComponent<AeroLabPanelGraphic>();
            bg.FillColor = Surface1;
            bg.BorderColor = Color.clear;
            bg.BorderThickness = 1f;
            bg.HoverHighlight = true;
            bg.raycastTarget = true;

            var btn = go.AddComponent<Button>();
            btn.transition = Selectable.Transition.None;
            if (onClick != null) btn.onClick.AddListener(() => onClick());

            var hover = go.AddComponent<AeroLabHoverRelay>();
            hover.Graphic = bg;

            lbl = CreateText("Lbl", go.transform, label, fontSize, Fg2, TextAlignmentOptions.Center, FontStyles.Bold);
            Stretch(lbl.rectTransform, 1f, 0f, 1f, 0f);
            return btn;
        }

        public static Slider CreateSlider(
            string name, Transform parent, float minVal, float maxVal, float initVal,
            Action<float> onChanged, out RectTransform rt)
        {
            var go = CreateUIObject(name, parent);
            rt = go.GetComponent<RectTransform>();

            var track = CreatePanel("Track", go.transform, WellBg, Color.clear, 0f, true);
            Stretch(track.rectTransform, 0f, 4f, 0f, 4f);

            var fillArea = CreateUIObject("FillArea", go.transform);
            Stretch(fillArea.GetComponent<RectTransform>(), 1f, 5f, 1f, 5f);
            var fill = CreatePanel("Fill", fillArea.transform, new Color(Accent.r, Accent.g, Accent.b, 0.35f), Color.clear, 0f);
            Stretch(fill.rectTransform);

            var handleArea = CreateUIObject("HandleArea", go.transform);
            Stretch(handleArea.GetComponent<RectTransform>(), 4f, 0f, 4f, 0f);
            var handle = CreatePanel("Handle", handleArea.transform, Accent, Color.clear, 0f, true);
            handle.rectTransform.sizeDelta = new Vector2(8f, 12f);

            var sl = go.AddComponent<Slider>();
            sl.minValue = minVal;
            sl.maxValue = maxVal;
            sl.value = Mathf.Clamp(initVal, minVal, maxVal);
            sl.fillRect = fill.rectTransform;
            sl.handleRect = handle.rectTransform;
            sl.targetGraphic = handle;
            sl.transition = Selectable.Transition.None;
            if (onChanged != null) sl.onValueChanged.AddListener(v => onChanged(v));
            return sl;
        }

        public static void SetButtonStyle(
            AeroLabPanelGraphic bg, TextMeshProUGUI lbl, Color fill, Color border, Color text, bool keepBorder = false)
        {
            Color effBorder = keepBorder ? border : Color.clear;
            if (bg != null && (bg.FillColor != fill || bg.BorderColor != effBorder))
            {
                bg.FillColor = fill;
                bg.BorderColor = effBorder;
                bg.SetVerticesDirty();
            }
            if (lbl != null && lbl.color != text)
                lbl.color = text;
        }

        public static void SetTopLeft(RectTransform rt, float x, float y, float w, float h)
        {
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(x, -y);
            rt.sizeDelta = new Vector2(w, h);
        }

        public static void Stretch(RectTransform rt, float left = 0f, float top = 0f, float right = 0f, float bottom = 0f)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.offsetMin = new Vector2(left, bottom);
            rt.offsetMax = new Vector2(-right, -top);
        }

        private sealed class AeroLabHoverRelay : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
        {
            public AeroLabPanelGraphic Graphic;

            public void OnPointerEnter(PointerEventData eventData)
            {
                if (Graphic != null && !Graphic.IsHovered)
                {
                    Graphic.IsHovered = true;
                    Graphic.SetVerticesDirty();
                }
            }

            public void OnPointerExit(PointerEventData eventData)
            {
                if (Graphic != null && Graphic.IsHovered)
                {
                    Graphic.IsHovered = false;
                    Graphic.SetVerticesDirty();
                }
            }

            private void OnDisable()
            {
                if (Graphic != null && Graphic.IsHovered)
                {
                    Graphic.IsHovered = false;
                    Graphic.SetVerticesDirty();
                }
            }
        }
    }
}
