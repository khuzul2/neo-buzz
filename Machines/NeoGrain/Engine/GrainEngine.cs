#nullable disable
// Neo Grain (docs/specs/neo-grain.md): a granular synth. Each note is a cloud: a grain is a short slice of the source read at a pitch ratio through a
// band-limited interpolator (a Blackman-Harris windowed sinc, 12 taps, its cutoff lowered by the ratio when a grain is read faster than the source
// so a pitch up does not alias) and faded in and out by a window; grains start at the Density, each at the Position plus a random Spray, with a random
// detune, direction and pan (Roads, Microsound; Truax, Real-time granular synthesis; our own DSP). The first grain of a note starts at once; a cloud
// is made of at most 128 grains in all, 16 voices and a drone voice. A grain that starts near sounding ones can be aligned to them (the start moves
// within +-20 ms to where the waveform continues best, as WSOLA does), so a tonal source keeps its pitch instead of taking the comb of the grain rate.
// Randomness comes from one seeded stream per note: a render repeats exactly. Live input (AI1b): with Grains from = Live the audio wired in is recorded into
// a ring (LiveBuffer) that the grains read, Position meaning how far back from now; Mix and Amount (the shared FxStage) act in this mode only, and in Wave mode the
// engine reads the machine's settings as they are, bit for bit as before. Pure; no allocation after construction.

using System;
using NeoBuzz.Dsp;

namespace NeoBuzz.Grain
{
    internal sealed class GrainEngine : INoteSink
    {
        public const int MaxBlock = 256;
        public const int Voices = 16;
        /// <summary>The 16 note voices and the drone voice.</summary>
        public const int Slots = Voices + 1;
        public const int DroneSlot = Voices;
        public const int MaxGrains = 128;
        public const int Tick = 16;
        /// <summary>The note that plays the source at its own pitch (C3 in the project's naming; MIDI 60).</summary>
        public const int RootNote = 60;
        /// <summary>The length of a steal's or a kill's fade, seconds (at least 3 ms).</summary>
        public const double FadeSeconds = 0.005;
        /// <summary>The source's longest alignment shift, seconds.</summary>
        public const double AlignSeconds = 0.020;

        const int Free = 0, Held = 1, Released = 2, Fading = 3;
        const int WinSize = 1024;
        const int Half = 6, TableRes = 2048;
        const int MaxTaps = 2 * (Half * 8) + 2;
        const int AlignWidth = 32;
        /// <summary>The stretch a frozen cloud's new grain is matched over (about 4 ms): longer, so that the grains of a frozen cloud keep in step with each other, not only with the one before.</summary>
        const int AlignWidthFrozen = 192;
        const float LimitKnee = 0.7f, LimitCeiling = 0.89f;

        /// <summary>The settings the engine reads: the machine's own in Wave mode, those with Amount applied in Live mode.</summary>
        ParamValues values;
        readonly ParamValues raw;
        readonly FxStage fx;
        bool liveMode;
        readonly LiveBuffer live = new LiveBuffer();
        bool frozen;
        long sinceUnfreeze = long.MaxValue / 2;     // frames since the freeze was released (large: never frozen)
        long blockEdge;                       // the frames recorded before this block's
        int chunkPos;                         // where the chunk being rendered starts in its block
        double fs = 48000;

        // The source: a built-in one or the song's wave; a grain keeps the one it started with.
        readonly GrainSource[] builtIns = new GrainSource[GrainSource.BuiltInCount];
        volatile GrainSource songSource;
        GrainSource sourceNow;
        int sourceKind;
        int stereoMode;          // Live stereo (Off, Keep, Wide) as the last Update read it
        float bloomTarget;       // Bloom as a share, 0 to 1 (Live)
        bool bloomOn;            // this block's cloud is lifted by bloomGain (Bloom above 0, or still settling back to 0)
        readonly float[] bloomGain = new float[MaxBlock];
        double bloomFast, bloomHold;     // the input's power over 20 ms, and its slowly falling peak (0.5 s time constant)
        float bloomBeta, bloomLast = 1f; // how much of the fall is lifted (smoothed), and the last gain

        // Tables.
        static readonly float[] kernel = MakeKernel();
        static readonly float[][] windows = MakeWindows();

        // Per voice.
        readonly int[] state = new int[Slots];
        readonly int[] key = new int[Slots];
        readonly float[] note = new float[Slots], velocity = new float[Slots];
        readonly long[] age = new long[Slots];
        readonly float[] level = new float[Slots];
        readonly int[] stage = new int[Slots];
        readonly float[] fadeFrom = new float[Slots], fadeAt = new float[Slots];
        readonly bool[] sustained = new bool[Slots];
        readonly double[] untilSpawn = new double[Slots], scanOffset = new double[Slots];
        readonly Rng[] rng = new Rng[Slots];
        readonly bool[] hasPending = new bool[Slots];
        readonly int[] pendKey = new int[Slots];
        readonly float[] pendNote = new float[Slots], pendVel = new float[Slots];
        readonly int[] lastGrain = new int[Slots];
        readonly long[] lastSerial = new long[Slots];
        long clock;
        long serial;
        bool sustainDown;

        // Per grain.
        readonly bool[] gActive = new bool[MaxGrains];
        readonly int[] gVoice = new int[MaxGrains], gN = new int[MaxGrains], gLen = new int[MaxGrains], gDelay = new int[MaxGrains], gTaps = new int[MaxGrains], gWin = new int[MaxGrains];
        readonly GrainSource[] gSrc = new GrainSource[MaxGrains];
        readonly double[] gPos = new double[MaxGrains], gInc = new double[MaxGrains];
        readonly float[] gL = new float[MaxGrains], gR = new float[MaxGrains], gScale = new float[MaxGrains];
        readonly long[] gSerial = new long[MaxGrains];
        readonly float[] gFade = new float[MaxGrains], gFadeStep = new float[MaxGrains];     // a live grain the freeze would cut off fades out over 5 ms
        readonly byte[] gStereo = new byte[MaxGrains];                                          // Live stereo for this grain, latched when it starts: 0 mono sum, 1 Keep, 2 Wide
        readonly float[] gRise = new float[MaxGrains];                                        // its stand-in (see FadeGrainsThatWouldCrossTheEdge) fades in over the same 5 ms
        int activeGrains;

