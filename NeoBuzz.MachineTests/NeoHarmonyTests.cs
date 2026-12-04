using NeoBuzz.Dsp;
using NeoBuzz.Harmony;
using NeoBuzz.TestSupport;
using static NeoBuzz.MachineTests.HarmonyRig;

namespace NeoBuzz.MachineTests
{
    /// <summary>Neo Harmony's gates (docs/specs/neo-harmony.md section 9, issue #202), on our own synthetic singer (HarmonySinger.cs).</summary>
    [TestFixture]
    public class NeoHarmonyTests
    {
        const double R = HarmonySinger.Rate;
        static void Say(string s) => TestContext.Out.WriteLine(s);
        static string F(double v, string f = "F1") => v.ToString(f, System.Globalization.CultureInfo.InvariantCulture);

        // ---- what the test knows about the scale, independently of the engine

        /// <summary>The note <paramref name="n"/> scale steps from <paramref name="midi"/>, in the key and scale (every note of it from 0 to 127 in a list).</summary>
        static int ScaleTarget(int key, int scale, int midi, int n)
        {
            var steps = NoteScale.Steps[scale];
            var notes = new List<int>();
            for (int m = 0; m < 128; m++) if (Array.IndexOf(steps, ((m - key) % 12 + 12) % 12) >= 0) notes.Add(m);
            return notes[notes.IndexOf(midi) + n];
        }

        static int ChordTarget(int[] pcs, int sung, int step)
        {
            bool In(int m) => Array.IndexOf(pcs, ((m % 12) + 12) % 12) >= 0;
            if (step == 0)
            {
                for (int d = 0; d < 12; d++) { bool up = In(sung + d), dn = In(sung - d); if (up || dn) return dn ? sung - d : sung + d; }
                return sung;
            }
            int dir = step > 0 ? 1 : -1, m = sung;
            for (int k = 0; k < Math.Abs(step); k++) { do m += dir; while (!In(m)); }
            return m;
        }

        /// <summary>The nearest chord tone, with a tie going up (ChordTarget sends it down).</summary>
        static int ChordTargetUp(int[] pcs, int sung)
        {
            bool In(int m) => Array.IndexOf(pcs, ((m % 12) + 12) % 12) >= 0;
            for (int d = 0; d < 12; d++) { bool up = In(sung + d), dn = In(sung - d); if (up || dn) return up ? sung + d : sung - d; }
            return sung;
        }

        // ---- 1. in tune

        /// <summary>The frames of the output judged within a note's held part: (frame, the note index).</summary>
        static IEnumerable<(double Midi, int Note, double T)> Held(SungLine line, List<(long At, double Midi)> judged, int latency, double from, double to)
        {
            foreach (var (at, midi) in judged)
            {
                double t = (at - latency) / R;
                for (int k = 0; k < line.Notes.Length; k++)
                    if (t >= line.Notes[k].Start + from && t <= line.Notes[k].Start + line.Notes[k].Length - to) { yield return (midi, k, t); break; }
            }
        }

        static readonly int[] Keys = { 0, 6, 9 };
        static readonly int[] Scales = { 1, 2 };

        [Test]
        public void EveryVoiceIsInTuneWithinTenCentsOfItsTargetInThreeKeysAndTwoScales([ValueSource(nameof(Keys))] int key, [ValueSource(nameof(Scales))] int scale)
        {
            var line = HarmonySinger.Sing(HarmonySinger.Melody(key, scale), 35, 6.0);
            var voices = new[] { (V: 1, Step: 2, Oct: 0), (V: 2, Step: 4, Oct: 0), (V: 3, Step: -2, Oct: 0), (V: 4, Step: -7, Oct: 1) };
            foreach (var (voice, step, oct) in voices)
            {
                var v = Values(x => { OneVoice(x, voice, step, oct); SetRaw(x, "Key", key); SetRaw(x, "Scale", scale); Set(x, "Expression", 0); });
                var r = Run(line.X, v);
                var frames = Held(line, Judge(r.L), r.Latency, 0.15, 0.08).ToList();
                double worst = 0; int bad = 0;
                foreach (var (midi, k, t) in frames)
                {
                    int target = ScaleTarget(key, scale, (int)line.Notes[k].Midi, step) + 12 * oct;
                    double err = (midi - target) * 100;
                    if (Math.Abs(err) > Math.Abs(worst)) worst = err;
                    if (Math.Abs(err) > 10) bad++;
                }
                Say($"key {key} scale {scale} voice {voice} ({step:+0;-0}, oct {oct:+0;-0;0}): {frames.Count} frames, worst {F(worst)} cents, {bad} over 10");
                Assert.That(frames.Count, Is.GreaterThan(300), "enough held frames judged");
                Assert.That(bad, Is.EqualTo(0), $"voice {voice}: frames beyond 10 cents (worst {F(worst)})");
            }
        }

