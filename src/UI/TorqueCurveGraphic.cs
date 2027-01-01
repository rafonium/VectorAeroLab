using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using VectorAeroLab.Core;

namespace VectorAeroLab.UI
{
    /// <summary>
    /// Hero interactive pure-vector Pitch Torque & Control Authority graph (-15 deg to +90 deg AoA):
    /// - Shaded Emerald Aero Control Authority envelope (MinAuth..MaxAuth)
    /// - Optional outer Cyan RCS/RW authority envelope
    /// - Crisp Amber Neutral Pitch Torque curve with natural trim-crossing markers (green=stable, red=unstable)
    /// - Click or drag anywhere on the chart to scrub Target AoA live!
    /// Zero GC per redraw.
    /// </summary>
    public sealed class TorqueCurveGraphic : MaskableGraphic, IPointerDownHandler, IDragHandler
    {
        public AeroSweepOutput Data;
        public float TargetAoADeg = 45f;
        public bool IncludeRcs;
        public float ScaleMaxTorqueKNm { get; private set; } = 10f;

        public Action<float> OnAoAScrubbed;

        private readonly Vector2[] _neutralPts = new Vector2[AeroSweepOutput.SweepSamples];
        private readonly Vector2[] _minPts = new Vector2[AeroSweepOutput.SweepSamples];
        private readonly Vector2[] _maxPts = new Vector2[AeroSweepOutput.SweepSamples];
        private readonly Vector2[] _rcsMinPts = new Vector2[AeroSweepOutput.SweepSamples];
        private readonly Vector2[] _rcsMaxPts = new Vector2[AeroSweepOutput.SweepSamples];

        private const float PadLeft = 8f;
        private const float PadRight = 8f;
        private const float PadTop = 10f;
        private const float PadBottom = 16f;

        private static readonly Color BgWell    = new Color(0.020f, 0.027f, 0.043f, 1.00f);
        private static readonly Color GridLine  = new Color(1.00f, 1.00f, 1.00f, 0.065f);
        private static readonly Color ZeroLine  = new Color(1.00f, 1.00f, 1.00f, 0.24f);
        private static readonly Color AeroBand  = new Color(0.133f, 0.773f, 0.369f, 0.17f);
        private static readonly Color AeroEdge  = new Color(0.133f, 0.773f, 0.369f, 0.50f);
        private static readonly Color RcsBand   = new Color(0.220f, 0.741f, 0.973f, 0.10f);
        private static readonly Color RcsEdge   = new Color(0.220f, 0.741f, 0.973f, 0.32f);

        public float RangeMinAoA { get; private set; } = AeroSweepOutput.SweepMinAoA;
        public float RangeMaxAoA { get; private set; } = AeroSweepOutput.SweepMaxAoA;

        public void Refresh(AeroSweepOutput data, float targetAoA, bool includeRcs, float minAoA, float maxAoA)
        {
            Data = data;
            TargetAoADeg = targetAoA;
            IncludeRcs = includeRcs;
            RangeMinAoA = minAoA;
            RangeMaxAoA = Mathf.Max(minAoA + 10f, maxAoA);
            ComputeScale();
            SetVerticesDirty();
        }

