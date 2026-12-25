#nullable disable
// Dye Essence (docs/specs/dye-essence.md §4.12): the Spectral engine, the resynthesis half. A voice reads the
// sample's model (SpectralModel.cs) at a time position: each tick it works out, for each of the 64 partial slots,
// the frequency and amplitude the model has there (between two frames, over up to five taps of time when Blur is
// on), moves them by the controls (pitch with the key, Formant keep, Harmonic snap, Stretch, Tilt, Tonal/Noise,
// Partials), and hands them to the Harmonic engine's phasor bank (HarmonicEngine.cs: four partials to a 128-bit
// vector, a rotation and a level ramp each, the same bits on every lane implementation). The residual is band-
// filtered noise: 24 biquad band-passes in six vectors, their gains following the model's band levels.
// Like the Harmonic and Modal engines it renders beside the lanes (RenderExt).

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Threading;
using System.Threading.Tasks;
using NeoBuzz.Dsp;
using NeoBuzz.Sampler;

namespace NeoBuzz.DyeEssence
{
    internal sealed class SpectralEngine : IEngine
    {
        public TableArena TableOf(OscSettings os) => null;
        public float PositionOf(OscSettings os) => os.Position;
        public float DriftCents(OscSettings os, float r) => 0f;
    }

    /// <summary>The built-in samples' models, made by the analysis in the background once per process (as the samples are).</summary>
    internal static class SpectralSources
    {
        public const int Count = 5;
        static readonly SpectralModel[] built = new SpectralModel[Count];
        static readonly NeoBuzz.Wave.BackgroundBuilds builds = new NeoBuzz.Wave.BackgroundBuilds(Count, i => Volatile.Write(ref built[i], Make(i)));

        public static SpectralModel Get(int index)
        {
            if (index < 0 || index >= built.Length) return null;
            var t = Volatile.Read(ref built[index]);
            if (t != null) return t;
            builds.Request(index);
            return null;
        }

        public static bool AllBuilt()
        {
            bool all = true;
            for (int i = 0; i < built.Length; i++)
                if (Get(i) == null && !builds.Settled(i)) all = false;
            return all;
        }

        /// <summary>
        /// A user sample's analysis (Dye Essence's slots, Learn Spectral) is over: clears <paramref name="analysing"/> if it still holds
        /// <paramref name="cts"/>, and resets <paramref name="progress"/> to -1 only if no newer analysis has taken the field, so a cancelled
        /// one that finishes late leaves the newer one's progress alone.
        /// </summary>
        internal static void EndAnalysis(ref CancellationTokenSource analysing, CancellationTokenSource cts, ref float progress)
        {
            var was = Interlocked.CompareExchange(ref analysing, null, cts);
            if (ReferenceEquals(was, cts) || was == null) Volatile.Write(ref progress, -1f);
        }

        public static SpectralModel GetNow(int index)
        {
            var t = Volatile.Read(ref built[index]);
            if (t != null) return t;
            t = Make(index);
            Volatile.Write(ref built[index], t);
            builds.MarkDone(index);
            return t;
        }

        static SpectralModel Make(int index)
        {
            var layer = SampleSources.GetNow(index);
            return SpectralAnalysis.Analyse(MonoOf(layer), layer.Rate, name: SampleSources.Names[index]);
        }

        /// <summary>The sample's channels mixed to mono, as the analysis reads it.</summary>
        public static float[] MonoOf(SampleLayer layer)
        {
            var x = new float[layer.Length];
            var l = layer.Left[0];
            var r = layer.Stereo ? layer.Right[0] : null;
            for (int i = 0; i < x.Length; i++) x[i] = r == null ? l[SampleLayer.Pad + i] : 0.5f * (l[SampleLayer.Pad + i] + r[SampleLayer.Pad + i]);
            return x;
        }
    }

    internal sealed partial class NoteBank
    {
        /// <summary>A slot's partials times its unison voices, at most, a note (the Harmonic engine's budget, <see cref="HarmBudget"/>).</summary>
        const int SpecBands = SpectralModel.Bands, SpecGroups = SpectralModel.Bands / 4, SpecSlots = SpectralModel.MaxPartials;

        sealed class SpectralSlab
        {
            public readonly double[] Elapsed;
            public readonly Vector128<uint>[] RngV;
            public readonly bool[] NzOn;
            public readonly float[] PanL, PanR;
            public readonly Vector128<float>[] Z1, Z2, Z3, Z4, G, DG;
            public readonly float[] Turns;
            public readonly float[] Amp = new float[SpecSlots], Freq = new float[SpecSlots];
            public readonly float[] CacheAmp, CacheFreq;
            public readonly int[] CacheFrame;
            public readonly float[] CacheKey;
            public readonly float[] SumA = new float[SpecSlots], SumF = new float[SpecSlots], Env = new float[SpecSlots];
            public readonly float[] Noise = new float[SpecBands], NoiseTarget = new float[SpecBands];
            public readonly Vector128<float>[] B0 = new Vector128<float>[3 * SpecGroups], B2 = new Vector128<float>[3 * SpecGroups],
                A1 = new Vector128<float>[3 * SpecGroups], A2 = new Vector128<float>[3 * SpecGroups];
            public readonly float[] Cal = new float[3 * SpecBands];
            public readonly float[] PrepB0 = new float[SpecBands], PrepB2 = new float[SpecBands], PrepA1 = new float[SpecBands], PrepA2 = new float[SpecBands];
            public float PreparedRate;

