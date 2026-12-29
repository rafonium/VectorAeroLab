using System;
using UnityEngine;
using VectorAeroLab.Core;

namespace VectorAeroLab.Rendering
{
    /// <summary>
    /// Zero-GC 3D VAB/SPH aerodynamic stability overlay rendered via Unity GL on EditorCamera:
    /// - Active CoM (Gold) + Dry CoM shift ghost line (Amber)
    /// - True Center of Pressure at active AoA/Mach (Cyan/Amber/Red) + CoM->CoP lever line
    /// - Incoming airflow velocity arrow (exact AoA & sideslip beta angle)
    /// - Total Lift (Green) & Drag (Red-Orange) force vectors at True CoP
    /// - Pitch torque tendency arc + per-flap/elevon saturation diamonds
    /// </summary>
    public sealed class AeroLab3DOverlay : MonoBehaviour
    {
        private static Material _glMat;

        public bool Visible;
        public AeroSweepOutput Data;
        public double TargetAoADeg;
        public double BetaDeg;

        private static void EnsureMaterial()
        {
            if (_glMat != null) return;
            Shader sh = Shader.Find("Hidden/Internal-Colored");
            if (sh == null) sh = Shader.Find("Sprites/Default");
            if (sh == null) return;
            _glMat = new Material(sh) { hideFlags = HideFlags.HideAndDontSave };
            _glMat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            _glMat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            _glMat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            _glMat.SetInt("_ZWrite", 0);
            _glMat.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
        }

        private void OnPostRender()
        {
            if (!Visible || Data == null || !Data.Valid) return;
            EnsureMaterial();
            if (_glMat == null) return;

            CraftBasis basis = CraftBasis.ForCurrentEditor();
            basis.ComputeFlowFrame(TargetAoADeg, BetaDeg, out Vector3 velDir, out Vector3 liftDown, out Vector3 sideways);

            Vector3 com = Data.ActiveCoMWorld;
            Vector3 dryCom = Data.DryCoMWorld;
            float scaleRef = Mathf.Clamp(Data.CraftLengthM * 0.12f, 0.7f, 3.2f);

            GL.PushMatrix();
            _glMat.SetPass(0);
            GL.Begin(GL.LINES);

            // 1. Active CoM marker (crisp gold/amber 3D octahedron + cross)
            DrawOctahedron(com, scaleRef * 0.28f, new Color(0.98f, 0.80f, 0.20f, 0.96f));
            DrawCross3D(com, scaleRef * 0.45f, new Color(1.00f, 0.92f, 0.55f, 0.85f));

            // 2. Dry CoM ghost marker + shift vector (if distinct from active CoM)
            if ((dryCom - com).sqrMagnitude > 0.0064f)
            {
                Color ghostCol = new Color(0.961f, 0.620f, 0.043f, 0.65f);
                DrawOctahedron(dryCom, scaleRef * 0.20f, ghostCol);
                GL.Color(ghostCol);
                GL.Vertex(com);
                GL.Vertex(dryCom);
            }

            // 3. True CoP marker + CoM->CoP lever line + Lift & Drag vectors
            if (Data.Target.HasValidCoP)
            {
                Vector3 cop = Data.Target.CoPWorld;
                Color copCol = Data.Status == StabilityStatus.Saturated
                    ? new Color(0.937f, 0.267f, 0.267f, 0.98f)
                    : (Data.Status == StabilityStatus.Marginal || Data.StaticSlopeKNmPerDeg > 0.02f
                        ? new Color(0.961f, 0.620f, 0.043f, 0.98f)
                        : new Color(0.220f, 0.741f, 0.973f, 0.98f));

                DrawOctahedron(cop, scaleRef * 0.25f, copCol);
                DrawCross3D(cop, scaleRef * 0.38f, copCol);

                // Lever line from CoM to True CoP
                GL.Color(new Color(copCol.r, copCol.g, copCol.b, 0.55f));
                GL.Vertex(com);
                GL.Vertex(cop);

                // Log-scaled Lift (Emerald Green) & Drag (Red-Orange) force arrows anchored at True CoP
                float liftMag = Data.Target.LiftVecWorldKN.magnitude;
                if (liftMag > 0.01f)
                {
                    float lLen = scaleRef * (0.7f + 0.55f * Mathf.Log10(1f + liftMag));
                    DrawArrow(cop, Data.Target.LiftVecWorldKN.normalized, Mathf.Min(lLen, scaleRef * 4.0f),
                        new Color(0.133f, 0.773f, 0.369f, 0.95f));
                }

                float dragMag = Data.Target.DragVecWorldKN.magnitude;
                if (dragMag > 0.01f)
                {
                    float dLen = scaleRef * (0.7f + 0.55f * Mathf.Log10(1f + dragMag));
                    DrawArrow(cop, Data.Target.DragVecWorldKN.normalized, Mathf.Min(dLen, scaleRef * 4.0f),
                        new Color(0.937f, 0.350f, 0.220f, 0.92f));
                }
            }

            // 4. Incoming Airflow Arrow (points along -velDir so pilot immediately sees wind striking belly/nose!)
            Vector3 windDir = -velDir;
            float windOffset = Mathf.Clamp(Data.CraftLengthM * 0.62f, 3.0f, 16.0f);
            Vector3 windStart = com - windDir * (windOffset + scaleRef * 1.4f);
            DrawArrow(windStart, windDir, scaleRef * 1.8f, new Color(0.75f, 0.92f, 1.0f, 0.85f));

            // 5. Pitch Torque Tendency Arc around CoM (visualizes nose-up / nose-down pitching tendency)
            float pTau = Data.Target.PitchTorqueNeutral;
            if (Mathf.Abs(pTau) > 0.1f)
            {
                Color arcCol = Data.Status == StabilityStatus.Saturated
                    ? new Color(0.937f, 0.267f, 0.267f, 0.92f)
                    : (Data.Status == StabilityStatus.Marginal
                        ? new Color(0.961f, 0.620f, 0.043f, 0.85f)
                        : new Color(0.220f, 0.741f, 0.973f, 0.70f));
                DrawPitchArc(com, basis.Forward, basis.Up, scaleRef * 1.1f, pTau > 0f ? 1f : -1f, arcCol);
            }

            // 6. Control surface / StarshipFlap saturation indicators
            for (int i = 0; i < Data.SurfaceDiagCount; i++)
            {
                var d = Data.SurfaceDiags[i];
                Color c = d.Saturation > 1.0f
                    ? new Color(0.937f, 0.267f, 0.267f, 0.95f)
                    : (d.Saturation > 0.75f
                        ? new Color(0.961f, 0.620f, 0.043f, 0.92f)
                        : new Color(0.133f, 0.773f, 0.369f, 0.88f));
                DrawOctahedron(d.WorldPos, scaleRef * (d.IsStarshipFlap ? 0.22f : 0.15f), c);
            }

            GL.End();
            GL.PopMatrix();
        }