        // Block buffers.
        readonly float[] outL = new float[MaxBlock], outR = new float[MaxBlock];
        readonly float[][] busL = new float[Slots][], busR = new float[Slots][];
        readonly float[] envBuf = new float[Tick];
        readonly float[] align = new float[AlignWidth];
        readonly float[] alignWide = new float[AlignWidthFrozen];

        // Smoothed settings.
        SmoothRamp volume, size, density, position, spray, scan, pitch, pitchSpray, reverse, panSpread, alignAmt;
        int tickLeft;
        float sizeNow, densityNow, positionNow, sprayNow, scanNow, pitchNow, pitchSprayNow, reverseNow, panNow, alignNow, normNow;
        int windowShape, seed;
        float attackStep, sustain, decayK, releaseK;
        bool wantDrone;

        /// <summary>The transport runs: the Drone voice plays only then (the machine sets it from the host's play state).</summary>
        public bool Playing;

        public readonly LevelMeter OutMeter = new LevelMeter();

        /// <summary>For the tests: when set, every grain's start (in samples since the engine's reset) and length are written here, up to the arrays' length.</summary>
        public long[] LogStart;
        public int[] LogLength;
        /// <summary>With <see cref="LogStart"/>: where in the source each grain starts (frames, after any alignment; the end of the segment for a reversed grain) and whether it plays backwards.</summary>
        public double[] LogPosition;
        public bool[] LogBackwards;
        public int LogCount;
        /// <summary>Grains that could not start because 128 were sounding.</summary>
        public long Dropped;

        // The editor's picture: the grains playing at the end of the last block (their place in the source, 0 to 1, and how far through their window), published whole.
        readonly float[][] dotPos = { new float[MaxGrains], new float[MaxGrains] }, dotLevel = { new float[MaxGrains], new float[MaxGrains] };
        readonly int[] dotCount = new int[2];
        volatile int dotPublished;

        public GrainEngine(ParamValues values)
        {
            raw = values;
            this.values = values;
            fx = new FxStage(values, P.Amount, P.Mix, AmountRules, maxLatency: 16, maxBlock: MaxBlock);
            for (int k = 0; k < GrainSource.BuiltInCount; k++) builtIns[k] = GrainSource.BuiltIn(k);
            for (int v = 0; v < Slots; v++) { busL[v] = new float[Tick]; busR[v] = new float[Tick]; lastGrain[v] = -1; }
            SetSampleRate(48000);
        }

        /// <summary>What Amount scales (Live mode): the scatter of the cloud, so that 0 is a plain trailing echo and 200 % twice the spray, pitch, detune and reversed share.</summary>
        public static readonly AmountRule[] AmountRules =
        {
            AmountRule.Lin(P.Spray, 0),
            AmountRule.Lin(P.Pitch, 0),
            AmountRule.Lin(P.PitchSpray, 0),
            AmountRule.Lin(P.Reverse, 0),
        };

        public float SampleRate => (float)fs;

        /// <summary>The source is Live: the audio wired in is recorded and the grains are cut from it.</summary>
        public bool IsLive => liveMode;

        /// <summary>Latency of the effect path: none (the dry is the input, not delayed).</summary>
        public int Latency => 0;

        /// <summary>The live buffer (the editor draws it; the tests read its span).</summary>
        internal LiveBuffer Live => live;

        /// <summary>Whether this block's source is Live (and so reads the input), settled before the block is rendered.</summary>
        public bool WantsInput()
        {
            Select();
            return liveMode;
        }

        public bool IsActive
        {
            get
            {
                for (int v = 0; v < Slots; v++) if (state[v] != Free) return true;
                return false;
            }
        }

        public int ActiveVoices { get { int n = 0; for (int v = 0; v < Slots; v++) if (state[v] != Free) n++; return n; } }
        public int ActiveGrains => activeGrains;

        /// <summary>The song's wave to read when Source is Song wave (null: none, silence). Any thread.</summary>
        public void SetWave(GrainSource wave) => songSource = wave;

        /// <summary>The song's wave the engine holds (null: none).</summary>
        public GrainSource SongWave => songSource;

        /// <summary>The source the grains are cut from now (null: a Song wave source with no wave); in Live mode the live buffer.</summary>
        public GrainSource CurrentSource => liveMode ? live.Source : sourceKind == 3 ? songSource : builtIns[Math.Clamp(sourceKind, 0, 2)];

        public void SetSampleRate(float rate)
        {
            fs = rate;
            volume.Setup(0.02, rate);
            double tickRate = rate / Tick;
            size.Setup(0.03, tickRate); density.Setup(0.03, tickRate); position.Setup(0.03, tickRate); spray.Setup(0.03, tickRate);
            scan.Setup(0.03, tickRate); pitch.Setup(0.03, tickRate); pitchSpray.Setup(0.03, tickRate); reverse.Setup(0.03, tickRate);
            panSpread.Setup(0.03, tickRate); alignAmt.Setup(0.03, tickRate);
            OutMeter.SetSampleRate(rate);
            fx.SetSampleRate(rate);
            live.SetSampleRate(rate);
            liveMode = raw.Choice(P.Origin) == 1;
            values = liveMode ? fx.Effective : raw;
            KillAll();
            Update(true);
            volume.Reset(volume.Target); size.Reset(size.Target); density.Reset(density.Target); position.Reset(position.Target); spray.Reset(spray.Target);
            scan.Reset(scan.Target); pitch.Reset(pitch.Target); pitchSpray.Reset(pitchSpray.Target); reverse.Reset(reverse.Target);
            panSpread.Reset(panSpread.Target); alignAmt.Reset(alignAmt.Target);
            Latch();
        }