        private void ComputeScale()
        {
            float maxAbs = 1.0f;
            if (Data != null && Data.Valid)
            {
                for (int i = 0; i < AeroSweepOutput.SweepSamples; i++)
                {
                    var p = Data.Curve[i];
                    maxAbs = Mathf.Max(maxAbs, Mathf.Abs(p.PitchTorqueNeutral));
                    maxAbs = Mathf.Max(maxAbs, Mathf.Abs(p.PitchTorqueMinAuth));
                    maxAbs = Mathf.Max(maxAbs, Mathf.Abs(p.PitchTorqueMaxAuth));
                    if (IncludeRcs)
                    {
                        maxAbs = Mathf.Max(maxAbs, Mathf.Abs(p.PitchTorqueMinWithRcs));
                        maxAbs = Mathf.Max(maxAbs, Mathf.Abs(p.PitchTorqueMaxWithRcs));
                    }
                }
            }

            // Round scale cleanly to 1 / 2 / 5 * 10^n for steady visual readability
            float exp = Mathf.Pow(10f, Mathf.Floor(Mathf.Log10(maxAbs)));
            float norm = maxAbs / exp;
            float nice = norm <= 1.2f ? 1.2f : (norm <= 2.5f ? 2.5f : (norm <= 5f ? 5f : 10f));
            ScaleMaxTorqueKNm = nice * exp * 1.05f;
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            Rect r = GetPixelAdjustedRect();
            if (r.width <= 16f || r.height <= 16f) return;
            float aa = AeroLabAA.GetAaWidth(this);

            // Recessed chart well
            AeroLabAA.AddQuad(vh, r.xMin, r.yMin, r.xMax, r.yMax, BgWell);

            float x0 = r.xMin + PadLeft;
            float x1 = r.xMax - PadRight;
            float y0 = r.yMin + PadBottom;
            float y1 = r.yMax - PadTop;
            float pw = x1 - x0;
            float ph = y1 - y0;
            if (pw <= 8f || ph <= 8f) return;

            float yZero = (y0 + y1) * 0.5f;

            // Vertical AoA gridlines adapting cleanly to PLANE (-5..55) vs FULL (-15..90) range
            int stepDeg = (RangeMaxAoA - RangeMinAoA) <= 65f ? 10 : 15;
            int firstDeg = Mathf.CeilToInt(RangeMinAoA / stepDeg) * stepDeg;
            for (int deg = firstDeg; deg <= (int)RangeMaxAoA; deg += stepDeg)
            {
                float gx = AoAToX(deg, x0, pw);
                Color gc = (deg == 0 || deg == 30 || deg == 45 || deg == 90) ? new Color(1f, 1f, 1f, 0.12f) : GridLine;
                AeroLabAA.AddQuad(vh, gx - 0.5f, y0, gx + 0.5f, y1, gc);
            }

            // Horizontal +/- 50% torque hairlines + solid Torque=0 reference axis
            AeroLabAA.AddQuad(vh, x0, Mathf.Lerp(y0, y1, 0.25f) - 0.5f, x1, Mathf.Lerp(y0, y1, 0.25f) + 0.5f, GridLine);
            AeroLabAA.AddQuad(vh, x0, Mathf.Lerp(y0, y1, 0.75f) - 0.5f, x1, Mathf.Lerp(y0, y1, 0.75f) + 0.5f, GridLine);
            AeroLabAA.AddQuad(vh, x0, yZero - 0.5f, x1, yZero + 0.5f, ZeroLine);

            if (Data != null && Data.Valid)
            {
                int n = AeroSweepOutput.SweepSamples;
                float invMax = 1f / Mathf.Max(0.1f, ScaleMaxTorqueKNm);

                for (int i = 0; i < n; i++)
                {
                    var p = Data.Curve[i];
                    float px = AoAToX(p.AoADeg, x0, pw);
                    _neutralPts[i] = new Vector2(px, TorqueToY(p.PitchTorqueNeutral, yZero, ph * 0.5f, invMax));
                    _minPts[i] = new Vector2(px, TorqueToY(p.PitchTorqueMinAuth, yZero, ph * 0.5f, invMax));
                    _maxPts[i] = new Vector2(px, TorqueToY(p.PitchTorqueMaxAuth, yZero, ph * 0.5f, invMax));
                    if (IncludeRcs)
                    {
                        _rcsMinPts[i] = new Vector2(px, TorqueToY(p.PitchTorqueMinWithRcs, yZero, ph * 0.5f, invMax));
                        _rcsMaxPts[i] = new Vector2(px, TorqueToY(p.PitchTorqueMaxWithRcs, yZero, ph * 0.5f, invMax));
                    }
                }

                // 1. Optional outer RCS/RW authority band
                if (IncludeRcs && Data.RcsPitchTorqueKNm > 0.05f)
                {
                    AddBandStrip(vh, _rcsMinPts, _rcsMaxPts, n, RcsBand);
                    AeroLabAA.AddPolyline(vh, _rcsMinPts, n, 1.0f, RcsEdge, aa);
                    AeroLabAA.AddPolyline(vh, _rcsMaxPts, n, 1.0f, RcsEdge, aa);
                }

                // 2. Aero Control Authority envelope (MinAuth .. MaxAuth)
                AddBandStrip(vh, _minPts, _maxPts, n, AeroBand);
                AeroLabAA.AddPolyline(vh, _minPts, n, 1.25f, AeroEdge, aa);
                AeroLabAA.AddPolyline(vh, _maxPts, n, 1.25f, AeroEdge, aa);

                // 3. Neutral Pitch Torque curve
                AeroLabAA.AddPolyline(vh, _neutralPts, n, 2.0f, AeroLabResources.Amber, aa);

                // 4. Natural trim zero-crossings (green solid = statically stable, red ring = statically unstable)
                for (int i = 0; i < n - 1; i++)
                {
                    float t0 = Data.Curve[i].PitchTorqueNeutral;
                    float t1 = Data.Curve[i + 1].PitchTorqueNeutral;
                    if ((t0 <= 0f && t1 >= 0f) || (t0 >= 0f && t1 <= 0f))
                    {
                        float denom = t1 - t0;
                        if (Mathf.Abs(denom) < 1e-5f) continue;
                        float frac = Mathf.Clamp01(-t0 / denom);
                        float cx = Mathf.Lerp(_neutralPts[i].x, _neutralPts[i + 1].x, frac);
                        bool stable = denom < 0f;
                        if (stable)
                            AeroLabAA.AddCircleFilled(vh, new Vector2(cx, yZero), 3.4f, 16, AeroLabResources.Ok, aa);
                        else
                            AeroLabAA.AddCircleOutline(vh, new Vector2(cx, yZero), 3.8f, 16, 1.5f, AeroLabResources.Danger, aa);
                    }
                }

                // 5. Active Target AoA vertical cursor + trim effort bar from zero to Neutral torque
                float tx = AoAToX(TargetAoADeg, x0, pw);
                AeroLabAA.AddQuad(vh, tx - 0.5f, y0, tx + 0.5f, y1, new Color(0.220f, 0.741f, 0.973f, 0.55f));

                float tNeutY = TorqueToY(Data.Target.PitchTorqueNeutral, yZero, ph * 0.5f, invMax);
                Color trimBarCol = Data.Status == StabilityStatus.Saturated
                    ? AeroLabResources.Danger
                    : (Data.Status == StabilityStatus.Marginal ? AeroLabResources.Amber : AeroLabResources.Ok);
                AeroLabAA.AddLine(vh, new Vector2(tx, yZero), new Vector2(tx, tNeutY), 2.8f, trimBarCol, aa);
                AeroLabAA.AddCircleFilled(vh, new Vector2(tx, tNeutY), 3.8f, 18, AeroLabResources.Accent, aa);
                AeroLabAA.AddCircleOutline(vh, new Vector2(tx, tNeutY), 5.6f, 18, 1.1f, trimBarCol, aa);
            }

            // 1px outer well seam
            AeroLabAA.AddQuad(vh, r.xMin, r.yMax - 1f, r.xMax, r.yMax, AeroLabResources.Line);
            AeroLabAA.AddQuad(vh, r.xMin, r.yMin, r.xMax, r.yMin + 1f, AeroLabResources.Line);
            AeroLabAA.AddQuad(vh, r.xMin, r.yMin, r.xMin + 1f, r.yMax, AeroLabResources.Line);
            AeroLabAA.AddQuad(vh, r.xMax - 1f, r.yMin, r.xMax, r.yMax, AeroLabResources.Line);
        }