        [Test]
        public void WithExpressionAt100PercentTheVoiceFollowsTheSingersDistanceFromTheNoteCentreWithinTenCents([ValueSource(nameof(Keys))] int key)
        {
            var line = HarmonySinger.Sing(HarmonySinger.Melody(key, 1), 35, 6.0);
            var v = Values(x => { OneVoice(x, 1, 2); SetRaw(x, "Key", key); SetRaw(x, "Scale", 1); });
            var r = Run(line.X, v);
            // The same judge reads the singer and the voice, so its own delay and smoothing cancel: the voice's distance from its target
            // (the note two steps up) against the singer's distance from the written note centre.
            var jin = Judge(line.X, PitchRange.Voice);
            var jout = Judge(r.L, PitchRange.Voice);
            double worst = 0, sumAbs = 0; int bad = 0, n = 0;
            foreach (var (at, midi) in jout)
            {
                double ti = (at - r.Latency) / R;
                int k = -1;
                for (int i = 0; i < line.Notes.Length; i++)
                    if (ti >= line.Notes[i].Start + 0.15 && ti <= line.Notes[i].Start + line.Notes[i].Length - 0.08) { k = i; break; }
                if (k < 0) continue;
                double sung = HarmonyRig.At(jin, at - r.Latency);
                if (double.IsNaN(sung)) continue;
                int target = ScaleTarget(key, 1, (int)line.Notes[k].Midi, 2);
                double err = ((midi - target) - (sung - line.Notes[k].Midi)) * 100;
                n++; sumAbs += Math.Abs(err);
                if (Math.Abs(err) > Math.Abs(worst)) worst = err;
                if (Math.Abs(err) > 10) { bad++; if (bad <= 6) Say($"  note {k} +{(ti - line.Notes[k].Start) * 1000:F0} ms: error {F(err)}"); }
            }
            Say($"key {key}: {n} frames, worst {F(worst)} cents, mean |error| {F(sumAbs / n)}, {bad} over 10");
            Assert.That(n, Is.GreaterThan(300));
            Assert.That(bad, Is.EqualTo(0), $"frames beyond 10 cents (worst {F(worst)})");
        }

        // ---- 2. chords

        static readonly int[][] Chords =
        {
            new[] { 0, 4, 7 }, new[] { 5, 9, 0 }, new[] { 7, 11, 2 }, new[] { 9, 0, 4 }, new[] { 2, 5, 9 }, new[] { 4, 7, 11 }, new[] { 7, 11, 2, 5 }, new[] { 0, 4, 7, 11 },
        };

        static void Chord(HarmonyEngine e, int[] pcs, bool on)
        {
            foreach (int pc in pcs) e.MidiNote(0, 48 + pc, on ? 90 : 0);
        }