            public SpectralSlab(int slots, int voices)
            {
                Elapsed = new double[slots];
                RngV = new Vector128<uint>[slots * SpecGroups];
                NzOn = new bool[slots];
                PanL = new float[slots]; PanR = new float[slots];
                Z1 = new Vector128<float>[slots * SpecGroups]; Z2 = new Vector128<float>[slots * SpecGroups];
                Z3 = new Vector128<float>[slots * SpecGroups]; Z4 = new Vector128<float>[slots * SpecGroups];
                G = new Vector128<float>[slots * SpecGroups]; DG = new Vector128<float>[slots * SpecGroups];
                Turns = new float[voices * SpecSlots];
                CacheAmp = new float[slots * SpecEntries * SpecSlots];
                CacheFreq = new float[slots * SpecEntries * SpecSlots];
                CacheFrame = new int[slots * SpecEntries];
                CacheKey = new float[slots * SpecEntries * 6];
            }
        }

        SpectralSlab spectralSlab;
        int wantSpectral;
        // Read by StreamEngines.ExtControl before a slab exists (768 B).
        readonly SpectralModel[] spModel = new SpectralModel[Notes * Oscillators];
        // Bound lazily when Spectral is active.
        double[] spElapsed;
        Vector128<uint>[] spRngV;
        bool[] spNzOn;
        float[] spPanL, spPanR;
        Vector128<float>[] spZ1, spZ2, spZ3, spZ4, spG, spDG;
        float[] spTurns, spAmp, spFreq;
        const int SpecTaps = 5, SpecEntries = SpecTaps * 2;
        float[] spCacheAmp, spCacheFreq;
        int[] spCacheFrame;
        float[] spCacheKey;
        float[] spSumA, spSumF, spEnv, spNoise, spNoiseTarget;
        Vector128<float>[] spB0, spB2, spA1, spA2;
        float[] spCal;

        SpectralSlab BuildSpectralSlab()
        {
            var existing = System.Threading.Volatile.Read(ref spectralSlab);
            if (existing != null) return existing;
            var created = new SpectralSlab(slabNotes * Oscillators, slabNotes * slabOscillators * slabUnison);
            SpecPrepare(created, sampleRate);
            return System.Threading.Interlocked.CompareExchange(ref spectralSlab, created, null) ?? created;
        }

        bool EnsureSpectral()
        {
            if (spTurns != null && hC != null) return true;
            var hs = System.Threading.Volatile.Read(ref harmonicSlab);
            var ss = System.Threading.Volatile.Read(ref spectralSlab);
            if (hs == null || ss == null)
            {
                if (asyncSlabs) { RequestSlab(ref wantSpectral); return false; }
                BuildHarmonicSlab();
                ss = BuildSpectralSlab();
            }
            EnsureHarmonic();
            if (ss.PreparedRate != sampleRate) SpecPrepare(ss, sampleRate);
            spElapsed = ss.Elapsed; spRngV = ss.RngV; spNzOn = ss.NzOn; spPanL = ss.PanL; spPanR = ss.PanR;
            spZ1 = ss.Z1; spZ2 = ss.Z2; spZ3 = ss.Z3; spZ4 = ss.Z4; spG = ss.G; spDG = ss.DG;
            spTurns = ss.Turns; spAmp = ss.Amp; spFreq = ss.Freq;
            spCacheAmp = ss.CacheAmp; spCacheFreq = ss.CacheFreq; spCacheFrame = ss.CacheFrame; spCacheKey = ss.CacheKey;
            spSumA = ss.SumA; spSumF = ss.SumF; spEnv = ss.Env; spNoise = ss.Noise; spNoiseTarget = ss.NoiseTarget;
            spB0 = ss.B0; spB2 = ss.B2; spA1 = ss.A1; spA2 = ss.A2; spCal = ss.Cal;
            return true;
        }

        /// <summary>Blur's widest reach in seconds either side at 100 %; the taps' weights (1 2 3 2 1) / 9.</summary>
        const float BlurSeconds = 0.3f;

        static int OvIndex(int ov) => ov >= 4 ? 2 : ov >= 2 ? 1 : 0;

        /// <summary>The noise's band-pass filters for each oversampling at the sample rate (0 B allocated: uses the slab's own scratch).</summary>
        const double BandWiden = 1.5;