        private static void AddBandStrip(VertexHelper vh, Vector2[] lo, Vector2[] hi, int n, Color col)
        {
            if (col.a <= 0.001f || n < 2) return;
            Color32 c = col;
            int bi = vh.currentVertCount;
            for (int i = 0; i < n; i++)
            {
                vh.AddVert(new Vector3(lo[i].x, lo[i].y, 0f), c, Vector2.zero);
                vh.AddVert(new Vector3(hi[i].x, hi[i].y, 0f), c, Vector2.zero);
            }
            for (int i = 0; i < n - 1; i++)
            {
                int i0 = bi + i * 2;
                int j0 = i0 + 2;
                vh.AddTriangle(i0, i0 + 1, j0 + 1);
                vh.AddTriangle(i0, j0 + 1, j0);
            }
        }

        private float AoAToX(float aoaDeg, float x0, float pw)
        {
            float frac = Mathf.Clamp01((aoaDeg - RangeMinAoA) / Mathf.Max(1f, RangeMaxAoA - RangeMinAoA));
            return x0 + frac * pw;
        }

        private static float TorqueToY(float torqueKNm, float yZero, float halfH, float invMax)
        {
            float norm = Mathf.Clamp(torqueKNm * invMax, -1f, 1f);
            return yZero + norm * halfH;
        }

        public void OnPointerDown(PointerEventData eventData) => ScrubFromPointer(eventData);
        public void OnDrag(PointerEventData eventData) => ScrubFromPointer(eventData);

        private void ScrubFromPointer(PointerEventData e)
        {
            Rect r = GetPixelAdjustedRect();
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rectTransform, e.position, e.pressEventCamera, out Vector2 lp))
                return;
            float pw = Mathf.Max(8f, r.width - PadLeft - PadRight);
            float frac = Mathf.Clamp01((lp.x - (r.xMin + PadLeft)) / pw);
            float aoa = Mathf.Round((RangeMinAoA + frac * (RangeMaxAoA - RangeMinAoA)) * 2f) * 0.5f;
            TargetAoADeg = aoa;
            OnAoAScrubbed?.Invoke(aoa);
        }
    }
}