        [Test]
        public void AChordChangeMovesTheVoicesToTheNewChordTonesWithin30Milliseconds()
        {
            var notes = new[] { new SungNote(0.1, 13.0, 62, 0.0) };
            var line = HarmonySinger.Sing(notes, 20, 13.5);
            var v = Values(x =>
            {
                SetRaw(x, "Mode", 1); Set(x, "Glide", 20); Set(x, "Expression", 0);
                int[] steps = { 1, 2, -1, 0 };
                for (int k = 1; k <= 4; k++) { SetRaw(x, $"V{k}On", 1); SetRaw(x, $"V{k}Step", steps[k - 1] + 7); }
            });
            const int Block = 64;
            var rng = new Random(5);
            int changes = 24;
            var at = new int[changes];
            var chords = new int[changes][];
            for (int i = 0; i < changes; i++) { at[i] = (int)((1.0 + i * 0.5) * R) / Block; chords[i] = Chords[rng.Next(Chords.Length)]; }
            int[] prev = null;
            var pitch = new double[line.X.Length / Block + 1][];
            var target = new double[pitch.Length][];
            int ci = 0;
            var r = Run(line.X, v, Block, (b, e) =>
            {
                if (b > 0)
                {
                    pitch[b - 1] = new[] { e.VoicePitch(0), e.VoicePitch(1), e.VoicePitch(2), e.VoicePitch(3) };
                    target[b - 1] = new[] { e.VoiceTarget(0), e.VoiceTarget(1), e.VoiceTarget(2), e.VoiceTarget(3) };
                }
                if (ci < changes && b == at[ci])
                {
                    if (prev != null) Chord(e, prev, false);
                    Chord(e, chords[ci], true);
                    prev = chords[ci];
                    ci++;
                }
            });
            double worstMs = 0;
            int outside = 0, checkedBlocks = 0;
            for (int i = 0; i < changes; i++)
            {
                int sung = 62;
                int[] steps = { 1, 2, -1, 0 };
                int b0 = at[i];
                for (int k = 0; k < 4; k++)
                {
                    double want = ChordTarget(chords[i], sung, steps[k]);
                    // A sung note midway between two chord tones: the nearest tone is either one (the voice keeps the one it was on).
                    double alt = steps[k] == 0 ? ChordTargetUp(chords[i], sung) : want;
                    int first = -1;
                    for (int b = b0; b < b0 + 60 && pitch[b] != null; b++)
                        if (Math.Abs(pitch[b][k] - want) <= 0.10 || Math.Abs(pitch[b][k] - alt) <= 0.10) { first = b; break; }
                    Assert.That(first, Is.GreaterThanOrEqualTo(0), $"change {i} voice {k + 1}: never reached {want}");
                    double ms = (first - b0 + 1) * Block / R * 1000;
                    worstMs = Math.Max(worstMs, ms);
                }
                // no voice is ever heading outside the held chord (the blocks after the change)
                for (int b = b0 + 2; b < (i + 1 < changes ? at[i + 1] : pitch.Length - 2); b++)
                    for (int k = 0; k < 4; k++)
                    {
                        if (target[b][k] == 0) continue;   // the note has ended: no voice is heading anywhere
                        checkedBlocks++;
                        int pc = (((int)Math.Round(target[b][k]) % 12) + 12) % 12;
                        if (Array.IndexOf(chords[i], pc) < 0) outside++;
                    }
            }
            Say($"{changes} chord changes: the last voice arrived after at most {F(worstMs)} ms (block {Block} samples); {checkedBlocks} voice-blocks checked, {outside} outside the chord");
            Assert.That(worstMs, Is.LessThanOrEqualTo(30.0));
            Assert.That(outside, Is.EqualTo(0));
        }

        [Test]
        public void InChordsModeTheSungAudioStaysInTheHeldChord()
        {
            var notes = new[] { new SungNote(0.1, 9.0, 64, 0.0) };
            var line = HarmonySinger.Sing(notes, 25, 9.5);
            int[] steps = { 1, 2, -1, 0 };
            for (int voice = 1; voice <= 4; voice++)
            {
                var v = Values(x => { OneVoice(x, voice, steps[voice - 1]); SetRaw(x, "Mode", 1); Set(x, "Expression", 0); });
                var rng = new Random(11);
                int changes = 16;
                int[] at = new int[changes]; int[][] ch = new int[changes][];
                for (int i = 0; i < changes; i++) { at[i] = (int)((0.8 + i * 0.5) * R) / 256; ch[i] = Chords[rng.Next(Chords.Length)]; }
                int[] prev = null; int ci = 0;
                var r = Run(line.X, v, 256, (b, e) =>
                {
                    if (ci < changes && b == at[ci]) { if (prev != null) Chord(e, prev, false); Chord(e, ch[ci], true); prev = ch[ci]; ci++; }
                });
                long at0(int k) => at[k] * 256L;
                var judged = Judge(r.L, PitchRange.Voice);
                int bad = 0, n = 0;
                foreach (var (a, midi) in judged)
                {
                    long inSample = a - r.Latency;
                    int i = -1;
                    for (int k = 0; k < changes; k++) if (inSample >= at[k] * 256L + 0.08 * R) i = k;
                    if (i < 0 || (i + 1 < changes && inSample > at[i + 1] * 256L - 0.03 * R)) continue;
                    n++;
                    double pc = ((midi % 12) + 12) % 12;
                    double best = 12;
                    foreach (int c in ch[i]) best = Math.Min(best, Math.Min(Math.Abs(pc - c), 12 - Math.Abs(pc - c)));
                    if (best > 0.15) { bad++; if (bad <= 4) Say($"  voice {voice}: {midi:F2} at input {inSample / R:F3} s, chord {string.Join(' ', ch[i])}, {(inSample - at0(i)) / R * 1000:F0} ms after the change"); }
                }
                Say($"voice {voice}: {n} frames in chord windows, {bad} more than 15 cents from a chord tone");
                Assert.That(n, Is.GreaterThan(200));
                Assert.That(bad, Is.EqualTo(0));
            }
        }

