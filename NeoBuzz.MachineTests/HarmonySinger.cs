using NeoBuzz.DyeEssence;
using NeoBuzz.Dsp;
using NeoBuzz.Harmony;

namespace NeoBuzz.MachineTests
{
    /// <summary>A note of the synthetic singer: start and length (s), the written pitch (MIDI), the vowel (Neo Learn Formant's morph 0 = a ... 1 = u) and the glide into it (s).</summary>
    internal readonly record struct SungNote(double Start, double Length, double Midi, double Morph, double Glide = 0.06);

    /// <summary>
    /// The test singer (docs/specs/neo-harmony.md section 9): a harmonic tone (a source falling 1.5 octaves per octave) through the vowel formants of Neo Learn Formant (its
    /// VowelTable, so the spectral envelope is known exactly), with vibrato, glides between the notes, and short noise bursts between them for the consonants.
    /// Our own signal: no recording, no speech model.
    /// </summary>
    internal sealed class SungLine
    {
        public float[] X;
        public double Rate;
        public SungNote[] Notes;
        public double VibratoCents;
        /// <summary>The sung pitch (MIDI) at time t, 0 where the line is a consonant or a rest.</summary>
        public Func<double, double> Midi;
        /// <summary>The written note at time t (its centre), 0 where unvoiced.</summary>
        public Func<double, double> Centre;
    }

    internal static class HarmonySinger
    {
        public const double Rate = 48000;

        /// <summary>The vowel's envelope (linear) at <paramref name="hz"/> for a morph, with a wide, choir-like bandwidth (Q 0.2).</summary>
        public static double Envelope(double morph, double hz, double q = 0.2)
        {
            var f = new double[VowelTable.Bands]; var b = new double[VowelTable.Bands]; var a = new double[VowelTable.Bands];
            VowelTable.At(morph, 0, q, 20000, f, b, a);
            return VowelTable.Response(hz, f, b, a);
        }

        public static SungLine Sing(SungNote[] notes, double vibratoCents, double seconds, ulong seed = 3, double consonants = 0.015, double q = 0.2)
        {
            int len = (int)(seconds * Rate);
            var x = new float[len];
            var rng = new SynthRng(seed);
            double Idx(double t) { int k = -1; for (int i = 0; i < notes.Length; i++) if (t >= notes[i].Start) k = i; return k; }
            double PitchAt(double t)
            {
                int k = (int)Idx(t);
                if (k < 0) return 0;
                var n = notes[k];
                if (t >= n.Start + n.Length) return 0;
                double m = n.Midi;
                if (k > 0 && t - n.Start < n.Glide && notes[k - 1].Start + notes[k - 1].Length >= n.Start - 0.001)
                {
                    double u = (t - n.Start) / n.Glide;
                    m = notes[k - 1].Midi + (n.Midi - notes[k - 1].Midi) * (u * u * (3 - 2 * u));
                }
                double v = t - n.Start - 0.12;
                if (vibratoCents != 0 && v > 0) m += vibratoCents / 100.0 * Math.Sin(2 * Math.PI * 5.5 * v) * Math.Min(1.0, v / 0.15);
                return m;
            }
            double CentreAt(double t)
            {
                int k = (int)Idx(t);
                if (k < 0) return 0;
                var n = notes[k];
                return t >= n.Start + n.Length ? 0 : n.Midi;
            }
            var env = new double[len];
            double phase = 0;
            var fh = new double[VowelTable.Bands]; var bh = new double[VowelTable.Bands]; var ah = new double[VowelTable.Bands];
            int cached = -1;
            for (int i = 0; i < len; i++)
            {
                double t = i / Rate;
                double m = PitchAt(t);
                if (m <= 0) continue;
                int k = (int)Idx(t);
                if (k != cached) { VowelTable.At(notes[k].Morph, 0, q, 20000, fh, bh, ah); cached = k; }
                double f = 440.0 * Math.Pow(2, (m - 69) / 12.0);
                phase += f / Rate; phase -= Math.Floor(phase);
                double s = 0;
                for (int h = 1; h * f < 6000; h++)
                    s += Math.Pow(h, -1.5) * VowelTable.Response(h * f, fh, bh, ah) * Math.Sin(2 * Math.PI * h * phase);
                // 4 ms fades at the start and the end of a note
                var n = notes[k];
                double fade = Math.Min(1.0, Math.Min((t - n.Start) / 0.004, (n.Start + n.Length - t) / 0.004));
                x[i] = (float)(s * fade);
            }
            float peak = 0;
            foreach (var v in x) peak = Math.Max(peak, Math.Abs(v));
            if (peak > 0) for (int i = 0; i < len; i++) x[i] *= 0.5f / peak;
            // consonants: a noise burst (high-passed by a first difference) in each gap before a note
            if (consonants > 0)
                for (int k = 1; k < notes.Length; k++)
                {
                    double gapStart = notes[k - 1].Start + notes[k - 1].Length, gapEnd = notes[k].Start;
                    if (gapEnd - gapStart < 0.005) continue;
                    int a = (int)(gapStart * Rate), b = (int)(gapEnd * Rate);
                    double prev = 0;
                    for (int i = a; i < b && i < len; i++)
                    {
                        double w = rng.Gauss();
                        double burst = Math.Sin(Math.PI * (i - a) / Math.Max(1, b - a));
                        x[i] += (float)(consonants * burst * (w - prev) * 0.5);
                        prev = w;
                    }
                }
            return new SungLine { X = x, Rate = Rate, Notes = notes, VibratoCents = vibratoCents, Midi = PitchAt, Centre = CentreAt };
        }

