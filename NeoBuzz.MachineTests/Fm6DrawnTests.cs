using NeoBuzz.Dsp;
using NeoBuzz.Fm6;

namespace NeoBuzz.MachineTests
{
    /// <summary>Neo FM6's drawn envelopes (issue #360): the shape and its text, how a note follows it, and the way from and to the classic four stages.</summary>
    [TestFixture]
    public class Fm6DrawnTests
    {
        const int Rate = 48000, Pitch = FmEngine.PitchEnvelope;

        static void Set(ParamValues v, int p, double value) => v.Set(p, Params.Table[p].Raw(value));

        /// <summary>Operator 1 alone, a sine carrier, with <paramref name="shape"/> drawn.</summary>
        static (FmEngine Engine, ParamValues Values) Make(string shape, Action<ParamValues>? setup = null)
        {
            var v = new ParamValues(Params.Table);
            v.Set(P.O1Env, 1);
            setup?.Invoke(v);
            var e = new FmEngine(v);
            e.SetSampleRate(Rate);
            e.SetDrawn(0, Shape(shape));
            return (e, v);
        }

        static DrawnEnvelope Shape(string text, bool pitch = false)
        {
            Assert.That(DrawnEnvelope.TryParse(text, pitch, out var e, out string error), Is.True, error);
            return e;
        }

        static float[] Render(FmEngine e, double seconds, Action<int>? atBlock = null)
        {
            var y = new float[(int)(seconds * Rate)];
            float[] l = new float[64], r = new float[64];
            for (int pos = 0; pos < y.Length; pos += 64)
            {
                atBlock?.Invoke(pos);
                int n = Math.Min(64, y.Length - pos);
                e.Process(l, r, n);
                Array.Copy(l, 0, y, pos, n);
            }
            return y;
        }

        /// <summary>The level (dB) of a sine around <paramref name="at"/> seconds.</summary>
        static double LevelAt(float[] y, double at)
        {
            int n = Rate / 50, from = Math.Clamp((int)(at * Rate) - n / 2, 0, y.Length - n);
            double sum = 0;
            for (int i = 0; i < n; i++) sum += y[from + i] * (double)y[from + i];
            return 10 * Math.Log10(Math.Max(1e-20, 2 * sum / n));
        }

        // ------------------------------------------------------------------ the shape

        [Test]
        public void TheShapesOnTheMenuAreEnvelopesUnderNamesOfTheirOwn()
        {
            foreach (bool pitch in new[] { false, true })
            {
                var shapes = pitch ? DrawnShapes.Pitch : DrawnShapes.Operator;
                Assert.That(shapes.Select(s => s.Name), Is.Unique);
                foreach (var (name, text) in shapes)
                {
                    Assert.That(DrawnEnvelope.TryParse(text, pitch, out var e, out string error), Is.True, $"{name}: {error}");
                    Assert.That(e.Loops, Is.EqualTo(name.EndsWith("(Loop)")), name);
                    // After the release it ends: silent, or (the pitch) wherever it goes.
                    if (!pitch) Assert.That(e.Level(e.Count - 1), Is.EqualTo(DrawnEnvelope.Silence), name);
                }
            }
        }

        [Test]
        public void AShapeAndItsTextAreTheSame()
        {
            var rng = new Random(360);
            for (int trial = 0; trial < 300; trial++)
            {
                bool pitch = trial % 3 == 0;
                int n = rng.Next(DrawnEnvelope.MinPoints, DrawnEnvelope.MaxPoints + 1), hold = rng.Next(n);
                double t = 0;
                var points = Enumerable.Range(0, n).Select(i => (i == 0 ? 0 : t += rng.Next(4) == 0 ? 0 : rng.NextDouble() * 2, pitch ? rng.NextDouble() * 96 - 48 : -96 * rng.NextDouble(), rng.NextDouble() * 2 - 1)).ToList();
                var e = DrawnEnvelope.From(points, hold, rng.Next(-1, hold), pitch);
                var back = Shape(e.ToString(), pitch);
                Assert.That(back.ToString(), Is.EqualTo(e.ToString()));
                Assert.That((back.Hold, back.Loop, back.Count), Is.EqualTo((e.Hold, e.Loop, e.Count)));
                for (double at = 0; at < e.Length; at += e.Length / 37 + 0.01) Assert.That(back.Value(at), Is.EqualTo(e.Value(at)).Within(1e-9));
            }
        }

