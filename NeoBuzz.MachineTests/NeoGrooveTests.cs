#nullable disable
using NeoBuzz.Dsp;
using NeoBuzz.Groove;

namespace NeoBuzz.MachineTests
{
    /// <summary>Neo Groove (docs/specs/neo-groove.md): the gates of GRV1, measured on the engine and the analysis (the machine adds the host's note queues and the wave reader).</summary>
    [TestFixture]
    public class NeoGrooveTests
    {
        const int Rate = 48000;

        // ---------------------------------------------------------------------------------------------------------- helpers

        static void Set(ParamValues v, int p, double value) => v.Set(p, Params.Table[p].Raw(value));
        static void Pick(ParamValues v, int p, string name)
        {
            int i = Array.IndexOf(Params.Table[p].Names, name);
            Assert.That(i, Is.GreaterThanOrEqualTo(0), $"{Params.Table[p].Name} has no choice {name}");
            v.Set(p, i);
        }

        /// <summary>The engine on a song at <c>spb</c> samples a beat, run in blocks of a size; notes fed by absolute sample time, what it sent recorded the same way.</summary>
        sealed class Rig
        {
            public readonly ParamValues V = new ParamValues(Params.Table);
            public readonly GrooveEngine E;
            public readonly List<(long T, GrooveEvent Ev)> Sent = new List<(long, GrooveEvent)>();
            readonly List<(long T, GrooveEvent Ev)> input = new List<(long, GrooveEvent)>();
            readonly int block;
            long pos;
            public double Spb;
            public Func<long, double> SpbAt;        // a tempo that changes: samples a beat at a block start
            double beat;
            int next;

            public Rig(int block, Action<ParamValues> setup, double spb = 24000)
            {
                this.block = block;
                Spb = spb;
                E = new GrooveEngine(V);
                E.SetSampleRate(Rate);
                setup?.Invoke(V);
            }

            public void On(long t, int note, int vel, int ch = 0) => input.Add((t, new GrooveEvent { Kind = GrooveEvent.On, Channel = (byte)ch, Data1 = (byte)note, Data2 = vel }));
            public void Off(long t, int note, int ch = 0) => input.Add((t, new GrooveEvent { Kind = GrooveEvent.Off, Channel = (byte)ch, Data1 = (byte)note }));

            public long Position => pos;

            public void Run(long until, Action<long> atBlock = null)
            {
                var sorted = input.Select((x, i) => (x, i)).OrderBy(z => z.x.T).ThenBy(z => z.i).Select(z => z.x).ToList();
                while (pos < until)
                {
                    atBlock?.Invoke(pos);
                    if (SpbAt != null) Spb = SpbAt(pos);
                    E.SamplesPerBeat = Spb;
                    E.Playing = true;
                    E.Beat = beat;
                    while (next < sorted.Count && sorted[next].T < pos + block)
                    {
                        var e = sorted[next].Ev;
                        e.Offset = (int)(sorted[next].T - pos);
                        E.Input(e);
                        next++;
                    }
                    var o = E.Process(block);
                    for (int i = 0; i < o.Length; i++) Sent.Add((pos + o[i].Offset, o[i]));
                    pos += block;
                    beat += block / Spb;
                }
            }
        }

        static IEnumerable<int> Blocks => new[] { 16, 64, 100, 256, 512 };

        // ---------------------------------------------------------------------------------------------------------- apply