        /// <summary>A melody of scale degrees in a key and scale (notes 0.5 s, a gap of 0.04 s, 5 s in all): every sung note is in the key.</summary>
        public static SungNote[] Melody(int key, int scale, int octaveBase = 60, double noteSeconds = 0.5, double gap = 0.04, int[] degrees = null)
        {
            degrees ??= new[] { 0, 2, 4, 2, 1, 3, 5, 4, 0, 2 };
            var steps = NoteScale.Steps[scale];
            int root = octaveBase + ((key - octaveBase % 12) + 12) % 12;
            var list = new List<SungNote>();
            double t = 0.1;
            int vowel = 0;
            foreach (int d in degrees)
            {
                int oct = Math.DivRem(d, steps.Length, out int rem);
                if (rem < 0) { rem += steps.Length; oct--; }
                int midi = root + 12 * oct + steps[rem];
                list.Add(new SungNote(t, noteSeconds, midi, (vowel++ % 5) / 4.0));
                t += noteSeconds + gap;
            }
            return list.ToArray();
        }
    }

    /// <summary>Runs the engine over a signal for the tests.</summary>
    internal static class HarmonyRig
    {
        public static int Idx(string id) { int i = Array.FindIndex(NeoBuzz.Harmony.Params.Table, p => p.Id == id); Assert.That(i, Is.GreaterThanOrEqualTo(0), "parameter " + id); return i; }

        public static void Set(ParamValues v, string id, double physical) { int i = Idx(id); v.Set(i, v.Table[i].Raw(physical)); }

        public static void SetRaw(ParamValues v, string id, int raw) => v.Set(Idx(id), raw);

        /// <summary>The defaults, then <paramref name="set"/>.</summary>
        public static ParamValues Values(Action<ParamValues> set = null)
        {
            var v = new ParamValues(NeoBuzz.Harmony.Params.Table);
            set?.Invoke(v);
            return v;
        }

        /// <summary>Only voice <paramref name="voice"/> (1 to 4) on at <paramref name="step"/> and <paramref name="oct"/>, at 0 dB in the middle, no dry, no glide.</summary>
        public static void OneVoice(ParamValues v, int voice, int step, int oct = 0)
        {
            for (int k = 1; k <= 4; k++) SetRaw(v, $"V{k}On", k == voice ? 1 : 0);
            SetRaw(v, $"V{voice}Step", step + 7);
            SetRaw(v, $"V{voice}Oct", oct + 2);
            Set(v, $"V{voice}Level", 0);
            Set(v, $"V{voice}Pan", 0);
            Set(v, $"V{voice}Detune", 0);
            Set(v, $"V{voice}Delay", 0);
            SetRaw(v, "DryLevel", 0);
            Set(v, "Glide", 0);
        }