        [Test]
        public void WithNoNoteHeldTheVoicesUseTheScaleOrKeepTheLastChordAndStopClearsIt()
        {
            var line = HarmonySinger.Sing(new[] { new SungNote(0.1, 4.0, 62, 0.0) }, 0, 4.5);
            double Target(int noChord, Func<HarmonyEngine, int, bool> hold, out HarmonyEngine eng)
            {
                var v = Values(x => { SetRaw(x, "Mode", 1); SetRaw(x, "NoChord", noChord); Set(x, "Glide", 0); OneVoice(x, 1, 1); });
                double last = 0;
                var r = Run(line.X, v, 256, (b, e) =>
                {
                    int ms = (int)(b * 256 / R * 1000);
                    if (b == 100) Chord(e, new[] { 0, 4, 7 }, true);      // C E G
                    if (b == 150) Chord(e, new[] { 0, 4, 7 }, false);
                    if (b == 200 && hold(e, b)) { }
                    last = e.VoiceTarget(0);
                });
                eng = r.Engine;
                return last;
            }
            // sung D (62): one step up in C major (the scale) is E (64); one chord tone above D in C E G is E (64) too, so use a step of 2: scale F#?-no: in C major two steps above D is F (65), in the chord G (67)
            double Final(int noChord, bool stop)
            {
                var v = Values(x => { SetRaw(x, "Mode", 1); SetRaw(x, "NoChord", noChord); Set(x, "Glide", 0); OneVoice(x, 1, 2); });
                double heard = 0, during = 0;
                Run(line.X, v, 256, (b, e) =>
                {
                    if (b == 60) Chord(e, new[] { 0, 4, 7 }, true);
                    if (b == 100) during = e.VoiceTarget(0);
                    if (b == 110) Chord(e, new[] { 0, 4, 7 }, false);
                    if (b == 130 && stop) e.AllNotesOff();
                    if (b == 170) heard = e.VoiceTarget(0);
                });
                Assert.That(during, Is.EqualTo(67), "with C E G held: two chord tones above D is G");
                return heard;
            }
            Assert.That(Final(0, false), Is.EqualTo(65), "Use scale: back to the scale, two steps above D in C major is F");
            Assert.That(Final(1, false), Is.EqualTo(67), "Hold last: stays on the chord");
            Assert.That(Final(1, true), Is.EqualTo(65), "Hold last, then stop: the scale again");
        }

        [Test]
        public void TheChordIsReadFromTheChosenChannelAndTheSustainPedalHoldsIt()
        {
            var line = HarmonySinger.Sing(new[] { new SungNote(0.1, 3.0, 62, 0.0) }, 0, 3.5);
            var v = Values(x => { SetRaw(x, "Mode", 1); SetRaw(x, "NoChord", 0); SetRaw(x, "Channel", 3); Set(x, "Glide", 0); OneVoice(x, 1, 2); });
            double a = 0, b2 = 0, c = 0;
            Run(line.X, v, 256, (b, e) =>
            {
                if (b == 40) { e.MidiNote(0, 48, 90); e.MidiNote(0, 52, 90); e.MidiNote(0, 55, 90); }     // channel 1: ignored (the machine listens to channel 3)
                if (b == 80) a = e.VoiceTarget(0);
                if (b == 81) { e.MidiNote(2, 48 + 2, 90); e.MidiNote(2, 48 + 5, 90); e.MidiNote(2, 48 + 9, 90); }   // D F A on channel 3
                if (b == 110) b2 = e.VoiceTarget(0);
                if (b == 111) { e.Sustain(2, 127); e.MidiNote(2, 50, 0); e.MidiNote(2, 53, 0); e.MidiNote(2, 57, 0); }
                if (b == 140) c = e.VoiceTarget(0);
            });
            Assert.That(a, Is.EqualTo(65), "channel 1 ignored: the scale (F)");
            Assert.That(b2, Is.EqualTo(69), "D F A on channel 3: two tones above D is A");
            Assert.That(c, Is.EqualTo(69), "pedal down: the released notes are still held");
        }


