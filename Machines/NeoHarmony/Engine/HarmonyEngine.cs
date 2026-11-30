#nullable disable
// Neo Harmony's engine (docs/specs/neo-harmony.md): the control stage (the sung note, the voices' notes from a scale or from the chord held on
// the note input, glide, expression), the shared tracker and HarmonyBank (the pitch-synchronous voices), and the mix of the voices, the lead and
// the stage's Amount and Mix. Allocation-free after SetSampleRate; PortableMath only.

using System;
using System.Collections.Generic;
using System.Threading;
using NeoBuzz.Dsp;

namespace NeoBuzz.Harmony
{
    internal sealed class HarmonyEngine
    {
        public const int MaxBlock = 256;
        const int Voices = HarmonyBank.Voices;
        const int VoiceSpan = P.V2On - P.V1On;

        /// <summary>What Amount scales: every harmony voice's level (dB) moves by 20 log10(Amount), within the level's range.</summary>
        public static readonly AmountRule[] AmountRules =
        {
            LevelRule(P.V1Level), LevelRule(P.V2Level), LevelRule(P.V3Level), LevelRule(P.V4Level),
        };

        static AmountRule LevelRule(int index) =>
            AmountRule.Fun(index, (raw, a) => raw.Value(index) + 20.0 * PortableMath.Log10(Math.Max(a, 1e-6)), -60, 6);

        /// <summary>The latency of Low latency and of Quality, seconds (the same in ms at every sample rate).</summary>
        public const double LowLatencySeconds = 0.010, QualitySeconds = 0.028;

        readonly FxStage fx;
        readonly ParamValues values;
        double sr = 48000;
        PitchTracker[] trackers;
        PitchEstimate[] frames;
        HarmonyBank bank;
        int range, latency;
        readonly float[] mono = new float[MaxBlock];
        readonly float[][] vOut = new float[Voices][];
        readonly bool[][] vOn = new bool[Voices][];
        float[] dryL, dryR;
        int dryMask;
        long inCount, outT;
        float[][] dline;
        int dlMask;
        long dlPos;

        // parameters now
        int mode, key, scale, noChord, channelSel, lowNote, highNote, scaleMask;
        double glideSamples, expression, dryTarget;
        readonly bool[] vOnParam = new bool[Voices], vKeep = new bool[Voices];
        readonly int[] vStep = new int[Voices], vOct = new int[Voices];
        readonly double[] vLevel = new double[Voices], vPanL = new double[Voices], vPanR = new double[Voices], vDetune = new double[Voices], vDelay = new double[Voices];

        // output smoothers
        double kSmooth, gateIn, gateOut, kDelay;
        double dryGain;
        readonly double[] gate = new double[Voices], lvl = new double[Voices], panL = new double[Voices], panR = new double[Voices], dly = new double[Voices];

        // control stage
        bool active;
        int voicedRun;
        double gapSamples, lastP;
        int note = -1, pendCand, pendCount, age;
        double[] win;
        int winPos, winCount, winN;
        double winSum;
        readonly double[] tgt = new double[Voices], gFrom = new double[Voices], gNow = new double[Voices], gElapsed = new double[Voices], detS = new double[Voices];
        readonly bool[] vWas = new bool[Voices];
        long lastTime = long.MinValue;

        // note input
        readonly object midiLock = new object();
        readonly int[] qA = new int[256], qB = new int[256];
        int qWrite, qRead;
        readonly bool[] down = new bool[128], sustained = new bool[128];
        bool pedal;
        int chordMask, lastMask, heldCount;

        // published
        double pubSung;
        readonly double[] pubVoice = new double[Voices], pubPitch = new double[Voices], pubTarget = new double[Voices];
        int pubActive, pubHeldMask, pubHeldCount;

        public HarmonyEngine(ParamValues raw)
        {
            fx = new FxStage(raw, P.Amount, P.Mix, AmountRules);
            values = fx.Effective;
            for (int v = 0; v < Voices; v++) { vOut[v] = new float[MaxBlock]; vOn[v] = new bool[MaxBlock]; }
        }

        // ------------------------------------------------------------------ surface

        /// <summary>Samples the output lags the input by (reported to the app).</summary>
        public int Latency => latency;

        /// <summary>The sung note now (MIDI, fractional, 0 when not voiced).</summary>
        public double SungNote => Volatile.Read(ref pubSung);

        /// <summary>The note voice <paramref name="v"/> (0 to 3) is moving to or on, with its glide (0 when off or not voiced).</summary>
        public double VoiceNote(int v) => Volatile.Read(ref pubVoice[v]);