        static void SpecPrepare(SpectralSlab s, float sr)
        {
            if (s.PreparedRate == sr) return;
            var b0 = s.PrepB0; var b2 = s.PrepB2; var a1 = s.PrepA1; var a2 = s.PrepA2;
            for (int oi = 0; oi < 3; oi++)
            {
                double vr = sr * (1 << oi);
                for (int b = 0; b < SpecBands; b++)
                {
                    double lo = SpectralModel.BandEdges[b], hi = b == SpecBands - 1 ? 16000.0 : SpectralModel.BandEdges[b + 1];
                    double f0 = b == 0 ? 50.0 : Math.Sqrt(lo * hi);
                    double q = f0 / (BandWiden * (hi - lo));   // two such sections in a row: each wider, so the pair covers the band
                    double w0 = 2.0 * Math.PI * Math.Min(f0, 0.45 * vr) / vr;
                    double alpha = PortableMath.Sin(w0) / (2.0 * q);
                    double a0 = 1.0 + alpha;
                    double cb0 = alpha / a0, cb2 = -alpha / a0, ca1 = -2.0 * PortableMath.Cos(w0) / a0, ca2 = (1.0 - alpha) / a0;
                    b0[b] = (float)cb0; b2[b] = (float)cb2; a1[b] = (float)ca1; a2[b] = (float)ca2;
                    // The variance gain on white noise: the impulse response's energy (a unit variance in, this out).
                    double z1 = 0, z2 = 0, y1 = 0, y2 = 0, e = 0;
                    for (int i = 0; i < 16384; i++)
                    {
                        double x = i == 0 ? 1.0 : 0.0;
                        double y = cb0 * x + z1;
                        z1 = -ca1 * y + z2;
                        z2 = cb2 * x - ca2 * y;
                        double w = cb0 * y + y1;
                        y1 = -ca1 * w + y2;
                        y2 = cb2 * y - ca2 * w;
                        e += w * w;
                    }
                    s.Cal[oi * SpecBands + b] = (float)Math.Sqrt(e);
                }
                for (int g = 0; g < SpecGroups; g++)
                {
                    s.B0[oi * SpecGroups + g] = Vector128.Create(b0[4 * g], b0[4 * g + 1], b0[4 * g + 2], b0[4 * g + 3]);
                    s.B2[oi * SpecGroups + g] = Vector128.Create(b2[4 * g], b2[4 * g + 1], b2[4 * g + 2], b2[4 * g + 3]);
                    s.A1[oi * SpecGroups + g] = Vector128.Create(a1[4 * g], a1[4 * g + 1], a1[4 * g + 2], a1[4 * g + 3]);
                    s.A2[oi * SpecGroups + g] = Vector128.Create(a2[4 * g], a2[4 * g + 1], a2[4 * g + 2], a2[4 * g + 3]);
                }
            }
            s.PreparedRate = sr;
        }

        /// <summary>2^x in single precision from a polynomial (no libm: the same bits everywhere); good to about 1e-7 relative.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static float Exp2F(float x)
        {
            x = x < -60f ? -60f : x > 30f ? 30f : x;
            float fl = MathF.Floor(x);
            float g = x - fl - 0.5f;
            float g2 = g * g;
            // e^(g ln 2) to the sixth degree on -0.5 … 0.5, times 2^0.5.
            float p = 1f + g * (0.69314718f + g * (0.24022651f + g * (0.05550411f + g * (0.00961813f + g * (0.00133336f + g * 0.00015403f)))));
            return p * 1.41421356f * BitConverter.Int32BitsToSingle(((int)fl + 127) << 23);
        }

        /// <summary>
        /// <see cref="SinCosTurns"/> for four phases at once: the same operations in the same order on each lane, so the same bits as the scalar one.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void SinCosTurns4(Vector128<float> turns, out Vector128<float> sin, out Vector128<float> cos)
        {
            var t = turns - Vector128.Floor(turns);
            var x = t * Vector128.Create(4f);
            var q = Vector128.ConvertToInt32(x);
            var th = (x - Vector128.ConvertToSingle(q)) * Vector128.Create(1.57079637f);
            var th2 = th * th;
            var s = th * (Vector128.Create(1f) + th2 * (Vector128.Create(-1f / 6f) + th2 * (Vector128.Create(1f / 120f) + th2 * (Vector128.Create(-1f / 5040f) + th2 * (Vector128.Create(1f / 362880f) + th2 * Vector128.Create(-1f / 39916800f))))));
            var c = Vector128.Create(1f) + th2 * (Vector128.Create(-0.5f) + th2 * (Vector128.Create(1f / 24f) + th2 * (Vector128.Create(-1f / 720f) + th2 * (Vector128.Create(1f / 40320f) + th2 * (Vector128.Create(-1f / 3628800f) + th2 * Vector128.Create(1f / 479001600f))))));
            var qq = q & Vector128.Create(3);
            var m0 = Vector128.Equals(qq, Vector128<int>.Zero).AsSingle();
            var m1 = Vector128.Equals(qq, Vector128.Create(1)).AsSingle();
            var m2 = Vector128.Equals(qq, Vector128.Create(2)).AsSingle();
            sin = Vector128.ConditionalSelect(m0, s, Vector128.ConditionalSelect(m1, c, Vector128.ConditionalSelect(m2, -s, -c)));
            cos = Vector128.ConditionalSelect(m0, c, Vector128.ConditionalSelect(m1, -s, Vector128.ConditionalSelect(m2, -c, s)));
        }