        private static void DrawCross3D(Vector3 c, float r, Color col)
        {
            GL.Color(col);
            GL.Vertex(c - Vector3.right * r);   GL.Vertex(c + Vector3.right * r);
            GL.Vertex(c - Vector3.up * r);      GL.Vertex(c + Vector3.up * r);
            GL.Vertex(c - Vector3.forward * r); GL.Vertex(c + Vector3.forward * r);
        }

        private static void DrawOctahedron(Vector3 c, float r, Color col)
        {
            Vector3 px = c + Vector3.right * r, nx = c - Vector3.right * r;
            Vector3 py = c + Vector3.up * r, ny = c - Vector3.up * r;
            Vector3 pz = c + Vector3.forward * r, nz = c - Vector3.forward * r;

            GL.Color(col);
            GL.Vertex(py); GL.Vertex(px); GL.Vertex(py); GL.Vertex(nx);
            GL.Vertex(py); GL.Vertex(pz); GL.Vertex(py); GL.Vertex(nz);
            GL.Vertex(ny); GL.Vertex(px); GL.Vertex(ny); GL.Vertex(nx);
            GL.Vertex(ny); GL.Vertex(pz); GL.Vertex(ny); GL.Vertex(nz);
            GL.Vertex(px); GL.Vertex(pz); GL.Vertex(pz); GL.Vertex(nx);
            GL.Vertex(nx); GL.Vertex(nz); GL.Vertex(nz); GL.Vertex(px);
        }

        private static void DrawArrow(Vector3 origin, Vector3 dir, float length, Color col)
        {
            if (length < 0.05f) return;
            Vector3 tip = origin + dir * length;
            Vector3 perp1 = Vector3.Cross(dir, Mathf.Abs(dir.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
            Vector3 perp2 = Vector3.Cross(dir, perp1).normalized;
            float headLen = Mathf.Min(length * 0.26f, 0.55f);
            float headRad = headLen * 0.42f;
            Vector3 baseH = tip - dir * headLen;

            GL.Color(col);
            GL.Vertex(origin); GL.Vertex(tip);
            GL.Vertex(tip); GL.Vertex(baseH + perp1 * headRad);
            GL.Vertex(tip); GL.Vertex(baseH - perp1 * headRad);
            GL.Vertex(tip); GL.Vertex(baseH + perp2 * headRad);
            GL.Vertex(tip); GL.Vertex(baseH - perp2 * headRad);
        }

        private static void DrawPitchArc(Vector3 center, Vector3 forward, Vector3 up, float radius, float sign, Color col)
        {
            const int segs = 12;
            float startDeg = -22f * sign;
            float endDeg = 42f * sign;
            GL.Color(col);
            Vector3 prev = Vector3.zero;
            for (int i = 0; i <= segs; i++)
            {
                float rad = Mathf.Lerp(startDeg, endDeg, i / (float)segs) * Mathf.Deg2Rad;
                Vector3 pt = center + (forward * Mathf.Cos(rad) + up * Mathf.Sin(rad)) * radius;
                if (i > 0) { GL.Vertex(prev); GL.Vertex(pt); }
                prev = pt;
            }
            float endRad = endDeg * Mathf.Deg2Rad;
            Vector3 tangent = (-forward * Mathf.Sin(endRad) + up * Mathf.Cos(endRad)) * sign;
            Vector3 radial = (forward * Mathf.Cos(endRad) + up * Mathf.Sin(endRad));
            Vector3 tip = center + radial * radius;
            float h = radius * 0.16f;
            GL.Vertex(tip); GL.Vertex(tip - tangent * h + radial * (h * 0.5f));
            GL.Vertex(tip); GL.Vertex(tip - tangent * h - radial * (h * 0.5f));
        }
    }
}
