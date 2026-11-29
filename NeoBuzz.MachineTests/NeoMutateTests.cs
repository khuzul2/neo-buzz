using System.Xml.Linq;
using NeoBuzz.Dsp;
using NeoBuzz.Mutate;
using NeoBuzz.TestSupport;

namespace NeoBuzz.MachineTests
{
    /// <summary>Neo Mutate (docs/specs/neo-mutate.md): headless unit tests for every gate in issue #204.</summary>
    [TestFixture]
    public class NeoMutateTests
    {
        const int Rate = 48000;

        readonly record struct Rec(long Sample, byte Kind, int Channel, int Note, int Vel);

        static void Set(ParamValues v, int p, double value) => v.Set(p, Params.Table[p].Raw(value));

        /// <summary>The defaults, with the test's settings; steps of 1/16 at the song's tempo.</summary>
        static ParamValues Values(Action<ParamValues> setup = null)
        {
            var v = new ParamValues(Params.Table);
            setup?.Invoke(v);
            return v;
        }

        static MutateEngine Make(ParamValues v)
        {
            var e = new MutateEngine(v);
            e.SetSampleRate(Rate);
            return e;
        }

        /// <summary>Runs the engine over <paramref name="total"/> samples in blocks; the hook can stop, jump or change the tempo.</summary>
        static List<Rec> Run(MutateEngine e, double bpm, int blockSize, int total, double startBeat = 0,
            Func<int, double, (bool Playing, double? JumpBeat, double? NewBpm)> hook = null, Action<int> atBlock = null)
        {
            var log = new List<Rec>();
            double beat = startBeat, curBpm = bpm;
            for (int pos = 0; pos < total; pos += blockSize)
            {
                int n = Math.Min(blockSize, total - pos);
                bool playing = true;
                if (hook != null)
                {
                    var (p, jb, nb) = hook(pos, beat);
                    playing = p;
                    if (jb.HasValue) beat = jb.Value;
                    if (nb.HasValue) curBpm = nb.Value;
                }
                atBlock?.Invoke(pos);
                double spb = Rate * 60.0 / curBpm;
                e.Process(new MutateBlock { Samples = n, Playing = playing, Beat = beat, SamplesPerBeat = spb });
                for (int i = 0; i < e.OutCount; i++)
                {
                    var ev = e.Out[i];
                    log.Add(new Rec(pos + ev.Offset, ev.Kind, ev.Channel, ev.Data1, ev.Data2));
                }
                if (playing) beat += n / spb;
            }
            return log;
        }

        static List<Rec> Ons(List<Rec> log) => log.Where(r => r.Kind == 0).ToList();

        /// <summary>The note and velocity played at each step, or (-1, -1) for a rest; steps of <paramref name="stepSamples"/> (120 BPM, 1/16: 6000).</summary>
        static (int Note, int Vel)[] BySteps(List<Rec> log, int steps, double stepSamples = 6000)
        {
            var seq = new (int, int)[steps];
            for (int i = 0; i < steps; i++) seq[i] = (-1, -1);
            foreach (var r in Ons(log))
            {
                int k = (int)Math.Round(r.Sample / stepSamples);
                if (k >= 0 && k < steps) seq[k] = (r.Note, r.Vel);
            }
            return seq;
        }

        // ---------------------------------------------------------------------------------------------------------------- the lock gate

        [TestCase(2, 2)]
        [TestCase(7, 1)]
        [TestCase(16, 1)]
        [TestCase(7, 5)]
        [TestCase(16, 9)]
        public void ChangeZeroRepeatsEveryLoopSteps(int loop, int seed)
        {
            var v = Values(x => { Set(x, P.Loop, loop); Set(x, P.Change, 0); Set(x, P.Density, 70); Set(x, P.Seed, seed); Set(x, P.Accent, 60); });
            int steps = loop * 12;
            var seq = BySteps(Run(Make(v), 120, 512, steps * 6000), steps);
            Assert.That(seq.Count(s => s.Note >= 0), Is.GreaterThan(0), "something plays");
            for (int t = 0; t + loop < steps; t++)
                Assert.That(seq[t + loop], Is.EqualTo(seq[t]), $"step {t} and step {t + loop} (loop {loop})");
        }

        [TestCase(2, 1)]
        [TestCase(7, 1)]
        [TestCase(16, 1)]
        [TestCase(7, 5)]
        [TestCase(16, 9)]
        public void ChangeHundredRepeatsEveryTwiceLoopWithTheBitsInverted(int loop, int seed)
        {
            var v = Values(x => { Set(x, P.Loop, loop); Set(x, P.Change, 100); Set(x, P.Density, 70); Set(x, P.Seed, seed); Set(x, P.Accent, 60); });
            int steps = loop * 12;
            var seq = BySteps(Run(Make(v), 120, 512, steps * 6000), steps);
            for (int t = 0; t + 2 * loop < steps; t++)
                Assert.That(seq[t + 2 * loop], Is.EqualTo(seq[t]), $"step {t} and step {t + 2 * loop} (loop {loop})");
            int different = 0;
            for (int t = 0; t + loop < steps; t++) if (seq[t + loop] != seq[t]) different++;
            Assert.That(different, Is.GreaterThan(0), "the second pass is the first with its bits inverted: not the same notes");
        }

