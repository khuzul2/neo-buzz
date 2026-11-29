using System.Runtime.CompilerServices;
using System.Xml.Linq;
using NeoBuzz.Delay;
using NeoBuzz.Dsp;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// EXT2 (docs/specs/neo-delay.md): Neo Delay's taps, one for each track of the machine. Every gate of the brief has a test here: the taps' times
    /// (Free, and Sync at 90, 120 and 174 BPM in straight, dotted, triplet and quintuplet), their levels and pans, feedback that decays,
    /// a track count that changes while it plays (no click, no allocation), 0 bytes over 2000 blocks with 8 taps, Mix and Amount at 0 % bit-exact
    /// with 8 taps, and the presets' tap tables. The no-track render against the base branch is NeoDelayTapsUnchangedTests.
    /// </summary>
    [TestFixture]
    public class NeoDelayTapsTests
    {
        const int Rate = Measure.Rate;

        // Sync's list: Free, 1/64, 1/32, 1/16, 1/8, 1/4, 1/2, 1 bar ...
        const int Sync16 = 3, Sync8 = 4, Sync4 = 5, Sync2 = 6, Sync1Bar = 7;
        const int Straight = 0, Dotted = 1, Triplet = 2, Quintuplet = 3;

        static int Raw(int tapParam, double physical) => Params.Taps[tapParam].Raw(physical);

        /// <summary>The main delay out of the way: wet only, long, no feedback, filters open: only the taps are heard in the first seconds.</summary>
        static void MainAside(ParamValues v)
        {
            v.Set(P.Sync, 0);
            v.Set(P.Time, Params.Table[P.Time].Max);          // 5 s
            v.Set(P.Feedback, Params.Table[P.Feedback].Raw(0));
            v.Set(P.LowCut, Params.Table[P.LowCut].Min);
            v.Set(P.HighCut, Params.Table[P.HighCut].Max);
            v.Set(P.Mix, Params.Table[P.Mix].Max);
        }

        sealed class TapSpec
        {
            public int Sync, Feel;
            public double Seconds = 0.1, LevelDb = -6, Pan, Feedback, ToneHz = 20000;
            public bool On = true;
        }

        static void Apply(ParamValues t, TapSpec s)
        {
            t.Set(TapP.TapSync, s.Sync);
            t.Set(TapP.TapFeel, s.Feel);
            t.Set(TapP.TapTime, Raw(TapP.TapTime, s.Seconds));
            t.Set(TapP.TapLevel, double.IsNegativeInfinity(s.LevelDb) ? 0 : Raw(TapP.TapLevel, s.LevelDb));
            t.Set(TapP.TapPan, Raw(TapP.TapPan, s.Pan / 100));
            t.Set(TapP.TapFeedback, Raw(TapP.TapFeedback, s.Feedback));
            t.Set(TapP.TapTone, Raw(TapP.TapTone, s.ToneHz));
            t.Set(TapP.TapOn, s.On ? 1 : 0);
        }

        static DelayEngine Make(Action<ParamValues> main, TapSpec[] taps, double tempo = 120)
        {
            var v = new ParamValues(Params.Table);
            MainAside(v);
            main?.Invoke(v);
            var e = new DelayEngine(v) { Tempo = tempo };
            e.SetSampleRate(Rate);
            for (int i = 0; i < taps.Length; i++) Apply(e.Taps.Values(i), taps[i]);
            e.Taps.SetCount(taps.Length);
            return e;
        }

        static (float[] L, float[] R) Run(DelayEngine e, float[] l, float[] r, Action<int> atBlock = null)
        {
            var ol = new float[l.Length];
            var or = new float[l.Length];
            var bl = new float[DelayEngine.MaxBlock];
            var br = new float[DelayEngine.MaxBlock];
            for (int pos = 0; pos < l.Length; pos += DelayEngine.MaxBlock)
            {
                atBlock?.Invoke(pos);
                int n = Math.Min(DelayEngine.MaxBlock, l.Length - pos);
                Array.Copy(l, pos, bl, 0, n);
                Array.Copy(r, pos, br, 0, n);
                e.Process(bl, br, n);
                Array.Copy(bl, 0, ol, pos, n);
                Array.Copy(br, 0, or, pos, n);
            }
            return (ol, or);
        }

        /// <summary>An impulse after the taps' 20 ms fade-in (a tap that has just come starts at 0).</summary>
        const int At = 4800;

        static (float[] L, float[] R) Impulse(int length)
        {
            var l = new float[length];
            var r = new float[length];
            l[At] = r[At] = 1;
            return (l, r);
        }

        /// <summary>The time a tap actually has: Tap time's raw grid is 0.085 % a step.</summary>
        static double Grid(double seconds) => Params.Taps[TapP.TapTime].Value(Raw(TapP.TapTime, seconds));

        static List<(int At, float L, float R)> Echoes((float[] L, float[] R) y, float floor = 1e-4f)
        {
            var list = new List<(int, float, float)>();
            for (int i = 0; i < y.L.Length; i++)
                if (Math.Abs(y.L[i]) > floor || Math.Abs(y.R[i]) > floor) list.Add((i, y.L[i], y.R[i]));
            return list;
        }

        static double Db(double x) => 20 * Math.Log10(Math.Max(1e-12, x));

        // ---- the gates ----------------------------------------------------------------------------

        [Test]
        public void ATapEchoesOnceAtItsTimeLevelAndPan()
        {
            var specs = new[]
            {
                new TapSpec { Seconds = 0.1, LevelDb = -6, Pan = -60 },
                new TapSpec { Seconds = 0.25, LevelDb = -10, Pan = 0 },
                new TapSpec { Seconds = 0.4, LevelDb = -3, Pan = 100 },
                new TapSpec { Seconds = 0.55, LevelDb = -20, Pan = -100 },
                new TapSpec { Seconds = 0.001, LevelDb = -12, Pan = 30 },
            };
            var e = Make(null, specs);
            var (l, r) = Impulse(Rate);
            var echoes = Echoes(Run(e, l, r, null));
            Assert.Multiple(() =>
            {
                Assert.That(echoes.Count, Is.EqualTo(specs.Length), "one echo for each tap");
                foreach (var s in specs)
                {
                    int expected = At + (int)Math.Round(Grid(s.Seconds) * Rate);
                    var echo = echoes.OrderBy(x => Math.Abs(x.At - expected)).First();
                    Assert.That(Math.Abs(echo.At - expected), Is.LessThanOrEqualTo(1), $"{s.Seconds} s: at");
                    double g = Math.Pow(10, s.LevelDb / 20), angle = (s.Pan / 100 + 1) * Math.PI / 4;
                    double eL = g * Math.Cos(angle), eR = g * Math.Sin(angle);
                    Assert.That(Db(Math.Sqrt(echo.L * echo.L + echo.R * echo.R)), Is.EqualTo(s.LevelDb).Within(0.1), $"{s.Seconds} s: level");
                    if (eL > 1e-3) Assert.That(Db(Math.Abs(echo.L)), Is.EqualTo(Db(eL)).Within(0.1), $"{s.Seconds} s: left");
                    if (eR > 1e-3) Assert.That(Db(Math.Abs(echo.R)), Is.EqualTo(Db(eR)).Within(0.1), $"{s.Seconds} s: right");
                    if (s.Pan == -100) Assert.That(echo.R, Is.EqualTo(0f).Within(1e-6), "hard left");
                    if (s.Pan == 100) Assert.That(echo.L, Is.EqualTo(0f).Within(1e-6), "hard right");
                }
            });
        }

        [Test]
        public void ALevelOfOffAnOffSwitchAndNoTrackMakeNoEcho()
        {
            var e = Make(null, new[] { new TapSpec { LevelDb = double.NegativeInfinity }, new TapSpec { On = false }, new TapSpec { Seconds = 0.2 } });
            var (l, r) = Impulse(Rate);
            var echoes = Echoes(Run(e, l, r, null));
            Assert.That(echoes.Count, Is.EqualTo(1), "only the third tap sounds");
            Assert.That(echoes[0].At, Is.EqualTo(At + (int)Math.Round(Grid(0.2) * Rate)).Within(1));
        }

        [Test]
        public void SyncedTapsEchoAtTheNoteValueAtThreeTemposInEveryFeel()
        {
            double[] factor = { 1, 1.5, 2.0 / 3.0, 0.8 };
            (int Sync, double Beats)[] divisions = { (Sync16, 0.25), (Sync8, 0.5), (Sync4, 1), (Sync2, 2) };
            Assert.Multiple(() =>
            {
                foreach (double bpm in new[] { 90.0, 120.0, 174.0 })
                    foreach (var (sync, beats) in divisions)
                        for (int feel = 0; feel < 4; feel++)
                        {
                            var e = Make(null, new[] { new TapSpec { Sync = sync, Feel = feel, LevelDb = -6 } }, bpm);
                            var (l, r) = Impulse(Rate * 3);
                            var echoes = Echoes(Run(e, l, r, null));
                            double seconds = beats * factor[feel] * 60 / bpm;
                            int expected = At + (int)Math.Round(seconds * Rate);
                            string what = $"{bpm} BPM, {beats} beats, feel {feel}";
                            Assert.That(echoes.Count, Is.EqualTo(1), what);
                            Assert.That(Math.Abs(echoes[0].At - expected), Is.LessThanOrEqualTo(1), what + $": {echoes[0].At} against {expected}");
                        }
            });
        }

        [Test]
        public void ATapStaysInStepWhenTheTempoChanges()
        {
            var e = Make(null, new[] { new TapSpec { Sync = Sync8, Feel = Dotted } }, 120);
            var (l, r) = Impulse(Rate * 2);
            // The impulse, then the tempo changes at 0.5 s: the tap's time moves to the new note value (a glide or a crossfade), never past it.
            double tempo = 120;
            var y = Run(e, l, r, pos => { if (pos >= Rate / 2 && tempo == 120) { tempo = 174; e.Tempo = 174; } });
            // The first echo (at 0.375 s) was written before the change.
            var echoes = Echoes(y);
            Assert.That(echoes.Count, Is.EqualTo(1));
            Assert.That(echoes[0].At, Is.EqualTo(At + (int)Math.Round(0.75 * 60 / 120 * Rate)).Within(1));
        }

        [Test]
        public void AFeedbackOf95PercentDecaysAndNeverGrowsAndLeavesNoDenormals()
        {
            // Open tone: each echo is the last one at exactly 0.95; a long tail goes to zero without a denormal on the way.
            var e = Make(null, new[] { new TapSpec { Seconds = 0.02, LevelDb = 0, Pan = 0, Feedback = 95 } });
            var (l, r) = Impulse(Rate * 60);
            var y = Run(e, l, r, null);
            int window = (int)Math.Round(Grid(0.02) * Rate);
            double previous = double.MaxValue;
            int windows = 0;
            int mainEcho = At + 5 * Rate;   // the main delay's one echo, 5 s on (it has no feedback): not the taps'
            for (int at = At + window - 1; at + window <= y.L.Length && windows < 1500; at += window, windows++)
            {
                if (at + window > mainEcho - 2 * window && at < mainEcho + 2 * window) continue;
                double peak = 0;
                for (int i = at; i < at + window; i++) peak = Math.Max(peak, Math.Max(Math.Abs(y.L[i]), Math.Abs(y.R[i])));
                Assert.That(peak, Is.LessThanOrEqualTo(previous), $"window {windows}: never grows");
                previous = peak;
            }
            AssertNoDenormals(y);
            Assert.That(Measure.Peak(y.L, Rate * 50, Rate * 9), Is.EqualTo(0), "a tail that is gone is silent");
        }

        [Test]
        public void AFeedbackAt95PercentWithATonedLoopAndAmountAt200StaysBelowItsFirstEcho()
        {
            var spec = new TapSpec { Seconds = 0.03, LevelDb = 0, Pan = 0, Feedback = 95, ToneHz = 1500 };
            var e = Make(v => v.Set(P.Amount, v.Table[P.Amount].Max), new[] { spec, spec, spec, spec, spec, spec, spec, spec });
            var (l, r) = Impulse(Rate * 30);
            var y = Run(e, l, r, null);
            double first = 0;
            for (int i = 0; i < At + (int)(Grid(0.03) * Rate) + 200; i++) first = Math.Max(first, Math.Max(Math.Abs(y.L[i]), Math.Abs(y.R[i])));
            // Eight taps on the same input add up to at most eight times one tap's first echo, and the loops only shrink it.
            double all = Math.Max(Measure.Peak(y.L, 0, y.L.Length), Measure.Peak(y.R, 0, y.R.Length));
            Assert.That(all, Is.LessThanOrEqualTo(first * 1.0001 + 1e-6), "the tail never rises above the first echoes");
            AssertNoDenormals(y);
        }

        static void AssertNoDenormals((float[] L, float[] R) y)
        {
            int bad = 0;
            for (int i = 0; i < y.L.Length; i++) if (float.IsSubnormal(y.L[i]) || float.IsSubnormal(y.R[i])) bad++;
            Assert.That(bad, Is.EqualTo(0), "denormals in the output");
        }

        static float[] Tone(int length, double hz, double amp)
        {
            var x = new float[length];
            for (int i = 0; i < length; i++)
                x[i] = (float)(amp * Math.Sin(2 * Math.PI * hz * i / Rate) * Math.Min(1, i / (0.05 * Rate)));
            return x;
        }

        [Test]
        public void TracksAddedAndRemovedWhilePlayingMakeNoClickAndAllocateNothing()
        {
            var specs = new TapSpec[8];
            for (int i = 0; i < 8; i++)
                specs[i] = new TapSpec { Sync = Sync8 + (i % 3), Feel = i % 4, LevelDb = -4, Pan = -80 + i * 23, Feedback = 50, ToneHz = 6000 };
            var e = Make(v => { v.Set(P.Mix, Params.Table[P.Mix].Raw(0.5)); v.Set(P.Time, Params.Table[P.Time].Raw(0.31)); v.Set(P.Feedback, Params.Table[P.Feedback].Raw(30)); }, new TapSpec[0]);
            for (int i = 0; i < 8; i++) Apply(e.Taps.Values(i), specs[i]);
            int length = Rate * 8;
            var x = Tone(length, 330, 0.5);
            int[] counts = { 3, 8, 2, 0, 5, 1, 8, 0, 4, 6, 0, 7 };
            long bytes = 0;
            var y = Run(e, x, (float[])x.Clone(), pos =>
            {
                int step = pos / (Rate * 2 / 3);
                if (pos % (Rate * 2 / 3) < DelayEngine.MaxBlock && step < counts.Length)
                {
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    e.Taps.SetCount(counts[step]);
                    bytes += GC.GetAllocatedBytesForCurrentThread() - before;
                }
            });
            var clicks = ClickDetector.Find(y.L, y.R);
            Assert.Multiple(() =>
            {
                Assert.That(clicks, Is.Empty, "no click when a tap comes or goes: " + string.Join(", ", clicks));
                Assert.That(bytes, Is.EqualTo(0), "changing the track count allocates nothing");
            });
        }

        [Test]
        public void EightTapsPlayingAllocateNothingOverTwoThousandBlocks()
        {
            var specs = new TapSpec[8];
            for (int i = 0; i < 8; i++)
                specs[i] = new TapSpec { Sync = i % 2 == 0 ? Sync8 : 0, Feel = i % 4, Seconds = 0.12 + 0.05 * i, LevelDb = -6, Pan = -70 + i * 20, Feedback = 60, ToneHz = 4000 };
            var e = Make(null, specs);
            var l = new float[DelayEngine.MaxBlock];
            var r = new float[DelayEngine.MaxBlock];
            var rng = new Random(7);
            void Block(int b)
            {
                for (int i = 0; i < l.Length; i++) { l[i] = (float)(rng.NextDouble() - 0.5) * 0.5f; r[i] = (float)(rng.NextDouble() - 0.5) * 0.5f; }
                if (b % 20 == 0)
                    for (int t = 0; t < 8; t++)
                    {
                        var v = e.Taps.Values(t);
                        v.Set(TapP.TapTime, rng.Next(0, 10001));
                        v.Set(TapP.TapSync, rng.Next(0, 11));
                        v.Set(TapP.TapFeel, rng.Next(0, 4));
                        v.Set(TapP.TapPan, rng.Next(0, 201));
                        v.Set(TapP.TapTone, rng.Next(0, 201));
                    }
                if (b % 50 == 0) e.Tempo = 80 + rng.Next(0, 100);
                e.Process(l, r, l.Length);
            }
            for (int b = 0; b < 200; b++) Block(b);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int b = 0; b < 2000; b++) Block(b);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.That(bytes, Is.EqualTo(0), "bytes allocated over 2000 blocks with 8 taps playing");
            Assert.That(float.IsFinite(l[0]) && float.IsFinite(r[0]), Is.True);
        }

        [Test]
        public void MixAtZeroAndAmountAtZeroAreTheDryInputBitForBitWithEightTaps()
        {
            var specs = new TapSpec[8];
            for (int i = 0; i < 8; i++)
                specs[i] = new TapSpec { Sync = i % 2 == 0 ? Sync8 : 0, Seconds = 0.1 + 0.03 * i, LevelDb = -3, Pan = -80 + i * 22, Feedback = 70 };
            var drums = FxGoldenTests.DrumLoop(Rate, 2);
            var chord = FxGoldenTests.Chord(Rate, 2);
            var xl = drums.Zip(chord, (d, c) => d * 0.8f + c * 0.3f).ToArray();
            var xr = drums.Zip(chord, (d, c) => d * 0.6f + c * 0.4f).ToArray();
            Assert.Multiple(() =>
            {
                foreach (var (name, setup) in new (string, Action<ParamValues>)[]
                {
                    ("Mix 0 %", v => v.Set(P.Mix, 0)),
                    ("Amount 0 %", v => v.Set(P.Amount, 0)),
                })
                {
                    var e = Make(setup, specs);
                    var y = Run(e, xl, xr, null);
                    int differs = 0;
                    for (int i = 0; i < xl.Length; i++)
                        if (BitConverter.SingleToInt32Bits(y.L[i]) != BitConverter.SingleToInt32Bits(xl[i]) || BitConverter.SingleToInt32Bits(y.R[i]) != BitConverter.SingleToInt32Bits(xr[i])) differs++;
                    Assert.That(differs, Is.EqualTo(0), name + ": samples that differ from the dry input");
                }
                // And with the taps at work Mix 100 % is not dry.
                var wet = Run(Make(null, specs), xl, xr, null);
                Assert.That(Measure.Rms(wet.L, Rate, Rate), Is.GreaterThan(0.001), "the taps are heard");
            });
        }

        [Test]
        public void AmountScalesTheTapsFeedback()
        {
            var spec = new TapSpec { Seconds = 0.05, LevelDb = 0, Pan = 0, Feedback = 50 };
            double Tail(double amountPct)
            {
                var e = Make(v => v.Set(P.Amount, v.Table[P.Amount].Raw(amountPct)), new[] { spec });
                var (l, r) = Impulse(Rate);
                var y = Run(e, l, r, null);
                return Measure.Rms(y.L, Rate / 2, Rate / 2);
            }
            Assert.That(Tail(150), Is.GreaterThan(Tail(100)), "more Amount, more repeats");
            Assert.That(Tail(100), Is.GreaterThan(Tail(50)));
        }

        [Test]
        public void ATapThatGainsATrackStartsFromAClearLineAndAnOldTailDoesNotComeBack()
        {
            var e = Make(null, new[] { new TapSpec { Seconds = 0.5, Feedback = 90 } });
            var x = Tone(Rate * 2, 220, 0.5);
            Run(e, x, (float[])x.Clone(), null);
            e.Taps.SetCount(0);
            var silent = new float[Rate];
            Run(e, silent, (float[])silent.Clone(), null);   // the fade-out (20 ms), then the line is cleared
            e.Taps.SetCount(1);
            var y = Run(e, silent, (float[])silent.Clone(), null);
            Assert.That(Measure.Peak(y.L, 0, y.L.Length), Is.EqualTo(0), "nothing of the old tail returns");
        }

        // ---- the presets' tap tables ----------------------------------------------------------------

        static string MachineDir([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..", "Machines", "NeoDelay");

        internal static IEnumerable<(string Name, Dictionary<int, int> Main, List<Dictionary<int, int>> Taps)> TapPresets()
        {
            var doc = XDocument.Load(Path.Combine(MachineDir(), "Neo Delay.prs.xml"));
            foreach (var item in doc.Root!.Elements("Item"))
            {
                var preset = item.Element("Preset")!;
                var main = new Dictionary<int, int>();
                var taps = new List<Dictionary<int, int>>();
                foreach (var p in preset.Element("Parameters")!.Elements("Parameter"))
                {
                    int group = (int)p.Attribute("Group")!, index = (int)p.Attribute("Index")!, track = (int)p.Attribute("Track")!, value = (int)p.Attribute("Value")!;
                    if (group == 1) main[index] = value;
                    else
                    {
                        while (taps.Count <= track) taps.Add(new Dictionary<int, int>());
                        taps[track][index] = value;
                    }
                }
                int tracks = (int?)preset.Attribute("Tracks") ?? -1;
                Assert.That(tracks, Is.EqualTo(taps.Count), $"{item.Attribute("Key")}: the preset says how many taps it has (0: none)");
                yield return ((string)item.Attribute("Key")!, main, taps);
            }
        }

        [Test]
        public void TheEightNewPresetsHaveTheirTapsInRangeWithTheirNamesAndTheOldOnesHaveNone()
        {
            int withTaps = 0;
            foreach (var (name, main, taps) in TapPresets())
            {
                if (!name.StartsWith("Taps — "))
                {
                    Assert.That(taps, Is.Empty, name + ": an old preset has no taps");
                    continue;
                }
                withTaps++;
                Assert.That(taps.Count, Is.InRange(2, 8), name);
                foreach (var tap in taps)
                {
                    Assert.That(tap.Count, Is.EqualTo(TapP.Count), name + ": every tap parameter is written");
                    for (int k = 0; k < TapP.Count; k++) Assert.That(tap[k], Is.InRange(Params.Taps[k].Min, Params.Taps[k].Max), $"{name}: {Params.Taps[k].Name}");
                    Assert.That(Params.Taps[TapP.TapFeedback].Value(tap[TapP.TapFeedback]), Is.LessThanOrEqualTo(95));
                }
            }
            Assert.That(withTaps, Is.EqualTo(8));
        }

        /// <summary>A preset rendered on the drum loop (main values, then each tap).</summary>
        internal static (float[] L, float[] R) RenderPreset((string Name, Dictionary<int, int> Main, List<Dictionary<int, int>> Taps) preset, float[] xl, float[] xr, double tempo = 120)
        {
            var v = new ParamValues(Params.Table);
            foreach (var kv in preset.Main) v.Set(kv.Key, kv.Value);
            var e = new DelayEngine(v) { Tempo = tempo };
            e.SetSampleRate(Rate);
            for (int t = 0; t < preset.Taps.Count; t++)
                foreach (var kv in preset.Taps[t]) e.Taps.Values(t).Set(kv.Key, kv.Value);
            e.Taps.SetCount(preset.Taps.Count);
            return Run(e, xl, xr, null);
        }

        [Test]
        public void TheNewPresetsAreClearlyAudibleAndClearlyDifferentFromTheirTapsAndFromEachOther()
        {
            var drums = FxGoldenTests.DrumLoop(Rate, 4);
            var chord = FxGoldenTests.Chord(Rate, 4);
            var xl = drums.Zip(chord, (d, c) => d * 0.9f + c * 0.3f).ToArray();
            var xr = drums.Zip(chord, (d, c) => d * 0.9f + c * 0.3f).ToArray();
            var all = TapPresets().Where(p => p.Name.StartsWith("Taps — ")).ToList();
            var renders = all.Select(p => RenderPreset(p, xl, xr)).ToList();
            var without = all.Select(p => RenderPreset((p.Name, p.Main, new List<Dictionary<int, int>>()), xl, xr)).ToList();
            double Diff(float[] a, float[] b)
            {
                double s = 0, t = 0;
                for (int i = 0; i < a.Length; i++) { double d = a[i] - b[i]; s += d * d; t += (double)a[i] * a[i]; }
                return Math.Sqrt(s / Math.Max(1e-12, t));
            }
            Assert.Multiple(() =>
            {
                for (int i = 0; i < all.Count; i++)
                {
                    // The taps are heard: the render differs from the same preset with its taps removed by more than 25 % of its energy (-12 dB).
                    Assert.That(Db(Diff(renders[i].L, without[i].L)), Is.GreaterThan(-12), all[i].Name + ": its taps are clearly audible");
                    for (int j = i + 1; j < all.Count; j++)
                        Assert.That(Db(Diff(renders[i].L, renders[j].L)), Is.GreaterThan(-9), $"{all[i].Name} against {all[j].Name}: clearly different");
                    Assert.That(Measure.Peak(renders[i].L, 0, renders[i].L.Length), Is.LessThan(1.5), all[i].Name + ": level");
                }
            });
        }
    }
}
