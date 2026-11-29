#nullable disable
// Neo machines shared DSP (docs/specs/neo-harmony.md section 3): a bank of up to four pitch-synchronous overlap-add voices that sing the same
// input at other pitches. Neo Harmony's synthesis; reusable by any machine that wants several shifted copies of one monophonic voice.
//  - ANALYSIS (once for all voices): one mark per period of every voiced stretch, each placed where the waveform best repeats the one at the
//    previous mark (a normalised correlation over 0.5 period, a parabola through the best three positions, so a period of 53.76 samples is not
//    rounded to 54) - Moulines and Charpentier's pitch marks (1990). The period to step by comes from the pitch contour the caller supplies.
//  - SYNTHESIS (per voice): grains of two input periods (a Hann window) around the analysis mark nearest the synthesis position, laid at the
//    voice's own period (the sample rate over its pitch), added with their weights; the output is the sum divided by the weights, so the level does
//    not depend on how the grains overlap. A grain is the singer's own waveform, so Keep (grain read at speed 1) leaves the spectral envelope
//    where it was; Follow reads the grain at the pitch ratio, so the envelope moves with the pitch.
//  - CONTOUR: the caller pushes one entry per tracker estimate: the sung pitch and every voice's pitch (MIDI, fractional; 0 = the voice is off)
//    at the time the estimate describes. Voices sing where the contour says they are on.
// The output at time t is final when t < inCount - latency: a grain is placed only once the input it reads is there. The latency must be at
// least the tracker's lookahead (half its span) and gives the grains their room: a grain reads at most inCount - 3.
// Allocation-free after construction; PortableMath only; IEEE basic operations in a fixed order.

using System;

namespace NeoBuzz.Dsp
{
    internal sealed class HarmonyBank
    {
        public const int Voices = 4;
        const int CSize = 4096, CMask = CSize - 1;
        const int MSize = 2048, MMask = MSize - 1;
        const int HannSize = 1024;

        readonly double sr;
        readonly float[] ring;
        readonly int ringMask;
        long inCount;
        int latency;

        // pitch contour
        readonly long[] cT = new long[CSize];
        readonly bool[] cAct = new bool[CSize];
        readonly double[] cSung = new double[CSize];
        readonly double[][] cV = new double[Voices][];
        long cCount;
        readonly long[] hVoice = new long[Voices], hOn = new long[Voices], hRef = new long[1];

        // marks
        readonly double[] mT = new double[MSize];
        readonly int[] mRun = new int[MSize];
        long mCount;
        int runId;
        bool inRun;
        long markFrom = -1, markCi;
        long hMark;
        readonly float[] refw;
        readonly double[] score;

        // synthesis
        readonly float[][] num = new float[Voices][], den = new float[Voices][];
        readonly int olaMask;
        readonly double[] sNext = new double[Voices];
        readonly bool[] sActive = new bool[Voices];
        readonly int[] sRun = new int[Voices];
        readonly float[] hann = new float[HannSize + 2];
        long outPos;

        /// <param name="sampleRate">Hz.</param>
        /// <param name="maxLatency">The largest latency this bank will be given, samples (sizes the buffers).</param>
        public HarmonyBank(double sampleRate, int maxLatency)
        {
            sr = sampleRate;
            int n = 1 << 14;
            while (n < (int)(0.5 * sr) + 64) n <<= 1;
            ring = new float[n];
            ringMask = n - 1;
            for (int v = 0; v < Voices; v++) cV[v] = new double[CSize];
            int os = 1 << 11;
            while (os < 4 * maxLatency + 1024) os <<= 1;
            olaMask = os - 1;
            for (int v = 0; v < Voices; v++) { num[v] = new float[os]; den[v] = new float[os]; }
            int maxT = (int)(sr / 60.0) + 8;
            refw = new float[2 * (maxT / 4 + 8) + 8];
            score = new double[2 * (maxT / 6 + 8) + 8];
            for (int i = 0; i <= HannSize + 1; i++)
                hann[i] = i > HannSize ? 0f : (float)(0.5 * (1.0 + PortableMath.Cos(Math.PI * i / HannSize)));
            latency = maxLatency;
        }

        /// <summary>Samples between the newest input and the output (the bank's latency).</summary>
        public int Latency { get => latency; set => latency = value; }

        /// <summary>The time of the next output sample: the input's time, so it starts at minus the latency and the output is the input delayed by it.</summary>
        public long OutPos => outPos;

        public long InCount => inCount;