        [Test]
        public void LockFreezesTheLoopWhateverChangeSays()
        {
            var v = Values(x => { Set(x, P.Loop, 8); Set(x, P.Change, 100); Set(x, P.Lock, 1); Set(x, P.Density, 70); });
            var seq = BySteps(Run(Make(v), 120, 512, 96 * 6000), 96);
            for (int t = 0; t + 8 < 96; t++) Assert.That(seq[t + 8], Is.EqualTo(seq[t]), $"step {t}");
        }

        [Test]
        public void ChangeInBetweenMutatesSlowly()
        {
            var v = Values(x => { Set(x, P.Loop, 16); Set(x, P.Change, 3); Set(x, P.Density, 100); });
            var seq = BySteps(Run(Make(v), 120, 512, 640 * 6000), 640);
            int same = 0, total = 0;
            for (int t = 0; t + 16 < 640; t++) { total++; if (seq[t + 16] == seq[t]) same++; }
            Assert.That(same, Is.GreaterThan(total / 2), "at 3 % most notes come round the same");
            Assert.That(same, Is.LessThan(total), "but some changed");
        }

        // ---------------------------------------------------------------------------------------------------------------- timing

        static readonly double[] Feels = { 1.0, 1.5, 2.0 / 3.0, 4.0 / 5.0 };

        [Test]
        public void StepsLandOnTheRightSample([Values(90, 120, 174)] double bpm, [Values(0, 1, 2, 3)] int feel, [Values(5, 7)] int rate, [Values(64, 512)] int block)
        {
            var v = Values(x => { Set(x, P.Rate, rate); Set(x, P.Feel, feel); Set(x, P.Density, 100); Set(x, P.Gate, 50); });
            double spb = Rate * 60.0 / bpm;
            double stepBeats = TempoSync.Beats(MutateEngine.RateBeats[rate], feel);
            int steps = 40;
            var log = Run(Make(v), bpm, block, (int)(steps * stepBeats * spb) + 4000);
            var ons = Ons(log);
            Assert.That(ons.Count, Is.GreaterThanOrEqualTo(steps), "every step plays at Density 100");
            for (int k = 0; k < steps; k++)
                Assert.That(ons[k].Sample, Is.EqualTo(Math.Round(k * stepBeats * spb)).Within(1), $"step {k}");
            // The note off is at 50 % of the step.
            var offs = log.Where(r => r.Kind == 1).ToList();
            for (int k = 0; k < steps - 1; k++)
                Assert.That(offs[k].Sample, Is.EqualTo(Math.Round((k + 0.5) * stepBeats * spb)).Within(1), $"off {k}");
        }

        [Test]
        public void FreeTimeStepsLandOnTheMillisecondValue([Values(90, 174)] double bpm, [Values(20, 125, 333)] int ms)
        {
            var v = Values(x => { Set(x, P.Sync, 1); Set(x, P.FreeMs, ms); Set(x, P.Density, 100); });
            int steps = 30;
            var ons = Ons(Run(Make(v), bpm, 256, (int)(steps * ms * 48.0) + 4000));
            for (int k = 0; k < steps; k++)
                Assert.That(ons[k].Sample, Is.EqualTo(Math.Round(k * ms * 48.0)).Within(1), $"step {k} at {ms} ms, {bpm} BPM");
        }

        [Test]
        public void StepsDoNotDependOnTheBlockSize()
        {
            Func<int, List<Rec>> run = block => Run(Make(Values(x => { Set(x, P.Density, 80); Set(x, P.Change, 30); })), 123, block, 200000);
            var a = run(64);
            foreach (int block in new[] { 100, 512, 4096 })
                Assert.That(run(block), Is.EqualTo(a), $"block {block}");
        }

        [Test]
        public void StartingMidSongPlaysOnTheGrid()
        {
            var v = Values(x => { Set(x, P.Density, 100); });
            var ons = Ons(Run(Make(v), 120, 256, 30000, startBeat: 1.1));
            // 1/16 = 0.25 beat = 6000 samples: the first step at or after beat 1.1 is beat 1.25, 0.15 beat = 3600 samples in.
            Assert.That(ons[0].Sample, Is.EqualTo(3600).Within(1));
            Assert.That(ons[1].Sample, Is.EqualTo(9600).Within(1));
        }

        // ---------------------------------------------------------------------------------------------------------------- scale

