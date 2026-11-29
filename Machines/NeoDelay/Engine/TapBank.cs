#nullable disable
// Neo Delay's taps (docs/specs/neo-delay.md): up to eight extra delays, one for each track of the machine.
// A tap reads the dry input (summed to mono), through its own line at its own time (Free in ms, or Sync as a note value of
// the song's tempo with a Feel), and has a Level, a Pan, a Feedback into its own loop (0 to 95 %, so it can't run away),
// a Tone (a one-pole low-pass in the loop) and an On switch. The taps' echoes are added to the main delay's echoes after its
// width and before ducking and Mix, so ducking, Mix and Amount cover them. Level is the echo's total level (its two channels
// together carry that power: the pan law is constant-power).
//  - A time change moves like the main delay's: a glide (a small tape-like bend) or, past 50 ms, a crossfade over 40 ms.
//  - Level, Pan, Feedback, Tone and On change over 20 ms, so automation makes no zipper noise.
//  - A tap with no track fades out over 20 ms and its line is then cleared; a track that is added starts from a clear line and
//    fades in over 20 ms. Every tap's line exists from SetSampleRate on: nothing is allocated while the audio runs.
// With no track the bank does nothing at all: the main delay is bit for bit what it was.

using System;
using NeoBuzz.Dsp;

namespace NeoBuzz.Delay
{
    internal sealed class TapBank
    {
        public const int MaxTaps = 8;
        /// <summary>The longest a tap's delay runs (Tap time's top), and the room the line needs for it.</summary>
        internal const double MaxSeconds = 5;
        /// <summary>A tap's loop never feeds back more than this, whatever Amount does.</summary>
        internal const double MaxFeedback = 0.95;
        /// <summary>The time Level, Pan, Feedback, Tone and the track count change over.</summary>
        internal const double RampSeconds = 0.02;

        /// <summary>Sync's note values in beats, read from the tap list's names (the same list as the main delay's).</summary>
        internal static readonly double[] SyncBeats = TempoSync.BeatsTable(Params.Taps[TapP.TapSync].Names);

        sealed class Tap
        {
            public DelayLine Data;
            public readonly ParamValues Values = new ParamValues(Params.Taps);
            public double Tau, Target, TauB, Velocity;   // samples
            public bool Fading;
            public float Fade;
            public float Lp;                              // the tone's one-pole state
            public LinearRamp Gain, PanL, PanR, Feedback, ToneA;
            public bool Live;                             // the machine has this track
            public bool Fresh;                            // just added: its first settings land at once, its gain fades in
            public float FeedbackRaw;                     // Feedback as a fraction, before Amount

            public void Clear()
            {
                Data.Reset();
                Lp = 0;
                Velocity = 0;
                Fading = false;
                Fade = 0;
                Tau = TauB = Target;
            }
        }

        readonly Tap[] taps = new Tap[MaxTaps];
        readonly float[] tapL = new float[DelayEngine.MaxBlock], tapR = new float[DelayEngine.MaxBlock];
        double sampleRate = 48000;
        double jumpSamples, glideK, bendC, fadeStep;
        int count;
        double tempoApplied = -1;
        bool anyLive;
        float blockPeak;

        static bool Running(Tap t) => t.Live || !t.Gain.At(0f);

        public TapBank()
        {
            for (int i = 0; i < MaxTaps; i++) taps[i] = new Tap();
        }

        /// <summary>The values of tap <paramref name="index"/> (the machine writes them from its track).</summary>
        public ParamValues Values(int index) => taps[index].Values;

        /// <summary>How many tracks (taps) the machine has now.</summary>
        public int Count => count;

        /// <summary>The block's largest absolute value in the taps' loops and outputs, for the idle check.</summary>
        public float Peak => blockPeak;

        /// <summary>Whether any tap is running (a track, or fading out).</summary>
        public bool Active => anyLive;

        /// <summary>The longest delay any tap is at or moving to, in samples.</summary>
        public double Longest
        {
            get
            {
                double longest = 0;
                foreach (var t in taps)
                    if (Running(t)) longest = Math.Max(longest, Math.Max(t.Tau, t.TauB));
                return longest;
            }
        }