        // ---- 4. no clicks, unvoiced sounds

        static SungLine TestLine() => HarmonySinger.Sing(HarmonySinger.Melody(0, 1), 35, 6.0);

        static void AllVoices(ParamValues x, int glideMs = 0)
        {
            int[] steps = { 2, 4, -2, -7 };
            for (int k = 1; k <= 4; k++)
            {
                SetRaw(x, $"V{k}On", 1); SetRaw(x, $"V{k}Step", steps[k - 1] + 7); Set(x, $"V{k}Level", -6);
                Set(x, $"V{k}Pan", new[] { -0.6, 0.6, -0.2, 0.2 }[k - 1]); Set(x, $"V{k}Delay", new[] { 0, 8, 17, 30 }[k - 1]); Set(x, $"V{k}Detune", new[] { 0, 6, -7, 3 }[k - 1]);
            }
            SetRaw(x, "DryLevel", 1000); Set(x, "Glide", glideMs);
        }

        [Test]
        public void TheClickDetectorFindsNoClickAtNoteChangesOrAtTurnsFromVoicedToUnvoiced([Values(0, 40)] int glideMs, [Values(0, 100)] int expressionPct)
        {
            var line = TestLine();
            var v = Values(x => { AllVoices(x, glideMs); Set(x, "Expression", expressionPct); });
            var r = Run(line.X, v);
            int baseline = ClickDetector.Find(line.X).Count;
            var clicks = ClickDetector.Find(r.L, r.R);
            Say($"glide {glideMs} ms, expression {expressionPct} %: the dry line has {baseline} clicks, the output {clicks.Count}" + (clicks.Count > 0 ? " at " + string.Join(", ", clicks.Take(8).Select(c => F((c - r.Latency) / R, "F3") + " s")) : ""));
            Assert.That(baseline, Is.EqualTo(0));
            Assert.That(clicks.Count, Is.EqualTo(0));
        }

        [Test]
        public void ConsonantsAndBreathsFadeTheHarmoniesOutAndTheyComeBackOncePerNoteWithoutWarble()
        {
            var line = TestLine();
            var v = Values(x => { OneVoice(x, 1, 2); Set(x, "Expression", 100); });
            var r = Run(line.X, v);
            // 5 ms frames of the voice's RMS
            int fr = (int)(0.005 * R);
            var level = new double[r.L.Length / fr];
            for (int i = 0; i < level.Length; i++) { double s = 0; for (int k = 0; k < fr; k++) { double a = r.L[i * fr + k]; s += a * a; } level[i] = Math.Sqrt(s / fr); }
            double noteRms = 0; int nn = 0;
            double gapMax = 0; int gaps = 0;
            for (int k = 0; k + 1 < line.Notes.Length; k++)
            {
                double a = line.Notes[k].Start + line.Notes[k].Length, b = line.Notes[k + 1].Start;
                int g0 = (int)((a + 0.012) * R + r.Latency) / fr, g1 = (int)((b - 0.004) * R + r.Latency) / fr;
                for (int i = g0; i < g1; i++) { gapMax = Math.Max(gapMax, level[i]); }
                gaps++;
                int n0 = (int)((line.Notes[k].Start + 0.1) * R + r.Latency) / fr, n1 = (int)((a - 0.03) * R + r.Latency) / fr;
                for (int i = n0; i < n1; i++) { noteRms += level[i]; nn++; }
            }
            noteRms /= nn;
            double db = 20 * Math.Log10(gapMax / noteRms);
            // the turns: a frame above 20 % of the notes' level after a frame below it
            int ups = 0; bool high = false;
            foreach (double l in level) { if (!high && l > 0.2 * noteRms) { high = true; ups++; } else if (high && l < 0.05 * noteRms) high = false; }
            Say($"the voice's level in the {gaps} consonant gaps is at most {F(db)} dB against the notes; {ups} entries for {line.Notes.Length} notes");
            Assert.That(db, Is.LessThan(-40.0), "the harmonies are out in the gaps");
            Assert.That(ups, Is.EqualTo(line.Notes.Length), "one entry per note, no warble");
        }

        // ---- 5. latency, Mix, Amount