        /// <summary>The pitch voice <paramref name="v"/> sings now, with detune and expression (MIDI, fractional; 0 when off).</summary>
        public double VoicePitch(int v) => Volatile.Read(ref pubPitch[v]);

        /// <summary>The note voice <paramref name="v"/> is heading for (the whole note, before its detune and expression; 0 when off or not voiced).</summary>
        public double VoiceTarget(int v) => Volatile.Read(ref pubTarget[v]);

        public bool Voiced => Volatile.Read(ref pubActive) != 0;

        /// <summary>The pitch classes of the notes held on the note input (bit 0 = C).</summary>
        public int HeldMask => Volatile.Read(ref pubHeldMask);

        public int HeldCount => Volatile.Read(ref pubHeldCount);

        /// <summary>The key's notes now as a mask of pitch classes.</summary>
        public int ScaleMaskNow => NoteScale.Mask(values.Choice(P.Key), values.Choice(P.Scale));

        /// <summary>A note-on (velocity above 0) or note-off from the note input.</summary>
        public void MidiNote(int channel, int note, int velocity)
        {
            if (note < 0 || note > 127) return;
            Push(velocity > 0 ? 1 : 2, note, channel & 15);
        }

        /// <summary>The sustain pedal (value 64 and over is down).</summary>
        public void Sustain(int channel, int value) => Push(3, value, channel & 15);

        public void AllNotesOff() => Push(4, 0, 0);

        void Push(int kind, int a, int ch)
        {
            lock (midiLock)
            {
                int next = (qWrite + 1) & 255;
                if (next == qRead) return;
                qA[qWrite] = kind; qB[qWrite] = a | ch << 8;
                qWrite = next;
            }
        }

        public IReadOnlyDictionary<string, double> Readings() => new Dictionary<string, double>
        {
            ["sung_note"] = Math.Round(SungNote, 2),
            ["voice1_note"] = Math.Round(VoiceNote(0), 2),
            ["voice2_note"] = Math.Round(VoiceNote(1), 2),
            ["voice3_note"] = Math.Round(VoiceNote(2), 2),
            ["voice4_note"] = Math.Round(VoiceNote(3), 2),
            ["voiced"] = Voiced ? 1 : 0,
            ["held_notes"] = HeldCount,
            ["latency_samples"] = latency,
        };

        public void SetSampleRate(float rate)
        {
            fx.SetSampleRate(rate);
            sr = rate;
            trackers = new[]
            {
                new PitchTracker(sr, PitchRange.Voice, PitchQuality.LowLatency),
                new PitchTracker(sr, PitchRange.Voice, PitchQuality.Quality),
            };
            int fm = 0;
            for (int i = 0; i < trackers.Length; i++) fm = Math.Max(fm, trackers[i].MaxFrames(MaxBlock));
            frames = new PitchEstimate[fm];
            int maxLat = (int)Math.Ceiling(QualitySeconds * sr) + 4;
            bank = new HarmonyBank(sr, maxLat);
            int n = 1 << 12;
            while (n < 4 * maxLat + 4 * MaxBlock) n <<= 1;
            dryL = new float[n]; dryR = new float[n];
            dryMask = n - 1;
            int dn = 1 << 10;
            while (dn < (int)(0.06 * sr) + 16) dn <<= 1;
            dline = new float[Voices][];
            for (int v = 0; v < Voices; v++) dline[v] = new float[dn];
            dlMask = dn - 1;
            win = new double[512];
            kSmooth = 1.0 - PortableMath.Exp(-1.0 / (0.010 * sr));
            kDelay = 1.0 - PortableMath.Exp(-1.0 / (0.020 * sr));
            gateIn = 1.0 / (0.010 * sr);
            gateOut = 1.0 / (0.005 * sr);
            range = -1;
            Update(true);
            Reset();
        }

        public void Reset()
        {
            fx.Reset();
            bank.Reset();
            for (int i = 0; i < trackers.Length; i++) trackers[i].Reset();
            Array.Clear(dryL, 0, dryL.Length);
            Array.Clear(dryR, 0, dryR.Length);
            for (int v = 0; v < Voices; v++)
            {
                Array.Clear(dline[v], 0, dline[v].Length);
                gate[v] = 0; vWas[v] = false; tgt[v] = 0; gNow[v] = 0; gFrom[v] = 0; gElapsed[v] = 0;
                lvl[v] = vOnParam[v] ? vLevel[v] : 0; panL[v] = vPanL[v]; panR[v] = vPanR[v]; dly[v] = vDelay[v]; detS[v] = vDetune[v];
                pubVoice[v] = 0; pubPitch[v] = 0; pubTarget[v] = 0;
            }
            dryGain = dryTarget;
            inCount = 0; outT = -latency; dlPos = 0; lastTime = long.MinValue;
            active = false; voicedRun = 0; gapSamples = 0; lastP = 0; note = -1; pendCount = 0; age = 0; winCount = 0; winSum = 0; winPos = 0;
            pubSung = 0; pubActive = 0;
        }