        void KillAll()
        {
            for (int v = 0; v < Slots; v++) Clear(v);
            for (int g = 0; g < MaxGrains; g++) { gActive[g] = false; gSrc[g] = null; }
            activeGrains = 0;
        }

        void Clear(int v)
        {
            state[v] = Free;
            hasPending[v] = false;
            sustained[v] = false;
            level[v] = 0f;
            lastGrain[v] = -1;
            for (int g = 0; g < MaxGrains; g++)
                if (gActive[g] && gVoice[g] == v) { gActive[g] = false; gSrc[g] = null; activeGrains--; }
        }

        // ── settings ────────────────────────────────────────────────────────

        /// <summary>
        /// The source for this block: Wave reads the machine's settings as they are, Live the settings with Amount applied. A change of source fades every
        /// sounding voice out over 5 ms and reads the settings again.
        /// </summary>
        void Select()
        {
            bool l = raw.Choice(P.Origin) == 1;
            if (l) fx.Sync();
            if (l == liveMode) return;
            liveMode = l;
            values = l ? fx.Effective : raw;
            AllNotesOff(true);
            Update(true);
        }

        void Update(bool force)
        {
            if (!force && !values.AnyDirty) return;
            sourceKind = values.Choice(P.Source);
            stereoMode = values.Choice(P.LiveStereo);
            bloomTarget = values.F(P.Bloom);
            windowShape = values.Choice(P.Window);
            seed = (int)values.Value(P.Seed);
            size.SetTarget(values.F(P.Size));
            density.SetTarget(values.F(P.Density));
            position.SetTarget(values.F(P.Position));
            spray.SetTarget(values.F(P.Spray));
            scan.SetTarget(values.F(P.Scan) * 0.01f);
            pitch.SetTarget(values.F(P.Pitch));
            pitchSpray.SetTarget(values.F(P.PitchSpray));
            reverse.SetTarget(values.F(P.Reverse));
            panSpread.SetTarget(values.F(P.PanSpread));
            alignAmt.SetTarget(values.F(P.Align));
            double vol = values.Value(P.Volume);
            volume.SetTarget(double.IsNegativeInfinity(vol) ? 0f : (float)DspMath.DbToGain(vol));
            attackStep = (float)(1.0 / (values.Value(P.Attack) * 0.001 * fs));
            sustain = values.F(P.Sustain);
            decayK = (float)PortableMath.Exp(-6.9 / (values.Value(P.Decay) * 0.001 * fs));
            releaseK = (float)PortableMath.Exp(-3.0 * 2.302585092994046 / (values.Value(P.Release) * 0.001 * fs));
            wantDrone = values.On(P.Drone);
            values.Clean();
        }

        /// <summary>The ramps' values at the start of a tick.</summary>
        void Latch()
        {
            sizeNow = size.Next(); densityNow = density.Next(); positionNow = position.Next(); sprayNow = spray.Next(); scanNow = scan.Next();
            pitchNow = pitch.Next(); pitchSprayNow = pitchSpray.Next(); reverseNow = reverse.Next(); panNow = panSpread.Next(); alignNow = alignAmt.Next();
            // The cloud's level stays about the same as it thickens: the grains that overlap add up like uncorrelated sounds.
            double overlap = Math.Max(1.0, densityNow * sizeNow * 0.001 * 0.5);
            normNow = (float)(1.0 / Math.Sqrt(overlap));
            sourceNow = CurrentSource;
        }

        // ── notes ───────────────────────────────────────────────────────────

        public void NoteOn(int k, int n, float vel)
        {
            Select();
            Update(false);
            int slot = -1;
            for (int v = 0; v < Voices; v++) if (state[v] == Free) { slot = v; break; }
            if (slot >= 0)
            {
                Begin(slot, k, n, vel);
                return;
            }
            // Steal: the quietest released voice, else the oldest held one; one already fading is taken last (its pending note is replaced).
            int best = -1; double bestScore = double.MaxValue;
            for (int v = 0; v < Voices; v++)
            {
                double score = state[v] == Fading ? 1e12 + age[v] : state[v] == Released ? level[v] : 1e6 + age[v];
                if (score < bestScore) { bestScore = score; best = v; }
            }
            if (state[best] != Fading) StartFade(best);
            hasPending[best] = true;
            pendKey[best] = k; pendNote[best] = n; pendVel[best] = vel;
        }

        public void NoteOff(int k)
        {
            for (int v = 0; v < Voices; v++)
            {
                if (state[v] != Held || key[v] != k) continue;
                if (sustainDown) sustained[v] = true;
                else Release(v);
            }
        }

        void Release(int v)
        {
            sustained[v] = false;
            state[v] = Released;
        }

        void StartFade(int v)
        {
            state[v] = Fading;
            sustained[v] = false;
            fadeFrom[v] = level[v];
            fadeAt[v] = 0f;
        }

        public void ModWheel(float value) { }
        public void PitchBend(float value) { }
        public void Aftertouch(float value) { }

        public void Sustain(bool down)
        {
            sustainDown = down;
            if (down) return;
            for (int v = 0; v < Voices; v++) if (sustained[v] && state[v] == Held) Release(v);
        }

        public void AllNotesOff(bool hard)
        {
            for (int v = 0; v < Voices; v++)
            {
                hasPending[v] = false;
                if (state[v] == Free) continue;
                if (hard) { if (state[v] != Fading) StartFade(v); }
                else if (state[v] == Held) Release(v);
            }
            if (hard && state[DroneSlot] != Free && state[DroneSlot] != Fading) StartFade(DroneSlot);
            if (hard) sustainDown = false;
        }

