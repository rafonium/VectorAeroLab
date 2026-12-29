using UnityEngine;
using UnityEngine.UI;

namespace VectorAeroLab.UI
{
    /// <summary>
    /// Crisp pure-vector matte panel graphic with selective 1px structural hairline borders.
    /// </summary>
    public sealed class AeroLabPanelGraphic : MaskableGraphic
    {
        public Color FillColor = AeroLabResources.PanelBg;
        public Color BorderColor = AeroLabResources.Line;
        public float BorderThickness = 1f;
        public bool BorderTop = true;
        public bool BorderBottom = true;
        public bool BorderLeft = true;
        public bool BorderRight = true;

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            Rect r = GetPixelAdjustedRect();
            if (r.width <= 0.1f || r.height <= 0.1f) return;

            if (FillColor.a > 0.001f)
                AeroLabAA.AddQuad(vh, r.xMin, r.yMin, r.xMax, r.yMax, FillColor);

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