        void SpecInit(int note, int o, int no)
        {
            var os = S.Osc[o];
            spElapsed[no] = 0;
            spModel[no] = os.Spectrum;
            spNzOn[no] = false;
            int zb = no * SpecGroups;
            for (int g = 0; g < SpecGroups; g++)
            {
                spZ1[zb + g] = spZ2[zb + g] = spZ3[zb + g] = spZ4[zb + g] = spG[zb + g] = spDG[zb + g] = default;
                // Every band has a noise of its own (independent, so the bands' powers add exactly): xorshift lanes seeded apart.
                uint b0 = unchecked(seeds[note] * 2246822519u + (uint)(o + 1) * 3266489917u + (uint)g * 668265263u);
                spRngV[zb + g] = Vector128.Create(b0 | 1u, (b0 * 2654435761u) | 1u, (b0 * 40503u + 12345u) | 1u, (b0 * 2246822519u + 7u) | 1u);
            }
            hPer[no] = SpecSlots;
            for (int e = 0; e < SpecEntries; e++) spCacheFrame[no * SpecEntries + e] = int.MinValue;
        }

        /// <summary>
        /// The read position in seconds into the model for a slot of a note this tick (the start, plus the time travelled at Speed; the loop applied), or a
        /// negative number when the sample has ended (no loop) and nothing sounds.
        /// </summary>
        double SpecTime(int no, OscSettings os, double dur, float pos)
        {
            double s = pos * dur + spElapsed[no];   // reversed: the same distance, read from the end (the mirror is applied at the return)
            double ls = os.LoopStart * dur, le = os.LoopEnd * dur;
            if (os.Reverse) { double a = dur - le, b = dur - ls; ls = a; le = b; }
            double len = le - ls;
            if (os.Loop != SampleLoop.Off && len >= 0.02 && s >= le)
            {
                double u = s - ls;
                if (os.Loop == SampleLoop.Forward) s = ls + u - len * Math.Floor(u / len);
                else
                {
                    double period = 2.0 * len;
                    u -= period * Math.Floor(u / period);
                    s = ls + (u < len ? u : period - u);
                }
            }
            else if (s >= dur) return -1.0;
            return os.Reverse ? dur - s : s;
        }

        /// <summary>
        /// One frame's partials into the slot arrays <paramref name="amp"/> and <paramref name="freq"/> (zero where the frame has none): the pitch ratio
        /// (and Harmonic snap and Stretch before it), Formant keep (the amplitude the frame's own envelope has at the new place), Tilt.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        void SpecFrame(SpectralModel m, int f, float[] amp, float[] freq, int off, float l2r, float r, OscSettings os)
        {
            Array.Clear(amp, off, SpecSlots);
            Array.Clear(freq, off, SpecSlots);
            if ((uint)f >= (uint)m.Frames) return;
            int a0 = m.Start[f], a1 = m.Start[f + 1];
            if (a1 == a0) return;
            float formant = os.SpFormant, snap = os.SpSnap, stretch = os.SpStretch, tilt = os.SpTilt;
            float f0 = m.F0[f];
            float fref = f0 > 0f ? f0 : 200f;
            float fl2 = f0 > 0f ? m.F0L2[f] : 7.643856f;     // log2 200
            bool env = formant > 0f && l2r != 0f;
            if (env)
            {
                // The frame's own envelope (through its partials, log-linear; 12 dB an octave below the last) at each partial's place after the shift.
                int j = a0;
                for (int i = a0; i < a1; i++)
                {
                    float x = m.L2[i] + l2r;
                    while (j + 1 < a1 && m.L2[j + 1] <= x) j++;
                    float e;
                    if (x <= m.L2[a0]) e = m.LnA[a0];
                    else if (j >= a1 - 1) e = m.LnA[a1 - 1] - 1.38629436f * (x - m.L2[a1 - 1]);
                    else
                    {
                        float d = m.L2[j + 1] - m.L2[j];
                        float t = d > 1e-6f ? (x - m.L2[j]) / d : 0f;
                        e = m.LnA[j] + t * (m.LnA[j + 1] - m.LnA[j]);
                    }
                    spEnv[i - a0] = e;
                }
            }
            float tiltK = tilt * (1f / 6.0206f), cen = m.Centroid[f];
            for (int i = a0; i < a1; i++)
            {
                int s = m.Slot[i];
                float fi = m.Freq[i];
                if (snap > 0f && f0 > 0f)
                {
                    float h = MathF.Max(1f, MathF.Round(fi / f0));
                    fi += snap * (h * f0 - fi);
                }
                if (stretch != 0f)
                {
                    float oct = MathF.Max(0f, m.L2[i] - fl2);
                    fi *= Exp2F(0.5f * stretch * oct);
                }
                float a = m.Amp[i];
                float l2a = 0f;
                bool shape = false;
                if (env)
                {
                    l2a = formant * (spEnv[i - a0] - m.LnA[i]) * 1.44269504f;
                    shape = true;
                }
                if (tiltK != 0f)
                {
                    l2a += tiltK * (m.L2[i] - cen);
                    shape = true;
                }
                if (shape) a *= Exp2F(l2a);
                amp[off + s] = a;
                freq[off + s] = fi * r;
            }
        }