        [TestCaseSource(nameof(Blocks))]
        public void Apply_StraightSixteenthsLandOnTheirTargetWithTheirVelocity(int block)
        {
            const int step = 6000;                               // a sixteenth at 120 BPM and 48 kHz
            var rig = new Rig(block, v => { Pick(v, P.Groove, "Heavy shuffle"); Pick(v, P.Grid, "1/16"); Set(v, P.Timing, 100); Set(v, P.Velocity, 100); Set(v, P.Lookahead, 20); });
            var tpl = rig.E.Active;
            int look = rig.E.LookaheadSamples;
            Assert.That(look, Is.EqualTo(960));
            for (int k = 0; k < 64; k++) { rig.On(k * step + 100L * 0, 60, 100); rig.Off(k * step + 3000, 60); }
            rig.Run(64 * step + 20000);
            var ons = rig.Sent.Where(s => s.Ev.Kind == GrooveEvent.On).ToList();
            Assert.That(ons.Count, Is.EqualTo(64));
            for (int k = 0; k < 64; k++)
            {
                int idx = k % tpl.Steps;
                long expect = k * step + look + (long)Math.Floor(tpl.Offset[idx] / 10000.0 * step + 0.5);
                if (expect < k * step) expect = k * step;
                Assert.That(Math.Abs(ons[k].T - expect), Is.LessThanOrEqualTo(1), $"note {k}");
                int vel = Math.Clamp((int)Math.Floor(100 * PortableMath.Exp10(tpl.Level[idx] / 100.0 / 20) + 0.5), 1, 127);
                Assert.That(ons[k].Ev.Data2, Is.EqualTo(vel), $"velocity of note {k}");
            }
        }

        [TestCaseSource(nameof(Blocks))]
        public void Apply_TimingAndVelocityAtZeroPassNotesUnchanged_SampleExact(int block)
        {
            var rig = new Rig(block, v => { Pick(v, P.Groove, "Human drift"); Set(v, P.Timing, 0); Set(v, P.Velocity, 0); Set(v, P.Lookahead, 20); });
            var rnd = new Random(7);
            long t = 0;
            var played = new List<(long, int, int)>();
            for (int i = 0; i < 500; i++)
            {
                t += rnd.Next(1, 9000);
                int note = 24 + rnd.Next(60), vel = 1 + rnd.Next(127);
                long len = rnd.Next(1, 20000);
                // a note never overlaps itself here (the sent list is compared one to one)
                if (played.Any(p => p.Item2 == note && p.Item1 + 25000 > t)) continue;
                rig.On(t, note, vel); rig.Off(t + len, note);
                played.Add((t, note, vel));
            }
            rig.Run(t + 60000);
            int look = rig.E.LookaheadSamples;
            var ons = rig.Sent.Where(s => s.Ev.Kind == GrooveEvent.On).ToList();
            Assert.That(ons.Count, Is.EqualTo(played.Count));
            for (int i = 0; i < ons.Count; i++)
            {
                Assert.That(ons[i].T, Is.EqualTo(played[i].Item1 + look), $"note {i}");
                Assert.That(ons[i].Ev.Data2, Is.EqualTo(played[i].Item3));
                Assert.That((int)ons[i].Ev.Data1, Is.EqualTo(played[i].Item2));
            }
        }

        // ---------------------------------------------------------------------------------------------------------- early notes

        [Test]
        public void EarlyNotes_TwentyMillisecondsEarlyAgainstTheCompensatedTrack()
        {
            const int step = 6000, twenty = 960;
            var early = new GrooveTemplate(1, 0, 0);
            for (int i = 0; i < early.Steps; i++) early.Offset[i] = (short)(-twenty * 10000 / step);   // -20 ms: 0.16 of a step
            long Run(double timing)
            {
                var rig = new Rig(128, v => { Pick(v, P.Source, "Wave"); Pick(v, P.Grid, "1/16"); Set(v, P.Timing, timing); Set(v, P.Lookahead, 30); });
                rig.E.Stored = early;
                rig.On(5 * step, 64, 100); rig.Off(5 * step + 2000, 64);
                rig.Run(20000 * 3);
                return rig.Sent.First(s => s.Ev.Kind == GrooveEvent.On).T;
            }
            long onTime = Run(0), shifted = Run(100);
            Assert.That(onTime, Is.EqualTo(5 * step + 1440), "an unmoved note leaves 30 ms after it arrives (the track is compensated by that)");
            Assert.That(onTime - shifted, Is.EqualTo(twenty), "a note 20 ms early plays 20 ms before it, against the compensated track");
        }