        [TestCase("0,-96")]
        [TestCase("0,-96 0.5,3")]
        [TestCase("0,-96 0.5,0 0.4,-3")]
        [TestCase("0,-96 0.5,0,2")]
        [TestCase("0,-96 0.5,zero")]
        [TestCase("0,-96 0.5,0 1,-96 hold:7")]
        [TestCase("0,-96 0.5,0 1,-96 hold:1 loop:1")]
        [TestCase("0,-96 0.5,0 1,-96 hold:x")]
        public void AWrongTextSaysWhatIsWrongAndLoadsAsTheDefault(string text)
        {
            Assert.That(DrawnEnvelope.TryParse(text, false, out _, out string error), Is.False);
            Assert.That(error, Is.Not.Empty);
            Assert.That(DrawnEnvelope.Parse(text, false), Is.SameAs(DrawnEnvelope.OperatorDefault));
        }

        // ------------------------------------------------------------------ a note

        [Test]
        public void ANoteFollowsTheDrawnLevels()
        {
            var shape = Shape("0,-60 0.2,0 0.5,-30,-0.5 0.8,-6 1.1,-40 hold:3");
            var (e, _) = Make(shape.ToString());
            e.NoteOn(0, 60, 1f);
            var y = Render(e, 2.6, pos => { if (pos == 1500 * 64) e.NoteOff(0); });   // released at 2 s
            double top = LevelAt(y, 1.5) + 6;
            for (double at = 0.05; at < 0.78; at += 0.05)
                Assert.That(LevelAt(y, at), Is.EqualTo(top + shape.Value(at)).Within(0.6 + (Math.Abs(at - 0.2) < 0.02 || Math.Abs(at - 0.5) < 0.02 ? 2 : 0)), $"at {at:F2} s");
            Assert.That(LevelAt(y, 1.9), Is.EqualTo(top - 6).Within(0.05), "held");
            Assert.That(LevelAt(y, 2.15), Is.EqualTo(top - 23).Within(0.5), "half way down the release");
        }

        [Test]
        public void ANoteLetGoEarlyRunsOnFromWhereItIs()
        {
            var (e, _) = Make("0,-20 1,0 1.5,-80 hold:1");
            e.NoteOn(0, 60, 1f);
            var y = Render(e, 1.2, pos => { if (pos == 375 * 64) e.NoteOff(0); });   // at 0.5 s: -10 dB
            var (full, _) = Make("0,0 1,0 1.5,-80 hold:1");
            full.NoteOn(0, 60, 1f);
            double top = LevelAt(Render(full, 0.6), 0.4);
            Assert.That(LevelAt(y, 0.49), Is.EqualTo(top - 10.2).Within(0.4));
            Assert.That(LevelAt(y, 0.6), Is.EqualTo(top - 24).Within(0.6), "a fifth of the way from -10 to -80 dB");
        }

        [Test]
        public void TheLoopGoesRoundWhileTheKeyIsHeldAndEndsWithIt()
        {
            // 8 rounds a second between -30 and 0 dB.
            var (e, _) = Make("0,-30 0.0625,0 0.125,-30 0.3,-96 hold:2 loop:0");
            e.NoteOn(0, 72, 1f);
            var y = Render(e, 3, pos => { if (pos == 1500 * 64) e.NoteOff(0); });
            for (int k = 1; k < 15; k++)
                Assert.That(LevelAt(y, 0.0625 + 0.125 * k) - LevelAt(y, 0.125 * k), Is.GreaterThan(18), $"round {k}");
            Assert.That(LevelAt(y, 0.0625 + 0.125 * 12), Is.EqualTo(LevelAt(y, 0.0625)).Within(0.3), "every round as the first");
            Assert.That(LevelAt(y, 2.5), Is.LessThan(-100));
            Assert.That(e.ActiveVoices, Is.EqualTo(0));
        }