        /// <summary>A tap's delay now (samples; while crossfading, the one it leaves).</summary>
        internal double Delay(int index) => taps[index].Tau;

        /// <summary>Allocates the lines (the one place that does): at construction and when the sample rate changes.</summary>
        public void SetSampleRate(double sr)
        {
            sampleRate = sr;
            int max = (int)Math.Ceiling(MaxSeconds * sr) + 8;
            foreach (var t in taps)
            {
                t.Data = new DelayLine(max);
                t.Gain.Setup(RampSeconds, sr);
                t.PanL.Setup(RampSeconds, sr);
                t.PanR.Setup(RampSeconds, sr);
                t.Feedback.Setup(RampSeconds, sr);
                t.ToneA.Setup(RampSeconds, sr);
            }
            jumpSamples = DelayEngine.JumpSeconds * sr;
            glideK = 1 / (DelayEngine.GlideSeconds * sr);
            bendC = 1 - PortableMath.Exp(-1 / (DelayEngine.BendSeconds * sr));
            fadeStep = 1 / (DelayEngine.FadeSeconds * sr);
            Reset();
        }

        public void Reset()
        {
            foreach (var t in taps)
            {
                t.Live = false;
                t.Gain.Reset(0);
                t.Clear();
            }
            count = 0;
            anyLive = false;
            tempoApplied = -1;
        }

        /// <summary>The machine's track count: taps beyond it fade out, new ones fade in from a clear line.</summary>
        public void SetCount(int n)
        {
            n = Math.Clamp(n, 0, MaxTaps);
            if (n == count) return;
            count = n;
            for (int i = 0; i < MaxTaps; i++)
            {
                var t = taps[i];
                bool live = i < n;
                if (live == t.Live) continue;
                t.Live = live;
                if (live)
                {
                    t.Clear();
                    t.Gain.Reset(0);
                    t.Fresh = true;
                }
            }
            anyLive = n > 0 || AnyFading();
        }

        bool AnyFading()
        {
            foreach (var t in taps) if (!t.Gain.At(0f)) return true;
            return false;
        }

        // The settings a tap's values ask for, applied as targets (force: at once, for a tap that just started).
        void Update(Tap t, double tempo, bool force)
        {
            var v = t.Values;
            if (!t.Live)
            {
                t.Gain.SetTarget(0);
                return;
            }
            if (!force && !v.AnyDirty && tempo == tempoApplied) return;
            v.Clean();
            double seconds = Seconds(v, tempo);
            double target = Math.Clamp(Math.Round(seconds * sampleRate), Math.Ceiling(DelayDesign.MinSeconds * sampleRate), Math.Floor(MaxSeconds * sampleRate));
            if (force)
            {
                t.Target = t.Tau = t.TauB = target;
                t.Velocity = 0;
                t.Fading = false;
            }
            else if (target != t.Target)
            {
                t.Target = target;
                if (!t.Fading) Move(t);
            }
            double level = v.Value(TapP.TapLevel);                     // dB, −∞ at the bottom
            bool on = v.On(TapP.TapOn) && !double.IsNegativeInfinity(level);
            float g = on ? (float)DspMath.DbToGain(level) : 0f;
            double pan = v.Value(TapP.TapPan);                        // −1 … +1
            double angle = (pan + 1) * (Math.PI / 4);
            float pl = (float)PortableMath.Cos(angle), pr = (float)PortableMath.Sin(angle);
            double hz = v.Value(TapP.TapTone);
            float toneA = hz >= 19999.5 ? 0f : (float)PortableMath.Exp(-2 * Math.PI * hz / sampleRate);
            float fb = (float)(v.Value(TapP.TapFeedback) / 100.0);
            t.FeedbackRaw = fb;
            if (force)
            {
                t.PanL.Reset(pl);
                t.PanR.Reset(pr);
                t.ToneA.Reset(toneA);
            }
            t.PanL.SetTarget(pl);
            t.PanR.SetTarget(pr);
            t.ToneA.SetTarget(toneA);
            t.Gain.SetTarget(g);
        }