        [Test]
        public void EarlyNotes_AreCutAtTheLookahead_AndZeroLookaheadSendsNoNoteBeforeItArrives()
        {
            const int step = 6000;
            var early = new GrooveTemplate(1, 0, 0);
            for (int i = 0; i < early.Steps; i++) early.Offset[i] = -5000;       // half a step early: 62.5 ms
            var rig = new Rig(64, v => { Pick(v, P.Source, "Wave"); Pick(v, P.Grid, "1/16"); Set(v, P.Lookahead, 0); });
            rig.E.Stored = early;
            for (int k = 0; k < 16; k++) { rig.On(k * step, 60, 90); rig.Off(k * step + 1000, 60); }
            rig.Run(20 * step);
            var ons = rig.Sent.Where(s => s.Ev.Kind == GrooveEvent.On).ToList();
            Assert.That(ons.Count, Is.EqualTo(16));
            for (int k = 0; k < 16; k++) Assert.That(ons[k].T, Is.EqualTo(k * step), "no lookahead: cut to the time it arrived");
        }

        // ---------------------------------------------------------------------------------------------------------- notes end

        [Test]
        public void NotesEnd_TenThousandNotes_EveryOnHasItsOff_NothingHangs()
        {
            foreach (bool follow in new[] { false, true })
            {
                var rig = new Rig(97, v => { Pick(v, P.Groove, "Heavy shuffle"); Pick(v, P.Grid, "1/16"); Set(v, P.Timing, 150); Set(v, P.Velocity, 150); Set(v, P.Lookahead, 25); Pick(v, P.LengthMode, follow ? "Follow groove" : "As played"); });
                var rnd = new Random(follow ? 11 : 12);
                long t = 0; int made = 0;
                var heldUntil = new Dictionary<int, long>();
                while (made < 10000)
                {
                    t += rnd.Next(0, 4000);
                    int ch = rnd.Next(3), note = rnd.Next(48, 72);
                    long len = rnd.Next(0, 3) == 0 ? 0 : rnd.Next(1, 30000);
                    int key = ch * 128 + note;
                    if (heldUntil.TryGetValue(key, out long u) && u >= t) continue;      // a source never starts a held key again
                    heldUntil[key] = t + len;
                    rig.On(t, note, 1 + rnd.Next(127), ch); rig.Off(t + len, note, ch);
                    made++;
                }
                // the tempo moves through the whole run (60 to 180 BPM), and the groove changes under the notes
                rig.SpbAt = pos => 24000 * (1.0 + 0.5 * Math.Sin(pos / 700000.0));
                int swaps = 0;
                rig.Run(t + 200000, pos =>
                {
                    if (pos / 300000 != (pos - 97) / 300000) { Set(rig.V, P.Groove, (swaps++ * 5) % BuiltInGrooves.Count); Set(rig.V, P.Grid, swaps % 3); Set(rig.V, P.Feel, swaps % 2); }
                });
                var balance = new Dictionary<int, int>();
                foreach (var s in rig.Sent)
                {
                    int key = s.Ev.Channel * 128 + s.Ev.Data1;
                    balance.TryGetValue(key, out int b);
                    if (s.Ev.Kind == GrooveEvent.On) b++; else if (s.Ev.Kind == GrooveEvent.Off) b--;
                    Assert.That(b, Is.GreaterThanOrEqualTo(0), $"a note off with no note on, key {key}, follow {follow}");
                    balance[key] = b;
                }
                Assert.That(balance.Values.All(b => b == 0), Is.True, "every note on has its note off");
                Assert.That(rig.Sent.Count(s => s.Ev.Kind == GrooveEvent.On), Is.EqualTo(10000));
                Assert.That(rig.E.Pending, Is.EqualTo(0));
                Assert.That(rig.E.SoundingKeys, Is.EqualTo(0));
                Assert.That(rig.E.Dropped, Is.EqualTo(0));
            }
        }

        [Test]
        public void NotesEnd_StopReleasesWhatSounds_AndDropsWhatHasNotStarted()
        {
            var rig = new Rig(64, v => { Pick(v, P.Groove, "Laid back"); Set(v, P.Lookahead, 30); });
            for (int k = 0; k < 8; k++) { rig.On(k * 3000L, 60 + k, 100); rig.Off(k * 3000L + 40000, 60 + k); }
            rig.Run(20000);                                   // some sound, some are still to start
            Assert.That(rig.E.SoundingKeys + rig.E.Pending, Is.GreaterThan(0));
            rig.E.Panic();
            rig.Run(rig.Position + 120000);
            var balance = new Dictionary<int, int>();
            foreach (var s in rig.Sent) { int key = s.Ev.Data1; balance.TryGetValue(key, out int b); balance[key] = b + (s.Ev.Kind == GrooveEvent.On ? 1 : -1); }
            Assert.That(balance.Values.All(b => b == 0), Is.True);
            Assert.That(rig.E.SoundingKeys, Is.EqualTo(0));
            Assert.That(rig.E.Pending, Is.EqualTo(0));
        }