        /// <summary>The entry (0 or 1 of a tap's pair) holding frame <paramref name="f"/> under the present controls, made when none does; not <paramref name="avoid"/>.</summary>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        int SpecCached(int no, int tap, int f, int avoid, SpectralModel m, float l2r, float r, OscSettings os)
        {
            int eb = no * SpecEntries + tap * 2;
            float fo = os.SpFormant, sn = os.SpSnap, st = os.SpStretch, ti = os.SpTilt;
            for (int e = 0; e < 2; e++)
            {
                int ke = (eb + e) * 6;
                if (spCacheFrame[eb + e] == f && spCacheKey[ke] == r && spCacheKey[ke + 1] == l2r && spCacheKey[ke + 2] == fo && spCacheKey[ke + 3] == sn
                    && spCacheKey[ke + 4] == st && spCacheKey[ke + 5] == ti) return e;
            }
            int v = avoid == 0 ? 1 : avoid == 1 ? 0 : (spCacheFrame[eb] <= spCacheFrame[eb + 1] ? 0 : 1);
            int kv = (eb + v) * 6;
            spCacheFrame[eb + v] = f;
            spCacheKey[kv] = r; spCacheKey[kv + 1] = l2r; spCacheKey[kv + 2] = fo; spCacheKey[kv + 3] = sn; spCacheKey[kv + 4] = st; spCacheKey[kv + 5] = ti;
            SpecFrame(m, f, spCacheAmp, spCacheFreq, (eb + v) * SpecSlots, l2r, r, os);
            return v;
        }