        public void Reset()
        {
            Array.Clear(ring, 0, ring.Length);
            inCount = 0; outPos = -latency; cCount = 0; mCount = 0; runId = 0; inRun = false; markFrom = -1; markCi = 0;
            hMark = 0;
            for (int v = 0; v < Voices; v++)
            {
                Array.Clear(num[v], 0, num[v].Length); Array.Clear(den[v], 0, den[v].Length);
                sNext[v] = 0; sActive[v] = false; sRun[v] = 0; hVoice[v] = 0; hOn[v] = 0;
            }
        }

        /// <summary>Appends mono input.</summary>
        public void Ingest(float[] x, int offset, int count)
        {
            for (int i = 0; i < count; i++) ring[(int)((inCount + i) & ringMask)] = x[offset + i];
            inCount += count;
        }

        /// <summary>One contour entry: the audio at <paramref name="time"/> (an input sample index) was voiced or not, at the sung pitch, with voice pitches (0 = off).</summary>
        public void AddContour(long time, bool active, double sung, double v0, double v1, double v2, double v3)
        {
            int i = (int)(cCount & CMask);
            cT[i] = time; cAct[i] = active; cSung[i] = sung;
            cV[0][i] = v0; cV[1][i] = v1; cV[2][i] = v2; cV[3][i] = v3;
            cCount++;
        }

        static double Hz(double midi) => 440.0 * PortableMath.Exp2((midi - 69.0) / 12.0);

        // ------------------------------------------------------------------ contour lookups

        long Seek(long t, ref long hint)
        {
            long floor = Math.Max(0, cCount - CSize + 2);
            long i = hint;
            if (i > cCount - 1) i = cCount - 1;
            if (i < floor) i = floor;
            while (i < cCount - 1 && cT[(int)((i + 1) & CMask)] <= t) i++;
            while (i > floor && cT[(int)(i & CMask)] > t) i--;
            hint = i;
            if (cCount == 0 || cT[(int)(i & CMask)] > t) return -1;
            return i;
        }

        /// <summary>The sung pitch and whether it is voiced at time <paramref name="t"/> (interpolated between two voiced entries).</summary>
        bool SungAt(double t, ref long hint, out double midi)
        {
            midi = 0;
            long i = Seek((long)Math.Floor(t), ref hint);
            if (i < 0) return false;
            int a = (int)(i & CMask);
            if (!cAct[a]) return false;
            midi = cSung[a];
            if (i + 1 < cCount)
            {
                int b = (int)((i + 1) & CMask);
                if (cAct[b] && cT[b] > cT[a])
                {
                    double f = (t - cT[a]) / (cT[b] - cT[a]);
                    if (f > 0) midi += Math.Min(1.0, f) * (cSung[b] - cSung[a]);
                }
            }
            return true;
        }

        bool VoiceAt(int v, double t, ref long hint, out double midi)
        {
            midi = 0;
            long i = Seek((long)Math.Floor(t), ref hint);
            if (i < 0) return false;
            int a = (int)(i & CMask);
            if (!cAct[a] || cV[v][a] <= 0) return false;
            midi = cV[v][a];
            if (i + 1 < cCount)
            {
                int b = (int)((i + 1) & CMask);
                if (cAct[b] && cV[v][b] > 0 && cT[b] > cT[a])
                {
                    double f = (t - cT[a]) / (cT[b] - cT[a]);
                    if (f > 0) midi += Math.Min(1.0, f) * (cV[v][b] - cV[v][a]);
                }
            }
            return true;
        }

        bool OnAt(int v, long t)
        {
            long i = Seek(t, ref hOn[v]);
            if (i < 0) return false;
            int a = (int)(i & CMask);
            return cAct[a] && cV[v][a] > 0;
        }

        // ------------------------------------------------------------------ input access

        float X(long q)
        {
            long lo = Math.Max(0, inCount - ring.Length + 8);
            return q < lo || q >= inCount ? 0f : ring[(int)(q & ringMask)];
        }

        /// <summary>Catmull-Rom cubic through four input samples.</summary>
        float Interp(double pos)
        {
            long p = (long)Math.Floor(pos);
            float f = (float)(pos - p);
            float a = X(p - 1), b = X(p), c = X(p + 1), d = X(p + 2);
            return b + 0.5f * f * (c - a + f * (2f * a - 5f * b + 4f * c - d + f * (3f * (b - c) + d - a)));
        }

        float Hann(double u)
        {
            double x = u * HannSize;
            int i = (int)x;
            if (i >= HannSize) return 0f;
            double f = x - i;
            return (float)(hann[i] + f * (hann[i + 1] - hann[i]));
        }

