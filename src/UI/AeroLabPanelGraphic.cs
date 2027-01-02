using UnityEngine;
using UnityEngine.UI;

namespace VectorAeroLab.UI
{
    /// <summary>
    /// Crisp pure-vector borderless stepped matte panel graphic with optional hover highlight
    /// and selective 1px functional outlines (drag/focus only).
    /// </summary>
    public sealed class AeroLabPanelGraphic : MaskableGraphic
    {
        public Color FillColor = AeroLabResources.PanelBg;
        public Color BorderColor = Color.clear;
        public float BorderThickness = 1f;
        public bool BorderTop = true;
        public bool BorderBottom = true;
        public bool BorderLeft = true;
        public bool BorderRight = true;

        public bool HoverHighlight = false;
        internal bool IsHovered = false;

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            Rect r = GetPixelAdjustedRect();
            if (r.width <= 0.1f || r.height <= 0.1f) return;

            Color effFill = FillColor;
            if (HoverHighlight && IsHovered)
            {
                if (effFill.a < 0.02f)
                    effFill = new Color(AeroLabResources.Surface1.r, AeroLabResources.Surface1.g, AeroLabResources.Surface1.b, 0.85f);
                else
                    effFill = new Color(
                        Mathf.Min(1f, effFill.r + 0.042f),
                        Mathf.Min(1f, effFill.g + 0.050f),
                        Mathf.Min(1f, effFill.b + 0.064f),
                        Mathf.Min(1f, effFill.a + 0.08f));
            }

            if (effFill.a > 0.001f)
                AeroLabAA.AddQuad(vh, r.xMin, r.yMin, r.xMax, r.yMax, effFill);

            float t = BorderThickness;
            if (t > 0.01f && BorderColor.a > 0.001f)
            {
                if (BorderTop)    AeroLabAA.AddQuad(vh, r.xMin, r.yMax - t, r.xMax, r.yMax, BorderColor);
                if (BorderBottom) AeroLabAA.AddQuad(vh, r.xMin, r.yMin, r.xMax, r.yMin + t, BorderColor);
                if (BorderLeft)   AeroLabAA.AddQuad(vh, r.xMin, r.yMin, r.xMin + t, r.yMax, BorderColor);
                if (BorderRight)  AeroLabAA.AddQuad(vh, r.xMax - t, r.yMin, r.xMax, r.yMax, BorderColor);
            }
        }
    }
}