        // ---------------------------------------------------------------------------------------------------------- audio thread

        [Test]
        public void AudioThread_ZeroBytesPerBlockOver2000Blocks()
        {
            var rig = new Rig(128, v => { Pick(v, P.Groove, "Human drift"); Set(v, P.Lookahead, 20); });
            var rnd = new Random(3);
            long t = 0;
            for (int i = 0; i < 4000; i++) { t += rnd.Next(100, 900); int n = 40 + rnd.Next(30); rig.On(t, n, 100); rig.Off(t + rnd.Next(50, 3000), n); }
            rig.Run(128 * 200);                               // warm up
            long before = GC.GetAllocatedBytesForCurrentThread();
            rig.Run(128 * 2200);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            // The recording of what was sent (this test's own list) is not the engine's: measure with a bare loop.
            Assert.That(rig.Sent.Count, Is.GreaterThan(0));
            var bare = new Rig(128, v => { Pick(v, P.Groove, "Human drift"); Set(v, P.Lookahead, 20); });
            bare.E.Playing = true;
            for (int i = 0; i < 200; i++) bare.E.Process(128);
            before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 2000; i++)
            {
                bare.E.Beat = i * 128 / 24000.0;
                bare.E.Input(new GrooveEvent { Offset = 5, Kind = GrooveEvent.On, Data1 = (byte)(40 + i % 30), Data2 = 90 });
                bare.E.Input(new GrooveEvent { Offset = 90, Kind = GrooveEvent.Off, Data1 = (byte)(40 + i % 30) });
                bare.E.Process(128);
            }
            Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.EqualTo(0), "bytes allocated by the engine over 2000 blocks");
        }

        // ---------------------------------------------------------------------------------------------------------- the template

        [Test]
        public void Template_RoundTripsThroughBytes()
        {
            foreach (var (grid, feel, bars) in new[] { (0, 0, 0), (1, 0, 1), (2, 1, 2), (1, 1, 0) })
            {
                var t = BuiltInGrooves.Get(10, grid, feel, bars);
                var back = GrooveTemplate.FromBytes(t.ToBytes());
                Assert.That(back, Is.Not.Null);
                Assert.That(back.SameContent(t), Is.True);
            }
            Assert.That(GrooveTemplate.FromBytes(new byte[] { 9, 0, 0, 0, 0, 0, 0, 0, 0, 0 }), Is.Null, "a newer version is left alone");
            Assert.That(GrooveTemplate.FromBytes(null), Is.Null);
            Assert.That(GrooveTemplate.StepCount(2, 1, 2), Is.EqualTo(192));
        }

        [Test]
        public void BuiltIns_AreClearlyDifferentFromEachOtherOnAStraightLine()
        {
            // Each preset's groove, as the shift of a straight sixteenth line in ms at 120 BPM: every pair differs by at least 5 ms on some step, or 2 dB in level.
            var names = new[] { "Light swing", "Heavy shuffle", "Laid back", "Pushed", "Triplet roll", "Backbeat accent", "Dragged offbeats", "Rushing sixteenths" };
            var shapes = new List<(double[] Ms, double[] Db)>();
            foreach (var n in names)
            {
                int g = Array.IndexOf(BuiltInGrooves.Names, n);
                int feel = n == "Triplet roll" ? 1 : 0;
                var t = BuiltInGrooves.Get(g, 1, feel, 0);
                // a straight sixteenth line: the nearest step of each note and the snap to its groove position
                var ms = new double[16]; var db = new double[16];
                int spb = t.StepsPerBeat;
                for (int k = 0; k < 16; k++)
                {
                    double p = k / 4.0 * spb; double s = Math.Floor(p + 0.5);
                    int idx = (int)s % t.Steps;
                    ms[k] = ((s - p) + t.Offset[idx] / 10000.0) * (500.0 / spb);
                    db[k] = t.Level[idx] / 100.0;
                }
                shapes.Add((ms, db));
            }
            for (int a = 0; a < shapes.Count; a++)
                for (int b = a + 1; b < shapes.Count; b++)
                {
                    double dm = 0, dd = 0;
                    for (int k = 0; k < 16; k++) { dm = Math.Max(dm, Math.Abs(shapes[a].Ms[k] - shapes[b].Ms[k])); dd = Math.Max(dd, Math.Abs(shapes[a].Db[k] - shapes[b].Db[k])); }
                    Assert.That(dm >= 5 || dd >= 2, Is.True, $"{names[a]} and {names[b]} differ by {dm:0.0} ms and {dd:0.0} dB at most");
                }
            // each is clearly audible against the unmoved line: 8 ms of timing or 2 dB of level, at 120 BPM
            for (int a = 0; a < shapes.Count; a++)
                Assert.That(shapes[a].Ms.Max(Math.Abs) >= 8 || shapes[a].Db.Max(Math.Abs) >= 2, Is.True, names[a]);
        }

        // ---------------------------------------------------------------------------------------------------------- extract

        /// <summary>A drum loop of our own: a short noise burst on every sixteenth, offbeats late by <c>swing</c>, each at a known level.</summary>
        static float[] Loop(double bpm, int bars, double swingStep, double[] accentDb, out int length)
        {
            double stepSamples = 60.0 / bpm * Rate / 4;
            length = (int)Math.Round(stepSamples * 16 * bars);
            var x = new float[length + 4000];
            var rnd = new Random(5);
            var burst = new float[2400];
            for (int i = 0; i < burst.Length; i++) burst[i] = (float)((rnd.NextDouble() * 2 - 1) * Math.Exp(-i / 700.0));
            for (int s = 0; s < 16 * bars; s++)
            {
                double at = (s + ((s & 1) == 1 ? swingStep : 0)) * stepSamples;
                double amp = 0.5 * PortableMath.Exp10(accentDb[s % 16] / 20);
                int start = (int)Math.Round(at);
                for (int i = 0; i < burst.Length && start + i < x.Length; i++) x[start + i] += (float)(amp * burst[i]);
            }
            return x;
        }

        static readonly double[] Accents = { 0, -8, -3, -10, -1, -8, -4, -10, 0, -8, -3, -9, -2, -8, -5, -10 };

        [TestCase(90.0)]
        [TestCase(120.0)]
        [TestCase(174.0)]
        public void Extract_SixtyPercentSwingAndKnownAccents_WithinTwoMillisecondsAndOneDecibel(double bpm)
        {
            var x = Loop(bpm, 2, 0.2, Accents, out int length);       // 60 % swing: the offbeat sixteenth is 0.2 of a step late
            var t = GrooveAnalysis.FromLoop(x, length, Rate, 1, 0, 1, out string why);
            Assert.That(t, Is.Not.Null, why);
            double stepMs = 60000.0 / bpm / 4;
            double mean = Accents.Average();
            for (int s = 0; s < t.Steps; s++)
            {
                double knownOffset = (s & 1) == 1 ? 0.2 : 0;
                double gotMs = t.Offset[s] / 10000.0 * stepMs, wantMs = knownOffset * stepMs;
                Assert.That(Math.Abs(gotMs - wantMs), Is.LessThanOrEqualTo(2.0), $"step {s} offset at {bpm} BPM: {gotMs:0.00} ms against {wantMs:0.00} ms");
                double gotDb = t.Level[s] / 100.0, wantDb = Accents[s % 16] - mean;
                Assert.That(Math.Abs(gotDb - wantDb), Is.LessThanOrEqualTo(1.0), $"step {s} level at {bpm} BPM: {gotDb:0.00} dB against {wantDb:0.00} dB");
            }
        }

        /// <summary>A loop of a kick on every beat (60 Hz, 180 ms) and a hat on every sixteenth (offbeats a fifth of a step late): the hat 1/4 beat after each kick sits in the kick's shadow.</summary>
        static float[] KickAndHats(double bpm, int bars, out int length)
        {
            double stepSamples = 60.0 / bpm * Rate / 4;
            length = (int)Math.Round(stepSamples * 16 * bars);
            var x = new float[length + 8000];
            var rnd = new Random(11);
            var hat = new float[1800];
            double w1 = 0, w2 = 0;
            for (int i = 0; i < hat.Length; i++)
            {
                double w = rnd.NextDouble() * 2 - 1;
                double d = w - 2 * w1 + w2;                      // a second difference: the noise's top
                w2 = w1; w1 = w;
                hat[i] = (float)(d * 0.25 * Math.Exp(-i / 350.0));
            }
            for (int s = 0; s < 16 * bars; s++)
            {
                int start = (int)Math.Round((s + ((s & 1) == 1 ? 0.2 : 0)) * stepSamples);
                for (int i = 0; i < hat.Length && start + i < x.Length; i++) x[start + i] += hat[i] * (s % 4 == 0 ? 1f : 0.8f);
                if (s % 4 == 0)
                    for (int i = 0; i < 8600 && start + i < x.Length; i++)
                        x[start + i] += (float)(0.9 * Math.Sin(2 * Math.PI * 60 * i / Rate) * Math.Exp(-i / 2200.0));
            }
            return x;
        }

        /// <summary>The steps (of a 16-step bar, taken over all its bars) whose offset is within 2 ms of the known one: the offbeats a fifth late, the others on the line.</summary>
        static int StepsFound(GrooveTemplate t, double bpm)
        {
            double stepMs = 60000.0 / bpm / 4;
            int found = 0;
            for (int s = 0; s < t.Steps; s++)
            {
                double wantMs = (s & 1) == 1 ? 0.2 * stepMs : 0;
                if (Math.Abs(t.Offset[s] / 10000.0 * stepMs - wantMs) <= 2.0 && ((s & 1) == 0 || t.Offset[s] != 0)) found++;
            }
            return found;
        }

        [TestCase(90.0)]
        [TestCase(120.0)]
        [TestCase(174.0)]
        public void Extract_HatsInTheShadowOfAKickOnEveryBeat_AreAllFound(double bpm)
        {
            var x = KickAndHats(bpm, 2, out int length);
            var before = GrooveAnalysis.FromLoop(x, length, Rate, 1, 0, 1, out string why0, highBand: false);
            var after = GrooveAnalysis.FromLoop(x, length, Rate, 1, 0, 1, out string why);
            Assert.That(after, Is.Not.Null, why);
            int nb = before == null ? 0 : StepsFound(before, bpm), na = StepsFound(after, bpm);
            TestContext.Out.WriteLine($"kick + hats at {bpm} BPM: steps found full band only {nb} of {after.Steps}, with the high band {na} of {after.Steps}");
            Assert.That(na, Is.EqualTo(after.Steps), $"every step has a hit and is read within 2 ms of its offset at {bpm} BPM (the full band alone found {nb} of {after.Steps})");
        }

        [Test]
        public void Extract_ThePacksSwungDrumLoop_FindsEveryOffbeatWithinTwoMilliseconds()
        {
            var x = NeoGroovePack.SourceLoop(out int length);                        // 120 BPM, 2 bars, hats on every sixteenth, kicks on steps 0, 8, 10
            var before = GrooveAnalysis.FromLoop(x, length, Rate, 1, 0, 1, out _, highBand: false);
            var after = GrooveAnalysis.FromLoop(x, length, Rate, 1, 0, 1, out string why);
            Assert.That(after, Is.Not.Null, why);
            int nb = before == null ? 0 : StepsFound(before, 120), na = StepsFound(after, 120);
            TestContext.Out.WriteLine($"the pack's loop: steps found full band only {nb} of {after.Steps}, with the high band {na} of {after.Steps}");
            Assert.That(na, Is.EqualTo(after.Steps), $"all {after.Steps} steps found (the full band alone found {nb})");
        }

        [Test]
        public void Extract_SilenceGivesNoTemplate()
        {
            var t = GrooveAnalysis.FromLoop(new float[Rate * 4], Rate * 4, Rate, 1, 0, 0, out string why);
            Assert.That(t, Is.Null);
            Assert.That(why, Is.Not.Empty);
        }
    }
}