        // ------------------------------------------------------------------ marks

        void AddMark(double t)
        {
            int i = (int)(mCount & MMask);
            mT[i] = t; mRun[i] = runId;
            mCount++;
        }

        /// <summary>The newest contour time (the entry before the stream's end).</summary>
        long NewestContour() => cCount == 0 ? -1 : cT[(int)((cCount - 1) & CMask)];

        void GenerateMarks()
        {
            for (int guard = 0; guard < 512; guard++)
            {
                if (!inRun)
                {
                    long floor = Math.Max(0, cCount - CSize + 2);
                    if (markCi < floor) markCi = floor;
                    while (markCi < cCount && !(cT[(int)(markCi & CMask)] > markFrom && cAct[(int)(markCi & CMask)])) markCi++;
                    if (markCi >= cCount) return;
                    int ci = (int)(markCi & CMask);
                    long t0 = cT[ci];
                    double per = sr / Hz(cSung[ci]);
                    if (t0 + (long)(1.2 * per) + 8 > inCount) return;
                    long best = t0;
                    float bv = -1f;
                    long end = t0 + (long)Math.Ceiling(per);
                    for (long k = t0; k < end; k++)
                    {
                        float a = Math.Abs(X(k));
                        if (a > bv) { bv = a; best = k; }
                    }
                    runId++;
                    AddMark(best);
                    inRun = true;
                    continue;
                }
                double last = mT[(int)((mCount - 1) & MMask)];
                if (last >= NewestContour()) return;
                if (!SungAt(last, ref hMark, out double midi))
                {
                    inRun = false;
                    markFrom = (long)last;
                    continue;
                }
                double T = sr / Hz(midi);
                double pred = last + T;
                int hw = Math.Max(4, (int)(0.25 * T)), rg = Math.Max(2, (int)(0.15 * T));
                if (pred + hw + rg + 6 > inCount) return;
                double m = Refine(pred, last, hw, rg);
                if (m - last < 0.6 * T || m - last > 1.5 * T) m = pred;
                AddMark(m);
            }
        }

        double Refine(double pred, double last, int hw, int rg)
        {
            int step = Math.Max(1, hw / 48);
            int terms = 0;
            double eref = 0;
            for (int j = -hw; j <= hw; j += step)
            {
                float v = Interp(last + j);
                refw[terms++] = v;
                eref += (double)v * v;
            }
            if (eref < 1e-12) return pred;
            long centre = (long)Math.Round(pred);
            int n = 2 * rg + 1;
            double best = double.MinValue;
            int bestI = rg;
            for (int di = 0; di < n; di++)
            {
                long k = centre + di - rg;
                double c = 0, e = 0;
                int q = 0;
                for (int j = -hw; j <= hw; j += step)
                {
                    float a = X(k + j);
                    c += (double)a * refw[q++];
                    e += (double)a * a;
                }
                double sc = c / Math.Sqrt(e * eref + 1e-18);
                score[di] = sc;
                double biased = sc - 0.15 * Math.Abs(k - pred) / rg;
                if (biased > best) { best = biased; bestI = di; }
            }
            double frac = 0;
            if (bestI > 0 && bestI < n - 1)
            {
                double a = score[bestI - 1], b = score[bestI], c2 = score[bestI + 1];
                double d = a - 2 * b + c2;
                if (d < -1e-12) frac = Math.Clamp(0.5 * (a - c2) / d, -0.5, 0.5);
            }
            return centre + bestI - rg + frac;
        }

        /// <summary>The mark of run <paramref name="run"/> (any run when 0) nearest to <paramref name="s"/>, its run, and the spacing around it; -1 when there is none.</summary>
        double NearestMark(double s, int run, out int foundRun, out double spacing)
        {
            spacing = 0; foundRun = 0;
            long floor = Math.Max(0, mCount - MSize + 4);
            double bd = double.MaxValue, best = -1;
            long bi = -1;
            for (long i = mCount - 1; i >= floor; i--)
            {
                int ri = mRun[(int)(i & MMask)];
                if (run != 0 && ri > run) continue;
                if (run != 0 && ri < run) break;
                double t = mT[(int)(i & MMask)];
                double d = Math.Abs(t - s);
                if (d < bd) { bd = d; best = t; bi = i; foundRun = ri; }
                else if (t < s) break;
            }
            if (bi < 0) return -1;
            int r0 = foundRun;
            if (bi + 1 < mCount && mRun[(int)((bi + 1) & MMask)] == r0) spacing = mT[(int)((bi + 1) & MMask)] - best;
            else if (bi - 1 >= floor && mRun[(int)((bi - 1) & MMask)] == r0) spacing = best - mT[(int)((bi - 1) & MMask)];
            return best;
        }

