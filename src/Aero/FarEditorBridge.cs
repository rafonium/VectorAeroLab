using System;
using System.Reflection;
using UnityEngine;

namespace VectorAeroLab.Aero
{
    /// <summary>
    /// Soft-optional compiled-delegate bridge to FARRedux's additive Editor Aero API
    /// (FARAPI.IsEditorAeroReady, EditorVoxelVersion, TryEvaluateEditorAero).
    /// Zero hard DLL dependency on FerramAerospaceResearch.dll!
    /// </summary>
    public sealed class FarEditorBridge
    {
        private delegate bool EvalEditorDelegate(
            CelestialBody body,
            double altitude,
            double mach,
            double alphaDeg,
            double betaDeg,
            double pitchInput,
            double yawInput,
            double rollInput,
            Vector3 comOverride,
            bool useComOverride,
            out Vector3 forceKN,
            out Vector3 torqueKNm,
            out double cl,
            out double cd,
            out double cm,
            out double cn,
            out double cRoll,
            out double refArea,
            out double refMac,
            out double refSpan);

        private Func<bool> _isReady;
        private Func<int> _voxelVer;
        private EvalEditorDelegate _evalEditor;

        public bool IsFarInstalled { get; private set; }
        public bool HasEditorApi => _evalEditor != null;
        public bool IsReady => _isReady != null && SafeIsReady();
        public int VoxelVersion => _voxelVer != null ? SafeVoxelVer() : 0;

        public FarEditorBridge()
        {
            ResolveOnce();
        }

        private void ResolveOnce()
        {
            try
            {
                Assembly farAsm = null;
                foreach (var la in AssemblyLoader.loadedAssemblies)
                {
                    if (la.assembly != null && la.assembly.GetName().Name == "FerramAerospaceResearch")
                    {
                        farAsm = la.assembly;
                        break;
                    }
                }
                if (farAsm == null) return;
                IsFarInstalled = true;

                Type tApi = farAsm.GetType("FerramAerospaceResearch.FARAPI");
                if (tApi == null) return;

                const BindingFlags ps = BindingFlags.Public | BindingFlags.Static;
                MethodInfo mReady = tApi.GetMethod("IsEditorAeroReady", ps, null, Type.EmptyTypes, null);
                MethodInfo mVer = tApi.GetMethod("EditorVoxelVersion", ps, null, Type.EmptyTypes, null);
                MethodInfo mEval = tApi.GetMethod("TryEvaluateEditorAero", ps);

                if (mReady != null)
                    _isReady = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), mReady);
                if (mVer != null)
                    _voxelVer = (Func<int>)Delegate.CreateDelegate(typeof(Func<int>), mVer);
                if (mEval != null)
                    _evalEditor = (EvalEditorDelegate)Delegate.CreateDelegate(typeof(EvalEditorDelegate), mEval);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[VectorAeroLab] FarEditorBridge init fallback (Stock mode): " + ex.Message);
            }
        }

        private bool SafeIsReady()
        {
            try { return _isReady(); } catch { return false; }
        }

        private int SafeVoxelVer()
        {
            try { return _voxelVer(); } catch { return 0; }
        }

        public bool TryEvaluate(
            CelestialBody body,
            double altitude,
            double mach,
            double alphaDeg,
            double betaDeg,
            double pitchInput,
            double yawInput,
            double rollInput,
            Vector3 comOverride,
            bool useComOverride,
            out Vector3 forceKN,
            out Vector3 torqueKNm,
            out double cl,
            out double cd,
            out double cm,
            out double cn,
            out double cRoll,
            out double refArea,
            out double refMac,
            out double refSpan)
        {
            if (_evalEditor == null)
            {
                forceKN = torqueKNm = Vector3.zero;
                cl = cd = cm = cn = cRoll = refArea = refMac = refSpan = 0.0;
                return false;
            }
            try
            {
                return _evalEditor(
                    body, altitude, mach, alphaDeg, betaDeg,
                    pitchInput, yawInput, rollInput, comOverride, useComOverride,
                    out forceKN, out torqueKNm, out cl, out cd, out cm, out cn, out cRoll,
                    out refArea, out refMac, out refSpan);
            }
            catch
            {
                forceKN = torqueKNm = Vector3.zero;
                cl = cd = cm = cn = cRoll = refArea = refMac = refSpan = 0.0;
                return false;
            }
        }
    }
}