        // ------------------------------------------------------------------ parameters

        void Update(bool force)
        {
            int r = values.Choice(P.Range);
            if (r != range)
            {
                range = r;
                latency = (int)Math.Round((r == 0 ? LowLatencySeconds : QualitySeconds) * sr);
                bank.Latency = latency;
                if (!force) Reset();
            }
            mode = values.Choice(P.Mode);
            key = values.Choice(P.Key);
            scale = values.Choice(P.Scale);
            scaleMask = NoteScale.Mask(key, scale);
            noChord = values.Choice(P.NoChord);
            channelSel = values.Choice(P.Channel);
            lowNote = (int)values.Value(P.LowNote);
            highNote = (int)values.Value(P.HighNote);
            glideSamples = values.Value(P.Glide) * 0.001 * sr;
            expression = values.Value(P.Expression);
            double dry = values.Value(P.DryLevel);
            dryTarget = double.IsNegativeInfinity(dry) || dry <= -59.9 ? 0.0 : PortableMath.Exp10(dry / 20.0);
            for (int v = 0; v < Voices; v++)
            {
                int b = P.V1On + v * VoiceSpan;
                vOnParam[v] = values.On(b);
                vStep[v] = (int)values.Value(b + 1);
                vOct[v] = (int)values.Value(b + 2);
                double db = values.Value(b + 3);
                vLevel[v] = db <= -59.9 ? 0.0 : PortableMath.Exp10(db / 20.0);
                double pan = values.Value(b + 4);
                double ang = (pan + 1.0) * (Math.PI / 4.0);
                vPanL[v] = PortableMath.Cos(ang);
                vPanR[v] = PortableMath.Sin(ang);
                vDetune[v] = values.Value(b + 5);
                vDelay[v] = values.Value(b + 6) * 0.001 * sr;
                vKeep[v] = values.Choice(b + 7) == 0;
            }
        }

        // ------------------------------------------------------------------ processing

        public void Process(float[] left, float[] right, int n)
        {
            fx.Begin(left, right, n);
            Update(false);
            int done = 0;
            while (done < n)
            {
                int c = Math.Min(MaxBlock, n - done);
                Chunk(left, right, done, c);
                done += c;
            }
            fx.End(left, right, n, Latency);
        }

        void Chunk(float[] left, float[] right, int offset, int c)
        {
            DrainMidi();
            for (int i = 0; i < c; i++)
            {
                int idx = (int)((inCount + i) & dryMask);
                float l = left[offset + i], r = right[offset + i];
                dryL[idx] = l; dryR[idx] = r;
                mono[i] = 0.5f * (l + r);
            }
            inCount += c;
            bank.Ingest(mono, 0, c);
            var tr = trackers[range];
            int nf = tr.Process(mono, 0, c, frames, 0);
            for (int f = 0; f < nf; f++) Control(in frames[f], tr);
            bank.Advance(vKeep[0], vKeep[1], vKeep[2], vKeep[3]);
            bank.Take(vOut, vOn, c);
            Mix(left, right, offset, c);
        }

        void Mix(float[] left, float[] right, int offset, int c)
        {
            for (int i = 0; i < c; i++)
            {
                long t = outT + i;
                int di = (int)(t & dryMask);
                float dl = t >= 0 ? dryL[di] : 0f, dr = t >= 0 ? dryR[di] : 0f;
                dryGain += (dryTarget - dryGain) * kSmooth;
                double wl = dl * dryGain, wr = dr * dryGain;
                int wp = (int)((dlPos + i) & dlMask);
                for (int v = 0; v < Voices; v++)
                {
                    double g = gate[v];
                    if (vOn[v][i]) { if (g < 1.0) { g += gateIn; if (g > 1.0) g = 1.0; } }
                    else if (g > 0.0) { g -= gateOut; if (g < 0.0) g = 0.0; }
                    gate[v] = g;
                    double lt = vOnParam[v] ? vLevel[v] : 0.0;
                    lvl[v] += (lt - lvl[v]) * kSmooth;
                    panL[v] += (vPanL[v] - panL[v]) * kSmooth;
                    panR[v] += (vPanR[v] - panR[v]) * kSmooth;
                    dly[v] += (vDelay[v] - dly[v]) * kDelay;
                    float y = (float)(vOut[v][i] * (g * g * (3.0 - 2.0 * g)) * lvl[v]);
                    var line = dline[v];
                    line[wp] = y;
                    double d = dly[v];
                    double s;
                    if (d < 1e-3) s = y;
                    else
                    {
                        int id = (int)d;
                        double f = d - id;
                        s = line[(wp - id) & dlMask] * (1.0 - f) + line[(wp - id - 1) & dlMask] * f;
                    }
                    wl += s * panL[v];
                    wr += s * panR[v];
                }
                left[offset + i] = (float)wl;
                right[offset + i] = (float)wr;
            }
            outT += c;
            dlPos += c;
        }