        [Test]
        public void EveryNoteIsInTheScaleAndInsideTheRange()
        {
            int checkedNotes = 0;
            for (int scale = 0; scale < NoteScale.Names.Length; scale++)
                foreach (int key in new[] { 0, 3, 9, 11 })
                    for (int range = 1; range <= 4; range++)
                        foreach (int octave in new[] { -3, 0, 3 })
                        {
                            var v = Values(x =>
                            {
                                Set(x, P.Scale, scale); Set(x, P.Key, key); Set(x, P.Range, range); Set(x, P.Octave, octave);
                                Set(x, P.Density, 100); Set(x, P.Change, 50); Set(x, P.Loop, 16); Set(x, P.Rate, 9); Set(x, P.Seed, 1 + scale * 7 + key);
                            });
                            var ons = Ons(Run(Make(v), 300, 512, 300 * 9600));
                            int low = 48 + 12 * octave + key, mask = NoteScale.Mask(key, scale);
                            foreach (var o in ons)
                            {
                                Assert.That(mask >> (o.Note % 12) & 1, Is.EqualTo(1), $"scale {scale} key {key}: note {o.Note} is not in it");
                                Assert.That(o.Note, Is.InRange(Math.Max(0, low), Math.Min(127, low + 12 * range - 1)), $"scale {scale} key {key} range {range} octave {octave}");
                                checkedNotes++;
                            }
                        }
            Assert.That(checkedNotes, Is.GreaterThan(10000));
            Measure.Report($"Neo Mutate scale gate: {checkedNotes} notes, all in the scale and inside Range");
        }

        [Test]
        public void TenThousandStepsOfEveryScaleStayInTheScale()
        {
            for (int scale = 0; scale < NoteScale.Names.Length; scale++)
            {
                var v = Values(x => { Set(x, P.Scale, scale); Set(x, P.Key, 7); Set(x, P.Range, 3); Set(x, P.Density, 100); Set(x, P.Change, 50); Set(x, P.Loop, 16); });
                var ons = Ons(Run(Make(v), 120, 4096, 10000 * 6000));
                Assert.That(ons.Count, Is.EqualTo(10000), $"scale {scale}");
                int mask = NoteScale.Mask(7, scale);
                Assert.That(ons.All(o => (mask >> (o.Note % 12) & 1) == 1 && o.Note >= 55 && o.Note < 55 + 36), Is.True, $"scale {scale}");
            }
        }

        [Test]
        public void ThePitchSpreadsOverTheWholeRange()
        {
            var v = Values(x => { Set(x, P.Scale, 1); Set(x, P.Key, 0); Set(x, P.Range, 2); Set(x, P.Density, 100); Set(x, P.Change, 50); Set(x, P.Loop, 16); });
            var notes = Ons(Run(Make(v), 120, 4096, 4000 * 6000)).Select(o => o.Note).Distinct().OrderBy(n => n).ToList();
            Assert.That(notes.Min(), Is.EqualTo(48));
            Assert.That(notes.Max(), Is.EqualTo(71));
            Assert.That(notes.Count, Is.EqualTo(14), "two octaves of seven notes");
        }

        // ---------------------------------------------------------------------------------------------------------------- density

        [Test]
        public void DensityZeroPlaysNothingAndHundredPlaysEveryStep()
        {
            var v0 = Values(x => { Set(x, P.Density, 0); Set(x, P.Change, 50); });
            Assert.That(Run(Make(v0), 120, 512, 10000 * 6000), Is.Empty, "0 % is silent");
            var v100 = Values(x => { Set(x, P.Density, 100); Set(x, P.Change, 50); });
            var log = Run(Make(v100), 120, 512, 10000 * 6000);
            Assert.That(Ons(log).Count, Is.EqualTo(10000), "100 % plays every step");
        }

        [TestCase(50, 4000, 6000)]
        [TestCase(25, 2000, 3000)]
        [TestCase(80, 7000, 9000)]
        public void DensityPlaysItsShareOfTheSteps(int density, int low, int high)
        {
            var v = Values(x => { Set(x, P.Density, density); Set(x, P.Change, 50); Set(x, P.Loop, 16); });
            int played = Ons(Run(Make(v), 120, 512, 10000 * 6000)).Count;
            Measure.Report($"Neo Mutate density {density} %: {played} of 10000 steps played");
            Assert.That(played, Is.InRange(low, high));
        }

        [Test]
        public void AccentZeroPlaysEveryNoteAtVelocityAndAccentLowersSome()
        {
            var v = Values(x => { Set(x, P.Density, 100); Set(x, P.Accent, 0); Set(x, P.Velocity, 90); Set(x, P.Change, 50); });
            Assert.That(Ons(Run(Make(v), 120, 512, 2000 * 6000)).All(o => o.Vel == 90), Is.True);
            var a = Values(x => { Set(x, P.Density, 100); Set(x, P.Accent, 100); Set(x, P.Velocity, 127); Set(x, P.Change, 50); });
            var vels = Ons(Run(Make(a), 120, 512, 2000 * 6000)).Select(o => o.Vel).ToList();
            Assert.That(vels.Max(), Is.GreaterThan(120));
            Assert.That(vels.Min(), Is.LessThan(20));
            Assert.That(vels.All(x => x >= 1 && x <= 127), Is.True);
        }

        // ---------------------------------------------------------------------------------------------------------------- determinism

        [Test]
        public void TheSameSongRenderedTwiceGivesTheSameNotes()
        {
            Func<List<Rec>> run = () => Run(Make(Values(x => { Set(x, P.Density, 75); Set(x, P.Change, 40); Set(x, P.Seed, 77); Set(x, P.Accent, 50); })), 120, 256, 80 * 6000);
            var a = run();
            Assert.That(a.Count, Is.GreaterThan(50));
            Assert.That(run(), Is.EqualTo(a));
            // and a second play of the same engine after the transport stopped
            var e = Make(Values(x => { Set(x, P.Density, 75); Set(x, P.Change, 40); Set(x, P.Seed, 77); Set(x, P.Accent, 50); }));
            var first = Run(e, 120, 256, 80 * 6000);
            Run(e, 120, 256, 6000, hook: (pos, beat) => (false, null, null));
            Assert.That(Run(e, 120, 256, 80 * 6000), Is.EqualTo(first), "every start loads the stored loop");
            Assert.That(first, Is.EqualTo(a));
        }