        /// <summary>This tick's partials and noise of a note's Spectral slot, then each voice's rotations and level steps.</summary>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        void SpecControl(int note, int o, int no, OscSettings os, int u, double noteHz, double vr, float invCount, float pitchMod)
        {
            var m = os.Spectrum;
            double dur = m.Duration, frameSec = m.FrameSeconds;
            // The pitch ratio: the key (as far as Key tracking follows it) from the root, the slot's tuning, the pitch modulation.
            double rootHz = DspMath.NoteToHz(os.Root);
            double keyRatio = noteHz / rootHz;
            double pitchRatio = os.SpKey >= 0.9999f ? keyRatio : PortableMath.Pow(keyRatio, os.SpKey);
            pitchRatio *= oscRatio[o];
            if (pitchMod != 0) pitchRatio *= PortableMath.Exp2(pitchMod);
            float r = (float)pitchRatio;
            float l2r = (float)PortableMath.Log2(pitchRatio);

            float pos = Math.Clamp(OscPosition(o) + Md(note, RouteDest.APosition + o), 0f, 1f);
            double t = SpecTime(no, os, dur, pos);
            spElapsed[no] += os.SpSpeed * tickDt;
            bool ended = t < 0;
            float blur = Math.Clamp(os.SpBlur, 0f, 1f);
            int taps = blur > 0.001f ? 5 : 1;
            float tonalGain = Math.Min(1f, 2f * os.SpBalance), noiseGain = Math.Min(1f, 2f * (1f - os.SpBalance));

            Array.Clear(spAmp, 0, SpecSlots);
            Array.Clear(spFreq, 0, SpecSlots);
            Array.Clear(spNoise, 0, SpecBands);
            if (!ended)
            {
                if (taps > 1)
                {
                    Array.Clear(spSumA, 0, SpecSlots);
                    Array.Clear(spSumF, 0, SpecSlots);
                }
                float width = BlurSeconds * blur * blur;
                for (int tp = 0; tp < taps; tp++)
                {
                    float wt = taps == 1 ? 1f : (tp == 0 || tp == 4 ? 1f : tp == 2 ? 3f : 2f) * (1f / 9f);
                    double tt = taps == 1 ? t : Math.Clamp(t + (tp - 2) * 0.5 * width, 0.0, dur);
                    double fpos = tt / frameSec;
                    int f0 = (int)Math.Floor(fpos);
                    float phi = (float)(fpos - f0);
                    if (f0 < 0) { f0 = 0; phi = 0f; }
                    int eA = SpecCached(no, tp, f0, -1, m, l2r, r, os);
                    int eB = SpecCached(no, tp, f0 + 1, eA, m, l2r, r, os);
                    int oA = (no * SpecEntries + tp * 2 + eA) * SpecSlots, oB = (no * SpecEntries + tp * 2 + eB) * SpecSlots;
                    float wA = 1f - phi, wB = phi;
                    // The two frames blended four slots at a time (lane masks for the branches: the same operations, the same bits).
                    var vwA = Vector128.Create(wA); var vwB = Vector128.Create(wB); var vwt = Vector128.Create(wt);
                    var vz = Vector128<float>.Zero;
                    for (int s = 0; s < SpecSlots; s += 4)
                    {
                        var aa = Vector128.LoadUnsafe(ref spCacheAmp[oA + s]);
                        var ab = Vector128.LoadUnsafe(ref spCacheAmp[oB + s]);
                        var fa = Vector128.LoadUnsafe(ref spCacheFreq[oA + s]);
                        var fb = Vector128.LoadUnsafe(ref spCacheFreq[oB + s]);
                        var a = vwA * aa + vwB * ab;
                        var nz = ~Vector128.Equals(a, vz);
                        var ga = Vector128.GreaterThan(aa, vz);
                        var fr = Vector128.ConditionalSelect(ga & Vector128.GreaterThan(ab, vz), vwA * fa + vwB * fb, Vector128.ConditionalSelect(ga, fa, fb));
                        if (taps == 1)
                        {
                            Vector128.ConditionalSelect(nz, a, vz).StoreUnsafe(ref spAmp[s]);
                            Vector128.ConditionalSelect(nz, fr, vz).StoreUnsafe(ref spFreq[s]);
                        }
                        else
                        {
                            var wa = vwt * a;
                            (Vector128.LoadUnsafe(ref spSumA[s]) + Vector128.ConditionalSelect(nz, wa, vz)).StoreUnsafe(ref spSumA[s]);
                            (Vector128.LoadUnsafe(ref spSumF[s]) + Vector128.ConditionalSelect(nz, wa * fr, vz)).StoreUnsafe(ref spSumF[s]);
                        }
                    }
                    // The residual's bands between the two frames.
                    int nb0 = f0 * SpecBands, nb1 = (f0 + 1) * SpecBands;
                    if (f0 + 1 < m.Frames)
                    {
                        for (int b = 0; b < SpecBands; b += 4)
                            (Vector128.LoadUnsafe(ref spNoise[b]) + vwt * (vwA * Vector128.LoadUnsafe(ref m.Noise[nb0 + b]) + vwB * Vector128.LoadUnsafe(ref m.Noise[nb1 + b]))).StoreUnsafe(ref spNoise[b]);
                    }
                    else
                        for (int b = 0; b < SpecBands; b++)
                        {
                            float na = f0 < m.Frames ? m.Noise[nb0 + b] : 0f, nbv = f0 + 1 < m.Frames ? m.Noise[nb1 + b] : 0f;
                            spNoise[b] += wt * (wA * na + wB * nbv);
                        }
                }
                if (taps > 1)
                    for (int s = 0; s < SpecSlots; s++)
                        if (spSumA[s] > 0f) { spAmp[s] = spSumA[s]; spFreq[s] = spSumF[s] / spSumA[s]; }
            }

            u = Math.Min(u, slabUnison);
            int count = oversample * ControlRate;
            int partials = Math.Clamp(os.SpPartials, 1, SpecSlots);
            int per = Math.Min(partials, Math.Max(HarmFloor, HarmBudget / u));
            per = Math.Min(SpecSlots, (per + 3) & ~3);
            float vnorm = 1f / MathF.Sqrt(u);
            float hi = 0.46f / oversample, fadeWidth = 0.06f / oversample;
            int vb = note * MaxLanes + o * MaxUnison, eb = ExtVoiceBase(note, o);
            int voices = Math.Min(slabUnison, Math.Max(u, extPrevU[no]));
            for (int l = 0; l < voices; l++)
            {
                int k = vb + l, vi = eb + l;
                bool live = l < u;
                int pb = vi * MaxPartials, tb = vi * SpecSlots;
                if (live)
                {
                    bool fresh = l >= extPrevU[no];
                    if (fresh) SpecStart(note, o, l, vi, k);
                    float vr_ = ratio_(o, l);
                    int top = 0;
                    // Four partials at a time, every branch of the one-at-a-time version made a lane mask (the same operations, so the same bits).
                    var vVr = Vector128.Create(vr_);
                    var vVrf = Vector128.Create((float)vr);
                    var vHi = Vector128.Create(hi);
                    var vFade = Vector128.Create(fadeWidth);
                    var vTonal = Vector128.Create(tonalGain);
                    var vInv = Vector128.Create(invCount);
                    var zero = Vector128<float>.Zero;
                    var one = Vector128.Create(1f);
                    var eight = Vector128.Create(8f);
                    var tiny = Vector128.Create(1e-9f);
                    var abs = Vector128.Create(0x7FFFFFFF).AsSingle();
                    for (int j = 0; j < per; j += 4)
                    {
                        var amp = Vector128.LoadUnsafe(ref spAmp[j]);
                        var turns = Vector128.LoadUnsafe(ref spFreq[j]) * vVr / vVrf;
                        SinCosTurns4(turns, out var sv, out var cv);
                        var x = (vHi - turns) / vFade;
                        var nyq = Vector128.ConditionalSelect(Vector128.LessThan(x, zero), zero, Vector128.ConditionalSelect(Vector128.GreaterThan(x, one), one, x));
                        var active = Vector128.GreaterThan(amp, zero) & Vector128.GreaterThan(nyq, zero);
                        var target = amp * vTonal * nyq;
                        target = Vector128.ConditionalSelect(Vector128.LessThan(target, eight), target,
                            Vector128.ConditionalSelect(Vector128.Equals(target, target), eight, zero));
                        target = Vector128.ConditionalSelect(active, target, zero);
                        var oldTurns = Vector128.LoadUnsafe(ref spTurns[tb + j]);
                        var upd = active & ~Vector128.Equals(turns, oldTurns);
                        Vector128.ConditionalSelect(upd, turns, oldTurns).StoreUnsafe(ref spTurns[tb + j]);
                        Vector128.ConditionalSelect(upd, sv, Vector128.LoadUnsafe(ref hRS[pb + j])).StoreUnsafe(ref hRS[pb + j]);
                        Vector128.ConditionalSelect(upd, cv, Vector128.LoadUnsafe(ref hRC[pb + j])).StoreUnsafe(ref hRC[pb + j]);
                        var ha = Vector128.LoadUnsafe(ref hA[pb + j]);
                        Vector128<float> da;
                        if (fresh) { ha = zero; da = target * vInv; }
                        else
                        {
                            var rundown = Vector128.Equals(target, zero) & Vector128.LessThan(ha.AsInt32().AsSingle() & abs, tiny);
                            da = Vector128.ConditionalSelect(rundown, zero, (target - ha) * vInv);
                            ha = Vector128.ConditionalSelect(rundown, zero, ha);
                        }
                        ha.StoreUnsafe(ref hA[pb + j]);
                        da.StoreUnsafe(ref hDA[pb + j]);
                        uint live_ = (~Vector128.Equals(target, zero) | ~Vector128.Equals(ha, zero)).ExtractMostSignificantBits();
                        if (live_ != 0) top = Math.Max(top, j + 1 + System.Numerics.BitOperations.Log2(live_));
                        // Keep the phasor on the unit circle (one Newton step each tick).
                        var c = Vector128.LoadUnsafe(ref hC[pb + j]);
                        var sn = Vector128.LoadUnsafe(ref hS[pb + j]);
                        var fct = Vector128.Create(1.5f) - Vector128.Create(0.5f) * (c * c + sn * sn);
                        (c * fct).StoreUnsafe(ref hC[pb + j]);
                        (sn * fct).StoreUnsafe(ref hS[pb + j]);
                    }
                    for (int j = per; j < SpecSlots; j++) { hDA[pb + j] = hA[pb + j] == 0f ? 0f : -hA[pb + j] * invCount; if (hA[pb + j] != 0f) top = j + 1; }
                    hBlocks[vi] = (top + 3) >> 2;
                }
                float tl = live ? vnorm * panL[o * MaxUnison + l] : 0f, tr = live ? vnorm * panR[o * MaxUnison + l] : 0f;
                svDL[k] = (tl - svGL[k]) * invCount;
                svDR[k] = (tr - svGR[k]) * invCount;
                if (!live && svGL[k] == 0f && svGR[k] == 0f) svDL[k] = svDR[k] = 0f;
                svOn[k] = (live || svGL[k] != 0f || svGR[k] != 0f);
            }
            extVoices[no] = voices;
            extPrevU[no] = u;

            // The noise: gains for each band from the model's levels, ramped across the tick.
            DspMath.PanGains(os.Pan, out float npl, out float npr);
            spPanL[no] = npl; spPanR[no] = npr;
            int oi = OvIndex(oversample);
            bool any = false;
            for (int b = 0; b < SpecBands; b++)
            {
                float g = spNoise[b] * noiseGain / spCal[oi * SpecBands + b];
                if (!(g < 64f)) g = float.IsNaN(g) ? 0f : 64f;
                spNoiseTarget[b] = g;
                if (g > 0f) any = true;
            }
            int gb = no * SpecGroups;
            bool wasOn = spNzOn[no];
            for (int g = 0; g < SpecGroups; g++)
            {
                var tgt = Vector128.LoadUnsafe(ref spNoiseTarget[4 * g]);
                var cur = spG[gb + g];
                // A gain running down to a zero target ends at exactly zero.
                cur = Vector128.ConditionalSelect(Vector128.LessThan(Vector128.Abs(cur), Vector128.Create(1e-9f)) & Vector128.Equals(tgt, Vector128<float>.Zero), Vector128<float>.Zero, cur);
                spG[gb + g] = cur;
                spDG[gb + g] = (tgt - cur) * Vector128.Create(invCount);
            }
            if (!any && wasOn)
            {
                // Silent targets: once every gain has run to zero the filters can rest (their state is cleared).
                bool zero = true;
                for (int g = 0; g < SpecGroups; g++) if (spG[gb + g] != Vector128<float>.Zero) zero = false;
                if (zero) { spNzOn[no] = false; for (int g = 0; g < SpecGroups; g++) spZ1[gb + g] = spZ2[gb + g] = spZ3[gb + g] = spZ4[gb + g] = default; }
            }
            else if (any) spNzOn[no] = true;
        }