        // ------------------------------------------------------------------ the note input

        void DrainMidi()
        {
            if (qRead == qWrite) return;
            lock (midiLock)
            {
                while (qRead != qWrite)
                {
                    int kind = qA[qRead], b = qB[qRead];
                    qRead = (qRead + 1) & 255;
                    int n = b & 0xFF, ch = b >> 8 & 15;
                    if (kind == 4)
                    {
                        Array.Clear(down, 0, 128); Array.Clear(sustained, 0, 128);
                        pedal = false; lastMask = 0;
                        continue;
                    }
                    if (channelSel != 0 && ch != channelSel - 1) continue;
                    if (kind == 1) { down[n] = true; sustained[n] = false; }
                    else if (kind == 2)
                    {
                        down[n] = false;
                        if (pedal) sustained[n] = true;
                    }
                    else if (kind == 3)
                    {
                        bool now = n >= 64;
                        if (pedal && !now) Array.Clear(sustained, 0, 128);
                        pedal = now;
                    }
                }
            }
            int mask = 0, count = 0;
            for (int i = 0; i < 128; i++)
                if (down[i] || sustained[i]) { mask |= 1 << (i % 12); count++; }
            chordMask = mask;
            heldCount = count;
            if (mask != 0) lastMask = mask;
            Volatile.Write(ref pubHeldMask, mask);
            Volatile.Write(ref pubHeldCount, count);
        }

        /// <summary>The pitch classes the voices may land on in Chords mode now (0: none, the scale is used).</summary>
        int ChordNow() => chordMask != 0 ? chordMask : noChord == 1 ? lastMask : 0;

        // ------------------------------------------------------------------ the control stage