        [Test]
        public void ASeedsLoopSurvivesASaveAndReload()
        {
            Action<ParamValues> setup = x => { Set(x, P.Density, 75); Set(x, P.Change, 40); Set(x, P.Seed, 321); };
            var e = Make(Values(setup));
            var a = Run(e, 120, 256, 120 * 6000);
            var saved = e.Stored;
            Assert.That(saved.Seed, Is.EqualTo(321));
            // a new machine opening the song: its parameters, then the saved loop
            var reloaded = Make(Values(setup));
            reloaded.LoadStored(new MutateStored { Seed = saved.Seed, Register = saved.Register, Rng = saved.Rng });
            Assert.That(Run(reloaded, 120, 256, 120 * 6000), Is.EqualTo(a));
            // a different seed is a different melody
            var other = Run(Make(Values(x => { setup(x); Set(x, P.Seed, 322); })), 120, 256, 120 * 6000);
            Assert.That(other.Select(r => r.Note), Is.Not.EqualTo(a.Select(r => r.Note)));
        }

        [Test]
        public void AKeptLoopSurvivesASaveAndReloadWhateverTheSeedParameterSaysFirst()
        {
            Action<ParamValues> setup = x => { Set(x, P.Density, 75); Set(x, P.Change, 40); Set(x, P.Seed, 5); };
            var v = Values(setup);
            var e = Make(v);
            bool pressed = false;
            // play 40 steps, press Keep (the 0 -> 1 edge) in the middle, release it
            Run(e, 120, 256, 40 * 6000, atBlock: pos =>
            {
                if (pos >= 20 * 6000 && !pressed) { pressed = true; v.Set(P.Keep, 1); }
                if (pos >= 21 * 6000) v.Set(P.Keep, 0);
            });
            var kept = e.Stored;
            var fresh = Make(Values(setup)).Stored;
            Assert.That(kept.Seed, Is.EqualTo(5));
            Assert.That(kept.Register != fresh.Register || kept.Rng != fresh.Rng, Is.True, "Keep stored the drifted loop, not the seed's");
            var a = Run(e, 120, 256, 60 * 6000);
            var reloaded = Make(Values(setup));
            reloaded.LoadStored(kept);
            Assert.That(Run(reloaded, 120, 256, 60 * 6000), Is.EqualTo(a));
            // the Seed parameter arriving after the saved loop does not replace it
            var late = Make(Values(x => { Set(x, P.Density, 75); Set(x, P.Change, 40); }));
            late.LoadStored(kept);
            Run(late, 120, 256, 6000);
            Assert.That(late.Stored.Register, Is.EqualTo(kept.Register));
        }

        [Test]
        public void ChangingTheSeedParameterStartsANewLoop()
        {
            var v = Values(x => Set(x, P.Seed, 1));
            var e = Make(v);
            Run(e, 120, 256, 6000);
            var one = e.Stored;
            Set(v, P.Seed, 2);
            Run(e, 120, 256, 6000);
            var two = e.Stored;
            Assert.That(two.Seed, Is.EqualTo(2));
            Assert.That(two.Register != one.Register || two.Rng != one.Rng, Is.True);
            MutateEngine.Generate(2, out int r, out ulong g);
            Assert.That((two.Register, two.Rng), Is.EqualTo((r, g)));
        }

        [Test]
        public void TheGeneratorsStatePinsTheRandomNumbers()
        {
            // The loop a Seed makes is part of every saved song's sound: pinned, so that it is the same on every platform and in every version.
            MutateEngine.Generate(1, out int r1, out ulong g1);
            MutateEngine.Generate(9999, out int r2, out ulong g2);
            Measure.Report($"Neo Mutate seed 1: register {r1:X4}, state {g1:X16}; seed 9999: register {r2:X4}, state {g2:X16}");
            Assert.That(Pinned, Is.EqualTo($"{r1:X4} {g1:X16} {r2:X4} {g2:X16}"));
        }

        const string Pinned = "7585 8674BBC2735955AF 28A3 2CC03AA45CF638EE";

        // ---------------------------------------------------------------------------------------------------------------- triggers

        /// <summary>The register after one more step with the trigger pressed (Change 0, so the turn alone rotates it).</summary>
        static int Rot(int reg, int loop)
        {
            int mask = (1 << loop) - 1;
            int outBit = reg >> (loop - 1) & 1;
            return (reg & ~mask & 0xFFFF) | (((reg << 1) | outBit) & mask);
        }

        /// <summary>Starts an engine at Change 0 and runs <paramref name="steps"/> steps.</summary>
        static (MutateEngine E, ParamValues V, double Beat) Started(int loop, int steps, Action<ParamValues> more = null)
        {
            var v = Values(x => { Set(x, P.Loop, loop); Set(x, P.Change, 0); Set(x, P.Density, 100); more?.Invoke(x); });
            var e = Make(v);
            double beat = 0;
            for (int s = 0; s < steps; s++) { Block(e, ref beat); }
            return (e, v, beat);
        }