        void Begin(int v, int k, float n, float vel)
        {
            state[v] = Held;
            key[v] = k; note[v] = n; velocity[v] = vel;
            age[v] = ++clock;
            sustained[v] = false;
            hasPending[v] = false;
            level[v] = 0f;
            stage[v] = 0;
            untilSpawn[v] = 0;
            scanOffset[v] = 0;
            lastGrain[v] = -1;
            rng[v] = new Rng(unchecked(0x9E3779B1u * (uint)(seed + 1) + (uint)(age[v] * 2654435761u) + (uint)v * 40503u));
        }

        // ── grains ──────────────────────────────────────────────────────────

        void Spawn(int v, int offset)
        {
            var src = sourceNow;
            if (src == null) return;
            int g = -1;
            for (int i = 0; i < MaxGrains; i++) if (!gActive[i]) { g = i; break; }
            if (g < 0) { Dropped++; return; }

            int len = Math.Max(16, (int)Math.Round(sizeNow * 0.001 * fs));
            double semis = note[v] - RootNote + pitchNow + (pitchSprayNow > 0 ? rng[v].NextBipolar() * pitchSprayNow * 0.01 : 0.0);
            double ratio = src.Rate / fs * PortableMath.Pow(2.0, semis / 12.0);
            ratio = Math.Clamp(ratio, 1e-3, 64.0);
            bool back = reverseNow > 0f && rng[v].NextUnipolar() < reverseNow;
            double inc = back ? -ratio : ratio;
            double s;
            if (src.IsLive)
            {
                // Position is how far back from now: the newest recorded frame (the one at this instant, or the last one before a freeze). The grain's
                // first frame is that far behind it, but never so near that the interpolator, or the grain running faster than the input, would
                // read what has not been recorded: at least the taps ahead of the read point plus the distance the read point gains on the input.
                double ak = ratio > 1.0 ? 0.95 / Math.Min(ratio, 8.0) : 1.0;
                double margin = Math.Ceiling(Half / ak) + 1.0;
                double reach = back || frozen ? len * ratio : Math.Max(0.0, len * (ratio - 1.0));
                double lowest = margin + reach, highest = live.Frames;
                if (lowest > highest) return;              // a grain this long pitched this far up would run past the input: it is not played
                double delay = positionNow * highest + (sprayNow > 0 ? rng[v].NextBipolar() * sprayNow * 0.001 * fs : 0.0);
                delay = Math.Clamp(delay, lowest, highest);
                double now = frozen ? blockEdge - 1 : blockEdge + chunkPos + offset;
                s = now - delay;
                // While the cloud is frozen, and for half a second after it is released, a new grain takes the place (further back, never nearer the edge) where it
                // carries on the waveform of the grain before it: the grains then add up to the level the cloud had, instead of passing through a dip where the
                // grains of the two stretches of the recording are out of step. Align sets how far it may look.
                if (alignNow > 0f && !back && (frozen || sinceUnfreeze < (long)(0.5 * fs))) s += AlignShift(v, offset, s, inc, len, src, highest - delay);
                s -= Math.Floor(s / LiveBuffer.Capacity) * LiveBuffer.Capacity;
                if (back) s += len * ratio;
            }
            else
            {
                s = positionNow * src.Length + scanOffset[v] + (sprayNow > 0 ? rng[v].NextBipolar() * sprayNow * 0.001 * src.Rate : 0.0);
                s -= Math.Floor(s / src.Length) * src.Length;
                if (back) s += len * ratio;
                if (alignNow > 0f) s += AlignShift(v, offset, s, inc, len, src);
            }

            float pan = panNow > 0f ? rng[v].NextBipolar() * panNow : 0f;
            DspMath.PanGains(pan, out float gl, out float gr);
            float amp = velocity[v] * normNow * 0.70710678f;

            gActive[g] = true; activeGrains++;
            gVoice[g] = v; gN[g] = 0; gLen[g] = len; gDelay[g] = offset; gSrc[g] = src; gWin[g] = windowShape;
            gPos[g] = s; gInc[g] = inc;
            gL[g] = gl * amp; gR[g] = gr * amp;
            double a = ratio > 1.0 ? 0.95 / Math.Min(ratio, 8.0) : 1.0;
            gScale[g] = (float)a;
            gTaps[g] = (int)Math.Ceiling(Half / a);
            gSerial[g] = ++serial;
            gFade[g] = 1f; gFadeStep[g] = 0f; gRise[g] = 0f;
            gStereo[g] = (byte)(src.IsLive ? stereoMode : 0);
            lastGrain[v] = g; lastSerial[v] = gSerial[g];
            if (LogStart != null && LogCount < LogStart.Length) { LogStart[LogCount] = chunkStart + offset; LogLength[LogCount] = len; if (LogPosition != null) { LogPosition[LogCount] = back ? s - len * ratio : s; LogBackwards[LogCount] = back; } LogCount++; }
        }

        long clock0, chunkStart;   // samples rendered before this block, and before this chunk: for the log