        // ------------------------------------------------------------------ synthesis

        void PlaceVoice(int v, long tEnd, bool keep)
        {
            var nu = num[v];
            var de = den[v];
            for (int guard = 0; guard < 4096; guard++)
            {
                if (sNext[v] < outPos) sNext[v] = outPos;
                if (!sActive[v])
                {
                    if (sNext[v] >= tEnd) return;
                    if (!VoiceAt(v, sNext[v], ref hVoice[v], out double _))
                    {
                        sNext[v] += 48;
                        continue;
                    }
                    double a0 = NearestMark(sNext[v], 0, out int run0, out double _);
                    if (a0 < 0) return;
                    sRun[v] = run0;
                    sActive[v] = true;
                    // the first grain sits on the mark itself, so a voice that sings the input's own pitch is the input, in time
                    if (a0 >= outPos) sNext[v] = a0;
                }
                if (!VoiceAt(v, sNext[v], ref hVoice[v], out double vm))
                {
                    sActive[v] = false;
                    sNext[v] += 48;
                    continue;
                }
                double a = NearestMark(sNext[v], sRun[v], out int fr, out double pin);
                if (a < 0) { sActive[v] = false; continue; }
                bool runOver = !(inRun && runId == sRun[v]);
                if (runOver && sNext[v] - a > 2.5 * Math.Max(pin, 8)) { sActive[v] = false; sNext[v] += 48; continue; }
                if (!SungAt(a, ref hRef[0], out double sm)) sm = vm;
                if (pin < 4) pin = sr / Hz(sm);
                double fv = Hz(vm);
                double pout = sr / fv;
                double ratio = pin / pout;
                if (ratio > 5) { ratio = 5; pout = pin / ratio; }
                else if (ratio < 0.2) { ratio = 0.2; pout = pin / ratio; }
                if (pout < 12) { pout = 12; ratio = pin / pout; }
                double phi = keep ? 1.0 : ratio;
                double hg = Math.Max(pin / phi, 0.55 * pout);
                double avail = (inCount - 3 - a) / Math.Max(1.0, phi);
                if (hg > avail) hg = avail;
                double back = (a - Math.Max(0, inCount - ring.Length + 8)) / Math.Max(1.0, phi);
                if (hg > back) hg = back;
                if (hg < 4) { if (sNext[v] >= tEnd) return; sNext[v] += pout; continue; }
                if (sNext[v] - hg >= tEnd) return;
                long kLo = (long)Math.Ceiling(sNext[v] - hg), kHi = (long)Math.Floor(sNext[v] + hg);
                if (kLo < outPos) kLo = outPos;
                double invHg = 1.0 / hg;
                for (long k = kLo; k <= kHi; k++)
                {
                    double u = k - sNext[v];
                    float w = Hann(Math.Abs(u) * invHg);
                    if (w <= 0f) continue;
                    float s = Interp(a + phi * u);
                    int oi = (int)(k & olaMask);
                    nu[oi] += w * s;
                    de[oi] += w;
                }
                sNext[v] += pout;
            }
        }

        /// <summary>Finds the marks of the input so far and places every voice's grains for the output that is final now. <paramref name="keep"/>: per voice, the formants stay (true) or follow the pitch.</summary>
        public void Advance(bool keep0, bool keep1, bool keep2, bool keep3)
        {
            GenerateMarks();
            long tEnd = inCount - latency;
            PlaceVoice(0, tEnd, keep0);
            PlaceVoice(1, tEnd, keep1);
            PlaceVoice(2, tEnd, keep2);
            PlaceVoice(3, tEnd, keep3);
        }

        /// <summary>Takes the next <paramref name="count"/> output samples of every voice (the voice's own signal, before the engine's gain), and whether each voice is on at that time.</summary>
        public void Take(float[][] voice, bool[][] on, int count)
        {
            for (int i = 0; i < count; i++)
            {
                long t = outPos + i;
                int oi = (int)(t & olaMask);
                for (int v = 0; v < Voices; v++)
                {
                    float nu = num[v][oi], de = den[v][oi];
                    num[v][oi] = 0f; den[v][oi] = 0f;
                    float y = nu / Math.Max(de, 1e-3f);
                    voice[v][i] = y * Math.Min(1f, de * 4f);
                    on[v][i] = OnAt(v, t);
                }
            }
            outPos += count;
        }
    }
}
