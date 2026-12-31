using Buzz.MachineInterface;
using BuzzGUI.Common;
using BuzzGUI.Common.Settings;
using ReBuzz.Core;
using System;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace ReBuzz.Audio.BurstProtection
{
    public sealed class BurstProtectionEngine
    {
        private readonly DcBlockerStereo _dc = new DcBlockerStereo();
        // Normalized to threshold `scale`: clean signals within [-1, +1] have legitimate sample-to-sample
        // jumps up to 2.0 (+1 to -1 at Nyquist). Clamping at 2.0 leaves all below-threshold frequencies
        // completely undistorted while catching sudden out-of-range burst steps.
        private readonly SlewLimiterStereo _slew = new SlewLimiterStereo(2.0f);
        private EnvelopeFollower _env;

        private readonly ReBuzzCore reBuzz;
        private readonly EngineSettings settings;
        private readonly bool applyToAudioOutput;
        private float scaleMul = 1.0f;
        bool enabled = false;

        private const float SoftKnee = 0.95f;
        private const float SoftKneeWidth = 1.0f - SoftKnee;

        public BurstProtectionEngine(ReBuzzCore reBuzz, bool applyToAudioOutput)
        {
            this.reBuzz = reBuzz;
            this.settings = reBuzz?.EngineSettings ?? Global.EngineSettings;
            this.applyToAudioOutput = applyToAudioOutput;

            UpdateScaleMul();

            if (reBuzz != null)
                reBuzz.PropertyChanged += ReBuzz_PropertyChanged;
            if (settings != null)
                settings.PropertyChanged += ReBuzz_PropertyChanged;

            int sr = Math.Max(1, reBuzz?.SelectedAudioDriverSampleRate ?? 48000);
            _env = new EnvelopeFollower(5f, 20f, sr);
        }

        private void ReBuzz_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "SelectedAudioDriverSampleRate" && reBuzz != null)
            {
                _env = new EnvelopeFollower(5f, 20f, Math.Max(1, reBuzz.SelectedAudioDriverSampleRate));
            }
            else if (e.PropertyName == "BurstProtectionAudioOutput")
            {
                UpdateScaleMul();
            }
            else if (e.PropertyName == "BurstProtectionConnections")
            {
                UpdateScaleMul();
            }
        }

        public void Release()
        {
            if (reBuzz != null)
                reBuzz.PropertyChanged -= ReBuzz_PropertyChanged;
            if (settings != null)
                settings.PropertyChanged -= ReBuzz_PropertyChanged;
        }

        public void Reset()
        {
            _dc.Reset();
            _slew.Reset();
            _env?.Reset();
        }

        void UpdateEnabled()
        {
            if (settings == null)
            {
                enabled = false;
                return;
            }
            bool prev = enabled;
            enabled = applyToAudioOutput && settings.BurstProtectionAudioOutput != BurstProtectionType.Off
                || !applyToAudioOutput && settings.BurstProtectionConnections != BurstProtectionType.Off;
            if (enabled && !prev)
                Reset();
        }

        void UpdateScaleMul()
        {
            UpdateEnabled();
            if (settings == null)
            {
                scaleMul = 1.0f;
                return;
            }
            if (applyToAudioOutput)
            {
                scaleMul = GetAmplitudeForType(settings.BurstProtectionAudioOutput);
            }
            else
            {
                scaleMul = GetAmplitudeForType(settings.BurstProtectionConnections);
            }
        }

        // ======================================================================
        // PROCESS: FLOAT[]
        // ======================================================================
        public void Process(float[] buffer, int offset, int count, bool active, bool buzzScale)
        {
            if (!enabled || buffer == null || count <= 0)
                return;

            float scale = buzzScale ? 32768.0f : 1.0f;

            scale *= scaleMul;

            ProcessFloat(buffer, offset, count, active, scale);
        }

        // ======================================================================
        // PROCESS: SAMPLE[]
        // ======================================================================
        public unsafe void Process(Sample[] samples, int offsetSamples, int sampleCount, bool active, bool buzzScale)
        {
            if (!enabled || samples == null || sampleCount <= 0)
                return;

            float scale = buzzScale ? 32768.0f : 1.0f;

            scale *= scaleMul;

            fixed (Sample* p = samples)
            {
                float* f = (float*)p; // reinterpret Sample[] as float*
                int floatOffset = offsetSamples * 2;
                int floatCount = sampleCount * 2;

                ProcessFloatPtr(f, floatOffset, floatCount, active, scale);
            }
        }

        float GetAmplitudeForType(BurstProtectionType type)
        {
            return type switch
            {
                BurstProtectionType.LimitTo0dB => (float)Decibel.ToAmplitude(0.0f),
                BurstProtectionType.LimitTo3dB => (float)Decibel.ToAmplitude(3.0f),
                BurstProtectionType.LimitTo6dB => (float)Decibel.ToAmplitude(6.0f),
                BurstProtectionType.LimitTo9dB => (float)Decibel.ToAmplitude(9.0f),
                BurstProtectionType.LimitTo12dB => (float)Decibel.ToAmplitude(12.0f),
                _ => 1.0f,
            };
        }

        // ======================================================================
        // INTERNAL FLOAT[] PROCESSOR (SIMD + DSP chain, normalized domain)
        // ======================================================================
        private void ProcessFloat(float[] buffer, int offset, int count, bool active, float scale)
        {
            int end = Math.Min(buffer.Length, offset + (count & ~1));
            int vecSize = Vector<float>.Count;

            int i = offset;
            float invScale = 1.0f / scale;

            if (Vector.IsHardwareAccelerated && vecSize >= 2 && (vecSize & 1) == 0 && end - i >= vecSize)
            {
                Span<float> xBuf = stackalloc float[vecSize];
                var vScale = new Vector<float>(scale);

                for (; i + vecSize <= end; i += vecSize)
                {
                    // Advance envelope once per stereo frame (2 floats) regardless of SIMD width (ISA-independent).
                    for (int lane = 0; lane < vecSize; lane += 2)
                    {
                        float gain = _env.Process(active);

                        float l = buffer[i + lane];
                        l = float.IsFinite(l) ? l * invScale : 0f;
                        l = _dc.ProcessL(l);
                        l = _slew.ProcessL(l);

                        float r = buffer[i + lane + 1];
                        r = float.IsFinite(r) ? r * invScale : 0f;
                        r = _dc.ProcessR(r);
                        r = _slew.ProcessR(r);

                        xBuf[lane] = l * gain;
                        xBuf[lane + 1] = r * gain;
                    }

                    var xVec = new Vector<float>(xBuf);
                    xVec = SoftClipVector(xVec) * vScale;
                    xVec.CopyTo(buffer, i);
                }
            }

            // scalar tail (identical per-frame math and envelope timing)
            for (; i + 1 < end; i += 2)
            {
                float gain = _env.Process(active);

                float l = buffer[i];
                float r = buffer[i + 1];
                l = float.IsFinite(l) ? l * invScale : 0f;
                r = float.IsFinite(r) ? r * invScale : 0f;

                l = _dc.ProcessL(l);
                r = _dc.ProcessR(r);

                l = _slew.ProcessL(l);
                r = _slew.ProcessR(r);

                l *= gain;
                r *= gain;

                l = SoftClipScalar(l);
                r = SoftClipScalar(r);

                buffer[i] = l * scale;
                buffer[i + 1] = r * scale;
            }
        }

        // ======================================================================
        // INTERNAL FLOAT* PROCESSOR (SIMD + DSP chain, normalized domain)
        // ======================================================================
        private unsafe void ProcessFloatPtr(float* ptr, int offset, int count, bool active, float scale)
        {
            int end = offset + (count & ~1);
            int vecSize = Vector<float>.Count;

            int i = offset;
            float invScale = 1.0f / scale;

            if (Vector.IsHardwareAccelerated && vecSize >= 2 && (vecSize & 1) == 0 && end - i >= vecSize)
            {
                Span<float> xBuf = stackalloc float[vecSize];
                var vScale = new Vector<float>(scale);

                for (; i + vecSize <= end; i += vecSize)
                {
                    // Advance envelope once per stereo frame (2 floats) regardless of SIMD width (ISA-independent).
                    for (int lane = 0; lane < vecSize; lane += 2)
                    {
                        float gain = _env.Process(active);

                        float l = ptr[i + lane];
                        l = float.IsFinite(l) ? l * invScale : 0f;
                        l = _dc.ProcessL(l);
                        l = _slew.ProcessL(l);

                        float r = ptr[i + lane + 1];
                        r = float.IsFinite(r) ? r * invScale : 0f;
                        r = _dc.ProcessR(r);
                        r = _slew.ProcessR(r);

                        xBuf[lane] = l * gain;
                        xBuf[lane + 1] = r * gain;
                    }

                    var xVec = new Vector<float>(xBuf);
                    xVec = SoftClipVector(xVec) * vScale;
                    UnsafeWrite(ptr + i, xVec);
                }
            }

            // scalar tail (identical per-frame math and envelope timing)
            for (; i + 1 < end; i += 2)
            {
                float gain = _env.Process(active);

                float l = ptr[i];
                float r = ptr[i + 1];
                l = float.IsFinite(l) ? l * invScale : 0f;
                r = float.IsFinite(r) ? r * invScale : 0f;

                l = _dc.ProcessL(l);
                r = _dc.ProcessR(r);

                l = _slew.ProcessL(l);
                r = _slew.ProcessR(r);

                l *= gain;
                r *= gain;

                l = SoftClipScalar(l);
                r = SoftClipScalar(r);

                ptr[i] = l * scale;
                ptr[i + 1] = r * scale;
            }
        }

        // ======================================================================
        // DC BLOCKER
        // ======================================================================
        private sealed class DcBlockerStereo
        {
            private float _xm1L, _ym1L;
            private float _xm1R, _ym1R;
            private const float R = 0.995f;

            public void Reset()
            {
                _xm1L = _ym1L = 0f;
                _xm1R = _ym1R = 0f;
            }

            public float ProcessL(float x)
            {
                float y = x - _xm1L + R * _ym1L;
                _xm1L = x;
                _ym1L = y;
                return y;
            }

            public float ProcessR(float x)
            {
                float y = x - _xm1R + R * _ym1R;
                _xm1R = x;
                _ym1R = y;
                return y;
            }

            public float ProcessLane(float x, int ch) => ch == 0 ? ProcessL(x) : ProcessR(x);
        }

        // ======================================================================
        // SLEW LIMITER
        // ======================================================================
        private sealed class SlewLimiterStereo
        {
            private float _prevL, _prevR;
            private readonly float _maxDelta;

            public SlewLimiterStereo(float maxDelta)
            {
                _maxDelta = maxDelta;
            }

            public void Reset()
            {
                _prevL = _prevR = 0f;
            }

            public float ProcessL(float x)
            {
                float delta = x - _prevL;
                if (delta > _maxDelta) delta = _maxDelta;
                if (delta < -_maxDelta) delta = -_maxDelta;
                float y = _prevL + delta;
                _prevL = y;
                return y;
            }

            public float ProcessR(float x)
            {
                float delta = x - _prevR;
                if (delta > _maxDelta) delta = _maxDelta;
                if (delta < -_maxDelta) delta = -_maxDelta;
                float y = _prevR + delta;
                _prevR = y;
                return y;
            }

            public float ProcessLane(float x, int ch) => ch == 0 ? ProcessL(x) : ProcessR(x);
        }

        // ======================================================================
        // ENVELOPE FOLLOWER
        // ======================================================================
        private sealed class EnvelopeFollower
        {
            private float _gain;
            private readonly float _attack;
            private readonly float _release;

            public EnvelopeFollower(float attackMs, float releaseMs, int sampleRate)
            {
                int sr = Math.Max(1, sampleRate);
                _attack = 1f / MathF.Max(1f, attackMs * 0.001f * sr);
                _release = 1f / MathF.Max(1f, releaseMs * 0.001f * sr);
            }

            public void Reset()
            {
                _gain = 0f;
            }

            public float Process(bool active)
            {
                float target = active ? 1f : 0f;
                float g = _gain;

                float step = g < target ? _attack : _release;
                g += (target - g) * step;

                _gain = Math.Clamp(g, 0f, 1f);
                return _gain;
            }
        }

        // ======================================================================
        // SOFT CLIPPER (normalized domain: linear below SoftKnee, C1-continuous rational knee to ±1)
        // ======================================================================
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector<float> SoftClipVector(Vector<float> x)
        {
            var absX = Vector.Abs(x);
            var knee = new Vector<float>(SoftKnee);
            var overMask = Vector.GreaterThan(absX, knee);
            if (overMask == Vector<int>.Zero)
                return x;

            var width = new Vector<float>(SoftKneeWidth);
            var one = Vector<float>.One;
            var u = Vector.Max(Vector<float>.Zero, absX - knee) / width;
            var satMag = Vector.Min(one, knee + width * (u / (one + u)));
            var negMask = Vector.LessThan(x, Vector<float>.Zero);
            var signedSat = Vector.ConditionalSelect(negMask, -satMag, satMag);
            return Vector.ConditionalSelect(overMask, signedSat, x);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float SoftClipScalar(float x)
        {
            float absX = MathF.Abs(x);
            if (absX <= SoftKnee)
                return x;

            float u = (absX - SoftKnee) / SoftKneeWidth;
            float mag = MathF.Min(1f, SoftKnee + SoftKneeWidth * (u / (1f + u)));
            return x < 0f ? -mag : mag;
        }

        // ======================================================================
        // SIMD LOAD/STORE HELPERS
        // ======================================================================
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private unsafe static Vector<float> UnsafeRead(float* src)
            => Unsafe.Read<Vector<float>>(src);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private unsafe static void UnsafeWrite(float* dst, Vector<float> v)
            => Unsafe.Write(dst, v);
    }
}