        /// <summary>A tap's delay in seconds at a tempo: Free, its time; Sync, its note value with the Feel; at most 5 s (the editor shows it too).</summary>
        public static double Seconds(ParamValues v, double tempo)
        {
            int sync = v.Choice(TapP.TapSync), feel = v.Choice(TapP.TapFeel);
            double seconds = sync > 0
                ? TempoSync.Seconds(TempoSync.Beats(SyncBeats[Math.Clamp(sync, 0, SyncBeats.Length - 1)], Math.Clamp(feel, 0, 3)), tempo)
                : v.Value(TapP.TapTime);
            return Math.Clamp(seconds, DelayDesign.MinSeconds, MaxSeconds);
        }

        void Move(Tap t)
        {
            if (Math.Abs(t.Target - t.Tau) <= jumpSamples) return;
            t.TauB = t.Target;
            t.Velocity = 0;
            t.Fade = 0;
            t.Fading = true;
        }

        void Advance(Tap t)
        {
            if (t.Fading)
            {
                t.Fade += (float)fadeStep;
                if (t.Fade >= 1f)
                {
                    t.Tau = t.TauB;
                    t.Fading = false;
                    t.Fade = 0;
                    if (t.Target != t.Tau) Move(t);
                }
            }
            else if (t.Tau != t.Target || t.Velocity != 0)
            {
                double want = Math.Clamp((t.Target - t.Tau) * glideK, -DelayEngine.MaxBend, DelayEngine.MaxBend);
                t.Velocity += (want - t.Velocity) * bendC;
                t.Tau += t.Velocity;
                if (Math.Abs(t.Target - t.Tau) < 1e-3 && Math.Abs(t.Velocity) < 1e-5)
                {
                    t.Tau = t.Target;
                    t.Velocity = 0;
                }
            }
        }

        static float Read(Tap t)
        {
            float a = t.Data.Read(t.Tau);
            if (!t.Fading) return a;
            float b = t.Data.Read(t.TauB);
            return a + (b - a) * t.Fade;
        }

        /// <summary>
        /// Runs the taps over a block of the dry input: <paramref name="amount"/> is Amount (1 = 100 %), which scales each tap's feedback.
        /// The taps' output is in <see cref="Left"/> and <see cref="Right"/> when this returns true; false: nothing to add.
        /// </summary>
        public bool Process(float[] inL, float[] inR, int n, double tempo, double amount)
        {
            blockPeak = 0;
            if (!anyLive) return false;
            for (int k = 0; k < MaxTaps; k++)
            {
                var t = taps[k];
                if (Running(t)) Update(t, tempo, t.Fresh);
            }
            tempoApplied = tempo;

            Array.Clear(tapL, 0, n);
            Array.Clear(tapR, 0, n);
            bool any = false;
            for (int k = 0; k < MaxTaps; k++)
            {
                var t = taps[k];
                if (!Running(t)) continue;
                any = true;
                float peak = 0;
                float fbScale = (float)Math.Min(MaxFeedback, Math.Max(0.0, amount * t.FeedbackRaw));
                if (t.Fresh) t.Feedback.Reset(fbScale);
                else t.Feedback.SetTarget(fbScale);
                t.Fresh = false;
                for (int i = 0; i < n; i++)
                {
                    Advance(t);
                    float y = Read(t);
                    float a = t.ToneA.Next();
                    float yf = DspMath.Flush(y + a * (t.Lp - y));
                    t.Lp = yf;
                    float x = 0.5f * (inL[i] + inR[i]);
                    float w = DspMath.Flush(x + t.Feedback.Next() * yf);
                    t.Data.Write(w);
                    float o = yf * t.Gain.Next();
                    tapL[i] += o * t.PanL.Next();
                    tapR[i] += o * t.PanR.Next();
                    float p = MathF.Max(MathF.Abs(w), MathF.Abs(yf));
                    if (p > peak) peak = p;
                }
                if (peak > blockPeak) blockPeak = peak;
                if (!t.Live && t.Gain.At(0f)) t.Clear();   // faded out: the line is cleared (no allocation); idle until a track comes back
            }
            anyLive = count > 0 || AnyFading();
            return any;
        }

        public float[] Left => tapL;
        public float[] Right => tapR;
    }
}