        [Test]
        public void TheReportedLatencyIsTheMeasuredOneAndMixAtFiftyPercentHasNoComb([Values(44100.0, 48000.0, 96000.0)] double rate, [Values(0, 1)] int range)
        {
            var rng = new SynthRng(9);
            var x = new float[(int)(rate * 1.5)];
            for (int i = 0; i < x.Length; i++) x[i] = (float)(0.3 * rng.Gauss());
            var v = Values(s => { OneVoice(s, 1, 0); for (int k = 1; k <= 4; k++) SetRaw(s, $"V{k}On", 0); SetRaw(s, "DryLevel", 1000); SetRaw(s, "Range", range); SetRaw(s, "Mix", 500); });
            var r = Run(x, v, 256, null, null, rate);
            int expected = (int)Math.Round((range == 0 ? 0.010 : 0.028) * rate);
            // measured: the lag that matches the output to the input (one sample resolution)
            int best = -1; double bestScore = double.MinValue;
            for (int lag = 0; lag < expected * 2; lag++)
            {
                double s = 0;
                for (int i = 20000; i < 40000; i++) s += (double)r.L[i + lag] * x[i];
                if (s > bestScore) { bestScore = s; best = lag; }
            }
            double maxDiff = 0;
            for (int i = r.Latency; i < x.Length; i++) maxDiff = Math.Max(maxDiff, Math.Abs(r.L[i] - x[i - r.Latency]));
            Say($"{rate} Hz, range {range}: reported {r.Latency} samples ({F(r.Latency / rate * 1000)} ms), measured {best}; Mix 50 % against the delayed input: largest difference {maxDiff:E1}");
            Assert.That(r.Latency, Is.EqualTo(expected));
            Assert.That(Math.Abs(best - r.Latency), Is.LessThanOrEqualTo(1));
            Assert.That(maxDiff, Is.LessThan(1e-6), "the lead through Mix 50 % is the delayed input: no comb");
        }

        [Test]
        public void ASingleVoiceOnTheSungNoteSitsInTimeWithTheDelayedLeadSoMixAtFiftyPercentHasNoNotches()
        {
            var line = HarmonySinger.Sing(new[] { new SungNote(0.1, 2.4, 60, 0.0) }, 0, 2.7, consonants: 0);
            var v = Values(x => { OneVoice(x, 1, 0); SetRaw(x, "Scale", 0); SetRaw(x, "DryLevel", 1000); Set(x, "Expression", 100); SetRaw(x, "Mix", 500); });
            var r = Run(line.X, v);
            double f0 = 440 * Math.Pow(2, (60 - 69) / 12.0);
            int from = (int)(0.8 * R), count = (int)(1.2 * R);
            double worst = 0;
            for (int k = 1; k * f0 < 5000; k++)
            {
                // dry 0 dB (x0.5 mix) + the voice at 0 dB, centred (0.7071) (x0.5 mix) against the dry delayed (x0.5 + x0.5 of the same): 1 + 0.7071 = 4.64 dB over the dry
                double dry = Harmonic(line.X, from - r.Latency, count, k * f0), outL = Harmonic(r.L, from, count, k * f0);
                double d = outL - dry - 20 * Math.Log10((1 + 0.70710678) / 2 + 0.5);
                if (Math.Abs(d) > Math.Abs(worst)) worst = d;
            }
            Say($"the sum of the lead and a unison voice: every harmonic to 5 kHz within {F(Math.Abs(worst), "F2")} dB of the in-phase sum");
            Assert.That(Math.Abs(worst), Is.LessThan(1.0));
        }

        static float[] Delayed(float[] x, int latency) { var d = new float[x.Length]; for (int i = latency; i < x.Length; i++) d[i] = x[i - latency]; return d; }

        [Test]
        public void AmountAtZeroAndMixAtZeroAreTheInputDelayedBitForBit([Values(0, 1)] int which)
        {
            var line = TestLine();
            var v = Values(x => { AllVoices(x, 40); SetRaw(x, which == 0 ? "Amount" : "Mix", 0); });
            var r = Run(line.X, v);
            var want = Delayed(line.X, r.Latency);
            for (int i = 0; i < want.Length; i++) Assert.That(r.L[i], Is.EqualTo(want[i]), $"left sample {i}");
            for (int i = 0; i < want.Length; i++) Assert.That(r.R[i], Is.EqualTo(want[i]), $"right sample {i}");
        }