        public sealed class Result
        {
            public float[] L, R;
            public int Latency;
            public HarmonyEngine Engine;
        }

        public static Result Run(float[] x, ParamValues v, int block = 256, Action<int, HarmonyEngine> each = null, float[] xr = null, double rate = HarmonySinger.Rate)
        {
            var e = new HarmonyEngine(v);
            e.SetSampleRate((float)rate);
            var l = new float[block]; var r = new float[block];
            var ol = new float[x.Length]; var or = new float[x.Length];
            for (int pos = 0, b = 0; pos < x.Length; pos += block, b++)
            {
                each?.Invoke(b, e);
                int n = Math.Min(block, x.Length - pos);
                Array.Copy(x, pos, l, 0, n); Array.Copy(xr ?? x, pos, r, 0, n);
                e.Process(l, r, n);
                Array.Copy(l, 0, ol, pos, n); Array.Copy(r, 0, or, pos, n);
            }
            return new Result { L = ol, R = or, Latency = e.Latency, Engine = e };
        }

        /// <summary>
        /// The preset tests' render: the shared noise source is unvoiced, where harmonies are silent by design, so the preset hears a sung line instead (our
        /// test singer in the preset's own key and scale, turned to the source's RMS) and, for Chords mode, a held C major triad on the note input.
        /// </summary>
        public static float[] PresetRender(ParamValues v, float[] x)
        {
            int key = v[Idx("Key")], scale = v[Idx("Scale")];
            bool chords = v[Idx("Mode")] == 1;
            var notes = HarmonySinger.Melody(chords ? 0 : key, chords ? 1 : scale, 60, 0.4, 0.03, new[] { 0, 2, 4, 2, 0 });
            var line = HarmonySinger.Sing(notes, 30, x.Length / HarmonySinger.Rate);
            double sq = 0, sx = 0; int half = x.Length / 2, cnt = x.Length - half;
            for (int i = half; i < x.Length; i++) { sq += (double)line.X[i] * line.X[i]; sx += (double)x[i] * x[i]; }
            float g = (float)Math.Sqrt(sx / Math.Max(1e-30, sq));
            var y = new float[x.Length];
            for (int i = 0; i < y.Length; i++) y[i] = line.X[i] * g;
            return Run(y, v, 256, (b, e) => { if (b == 0 && chords) foreach (int n in new[] { 48, 52, 55 }) e.MidiNote(0, n, 90); }).L;
        }

        /// <summary>The shared tracker as judge: (output sample index of the audio described, MIDI) of every voiced estimate.</summary>
        public static List<(long At, double Midi)> Judge(float[] y, PitchRange range = PitchRange.Full)
        {
            var tr = new PitchTracker(HarmonySinger.Rate, range, PitchQuality.Quality);
            var frames = new PitchEstimate[tr.MaxFrames(y.Length)];
            int n = tr.Process(y, 0, y.Length, frames, 0);
            var list = new List<(long, double)>();
            for (int i = 0; i < n; i++)
                if (frames[i].Voiced && frames[i].Confidence > 0.8f) list.Add((frames[i].EndSample - tr.Latency, frames[i].Midi));
            return list;
        }

        /// <summary>Linear interpolation of a judged list at sample time <paramref name="at"/> (NaN outside).</summary>
        public static double At(List<(long At, double Midi)> j, double at)
        {
            int lo = 0, hi = j.Count - 1;
            if (hi < 1 || at < j[0].At || at > j[hi].At) return double.NaN;
            while (hi - lo > 1) { int m = (lo + hi) / 2; if (j[m].At <= at) lo = m; else hi = m; }
            if (j[hi].At - j[lo].At > 400) return double.NaN;          // a gap between voiced stretches
            double f = (at - j[lo].At) / (j[hi].At - j[lo].At);
            return j[lo].Midi + f * (j[hi].Midi - j[lo].Midi);
        }
    }
}