        /// <summary>One block of exactly one step (6000 samples at 120 BPM, 1/16), the step at its first sample.</summary>
        static void Block(MutateEngine e, ref double beat)
        {
            e.Process(new MutateBlock { Samples = 6000, Playing = true, Beat = beat, SamplesPerBeat = 24000 });
            beat += 0.25;
        }

        static int Pop(int x) => System.Numerics.BitOperations.PopCount((uint)x);

        [Test]
        public void MutateFlipsAtLeastOneBitAndLeavesTheLoopLength()
        {
            for (int loop = 2; loop <= 16; loop++)
            {
                var (e, v, beat) = Started(loop, 4);
                int mask = (1 << loop) - 1;
                int before = e.Register;
                Assert.That(e.Loop, Is.EqualTo(loop));
                v.Set(P.Mutate, 1);
                Block(e, ref beat);
                int after = e.Register;
                int flipped = after ^ Rot(before, loop);
                Assert.That(Pop(flipped), Is.InRange(1, Math.Min(3, loop)), $"loop {loop}: bits changed");
                Assert.That(flipped & ~mask, Is.EqualTo(0), "no bit outside the loop moved");
                Assert.That(e.Loop, Is.EqualTo(loop), "the length is the same");
            }
        }

        [Test]
        public void ATriggerHeldOnActsOnce()
        {
            var (e, v, beat) = Started(16, 4);
            v.Set(P.Mutate, 1);
            Block(e, ref beat);
            int r = e.Register;
            for (int i = 0; i < 6; i++)
            {
                Block(e, ref beat);
                int next = e.Register;
                Assert.That(next, Is.EqualTo(Rot(r, 16)), $"step {i}: only the turn");
                r = next;
            }
        }

        [Test]
        public void APressAndReleaseBetweenTwoBlocksStillActs()
        {
            var (e, v, beat) = Started(16, 4);
            int before = e.Register;
            v.Set(P.Mutate, 1);
            v.Set(P.Mutate, 0);
            Block(e, ref beat);
            Assert.That(e.Register, Is.Not.EqualTo(Rot(before, 16)));
        }

        [Test]
        public void ResetRestoresTheStoredRegister()
        {
            var (e, v, beat) = Started(16, 3, x => Set(x, P.Seed, 12));
            var stored = e.Stored;
            for (int i = 0; i < 3; i++) { v.Set(P.Mutate, 1); Block(e, ref beat); v.Set(P.Mutate, 0); Block(e, ref beat); }
            Assert.That(e.Register, Is.Not.EqualTo(Rot(stored.Register, 16)));
            v.Set(P.Reset, 1);
            Block(e, ref beat);
            Assert.That(e.Register, Is.EqualTo(Rot(stored.Register, 16)), "the stored register, turned once");
        }

        [Test]
        public void ResetStillWorksWhileLocked()
        {
            var (e, v, beat) = Started(16, 3, x => Set(x, P.Seed, 12));
            var stored = e.Stored;
            v.Set(P.Mutate, 1);
            Block(e, ref beat);
            v.Set(P.Mutate, 0);
            v.Set(P.Lock, 1);
            v.Set(P.Reset, 1);
            Block(e, ref beat);
            Assert.That(e.Register, Is.EqualTo(Rot(stored.Register, 16)));
        }

        [Test]
        public void WriteOneAndWriteZeroForceTheNextBitIn()
        {
            var (e, v, beat) = Started(8, 4, x => Set(x, P.Seed, 3));
            v.Set(P.Write1, 1);
            Block(e, ref beat);
            Assert.That(e.Register & 1, Is.EqualTo(1));
            v.Set(P.Write1, 0);
            v.Set(P.Write0, 1);
            Block(e, ref beat);
            Assert.That(e.Register & 1, Is.EqualTo(0));
            // both together: Write 1 wins
            v.Set(P.Write0, 0);
            v.Set(P.Write1, 1);
            v.Set(P.Write0, 1);
            Block(e, ref beat);
            Assert.That(e.Register & 1, Is.EqualTo(1));
        }

        [Test]
        public void LockFreezesMutateAndWriteButNotTheTurn()
        {
            var (e, v, beat) = Started(16, 4, x => Set(x, P.Lock, 1));
            int r = e.Register;
            v.Set(P.Mutate, 1);
            v.Set(P.Write1, 1);
            Block(e, ref beat);
            Assert.That(e.Register, Is.EqualTo(Rot(r, 16)));
            v.Set(P.Mutate, 0); v.Set(P.Write1, 0);
            v.Set(P.Lock, 0);
            Block(e, ref beat);
            Assert.That(e.Register, Is.EqualTo(Rot(Rot(r, 16), 16)), "the presses made while locked are gone, not kept for later");
        }