        [Test]
        public void TimeStretchesAndDepthScalesTheMovement()
        {
            var (e, v) = Make("0,0 0.5,-40 1,-40 hold:1");
            e.NoteOn(0, 60, 1f);
            var plain = Render(e, 0.6);
            double top = LevelAt(plain, 0.25) + 20;
            (e, _) = Make("0,0 0.5,-40 1,-40 hold:1", x => Set(x, P.O1Time, 200));
            e.NoteOn(0, 60, 1f);
            Assert.That(LevelAt(Render(e, 0.6), 0.5), Is.EqualTo(top - 20).Within(0.6), "twice as long");
            (e, _) = Make("0,0 0.5,-40 1,-40 hold:1", x => Set(x, P.O1Depth, 50));
            e.NoteOn(0, 60, 1f);
            Assert.That(LevelAt(Render(e, 0.7), 0.6), Is.EqualTo(top - 20).Within(0.3), "half as deep");
        }

        [Test]
        public void ThePitchFollowsItsDrawnEnvelope()
        {
            var v = new ParamValues(Params.Table);
            v.Set(P.PegEnv, 1);
            var e = new FmEngine(v);
            e.SetSampleRate(Rate);
            e.SetDrawn(Pitch, Shape("0,12 0.5,-12 1,0 hold:1", true));
            e.NoteOn(0, 69, 1f);
            var y = Render(e, 1.5);
            int up = 0;
            for (int i = Rate; i < y.Length - 1; i++) if (y[i] <= 0 && y[i + 1] > 0) up++;
            Assert.That(up / 0.5, Is.EqualTo(220).Within(3), "held an octave down");
        }

        [Test]
        public void RateScalingMakesHighNotesFaster()
        {
            double Down(int note)
            {
                var (e, _) = Make("0,0 0.8,-80 1,-96 hold:1", x => x.Set(P.O1RateSc, 7));
                e.NoteOn(0, note, 1f);
                var y = Render(e, 0.6);
                return LevelAt(y, 0.05) - LevelAt(y, 0.15);
            }
            Assert.That(Down(60), Is.EqualTo(10).Within(0.7), "as drawn at middle C");
            Assert.That(Down(84), Is.EqualTo(10 * Math.Pow(2, (SixOp.ScaleRate(84, 7) - SixOp.ScaleRate(60, 7)) / 4.0)).Within(2.5));
        }

        // ------------------------------------------------------------------ no clicks, no stuck notes, no garbage

        /// <summary>The largest second difference of a low sine, against what the sine itself has at its peak level: near 1 without a click.</summary>
        static double Roughness(float[] y, double hz)
        {
            double worst = 0, peak = 0;
            for (int i = 0; i < y.Length; i++) peak = Math.Max(peak, Math.Abs(y[i]));
            for (int i = 2; i < y.Length; i++) worst = Math.Max(worst, Math.Abs(y[i] - 2.0 * y[i - 1] + y[i - 2]));
            double w = 2 * Math.PI * hz / Rate;
            return worst / (peak * w * w);
        }

        [Test]
        public void AnEnvelopeThatEndsAboveSilenceLetsTheNoteGoWithoutAClick()
        {
            foreach (string shape in new[] { "0,0 0.1,-3 0.3,-6 hold:1", "0,0 0.1,0 hold:1", "0,0 0.1,-10 0.2,0 hold:0" })
            {
                var (e, _) = Make(shape);
                e.NoteOn(0, 81, 1f);
                var y = Render(e, 1.5, pos => { if (pos == 375 * 64) e.NoteOff(0); });
                Assert.That(e.ActiveVoices, Is.EqualTo(0), shape + ": the voice ends");
                Assert.That(Roughness(y[(Rate / 4)..], 880), Is.LessThan(3), shape + ": no click");
            }
        }