        [Test]
        public void AmountScalesTheHarmoniesAgainstTheDryAndStaysBounded()
        {
            var line = TestLine();
            double Harm(double amount)
            {
                var v = Values(x => { OneVoice(x, 1, 2); SetRaw(x, "DryLevel", 1000); Set(x, "V1Level", -12); Set(x, "Amount", amount); });
                var r = Run(line.X, v);
                var d = Delayed(line.X, r.Latency);
                double s = 0;
                for (int i = 0; i < d.Length; i++) { double a = r.L[i] - d[i]; s += a * a; }
                Assert.That(r.L.All(float.IsFinite));
                return Math.Sqrt(s / d.Length);
            }
            double h50 = Harm(50), h100 = Harm(100), h200 = Harm(200);
            Say($"harmony RMS at Amount 50 / 100 / 200 %: {h50:F4} / {h100:F4} / {h200:F4} (ratios {F(h100 / h50, "F2")}, {F(h200 / h100, "F2")})");
            Assert.That(h100 / h50, Is.EqualTo(2.0).Within(0.15));
            Assert.That(h200 / h100, Is.EqualTo(2.0).Within(0.15));
        }

        // ---- 6. the audio thread

        [Test]
        public void TwoThousandBlocksWithFourVoicesAndChordsChangingAllocateNothingAndMakeNoDenormals()
        {
            var line = TestLine();
            var v = Values(x => { AllVoices(x, 30); SetRaw(x, "Mode", 1); });
            var e = new HarmonyEngine(v);
            e.SetSampleRate((float)R);
            var l = new float[256]; var r = new float[256];
            int blocks = line.X.Length / 256 - 1;
            var rng = new Random(2);
            int[] prev = null;
            bool subnormal = false;
            int iGlide = HarmonyRig.Idx("Glide"), iPan = HarmonyRig.Idx("V1Pan"), iExpr = HarmonyRig.Idx("Expression");
            void Block(int b)
            {
                if (b % 40 == 0)
                {
                    var ch = Chords[rng.Next(Chords.Length)];
                    if (prev != null) Chord(e, prev, false);
                    Chord(e, ch, true); prev = ch;
                }
                if (b % 25 == 0) { v.Set(iGlide, (b * 7) % 1001); v.Set(iPan, (b * 13) % 1001); v.Set(iExpr, (b * 29) % 1001); }
                Array.Copy(line.X, b % blocks * 256, l, 0, 256);
                Array.Copy(line.X, b % blocks * 256, r, 0, 256);
                e.Process(l, r, 256);
                for (int i = 0; i < 256; i++) if (float.IsSubnormal(l[i]) || float.IsSubnormal(r[i])) subnormal = true;
            }
            for (int b = 0; b < 200; b++) Block(b);          // warm-up
            var (bytes, why) = AllocationCheck.Run(2000, b => Block(b + 200));
            Assert.That(bytes, Is.EqualTo(0), why);
            // then silence: the tails and every state decay to exact zero or normal numbers
            Array.Clear(line.X);
            for (int b = 0; b < 400; b++) { Array.Clear(l); Array.Clear(r); e.Process(l, r, 256); for (int i = 0; i < 256; i++) if (float.IsSubnormal(l[i]) || float.IsSubnormal(r[i])) subnormal = true; }
            Assert.That(subnormal, Is.False, "no subnormal in the output");
        }

        [Test]
        public void RangeSetsTheLatencyAndTheMachineReportsIt()
        {
            foreach (var (range, ms) in new[] { (0, 10.0), (1, 28.0) })
            {
                var v = Values(x => SetRaw(x, "Range", range));
                var e = new HarmonyEngine(v);
                e.SetSampleRate(48000f);
                Assert.That(e.Latency, Is.EqualTo((int)Math.Round(ms * 48)));
            }
        }

        // ---- 3. formants

        /// <summary>The level (dB) of harmonic k of a steady signal at f0, by a Hann-windowed DFT at k f0.</summary>
        static double Harmonic(float[] x, int from, int count, double hz)
        {
            double re = 0, im = 0, w = 0;
            for (int i = 0; i < count; i++)
            {
                double win = 0.5 - 0.5 * Math.Cos(2 * Math.PI * (i + 0.5) / count);
                double ph = 2 * Math.PI * hz * i / R;
                re += win * x[from + i] * Math.Cos(ph); im -= win * x[from + i] * Math.Sin(ph); w += win;
            }
            return 20 * Math.Log10(Math.Max(1e-9, 2 * Math.Sqrt(re * re + im * im) / w));
        }