        [Test]
        public void KeepStoresTheLoopAsItIsNowAndResetReturnsToIt()
        {
            var (e, v, beat) = Started(16, 3, x => Set(x, P.Seed, 12));
            v.Set(P.Mutate, 1);
            Block(e, ref beat);
            v.Set(P.Mutate, 0);
            int now = e.Register;
            var workingRng = e.Working.Rng;
            v.Set(P.Keep, 1);
            Block(e, ref beat);
            v.Set(P.Keep, 0);
            var kept = e.Stored;
            Assert.That(kept.Register, Is.EqualTo(now), "the register as it was when Keep acted");
            Assert.That(kept.Seed, Is.EqualTo(12));
            Assert.That(kept.Rng, Is.EqualTo(workingRng), "and the generator's state");
            for (int i = 0; i < 3; i++) { v.Set(P.Mutate, 1); Block(e, ref beat); v.Set(P.Mutate, 0); Block(e, ref beat); }
            v.Set(P.Reset, 1);
            Block(e, ref beat);
            Assert.That(e.Register, Is.EqualTo(Rot(now, 16)));
        }

        [Test]
        public void EveryStartLoadsTheKeptLoop()
        {
            var (e, v, beat) = Started(16, 3, x => { Set(x, P.Seed, 12); Set(x, P.Density, 100); });
            v.Set(P.Mutate, 1);
            Block(e, ref beat);
            v.Set(P.Mutate, 0);
            v.Set(P.Keep, 1);
            Block(e, ref beat);
            v.Set(P.Keep, 0);
            var kept = e.Stored;
            // stop, then start again from the top
            e.Process(new MutateBlock { Samples = 256, Playing = false, Beat = 0, SamplesPerBeat = 24000 });
            double b2 = 0;
            Block(e, ref b2);
            Assert.That(e.Register, Is.EqualTo(Rot(kept.Register, 16)));
        }

        // ---------------------------------------------------------------------------------------------------------------- notes end

        /// <summary>Checks a log: every note on is released, never two at a time, offs only for a held note.</summary>
        static void AssertNoHangingNotes(List<Rec> log, string what)
        {
            var held = new HashSet<(int Ch, int Note)>();
            foreach (var r in log)
            {
                if (r.Kind == 0)
                {
                    Assert.That(held, Is.Empty, $"{what}: a note started at {r.Sample} while another was held");
                    held.Add((r.Channel, r.Note));
                }
                else
                {
                    Assert.That(held.Remove((r.Channel, r.Note)), Is.True, $"{what}: an off at {r.Sample} for a note that is not held");
                }
            }
            Assert.That(held, Is.Empty, $"{what}: notes left on");
        }

        /// <summary>The transport stops: one more block, not playing; whatever it sends is added to the log.</summary>
        static List<Rec> Stopped(MutateEngine e, List<Rec> log)
        {
            var all = new List<Rec>(log);
            e.Process(new MutateBlock { Samples = 256, Playing = false, Beat = 0, SamplesPerBeat = 24000 });
            long at = all.Count > 0 ? all[^1].Sample : 0;
            for (int i = 0; i < e.OutCount; i++) all.Add(new Rec(at, e.Out[i].Kind, e.Out[i].Channel, e.Out[i].Data1, e.Out[i].Data2));
            return all;
        }

        static ParamValues Busy(Action<ParamValues> more = null) => Values(x => { Set(x, P.Density, 100); Set(x, P.Gate, 100); Set(x, P.Change, 30); more?.Invoke(x); });

        [Test]
        public void NoNotesHangOnStop()
        {
            var e = Make(Busy());
            var log = Run(e, 120, 256, 60000, hook: (pos, beat) => (pos < 34000, null, null));
            Assert.That(Ons(log).Count, Is.GreaterThan(3));
            AssertNoHangingNotes(log, "stop");
            Assert.That(log.Where(r => r.Sample >= 34000 + 256).ToList(), Is.Empty, "nothing is sent while stopped");
        }

        [Test]
        public void NoNotesHangOnATempoChange([Values(0, 1)] int sync)
        {
            var e = Make(Busy(x => { Set(x, P.Sync, sync); Set(x, P.FreeMs, 250); }));
            var log = Run(e, 120, 256, 120000, hook: (pos, beat) => (true, null, pos == 31 * 256 ? 77.0 : pos == 211 * 256 ? 180.0 : (double?)null));
            Assert.That(Ons(log).Count, Is.GreaterThan(5));
            AssertNoHangingNotes(Stopped(e, log), "tempo change, then stop");
        }

        [Test]
        public void NoNotesHangWhenLoopRateOrFeelChange()
        {
            var v = Busy();
            var e = Make(v);
            var log = Run(e, 120, 256, 150000, atBlock: pos =>
            {
                int b = pos / 256;
                if (b == 40) Set(v, P.Loop, 3);
                if (b == 80) Set(v, P.Loop, 16);
                if (b == 120) Set(v, P.Rate, 9);
                if (b == 200) Set(v, P.Feel, 3);
                if (b == 300) Set(v, P.Lock, 1);
                if (b == 400) Set(v, P.Gate, 5);
            });
            AssertNoHangingNotes(Stopped(e, log), "parameter changes");
            Assert.That(Ons(log).Count, Is.GreaterThan(50));
        }