        [Test]
        public void EditingAndSwitchingWhileANoteSoundsDoesNotClick()
        {
            var (e, v) = Make("0,-3 0.1,-3 0.4,-96 hold:1");
            e.NoteOn(0, 81, 1f);
            Render(e, 0.5);
            var shapes = new[] { Shape("0,-3 0.1,-20 0.4,-96 hold:1"), Shape("0,-3 0.1,0 0.4,-96 hold:1"), Shape("0,-12 0.1,-12 0.4,-96 hold:1") };
            var y = Render(e, 2, pos =>
            {
                int step = pos / 64;
                if (step % 150 == 0) e.SetDrawn(0, shapes[step / 150 % 3]);
                if (step % 400 == 399) v.Set(P.O1Env, step / 400 % 2);
                if (step % 500 == 250) Set(v, P.O1Depth, step / 500 % 2 == 0 ? 150 : 100);
            });
            Assert.That(Measure.Peak(y, 0, y.Length), Is.GreaterThan(0.01));
            Assert.That(Roughness(y, 880), Is.LessThan(6));
        }

        [Test]
        public void DrawnEnvelopesAllocateNothingAlsoWhileTheyAreEdited()
        {
            var v = new ParamValues(Params.Table);
            for (int i = 0; i < FmEngine.Envelopes; i++) v.Set(FmEngine.EnvelopeParam(i), 1);
            for (int op = 0; op < 6; op++) v.Set(FmEngine.OpParam(op, P.O1Level - P.O1On), 80);
            var e = new FmEngine(v);
            e.SetSampleRate(Rate);
            var a = Shape("0,-30 0.02,0,0.4 0.05,-30,-0.4 0.3,-96 hold:2 loop:0");
            var b = Shape("0,-60 0.1,0 0.5,-96 hold:1");
            float[] l = new float[256], r = new float[256];
            void Play(int blocks)
            {
                for (int k = 0; k < blocks; k++)
                {
                    if (k % 20 == 0) e.NoteOn(k, 40 + k % 40, 0.8f);
                    if (k % 20 == 12) e.NoteOff(k - 12);
                    if (k % 7 == 0) e.SetDrawn(k % 6, k % 2 == 0 ? a : b);
                    e.Process(l, r, 256);
                }
            }
            Play(200);
            long before = GC.GetAllocatedBytesForCurrentThread();
            Play(400);
            Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.EqualTo(0));
        }

        [Test]
        public void SixteenVoicesWithEveryEnvelopeDrawnRunFasterThanRealTime()
        {
            Throughput.Guard("Neo FM6: 16 voices × 6 operators, every envelope drawn, Clean 2×", Throughput.Floor(x64: 7, arm64: 6.2), 2, Rate, FmEngine.MaxBlock, () =>
            {
                var v = new ParamValues(Params.Table);
                v.Set(P.Polyphony, 16);
                for (int i = 0; i < FmEngine.Envelopes; i++) v.Set(FmEngine.EnvelopeParam(i), 1);
                for (int op = 0; op < 6; op++) v.Set(FmEngine.OpParam(op, P.O1Level - P.O1On), 80);
                var e = new FmEngine(v);
                e.SetSampleRate(Rate);
                for (int op = 0; op < 6; op++) e.SetDrawn(op, Shape("0,-30 0.02,0,0.4 0.05,-30,-0.4 0.08,-10 0.12,-20 0.2,-5 0.3,-96 hold:5 loop:0"));
                for (int k = 0; k < 16; k++) e.NoteOn(k, 40 + 3 * k, 0.8f);
                Render(e, 0.1);
                float[] l = new float[FmEngine.MaxBlock], r = new float[FmEngine.MaxBlock];
                return Throughput.InBlocks(FmEngine.MaxBlock, (pos, n) => e.Process(l, r, n));
            }, Measure.Report);
        }

        // ------------------------------------------------------------------ from and to the classic envelope