        /// <summary>The four octave bands of the vowel's range.</summary>
        static readonly double[] BandEdges = { 300, 600, 1200, 2400, 4800 };

        /// <summary>
        /// Per octave band, the mean over the voice's harmonics in it of (the harmonic's level - the input's spectral envelope at its frequency), dB, and the largest single
        /// harmonic's deviation. The input's envelope is the singer's own: a source falling 1.5 octaves per octave (relative to its f0) times the vowel's four formants
        /// (Neo Learn Formant's VowelTable), a continuous curve known by construction, scaled to the input's measured level. It is read at the voice's harmonics, not
        /// interpolated between the input's: a formant narrower than the input's harmonic spacing (a vowel at 220 Hz) cannot be drawn from its harmonics.
        /// </summary>
        static (double[] Mean, double Worst, double[] Interpolated) FormantBands(double f0, int morph4, bool keep, int semis)
        {
            double midi = 69 + 12 * Math.Log2(f0 / 440.0);
            double morph = morph4 / 4.0;
            var line = HarmonySinger.Sing(new[] { new SungNote(0.1, 2.4, midi, morph) }, 0, 2.7, q: 0.0, consonants: 0);
            var v = Values(x =>
            {
                OneVoice(x, 1, semis); SetRaw(x, "Scale", 0); SetRaw(x, "V1Formant", keep ? 0 : 1);
                Set(x, "Expression", 0); Set(x, "DryLevel", -60);
            });
            var r = Run(line.X, v);
            var y = new float[r.L.Length];
            for (int i = 0; i < y.Length; i++) y[i] = (r.L[i] + r.R[i]) * 0.70710678f;       // the voice at 0 dB: left and right carry it at 0.7071
            double fo = 440.0 * Math.Pow(2, ((int)Math.Round(midi) + semis - 69) / 12.0);
            int from = (int)(0.8 * R), count = (int)(1.2 * R);
            // the level of the singer's curve: the mean over the input's own harmonics
            double c = 0; int nc = 0;
            for (int k = 1; k * f0 < 4800; k++)
            {
                double measured = Harmonic(line.X, from - r.Latency, count, k * f0);
                double shape = 20 * Math.Log10(Math.Pow(k, -1.5) * HarmonySinger.Envelope(morph, k * f0, 0.0));
                c += measured - shape; nc++;
            }
            c /= nc;
            double Env(double f) => c + 20 * Math.Log10(Math.Pow(f / f0, -1.5) * HarmonySinger.Envelope(morph, f, 0.0));
            var mean = new double[4]; var cnt = new int[4]; double worst = 0;
            for (int k = 1; k * fo < 4800; k++)
            {
                double f = k * fo;
                if (f < 300) continue;
                int b = f < 600 ? 0 : f < 1200 ? 1 : f < 2400 ? 2 : 3;
                double d = Harmonic(y, from, count, f) - Env(f);
                mean[b] += d; cnt[b]++;
                if (Math.Abs(d) > Math.Abs(worst)) worst = d;
            }
            for (int b = 0; b < 4; b++) mean[b] /= Math.Max(1, cnt[b]);
            return (mean, worst, null);
        }

        [Test]
        public void WithFormantKeepAVoiceShiftedSevenSemitonesKeepsTheInputsSpectralEnvelopeWithinThreeDecibelsPerBand([Values(150.0, 220.0)] double f0, [Values(0, 1, 3)] int vowel)
        {
            var (keep, kw, _) = FormantBands(f0, vowel, true, 7);
            var (follow, fw, _) = FormantBands(f0, vowel, false, 7);
            Say($"f0 {f0} Hz, vowel {vowel}, +7 st, octave bands 300-600, 600-1200, 1200-2400, 2400-4800 Hz, voice minus the input's envelope, dB:");
            Say("  Keep:   " + string.Join("  ", keep.Select(d => F(d, "+0.0;-0.0"))) + $"   (largest single harmonic {F(kw, "+0.0;-0.0")})");
            Say("  Follow: " + string.Join("  ", follow.Select(d => F(d, "+0.0;-0.0"))) + $"   (largest single harmonic {F(fw, "+0.0;-0.0")})");
            Assert.That(keep.Max(Math.Abs), Is.LessThanOrEqualTo(3.0), "Keep: every band within 3 dB");
            Assert.That(follow.Max(Math.Abs), Is.GreaterThan(3.0), "Follow moves the envelope (the test can fail)");
        }
    }
}