        [Test]
        public void NoNotesHangOnAJumpOrPanic()
        {
            var v = Busy();
            var e = Make(v);
            var log = Run(e, 120, 256, 90000, hook: (pos, beat) => (true, pos == 150 * 256 ? 9.3 : (double?)null, null), atBlock: pos => { if (pos == 250 * 256) e.RequestPanic(); });
            AssertNoHangingNotes(Stopped(e, log), "jump and panic");
        }

        [Test]
        public void TheChannelIsSentAndKept()
        {
            var v = Busy(x => Set(x, P.Channel, 5));
            var e = Make(v);
            var log = Run(e, 120, 256, 40000, atBlock: pos => { if (pos == 12 * 256) Set(v, P.Channel, 9); });
            Assert.That(log.Select(r => r.Channel).Distinct().OrderBy(c => c), Is.EqualTo(new[] { 4, 8 }));
            AssertNoHangingNotes(Stopped(e, log), "channel change");
        }

        // ---------------------------------------------------------------------------------------------------------------- the audio thread

        [Test]
        public void ZeroBytesPerBlockOver2000Blocks()
        {
            var v = Values(x => { Set(x, P.Density, 85); Set(x, P.Change, 35); Set(x, P.Rate, 9); });
            var e = Make(v);
            double beat = 0;
            var (bytes, why) = AllocationCheck.Run(2000, b =>
            {
                if (b % 50 == 10) v.Set(P.Mutate, 1);
                if (b % 50 == 11) v.Set(P.Mutate, 0);
                if (b % 70 == 5) { v.Set(P.Reset, 1); v.Set(P.Reset, 0); }
                if (b % 90 == 7) { v.Set(P.Keep, 1); v.Set(P.Keep, 0); }
                if (b % 33 == 3) Set(v, P.Loop, 2 + b % 15);
                if (b % 128 == 0) { Set(v, P.Seed, 1 + b % 40); v.Set(P.Write1, 1); v.Set(P.Write1, 0); }
                var block = new MutateBlock { Samples = 256, Playing = b % 600 < 560, Beat = beat, SamplesPerBeat = 24000 };
                e.Process(block);
                if (block.Playing) beat += 256 / 24000.0;
            });
            Assert.That(bytes, Is.EqualTo(0), why);
        }

        // ---------------------------------------------------------------------------------------------------------------- the words

        [Test]
        public void TheRateListIsInMusicalOrder()
        {
            Assert.That(MutateEngine.RateBeats, Is.EqualTo(new[] { 32.0, 16, 8, 4, 2, 1, 0.5, 0.25, 0.125, 0.0625 }));
            Assert.That(Params.Table[P.Rate].Default, Is.EqualTo(7), "1/16");
        }

        [Test]
        public void TheScaleWordsAreNeoNotesWordsWithTwoPentatonicsAppended()
        {
            var notes = NeoBuzz.Notes.Params.Table[NeoBuzz.Notes.P.Scale].Names;
            var mutate = Params.Table[P.Scale].Names;
            Assert.That(mutate.Take(notes.Length), Is.EqualTo(notes), "Neo Notes' ten words first, in order");
            Assert.That(mutate.Skip(notes.Length), Is.EqualTo(new[] { "Major pentatonic", "Minor pentatonic" }));
            Assert.That(mutate.Select(n => n.Replace('_', ' ')), Is.EqualTo(NoteScale.Names));
            Assert.That(Params.Table[P.Key].Names, Is.EqualTo(NeoBuzz.Notes.Params.Table[NeoBuzz.Notes.P.Key].Names));
            Assert.That(Params.Table[P.Key].Names, Is.EqualTo(NoteScale.Keys));
        }

        [Test]
        public void NoteScaleHoldsNeoChordsScalesAndNeoNotesMasks()
        {
            for (int s = 1; s <= 9; s++)
                Assert.That(NoteScale.Steps[s], Is.EqualTo(NeoBuzz.Chord.ChordTheory.Scales[s - 1]), $"scale {s}");
            for (int key = 0; key < 12; key++)
                for (int s = 0; s <= 9; s++)
                    Assert.That(NoteScale.Mask(key, s), Is.EqualTo(NeoBuzz.Notes.NotesEngine.ScaleMask(key, s)), $"key {key} scale {s}");
            Assert.That(NoteScale.Mask(0, 10), Is.EqualTo(0b10_1001_0101), "C major pentatonic: C D E G A");
            Assert.That(NoteScale.Mask(9, 11), Is.EqualTo((1 << 9) | (1 << 0) | (1 << 2) | (1 << 4) | (1 << 7)), "A minor pentatonic: A C D E G");
        }

        [Test]
        public void NoteScaleHelpers()
        {
            int major = NoteScale.Mask(0, 1);
            Assert.That(NoteScale.CountIn(major, 48, 24), Is.EqualTo(14));
            Assert.That(NoteScale.Nth(major, 48, 24, 0), Is.EqualTo(48));
            Assert.That(NoteScale.Nth(major, 48, 24, 7), Is.EqualTo(60));
            Assert.That(NoteScale.Nth(major, 48, 24, 14), Is.EqualTo(-1));
            Assert.That(NoteScale.CountIn(NoteScale.Mask(0, 0), 120, 24), Is.EqualTo(8), "only up to 127");
        }
    }