        /// <summary>The largest difference (dB) between a classic envelope and its drawn copy, wherever the classic one is above -60 dB: held to its third level, then let go.</summary>
        static double Difference(int[] rates, int[] levels, int outLevel, int scale)
        {
            var classic = new SixOpEnvelope();
            classic.SetRate(Rate);
            classic.Start(rates, levels, outLevel, scale);
            var drawn = EnvelopeConversion.FromClassic(rates, levels, outLevel, scale);
            DrawnPosition place = new DrawnPosition(), before = place;   // before: a millisecond behind
            place.Start();
            before.Start();
            int behind = Rate / 1000 / 16;
            bool letGo = false;
            int letGoAt = 0;
            double Db(double level) => (level - outLevel - SixOpEnvelope.FullLevel) / SixOpEnvelope.PerDecibel;
            double worst = 0;
            const int Step = 16;
            int held = -1;
            for (int i = 0; i < 40 * Rate / Step && !classic.Done; i++)
            {
                double c = Db(classic.Next(Step));
                place.Move(drawn, Step / (double)Rate);
                if (i >= behind) before.Move(drawn, Step / (double)Rate);
                if (letGo && i == letGoAt + behind) before.Release(drawn);
                double d = place.Level(drawn);
                // The classic envelope moves in steps of 1/3 ms and starts each stage on one, so a fast stage can be a little late: the nearest within 1 ms counts.
                if (c > -60 && classic.Level > 1716) worst = Math.Max(worst, Math.Min(Math.Abs(c - d), Near(drawn, before, letGo, c)));
                if (classic.Stage == 3 && classic.KeyIsDown)
                {
                    if (held < 0) held = i;
                    if (i > held + Rate / 10 / Step) { classic.KeyDown(false); place.Release(drawn); letGo = true; letGoAt = i; }
                }
            }
            return worst;
        }

        /// <summary>How far <paramref name="level"/> is from the drawn envelope within a millisecond either side of the note's place.</summary>
        static double Near(DrawnEnvelope e, DrawnPosition before, bool letGo, double level)
        {
            if (letGo) before.Release(e);   // (a place a millisecond behind has the release still to come)
            double best = double.MaxValue, last = before.Level(e);
            for (int k = 0; k < 20; k++)
            {
                before.Move(e, 0.0001);
                double now = before.Level(e);
                best = Math.Min(best, level >= Math.Min(last, now) && level <= Math.Max(last, now) ? 0 : Math.Min(Math.Abs(level - last), Math.Abs(level - now)));
                last = now;
            }
            return best;
        }

        [Test]
        public void AClassicEnvelopeTurnedIntoADrawnOneFollowsIt()
        {
            var rng = new Random(17);
            double worst = 0, worstPreset = 0;
            var failed = new List<string>();
            void Check(string name, int[] r, int[] l, int outLevel, int scale, ref double most)
            {
                double d = Difference(r, l, outLevel, scale);
                most = Math.Max(most, d);
                if (d > 1.5) failed.Add($"{name}: {d:F1} dB, rates {string.Join(" ", r)}, levels {string.Join(" ", l)}, output {outLevel}, scaling {scale}");
            }
            foreach (var (name, v) in Fm6WavesPack.Presets())
                for (int op = 0; op < 6; op++)
                {
                    int At(int p) => v[FmEngine.OpParam(op, p - P.O1On)];
                    if (At(P.O1On) == 0 || At(P.O1Level) == 0) continue;
                    int outLevel = SixOp.OutLevel(At(P.O1Level), 60, 100, At(P.O1Break), At(P.O1LDepth), At(P.O1RDepth), At(P.O1LCurve), At(P.O1RCurve), At(P.O1VelSens));
                    Check($"{name}, operator {op + 1}", Enumerable.Range(0, 4).Select(i => At(P.O1R1 + i)).ToArray(), Enumerable.Range(0, 4).Select(i => At(P.O1L1 + i)).ToArray(), outLevel, SixOp.ScaleRate(60, At(P.O1RateSc)), ref worstPreset);
                }
            for (int trial = 0; trial < 300; trial++)
                Check("random", Enumerable.Range(0, 4).Select(_ => rng.Next(25, 100)).ToArray(), Enumerable.Range(0, 4).Select(_ => rng.Next(5) == 0 ? 0 : rng.Next(20, 100)).ToArray(),
                    SixOp.OutLevel(rng.Next(60, 100), 60, 100, 39, 0, 0, 0, 0, 0), SixOp.ScaleRate(60, rng.Next(0, 8)), ref worst);
            Measure.Report($"Neo FM6, a classic envelope as a drawn one: within {worstPreset:F2} dB in the factory presets, {worst:F2} dB in 300 random ones (above -60 dB)");
            Assert.That(failed, Is.Empty, string.Join("\n", failed.Take(12)) + $"\n({failed.Count} in all)");
        }