        float ratio_(int o, int l) => ratio[o * MaxUnison + l];

        /// <summary>A voice starts: every partial at a place of its own in the cycle (from the voice's seed), silent.</summary>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        void SpecStart(int note, int o, int l, int vi, int k)
        {
            var rng = new Rng(unchecked(seeds[note] * 2654435761u + (uint)(o * MaxUnison + l + 1) * 0x85EBCA6Bu) | 1u);
            int pb = vi * MaxPartials, tb = vi * SpecSlots;
            for (int j = 0; j < SpecSlots; j++)
            {
                SinCosTurns((float)rng.NextUnipolar(), out float s, out float c);
                hS[pb + j] = s;
                hC[pb + j] = c;
                hA[pb + j] = hDA[pb + j] = 0f;
                hRS[pb + j] = 0f;
                hRC[pb + j] = 1f;
                spTurns[tb + j] = -1f;
            }
            hBlocks[vi] = 0;
            svGL[k] = svGR[k] = svDL[k] = svDR[k] = 0f;
        }

        /// <summary>A note's Spectral slot over <paramref name="count"/> samples into the engine buffers: the partials, then the noise.</summary>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        void SpecVoices(int note, int o, int no, int count)
        {
            HarmVoices(note, o, no, count);
            int gb = no * SpecGroups;
            if (!spNzOn[no]) return;
            int ob = OvIndex(oversample) * SpecGroups;
            float pl = spPanL[no], pr = spPanR[no];
            const float scale = 1.7320508f / 2147483648f;
            ref var rngR = ref spRngV[gb];
            ref var z1R = ref spZ1[gb]; ref var z2R = ref spZ2[gb]; ref var z3R = ref spZ3[gb]; ref var z4R = ref spZ4[gb];
            ref var gR = ref spG[gb]; ref var dgR = ref spDG[gb];
            ref var b0R = ref spB0[ob]; ref var b2R = ref spB2[ob]; ref var a1R = ref spA1[ob]; ref var a2R = ref spA2[ob];
            ref float lR = ref exL[0]; ref float rR = ref exR[0];
            if ((uint)count > (uint)exL.Length || (uint)count > (uint)exR.Length) throw new ArgumentOutOfRangeException(nameof(count));
            for (int i = 0; i < count; i++)
            {
                var acc = Vector128<float>.Zero;
                for (int g = 0; g < SpecGroups; g++)
                {
                    var rv = Unsafe.Add(ref rngR, g);
                    rv ^= Vector128.ShiftLeft(rv, 13);
                    rv ^= Vector128.ShiftRightLogical(rv, 17);
                    rv ^= Vector128.ShiftLeft(rv, 5);
                    Unsafe.Add(ref rngR, g) = rv;
                    var vx = Vector128.ConvertToSingle(rv.AsInt32()) * Vector128.Create(scale);
                    var b0 = Unsafe.Add(ref b0R, g); var b2 = Unsafe.Add(ref b2R, g); var a1 = Unsafe.Add(ref a1R, g); var a2 = Unsafe.Add(ref a2R, g);
                    var y = b0 * vx + Unsafe.Add(ref z1R, g);
                    Unsafe.Add(ref z1R, g) = Unsafe.Add(ref z2R, g) - a1 * y;
                    Unsafe.Add(ref z2R, g) = b2 * vx - a2 * y;
                    var w = b0 * y + Unsafe.Add(ref z3R, g);
                    Unsafe.Add(ref z3R, g) = Unsafe.Add(ref z4R, g) - a1 * w;
                    Unsafe.Add(ref z4R, g) = b2 * y - a2 * w;
                    var gain = Unsafe.Add(ref gR, g) + Unsafe.Add(ref dgR, g);
                    Unsafe.Add(ref gR, g) = gain;
                    acc += gain * w;
                }
                float s = ((acc.GetElement(0) + acc.GetElement(1)) + acc.GetElement(2)) + acc.GetElement(3);
                Unsafe.Add(ref lR, i) += pl * s;
                Unsafe.Add(ref rR, i) += pr * s;
            }
            // A filter ringing down to nothing leaves denormals: flush the states that are negligible.
            var tiny = Vector128.Create(1e-20f);
            for (int g = 0; g < SpecGroups; g++)
            {
                var z1 = spZ1[gb + g];
                var z2 = spZ2[gb + g];
                spZ1[gb + g] = Vector128.ConditionalSelect(Vector128.LessThan(Vector128.Abs(z1), tiny), Vector128<float>.Zero, z1);
                spZ2[gb + g] = Vector128.ConditionalSelect(Vector128.LessThan(Vector128.Abs(z2), tiny), Vector128<float>.Zero, z2);
                var z3 = spZ3[gb + g];
                var z4 = spZ4[gb + g];
                spZ3[gb + g] = Vector128.ConditionalSelect(Vector128.LessThan(Vector128.Abs(z3), tiny), Vector128<float>.Zero, z3);
                spZ4[gb + g] = Vector128.ConditionalSelect(Vector128.LessThan(Vector128.Abs(z4), tiny), Vector128<float>.Zero, z4);
            }
        }
    }
}