        /// <summary>
        /// The shift (in source frames, plus or minus <see cref="AlignSeconds"/> times Align) of a new grain's start that makes it continue the
        /// grain this voice started last: the sum of squared differences over 32 samples between the two grains' waveforms, searched coarsely and then
        /// frame by frame, with a parabola through the best three for the fraction.
        /// </summary>
        double AlignShift(int v, int offset, double s, double inc, int len, GrainSource src, double maxBack = double.MaxValue)
        {
            bool backOnly = maxBack != double.MaxValue;
            int pg = lastGrain[v];
            if (pg < 0 || !gActive[pg] || gSerial[pg] != lastSerial[v] || gSrc[pg] != src) return 0.0;
            int ahead = offset - Math.Max(0, gDelay[pg]);
            var buf = backOnly ? alignWide : align;
            int w = Math.Min(buf.Length, Math.Min(len / 2, gLen[pg] - gN[pg] - Math.Max(ahead, 0)));
            if (w < 8 || ahead < 0) return 0.0;
            double radius = Math.Min(AlignSeconds, sizeNow * 0.001 * 0.25) * alignNow * src.Rate;
            int r = (int)radius;
            if (backOnly) r = (int)Math.Min(r, maxBack - 2);
            if (r < 1) return 0.0;
            double p0 = gPos[pg] + gInc[pg] * ahead;
            double pinc = gInc[pg];
            for (int i = 0; i < w; i++) buf[i] = Lin(src, p0 + pinc * i);
            int stride = Math.Max(1, r / 48);
            double best = double.MaxValue; int bestD = 0;
            for (int d = 0; d <= r; d += stride)
            {
                for (int sign = d == 0 ? 1 : -1; sign <= (backOnly && d != 0 ? -1 : 1); sign += 2)
                {
                    int dd = sign * d;
                    double c = Cost(src, s + dd, inc, w, buf);
                    if (c < best) { best = c; bestD = dd; }
                }
            }
            if (stride > 1)
            {
                int lo = Math.Max(-r, bestD - stride), hi = Math.Min(backOnly ? 0 : r, bestD + stride);
                for (int dd = lo; dd <= hi; dd++)
                {
                    double c = Cost(src, s + dd, inc, w, buf);
                    if (c < best) { best = c; bestD = dd; }
                }
            }
            double c0 = Cost(src, s + bestD - 1, inc, w, buf), c1 = best, c2 = Cost(src, s + bestD + 1, inc, w, buf);
            double den = c0 - 2 * c1 + c2, frac = 0;
            if (den > 1e-20) frac = Math.Clamp(0.5 * (c0 - c2) / den, -1.0, 1.0);
            double shift = bestD + frac;
            return backOnly ? Math.Clamp(shift, -(double)r, 0.0) : shift;
        }

        double Cost(GrainSource src, double start, double inc, int w, float[] reference)
        {
            double sum = 0;
            for (int i = 0; i < w; i++)
            {
                float d = Lin(src, start + inc * i) - reference[i];
                sum += d * d;
            }
            return sum;
        }

        /// <summary>Linear reading, for the alignment search.</summary>
        static float Lin(GrainSource src, double p)
        {
            if (src.Loop) { p -= Math.Floor(p / src.Length) * src.Length; }
            int i = (int)Math.Floor(p);
            float f = (float)(p - i);
            if (i < -GrainSource.Pad + 1 || i >= src.Length + GrainSource.Pad - 2) return 0f;
            float a = src.Data[GrainSource.Pad + i], b = src.Data[GrainSource.Pad + i + 1];
            return a + (b - a) * f;
        }

        // ── a block ─────────────────────────────────────────────────────────

        /// <summary>
        /// One stereo block in place. Wave: the sound replaces whatever is in the buffers (the input is ignored). Live: the buffers hold the input on entry
        /// (it is recorded, and kept as the dry for Mix) and the sound on return; the result says whether the sound is not silent (a caller with an input
        /// wired keeps the block whatever it returns, as the dry passes).
        /// </summary>
        public bool Process(float[] left, float[] right, int n)
        {
            if (n > MaxBlock) throw new ArgumentOutOfRangeException(nameof(n));
            Select();
            if (!liveMode)
            {
                bloomOn = false;
                bool sounding = Render(left, right, n);
                OutMeter.Feed(left, right, n);
                return sounding;
            }
            fx.Begin(left, right, n);
            Update(false);
            bool freeze = values.On(P.Freeze);
            blockEdge = live.Edge;
            if (freeze && !frozen) FadeGrainsThatWouldCrossTheEdge();
            if (!freeze && frozen) { sinceUnfreeze = 0; live.JoinAfterFreeze((int)(FadeSeconds * fs)); }
            else if (!freeze && sinceUnfreeze < long.MaxValue / 4) sinceUnfreeze += n;
            frozen = freeze;
            if (!frozen) live.Record(left, right, n);
            ComputeBloom(left, right, n);
            bool wet = Render(left, right, n);
            fx.End(left, right, n, 0);
            OutMeter.Feed(left, right, n);
            return wet;
        }

        /// <summary>
        /// Bloom (Live): the gain that lifts the fading end of a decaying note. The input's power is followed (rising within 0.5 ms, falling over 20 ms, so a new attack is never lifted) and its peak is held and let fall with a time
        /// constant of 0.5 s; where the input has fallen below that peak the cloud is raised by the share Bloom sets of the fall (in dB, at most 12 dB). A steady
        /// sound is at its peak and is not changed; a note's start is not lifted (the peak is the note). While frozen the last gain stays. Off, nothing is touched.
        /// </summary>
        void ComputeBloom(float[] left, float[] right, int n)
        {
            float target = bloomTarget;
            bool active = target > 0f || bloomBeta > 1e-4f;
            bloomOn = active;
            if (!active) { bloomBeta = 0f; return; }
            if (frozen) { for (int i = 0; i < n; i++) bloomGain[i] = bloomLast; return; }
            double af = 1.0 - PortableMath.Exp(-1.0 / (0.02 * fs)), aa = 1.0 - PortableMath.Exp(-1.0 / (0.0005 * fs)), dh = PortableMath.Exp(-1.0 / (0.5 * fs)), bs = 1.0 - PortableMath.Exp(-1.0 / (0.03 * fs));
            double fast = bloomFast, hold = bloomHold, beta = bloomBeta;
            float last = bloomLast;
            for (int i = 0; i < n; i++)
            {
                double x = 0.5 * (left[i] + right[i]);
                if (!double.IsFinite(x)) x = 0;
                double p = x * x;
                fast += (p - fast) * (p > fast ? aa : af);
                hold = Math.Max(fast, hold * dh);
                beta += (target - beta) * bs;
                double ratio = (hold + 1e-10) / (fast + 1e-10);
                double g = PortableMath.Pow(ratio, 0.5 * beta);
                last = (float)Math.Min(4.0, g);
                bloomGain[i] = last;
            }
            bloomFast = fast; bloomHold = hold; bloomBeta = (float)beta; bloomLast = last;
        }