        void Control(in PitchEstimate e, PitchTracker tr)
        {
            long tEst = e.EndSample - tr.Latency;
            if (tEst <= lastTime) tEst = lastTime + 1;
            lastTime = tEst;
            double hop = tr.Hop;
            bool vo = e.Voiced && e.Midi >= lowNote - 0.5 && e.Midi <= highNote + 0.5;
            bool onset = false;
            if (vo) { voicedRun++; gapSamples = 0; lastP = e.Midi; }
            else { voicedRun = 0; gapSamples += hop; }
            if (!active)
            {
                if (voicedRun >= 2) { active = true; onset = true; }
            }
            else if (!vo && gapSamples > 0.012 * sr) active = false;

            if (!active)
            {
                note = -1;
                bank.AddContour(tEst, false, 0, 0, 0, 0, 0);
                Volatile.Write(ref pubSung, 0.0);
                Volatile.Write(ref pubActive, 0);
                for (int v = 0; v < Voices; v++) { vWas[v] = false; Volatile.Write(ref pubVoice[v], 0.0); Volatile.Write(ref pubPitch[v], 0.0); Volatile.Write(ref pubTarget[v], 0.0); }
                return;
            }

            double p = lastP;
            if (onset || note < 0)
            {
                note = (int)Math.Round(p);
                NoteReset();
                pendCount = 0;
                for (int v = 0; v < Voices; v++) vWas[v] = false;
            }
            else if (vo)
            {
                int cand = (int)Math.Round(p);
                if (cand != note && Math.Abs(p - cand) + 0.20 < Math.Abs(p - note))
                {
                    if (cand == pendCand) pendCount++; else { pendCand = cand; pendCount = 1; }
                    if (pendCount >= 3) { note = cand; NoteReset(); pendCount = 0; }
                }
                else pendCount = 0;
            }
            if (vo)
            {
                // the window of the note's pitches: the centre is its mean (a window of 0.2 s, longer than a vibrato period)
                winN = Math.Max(2, Math.Min(win.Length - 1, (int)(0.2 * sr / hop) + 1));
                if (winCount == winN) winSum -= win[winPos];
                else winCount++;
                win[winPos] = p; winSum += p;
                winPos = (winPos + 1) % winN;
                if (winCount > winN) winCount = winN;
                age++;
            }
            // the centre trusts the note at first and the measured mean more as the note goes on (a quadratic ramp over 0.45 s: a window that holds half a
            // vibrato cycle is off-centre)
            double u = Math.Min(1.0, age * hop / (0.45 * sr));
            double mean = winCount > 0 ? winSum / winCount : note;
            double centre = note + (mean - note) * u * u;
            double dev = Math.Clamp(p - centre, -1.5, 1.5);

            int chord = mode == 1 ? ChordNow() : 0;
            double[] vm = voiceMidi;
            for (int v = 0; v < Voices; v++)
            {
                vm[v] = 0;
                if (!vOnParam[v]) { vWas[v] = false; Volatile.Write(ref pubVoice[v], 0.0); Volatile.Write(ref pubPitch[v], 0.0); Volatile.Write(ref pubTarget[v], 0.0); continue; }
                double target = Target(v, chord) + 12 * vOct[v];
                if (target < 0) target = 0; else if (target > 127) target = 127;
                if (!vWas[v]) { tgt[v] = target; gFrom[v] = target; gNow[v] = target; gElapsed[v] = glideSamples; detS[v] = vDetune[v]; vWas[v] = true; }
                else
                {
                    if (target != tgt[v]) { gFrom[v] = gNow[v]; tgt[v] = target; gElapsed[v] = 0; }
                    gElapsed[v] += hop;
                    double f = glideSamples <= 0 ? 1.0 : Math.Min(1.0, gElapsed[v] / glideSamples);
                    gNow[v] = gFrom[v] + (target - gFrom[v]) * f;
                    detS[v] += (vDetune[v] - detS[v]) * Math.Min(1.0, hop / (0.02 * sr));
                }
                double pitch = gNow[v] + detS[v] * 0.01 + expression * dev;
                if (pitch < 1) pitch = 1; else if (pitch > 127) pitch = 127;
                vm[v] = pitch;
                Volatile.Write(ref pubVoice[v], gNow[v]);
                Volatile.Write(ref pubPitch[v], pitch);
                Volatile.Write(ref pubTarget[v], target);
            }
            bank.AddContour(tEst, true, p, vm[0], vm[1], vm[2], vm[3]);
            Volatile.Write(ref pubSung, p);
            Volatile.Write(ref pubActive, 1);
        }

        readonly double[] voiceMidi = new double[Voices];

        void NoteReset() { winCount = 0; winSum = 0; winPos = 0; age = 0; }

        /// <summary>The note (a whole MIDI number, before the voice's octave) voice <paramref name="v"/> sings for the sung note now.</summary>
        double Target(int v, int chord)
        {
            int step = vStep[v];
            if (chord != 0) return ChordTone(chord, note, step, tgt[v]);
            int sn = NearestIn(scaleMask, note);
            return Walk(scaleMask, sn, step);
        }

        static bool In(int mask, int n) => (mask >> (((n % 12) + 12) % 12) & 1) != 0;

        static int NearestIn(int mask, int n)
        {
            if (In(mask, n)) return n;
            for (int d = 1; d <= 6; d++)
            {
                if (In(mask, n - d)) return n - d;
                if (In(mask, n + d)) return n + d;
            }
            return n;
        }

        /// <summary>Moves <paramref name="steps"/> notes of the mask up (positive) or down from <paramref name="n"/>.</summary>
        static int Walk(int mask, int n, int steps)
        {
            int dir = steps < 0 ? -1 : 1;
            for (int k = Math.Abs(steps); k > 0; k--)
            {
                int m = n;
                for (int g = 0; g < 12; g++) { m += dir; if (In(mask, m)) break; }
                n = m;
            }
            return n;
        }

        /// <summary>Chord tone <paramref name="step"/> from the sung note: the step-th tone above (or below), or the nearest for 0 (a tie goes to the one nearer <paramref name="reference"/>).</summary>
        static double ChordTone(int mask, int sung, int step, double reference)
        {
            if (step != 0) return Walk(mask, sung, step);
            if (In(mask, sung)) return sung;
            for (int d = 1; d <= 6; d++)
            {
                bool up = In(mask, sung + d), dn = In(mask, sung - d);
                if (up && dn) return Math.Abs(sung + d - reference) < Math.Abs(sung - d - reference) ? sung + d : sung - d;
                if (up) return sung + d;
                if (dn) return sung - d;
            }
            return sung;
        }
    }
}