        [Test]
        public void ADrawnEnvelopeSimplifiedKeepsItsPeakHoldAndTimes()
        {
            var e = Shape("0,-96 0.05,0 0.3,-12,-0.3 0.6,-15 1.2,-24 2,-96 hold:4 loop:1");
            int outLevel = SixOp.OutLevel(99, 60, 100, 39, 0, 0, 0, 0, 0);
            var (r, l) = EnvelopeConversion.ToClassic(e, false, 1, 1, outLevel, 0);
            double Db(int level) => (((SixOp.ScaleOutLevel(level) >> 1) << 6) - 4032) / SixOpEnvelope.PerDecibel;
            Assert.That(l[0], Is.EqualTo(99));
            Assert.That(Db(l[1]), Is.EqualTo(-12).Within(0.8), "the point that says most");
            Assert.That(Db(l[2]), Is.EqualTo(-24).Within(0.8), "the hold level");
            Assert.That(l[3], Is.EqualTo(0));
            double[] want = { 0.05, 0.25, 0.9, 0.8 };
            for (int i = 0; i < 4; i++) Assert.That(SixOpEnvelope.StageSeconds(i, r, l, outLevel, 0), Is.EqualTo(want[i]).Within(want[i] * 0.15), $"stage {i + 1}");
        }

        [Test]
        public void ThePitchEnvelopeConvertsBothWays()
        {
            int[] r = { 60, 40, 70, 50 }, l = { 70, 40, 50, 50 };
            var e = EnvelopeConversion.FromClassicPitch(r, l);
            Assert.That(e.Level(e.Hold), Is.EqualTo(0).Within(1e-6));
            for (int i = 0; i < 3; i++) Assert.That(e.Level(i + 1), Is.EqualTo(12 * SixOp.PitchLevelOctaves(l[i])).Within(0.002));
            Assert.That(e.Time(3), Is.EqualTo(Enumerable.Range(0, 3).Sum(i => SixOpPitchEnvelope.StageSeconds(i, r, l))).Within(1e-3));
            var (r2, l2) = EnvelopeConversion.ToClassic(e, true, 1, 1, 0, 0);
            Assert.That(l2, Is.EqualTo(l));
            Assert.That(r2[..3], Is.EqualTo(r[..3]).Within(1));
            var still = EnvelopeConversion.FromClassicPitch(new[] { 99, 99, 99, 99 }, new[] { 50, 50, 50, 50 });
            Assert.That(still.Points().All(p => p.Level == 0) && still.Length > 0, Is.True, "nothing moves, and there is room to draw");
        }

        [Test]
        public void ABankVoiceSwitchesDrawnEnvelopesOff()
        {
            var set = Sysex.ToParams(Sysex.InitVoice()).ToDictionary(x => x.Param, x => x.Value);
            for (int i = 0; i < FmEngine.Envelopes; i++) Assert.That(set[FmEngine.EnvelopeParam(i)], Is.EqualTo(0));
        }

        [Test]
        public void OlderSongsLoadWithClassicEnvelopes()
        {
            Assert.That(Fm6Migrations.Chain.Current, Is.EqualTo(3));
            foreach (int version in new[] { 1, 2 })
            {
                var saved = Fm6Migrations.Version1.Select(k => Params.Table.First(p => p.Id == k).Default).ToArray();
                saved[Array.IndexOf(Fm6Migrations.Version1, "O3R2")] = 41;
                var now = Fm6Migrations.Chain.MigrateGlobals(version, saved);
                Assert.That(now.Length, Is.EqualTo(Params.Table.Length));
                for (int i = 0; i < now.Length; i++) Assert.That(now[i], Is.EqualTo(i == P.O3R2 ? 41 : Params.Table[i].Default), Params.Table[i].Id);
            }
        }
    }
}