        /// <summary>How far back (frames) and in what steps a stand-in grain looks for the place that carries on the waveform of the grain it replaces.</summary>
        const int StandInSearch = 480, StandInStep = 2, StandInMatch = 240;

        /// <summary>
        /// A freeze stops the input where it is: a live grain still running towards that edge would read what was never recorded, so it fades out over 5 ms.
        /// To keep the cloud going through that moment a stand-in grain (the same window position, level, pan and pitch) takes over at once, fading in over the
        /// same 5 ms, reading from far enough back to reach the end of its window before the edge: its place is the one, within the next 10 ms of the recording,
        /// where the stretch just before it best matches the stretch the grain it replaces has just played (what comes after the edge was never recorded), so the two add up to a steady level. If no grain is free the old one just fades out.
        /// </summary>
        void FadeGrainsThatWouldCrossTheEdge()
        {
            double newest = live.NewestRing, cap = LiveBuffer.Capacity;
            float step = (float)(1.0 / (FadeSeconds * fs));
            var data = live.Source.Data;
            int pad = GrainSource.Pad, capacity = LiveBuffer.Capacity;
            for (int g = 0; g < MaxGrains; g++)
            {
                if (!gActive[g] || gSrc[g] == null || !gSrc[g].IsLive || gInc[g] <= 0 || gFadeStep[g] > 0f || gRise[g] > 0f) continue;
                double room = newest - gPos[g];
                if (room < -0.5 * cap) room += cap; else if (room > 0.5 * cap) room -= cap;
                double reach = gInc[g] * (gLen[g] - gN[g]) + gTaps[g] + 1;
                if (reach <= room) continue;
                // The grain fades over 5 ms, or over the time it has recorded audio left to read if that is shorter (what lies past the edge is not the input).
                double valid = (room - gTaps[g] - 1) / gInc[g] / fs;
                float gStep = (float)(1.0 / (Math.Clamp(valid, 0.001, FadeSeconds) * fs));
                gFade[g] = 1f; gFadeStep[g] = gStep;
                if (gLen[g] - gN[g] < (int)(2 * FadeSeconds * fs)) continue;             // nearly over: its window is all but closed
                int c = -1;
                for (int i = 0; i < MaxGrains; i++) if (!gActive[i]) { c = i; break; }
                if (c < 0) continue;
                // The nearest place that reads only what was recorded, and how far back it may go.
                double nearest = reach - room, farthest = live.Frames - 2.0 * gTaps[g] - reach + room - StandInMatch * gInc[g];
                if (nearest > farthest) continue;
                double inc = gInc[g];
                int bestShift = 0; double best = double.NegativeInfinity;
                for (int sh = 0; sh <= StandInSearch && nearest + sh <= farthest; sh += StandInStep)
                {
                    double dot = 0, energy = 1e-12;
                    double a = gPos[g] - StandInMatch * inc, b = gPos[g] - nearest - sh - StandInMatch * inc;      // the stretch just played: a place that carries on from the same waveform
                    for (int k = 0; k < StandInMatch; k++)
                    {
                        int ia = (int)Math.Floor(a), ib = (int)Math.Floor(b);
                        ia = ((ia % capacity) + capacity) % capacity; ib = ((ib % capacity) + capacity) % capacity;
                        float x = data[pad + ia], y = data[pad + ib];
                        dot += (double)x * y; energy += (double)y * y;
                        a += inc; b += inc;
                    }
                    double score = dot / Math.Sqrt(energy);
                    if (score > best) { best = score; bestShift = sh; }
                }
                double p = gPos[g] - nearest - bestShift;
                p -= Math.Floor(p / cap) * cap;
                gActive[c] = true; activeGrains++;
                gVoice[c] = gVoice[g]; gN[c] = gN[g]; gLen[c] = gLen[g]; gDelay[c] = 0; gSrc[c] = gSrc[g]; gWin[c] = gWin[g];
                gStereo[c] = gStereo[g];
                gPos[c] = p; gInc[c] = gInc[g]; gL[c] = gL[g]; gR[c] = gR[g]; gScale[c] = gScale[g]; gTaps[c] = gTaps[g];
                gSerial[c] = ++serial;
                gFade[c] = 0f; gFadeStep[c] = 0f; gRise[c] = gStep;
                int vc = gVoice[g];
                if (lastGrain[vc] == g && lastSerial[vc] == gSerial[g]) { lastGrain[vc] = c; lastSerial[vc] = gSerial[c]; }     // the next grain matches the stand-in, whose waveform is all recorded
            }
        }

        bool Render(float[] left, float[] right, int n)
        {
            Update(false);
            bool any = IsActive || (Playing && wantDrone);
            int pos = 0;
            while (pos < n)
            {
                if (tickLeft <= 0) StartTick();
                int m = Math.Min(tickLeft, n - pos);
                Chunk(pos, m);
                tickLeft -= m;
                pos += m;
            }
            for (int i = 0; i < n; i++) { left[i] = outL[i]; right[i] = outR[i]; }
            clock0 += n;
            PublishDots();
            return any || IsActive;
        }

        void StartTick()
        {
            tickLeft = Tick;
            Latch();
            bool drone = wantDrone && Playing;
            if (drone && state[DroneSlot] == Free) { Begin(DroneSlot, -1, RootNote, 1f); }
            else if (!drone && state[DroneSlot] == Held) Release(DroneSlot);
        }