    /// <summary>The eight presets, played into a Neo Poly lead (docs/specs/neo-mutate.md).</summary>
    [TestFixture]
    public class NeoMutateChainTests
    {
        const int Rate = 48000;

        static List<(string Name, ParamValues Values)> LoadPresets()
        {
            string file = Path.Combine(PulseChainRig.RepoRoot(), "Machines", "NeoMutate", "Neo Mutate.prs.xml");
            var list = new List<(string, ParamValues)>();
            foreach (var item in XDocument.Load(file).Root!.Elements("Item"))
            {
                var v = new ParamValues(Params.Table);
                foreach (var p in item.Element("Preset")!.Element("Parameters")!.Elements("Parameter"))
                    v.Set((int)p.Attribute("Index")!, (int)p.Attribute("Value")!);
                list.Add(((string)item.Attribute("Key")!, v));
            }
            return list;
        }

        internal static (float[] L, float[] R, List<int> Notes) RenderIntoPoly(ParamValues v, double seconds, double bpm = 120)
        {
            var mutate = new MutateEngine(v);
            mutate.SetSampleRate(Rate);
            var poly = new NeoBuzz.Poly.PolyEngine(PulseChainRig.SynthPatch());
            poly.SetSampleRate(Rate);
            int total = (int)Math.Round(seconds * Rate);
            var outL = new float[total];
            var outR = new float[total];
            var bl = new float[64];
            var br = new float[64];
            double spb = Rate * 60.0 / bpm, beat = 0;
            var notes = new List<int>();
            for (int pos = 0; pos < total; pos += 64)
            {
                int n = Math.Min(64, total - pos);
                mutate.Process(new MutateBlock { Samples = n, Playing = true, Beat = beat, SamplesPerBeat = spb });
                for (int i = 0; i < mutate.OutCount; i++)
                {
                    var ev = mutate.Out[i];
                    if (ev.Kind == 0) { poly.NoteOn(1000 + ev.Data1, ev.Data1, ev.Data2 / 127f); notes.Add(ev.Data1); }
                    else poly.NoteOff(1000 + ev.Data1);
                }
                poly.Process(bl, br, n);
                Array.Copy(bl, 0, outL, pos, n);
                Array.Copy(br, 0, outR, pos, n);
                beat += n / spb;
            }
            return (outL, outR, notes);
        }

        [Test]
        public void AllEightPresetsAreAudibleAndDistinct()
        {
            var presets = LoadPresets();
            Assert.That(presets.Count, Is.EqualTo(8));
            var renders = new List<(string Name, float[] L, List<int> Notes)>();
            foreach (var (name, v) in presets)
            {
                var (l, r, notes) = RenderIntoPoly(v, 8.0);
                double rmsDb = Measure.Db(Measure.Rms(l, 0, l.Length));
                double peakDb = Measure.Db(Math.Max(Measure.Peak(l, 0, l.Length), Measure.Peak(r, 0, r.Length)));
                Measure.Report($"Neo Mutate preset '{name}': {notes.Count} notes, RMS {rmsDb:F1} dBFS, peak {peakDb:F1} dBFS");
                Assert.That(notes.Count, Is.GreaterThan(5), $"'{name}' plays");
                Assert.That(rmsDb, Is.GreaterThan(-40.0), $"'{name}' is clearly audible (the test patch is quiet: -9 dB, one voice)");
                Assert.That(peakDb, Is.LessThanOrEqualTo(0.0), $"'{name}' stays within headroom");
                renders.Add((name, l, notes));
            }
            // clearly different: the note sequences (as a pitch, a rhythm and a register), pairwise
            double min = double.MaxValue;
            string closest = "";
            for (int i = 0; i < renders.Count; i++)
                for (int j = i + 1; j < renders.Count; j++)
                {
                    double d = Distance(renders[i].L, renders[j].L, renders[i].Notes, renders[j].Notes);
                    if (d < min) { min = d; closest = $"{renders[i].Name} vs {renders[j].Name}"; }
                }
            Measure.Report($"Neo Mutate 8 presets: smallest distance {min:F3} ({closest})");
            Assert.That(min, Is.GreaterThan(0.25), closest);
        }

        static double Distance(float[] a, float[] b, List<int> na, List<int> nb)
        {
            // the envelope (rhythm, density, length) and the register (the mean and spread of the notes)
            const int Win = 2400;
            int frames = Math.Min(a.Length, b.Length) / Win;
            double sum = 0, sa = 0, sb = 0;
            for (int f = 0; f < frames; f++)
            {
                double ea = Measure.Rms(a, f * Win, Win), eb = Measure.Rms(b, f * Win, Win);
                sum += (ea - eb) * (ea - eb); sa += ea * ea; sb += eb * eb;
            }
            double env = Math.Sqrt(sum) / Math.Sqrt(Math.Max(1e-20, Math.Max(sa, sb)));
            double ma = na.Average(), mb = nb.Average();
            double reg = Math.Abs(ma - mb) / 12.0;
            double rate = Math.Abs(na.Count - nb.Count) / (double)Math.Max(na.Count, nb.Count);
            return Math.Max(env, Math.Max(reg, rate));
        }
    }
}