        void Chunk(int pos, int m)
        {
            for (int i = 0; i < m; i++) { outL[pos + i] = 0f; outR[pos + i] = 0f; }
            chunkStart = clock0 + pos;
            chunkPos = pos;
            double period = fs / Math.Max(0.5, densityNow);
            // Grains start.
            for (int v = 0; v < Slots; v++)
            {
                if (state[v] == Free) continue;
                Array.Clear(busL[v], 0, m); Array.Clear(busR[v], 0, m);
                if (state[v] == Fading) continue;
                for (int i = 0; i < m; i++)
                {
                    untilSpawn[v] -= 1.0;
                    if (untilSpawn[v] <= 0.0)
                    {
                        Spawn(v, i);
                        untilSpawn[v] += period;
                    }
                }
                scanOffset[v] += m * scanNow * (sourceNow != null ? sourceNow.Rate / fs : 0.0);
            }
            // Grains play.
            for (int g = 0; g < MaxGrains; g++)
            {
                if (!gActive[g]) continue;
                PlayGrain(g, m);
            }
            // Voices: the envelope, then into the mix.
            for (int v = 0; v < Slots; v++)
            {
                int st = state[v];
                if (st == Free) continue;
                float lv = level[v], fadeT = fadeAt[v];
                float sus = v == DroneSlot ? 1f : sustain;
                float fadeD = (float)(1.0 / (FadeSeconds * fs));
                var bl = busL[v]; var br = busR[v];
                for (int i = 0; i < m; i++)
                {
                    if (st == Held)
                    {
                        if (stage[v] == 0) { lv += attackStep; if (lv >= 1f) { lv = 1f; stage[v] = 1; } }
                        else lv = sus + (lv - sus) * decayK;
                    }
                    else if (st == Released) lv *= releaseK;
                    else { fadeT += fadeD; lv = fadeT >= 1f ? 0f : fadeFrom[v] * (0.5f + 0.5f * PortableMathF.Cos((float)(Math.PI * fadeT))); }
                    outL[pos + i] += bl[i] * lv;
                    outR[pos + i] += br[i] * lv;
                }
                level[v] = lv; fadeAt[v] = fadeT;
                if (st == Fading && lv <= 0f)
                {
                    if (hasPending[v])
                    {
                        int pk = pendKey[v]; float pn = pendNote[v], pv = pendVel[v];
                        Clear(v);
                        Begin(v, pk, pn, pv);
                    }
                    else Clear(v);
                }
                else if (st == Released && lv < 1e-5f) Clear(v);
            }
            for (int i = 0; i < m; i++)
            {
                float vol = volume.Next();
                if (bloomOn) vol *= bloomGain[pos + i];
                outL[pos + i] = DspMath.Flush(SoftLimit(outL[pos + i] * vol));
                outR[pos + i] = DspMath.Flush(SoftLimit(outR[pos + i] * vol));
            }
        }

        /// <summary>Live stereo Wide: the mid is read this many seconds earlier for the decorrelated side (2.2 ms: its comb has its first null at 450 Hz), and the side gets this share of the difference.</summary>
        const double WideSeconds = 0.0022;
        const float WideAmount = 0.3f;

        void PlayGrain(int g, int m)
        {
            var src = gSrc[g];
            int v = gVoice[g];
            var bl = busL[v]; var br = busR[v];
            if (state[v] == Free) { gActive[g] = false; gSrc[g] = null; activeGrains--; return; }
            int n = gN[g], len = gLen[g], i0 = gDelay[g], taps = gTaps[g];
            gDelay[g] = 0;
            double p = gPos[g], inc = gInc[g];
            float a = gScale[g], gl = gL[g], gr = gR[g];
            float[] win = windows[gWin[g]];
            float invLen = WinSize / (float)len;
            var data = src.Data;
            int length = src.Length, pad = GrainSource.Pad;
            bool loop = src.Loop;
            float aRes = a * TableRes;
            var kern = kernel;
            float fade = gFade[g], fadeStep = gFadeStep[g], rise = gRise[g];
            bool fading = fadeStep > 0f;
            int stereo = gStereo[g];
            float[] sideData = stereo != 0 ? live.Side.Data : null;
            int widen = (int)Math.Round(WideSeconds * fs);
            for (int i = i0; i < m; i++)
            {
                if (n >= len) { gActive[g] = false; gSrc[g] = null; activeGrains--; return; }
                float wt = (n + 0.5f) * invLen;
                int wi = (int)wt;
                float w = win[wi] + (win[wi + 1] - win[wi]) * (wt - wi);
                int ib = (int)p;
                if (p < ib) ib--;
                if (loop)
                {
                    if (ib >= length) { ib -= length; p -= length; }
                    else if (ib < 0) { ib += length; p += length; }
                }
                float fr = (float)(p - ib);
                float s = 0f, sSide = 0f, sLate = 0f;
                if (ib - taps >= -pad && ib + taps < length + pad)
                {
                    // The taps left of the point (distance fr, fr + 1, ...) and right of it (1 - fr, 2 - fr, ...): no sign to take, no range to test.
                    int dl = pad + ib, dr = dl + 1;
                    float ul = fr * aRes + 0.5f, ur = (1f - fr) * aRes + 0.5f;
                    for (int k = 0; k < taps; k++)
                    {
                        s += data[dl - k] * kern[(int)ul] + data[dr + k] * kern[(int)ur];
                        ul += aRes; ur += aRes;
                    }
                    s *= a;
                    if (stereo != 0)
                    {
                        // The side of the input at the same place; Wide also reads the mid a few milliseconds earlier (the same grain, later in the recording is not
                        // needed: earlier is always recorded), whose difference from the mid is the decorrelated side a centred input gets.
                        ul = fr * aRes + 0.5f; ur = (1f - fr) * aRes + 0.5f;
                        for (int k = 0; k < taps; k++)
                        {
                            sSide += sideData[dl - k] * kern[(int)ul] + sideData[dr + k] * kern[(int)ur];
                            ul += aRes; ur += aRes;
                        }
                        sSide *= a;
                        if (stereo == 2)
                        {
                            int sh = ib - widen - taps < -pad ? length : 0;
                            int el = dl - widen + sh, er = el + 1;
                            ul = fr * aRes + 0.5f; ur = (1f - fr) * aRes + 0.5f;
                            for (int k = 0; k < taps; k++)
                            {
                                sLate += data[el - k] * kern[(int)ul] + data[er + k] * kern[(int)ur];
                                ul += aRes; ur += aRes;
                            }
                            sLate *= a;
                        }
                    }
                }
                float o = s * w, oL = o, oR = o;
                if (stereo != 0)
                {
                    float wide = WideAmount * (s - sLate);
                    oL = (s + sSide + wide) * w; oR = (s - sSide - wide) * w;
                }
                if (fading)
                {
                    oL *= fade; oR *= fade; o *= fade;
                    fade -= fadeStep;
                    if (fade <= 0f) { gActive[g] = false; gSrc[g] = null; activeGrains--; return; }
                }
                else if (rise > 0f)
                {
                    oL *= fade; oR *= fade; o *= fade;
                    fade += rise;
                    if (fade >= 1f) { fade = 1f; rise = 0f; }
                }
                if (stereo != 0) { bl[i] += oL * gl; br[i] += oR * gr; }
                else { bl[i] += o * gl; br[i] += o * gr; }
                p += inc;
                n++;
            }
            gN[g] = n; gPos[g] = p; gFade[g] = fade; gRise[g] = rise;
            if (n >= len) { gActive[g] = false; gSrc[g] = null; activeGrains--; }
        }

        // ── tables ──────────────────────────────────────────────────────────

        static float[] MakeKernel()
        {
            var k = new float[(Half + 1) * TableRes + 2];
            for (int i = 0; i < k.Length; i++)
            {
                double v = (double)i / TableRes;
                if (v >= Half) { k[i] = 0f; continue; }
                double sinc = v < 1e-9 ? 1.0 : PortableMath.Sin(Math.PI * v) / (Math.PI * v);
                double t = Math.PI * v / Half;
                double win = 0.35875 + 0.48829 * PortableMath.Cos(t) + 0.14128 * PortableMath.Cos(2 * t) + 0.01168 * PortableMath.Cos(3 * t);
                k[i] = (float)(sinc * win);
            }
            return k;
        }

        /// <summary>Hann, Tukey (taper 50 %) and Gauss (sigma 0.14 of the length, lifted to zero at the ends), 1024 points and one more.</summary>
        static float[][] MakeWindows()
        {
            var w = new float[3][];
            for (int s = 0; s < 3; s++) w[s] = new float[WinSize + 2];
            double edge = PortableMath.Exp(-0.5 * (0.5 / 0.14) * (0.5 / 0.14));
            for (int i = 0; i <= WinSize + 1; i++)
            {
                double x = Math.Min(i, WinSize) / (double)WinSize;
                w[0][i] = (float)(0.5 - 0.5 * PortableMath.Cos(2 * Math.PI * x));
                double taper = 0.25;     // each side of a Tukey window with a taper of 0.5 of the length
                double t = x < taper ? 0.5 - 0.5 * PortableMath.Cos(Math.PI * x / taper) : x > 1 - taper ? 0.5 - 0.5 * PortableMath.Cos(Math.PI * (1 - x) / taper) : 1.0;
                w[1][i] = (float)t;
                double d = (x - 0.5) / 0.14;
                w[2][i] = (float)((PortableMath.Exp(-0.5 * d * d) - edge) / (1.0 - edge));
            }
            return w;
        }

        /// <summary>Transparent below 0.7 (-3.1 dBFS); above it a smooth knee to a ceiling of 0.89 (-1 dBFS), which it never reaches.</summary>
        static float SoftLimit(float x)
        {
            float a = Math.Abs(x);
            if (a <= LimitKnee) return x;
            float y = LimitKnee + (LimitCeiling - LimitKnee) * DspMath.FastTanh((a - LimitKnee) * (1f / (LimitCeiling - LimitKnee)));
            return x < 0 ? -y : y;
        }

        // ── for the editor and the tests ────────────────────────────────────

        void PublishDots()
        {
            int w = 1 - dotPublished;
            var pp = dotPos[w]; var pl = dotLevel[w];
            int c = 0;
            for (int g = 0; g < MaxGrains; g++)
            {
                if (!gActive[g]) continue;
                var src = gSrc[g];
                if (src == null) continue;
                double p;
                if (src.IsLive)
                {
                    // Live: how far back from now, as a share of the span: 1 is now (the right edge of the drawing), 0 is the oldest second.
                    double back = live.NewestRing - gPos[g];
                    back -= Math.Floor(back / LiveBuffer.Capacity) * LiveBuffer.Capacity;
                    p = 1.0 - back / Math.Max(1, live.Frames);
                    if (p < 0.0) p = 0.0; else if (p > 1.0) p = 1.0;
                }
                else
                {
                    p = gPos[g] / src.Length;
                    p -= Math.Floor(p);
                }
                pp[c] = (float)p;
                double x = (double)gN[g] / Math.Max(1, gLen[g]);
                pl[c] = (float)PortableMath.Sin(Math.PI * Math.Clamp(x, 0.0, 1.0));
                c++;
            }
            dotCount[w] = c;
            dotPublished = w;
        }

        /// <summary>The grains playing at the end of the last block: their place in the source (0 to 1) and how far through their window (0 to 1 to 0). Returns the count (UI thread; a torn read only moves a dot).</summary>
        public int Dots(float[] position, float[] weight)
        {
            int w = dotPublished;
            int c = Math.Min(dotCount[w], Math.Min(position.Length, weight.Length));
            Array.Copy(dotPos[w], position, c);
            Array.Copy(dotLevel[w], weight, c);
            return c;
        }
    }
}
