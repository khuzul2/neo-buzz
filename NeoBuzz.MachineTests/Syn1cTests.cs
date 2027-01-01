using NeoBuzz.Dsp;
using NeoBuzz.DyeEssence;
using NeoBuzz.Editor;
using NeoBuzz.Patch;
using NeoBuzz.TestSupport;
using static NeoBuzz.MachineTests.SpaceRig;
using KeysEngine = NeoBuzz.Keys.KeysEngine;
using MalletEngine = NeoBuzz.Mallet.MalletEngine;
using FmEngine = NeoBuzz.Fm6.FmEngine;
using VerbEngine = NeoBuzz.Verb.VerbEngine;
using SpaceEngine = NeoBuzz.Space.SpaceEngine;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// SYN1c (docs/sdk/tempo-sync.md): tempo sync in Neo Keys, Neo Mallet, Neo FM6, Neo Verb, Neo Space and Neo Patch. For a straight, dotted, triplet and
    /// quintuplet entry of every timing at 90, 120 and 174 BPM, the length each machine runs is the helper's; old state loads Free and unchanged;
    /// nothing is allocated and nothing clicks while the tempo or the Feel moves.
    /// </summary>
    [TestFixture]
    public class Syn1cTests
    {
        // The cycle of each division in beats, written out here (Free first), and of each Feel as a factor.
        static readonly double[] Division = { 0, 32, 16, 8, 4, 2, 1, 0.5, 0.25, 0.125, 0.0625 };
        static readonly double[] FeelFactor = { 1, 1.5, 2.0 / 3.0, 0.8 };
        static readonly double[] Tempos = { 90, 120, 174 };

        static IEnumerable<(double Bpm, int Div, int Feel, double Seconds)> Grid()
        {
            foreach (double bpm in Tempos)
                for (int d = 1; d < Division.Length; d++)
                    for (int f = 0; f < 4; f++)
                    {
                        double s = Division[d] * FeelFactor[f] * 60.0 / bpm;
                        Assert.That(TempoSync.Seconds(TempoSync.Beats(Division[d], f), bpm), Is.EqualTo(s).Within(1e-12), "the helper is the written-out value");
                        yield return (bpm, d, f, s);
                    }
        }

        const int Blocks = 2000;
        const int Block = 64;

        // ------------------------------------------------------------------------------------------ the lists

        [Test]
        public void EveryNewListIsFreeThenTheCanonicalDivisionsAndAppended()
        {
            string[] want = { "Free", "8 bars", "4 bars", "2 bars", "1 bar", "1/2", "1/4", "1/8", "1/16", "1/32", "1/64" };
            foreach (var (name, table, sync, feel, last) in new (string, ParamDef[], int, int, int)[]
            {
                ("Keys", NeoBuzz.Keys.Params.Table, NeoBuzz.Keys.P.TremSync, NeoBuzz.Keys.P.TremFeel, NeoBuzz.Keys.P.Count),
                ("Mallet", NeoBuzz.Mallet.Params.Table, NeoBuzz.Mallet.P.TremSync, NeoBuzz.Mallet.P.TremFeel, NeoBuzz.Mallet.P.Source),   // AI1b appended Source, Mix and Amount after the pair
                ("FM6", NeoBuzz.Fm6.Params.Table, NeoBuzz.Fm6.P.LfoTime, NeoBuzz.Fm6.P.LfoFeel, NeoBuzz.Fm6.P.PegEnv),   // #360 appended the drawn envelopes' parameters after the pair
                ("Verb", NeoBuzz.Verb.Params.Table, NeoBuzz.Verb.P.PreSync, NeoBuzz.Verb.P.PreFeel, NeoBuzz.Verb.P.Count),
                ("Space", NeoBuzz.Space.Params.Table, NeoBuzz.Space.P.PreSync, NeoBuzz.Space.P.PreFeel, NeoBuzz.Space.P.Count),
            })
            {
                Assert.That(table[sync].Names, Is.EqualTo(want), name);
                Assert.That(table[feel].Names, Is.EqualTo(new[] { "Straight", "Dotted", "Triplet", "Quintuplet" }), name);
                Assert.That(feel, Is.EqualTo(sync + 1), name + ": the pair is appended together");
                Assert.That(feel, Is.EqualTo(last - 1), name + ": at the very end, so every old parameter keeps its place");
                Assert.That(table[sync].Default, Is.EqualTo(0), name + ": old songs load Free");
                Assert.That(table[feel].Default, Is.EqualTo(0), name);
                var map = TempoSync.BeatsTable(table[sync].Names);
                for (int i = 1; i < want.Length; i++) Assert.That(map[i], Is.EqualTo(Division[i]), name + " " + want[i]);
            }
        }

        // ------------------------------------------------------------------------------------------ the periods

        [Test]
        public void KeysAndMalletTremoloRunsAtTheHelpersPeriod()
        {
            int n = 0;
            foreach (var g in Grid())
            {
                var kv = new ParamValues(NeoBuzz.Keys.Params.Table);
                kv.Set(NeoBuzz.Keys.P.TremSync, g.Div); kv.Set(NeoBuzz.Keys.P.TremFeel, g.Feel);
                var ke = new KeysEngine(kv) { Tempo = g.Bpm };
                Assert.That(1.0 / ke.TremHz(), Is.EqualTo(g.Seconds).Within(g.Seconds * 1e-6), $"Keys {g.Div}/{g.Feel} at {g.Bpm}");
                var mv = new ParamValues(NeoBuzz.Mallet.Params.Table);
                mv.Set(NeoBuzz.Mallet.P.TremSync, g.Div); mv.Set(NeoBuzz.Mallet.P.TremFeel, g.Feel);
                var me = new MalletEngine(mv) { Tempo = g.Bpm };
                Assert.That(1.0 / me.TremHz(), Is.EqualTo(g.Seconds).Within(g.Seconds * 1e-6), $"Mallet {g.Div}/{g.Feel} at {g.Bpm}");
                n++;
            }
            // Free: the rate knob, whatever the Feel and the tempo.
            var fv = new ParamValues(NeoBuzz.Keys.Params.Table);
            fv.Set(NeoBuzz.Keys.P.TremFeel, 2);
            var fe = new KeysEngine(fv) { Tempo = 174 };
            Assert.That(fe.TremHz(), Is.EqualTo(fv.F(NeoBuzz.Keys.P.TremRate)));
            Measure.Report($"Neo Keys and Neo Mallet tremolo: {n} entries x 2 machines at 90, 120 and 174 BPM run the helper's period (within 1e-6)");
        }

        [Test]
        public void Fm6LfoRunsAtTheHelpersPeriodAndFreeKeepsItsSpeed()
        {
            int n = 0;
            foreach (var g in Grid())
            {
                var v = new ParamValues(NeoBuzz.Fm6.Params.Table);
                v.Set(NeoBuzz.Fm6.P.LfoTime, g.Div); v.Set(NeoBuzz.Fm6.P.LfoFeel, g.Feel);
                var e = new FmEngine(v) { Tempo = g.Bpm };
                Assert.That(1.0 / e.LfoHz(), Is.EqualTo(g.Seconds).Within(g.Seconds * 1e-12), $"FM6 {g.Div}/{g.Feel} at {g.Bpm}");
                n++;
            }
            var fv = new ParamValues(NeoBuzz.Fm6.Params.Table);
            fv.Set(NeoBuzz.Fm6.P.LfoFeel, 3);
            var fe = new FmEngine(fv) { Tempo = 90 };
            Assert.That(fe.LfoHz(), Is.EqualTo(NeoBuzz.Fm6.SixOp.LfoHz(fv[NeoBuzz.Fm6.P.LfoSpeed])), "Free is the Speed knob, unchanged");
            Measure.Report($"Neo FM6 LFO: {n} entries at 90, 120 and 174 BPM run the helper's period");
        }

        [Test]
        public void VerbPreDelayIsTheHelpersTimeHeldAt250Ms()
        {
            int n = 0, clamped = 0;
            foreach (var g in Grid())
            {
                var v = new ParamValues(NeoBuzz.Verb.Params.Table);
                v.Set(NeoBuzz.Verb.P.PreSync, g.Div); v.Set(NeoBuzz.Verb.P.PreFeel, g.Feel);
                double want = Math.Min(250.0, g.Seconds * 1000.0);
                Assert.That(VerbEngine.PreDelayMs(v, g.Bpm), Is.EqualTo(want).Within(1e-9), $"Verb {g.Div}/{g.Feel} at {g.Bpm}");
                Assert.That(NeoBuzz.Space.SpaceEngine.PreDelayMs(g.Div, g.Feel, g.Bpm, 40), Is.EqualTo(want).Within(1e-9), $"Space {g.Div}/{g.Feel} at {g.Bpm}");
                if (g.Seconds * 1000.0 > 250) clamped++;
                n++;
            }
            Assert.That(clamped, Is.GreaterThan(50), "the long divisions are held, the short ones are not");
            var fv = new ParamValues(NeoBuzz.Verb.Params.Table);
            fv.Set(NeoBuzz.Verb.P.PreFeel, 1);
            Assert.That(VerbEngine.PreDelayMs(fv, 174), Is.EqualTo(fv.Value(NeoBuzz.Verb.P.PreDelay)), "Free is the Pre-delay knob");
            Assert.That(NeoBuzz.Space.SpaceEngine.PreDelayMs(0, 1, 174, 33.5), Is.EqualTo(33.5), "Free is the Pre-delay knob");
            Measure.Report($"Neo Verb and Neo Space pre-delay: {n} entries x 2 at 90, 120 and 174 BPM are the helper's time ({clamped} held at 250 ms)");
        }

        [Test]
        public void SpacesResponseHasItsPreDelayAtTheTempoAndRebuildsWhenTheTempoMoves()
        {
            static int Lead(float[] l) { for (int i = 0; i < l.Length; i++) if (Math.Abs(l[i]) > 1e-6f) return i; return l.Length; }
            var v = Values(x => { Wet(x); Room(x, "Small room"); x.Set(NeoBuzz.Space.P.PreSync, 8); });      // 1/16
            var e = new SpaceEngine(v, null) { Tempo = 120 };
            e.SetSampleRate(Rate);
            e.BuildNow();
            int at120 = Lead(e.Current.Left);
            Assert.That(at120 / (double)Rate * 1000, Is.EqualTo(125).Within(3), "a sixteenth at 120 BPM is 125 ms");
            e.Tempo = 90;
            e.Poll();
            e.BuildNow();
            int at90 = Lead(e.Current.Left);
            Assert.That(at90 / (double)Rate * 1000, Is.EqualTo(166.7).Within(3), "and 166.7 ms at 90 BPM");
            // Free: the tempo is not part of the response (the same response whatever the tempo).
            var f = Values(x => { Wet(x); Room(x, "Small room"); Set(x, NeoBuzz.Space.P.PreDelay, 40); });
            var fe = new SpaceEngine(f, null) { Tempo = 120 };
            fe.SetSampleRate(Rate); fe.BuildNow();
            var first = fe.Current;
            fe.Tempo = 174; fe.Poll(); fe.BuildNow();
            Assert.That(fe.Current.Key.Equals(first.Key), Is.True, "Free: a tempo change builds nothing");
        }

        [Test]
        public void PatchNodesRunAtTheHelpersLengthAndRateAndDelayIsHeldBetweenItsLimits()
        {
            int n = 0;
            foreach (var g in Grid())
            {
                double beats = NodeInfo.SyncedBeats(g.Div, g.Feel);
                Assert.That(beats * 60.0 / g.Bpm, Is.EqualTo(g.Seconds).Within(1e-12), $"{g.Div}/{g.Feel} at {g.Bpm}");
                float ms = DelayJob.SyncedMs(beats, g.Bpm);
                Assert.That(ms, Is.EqualTo((float)Math.Clamp(g.Seconds * 1000, 0.05, 2000)), $"Delay {g.Div}/{g.Feel} at {g.Bpm}");
                n++;
            }
            Assert.That(NodeInfo.SyncedBeats(0, 3), Is.EqualTo(0), "Free is no length");
            Assert.That(DelayJob.SyncedMs(32, 90), Is.EqualTo(2000f), "eight bars held at the 2 s the node runs");
            Measure.Report($"Neo Patch nodes: {n} entries at 90, 120 and 174 BPM are the helper's length; the Delay is held between 0.05 ms and 2 s");
        }

        static float[] PatchLfo(int div, int feel, double bpm, bool playing, double beat, int frames, bool retrig = false)
        {
            var g = new PatchGraph();
            var lfo = g.Add(NodeKind.Lfo);
            lfo.Set(NodeInfo.LfoRate, 1); lfo.Set(NodeInfo.LfoDepth, 1); lfo.Set(NodeInfo.LfoRetrig, retrig ? 1 : 0); lfo.Global = !retrig;
            lfo.Set(NodeInfo.LfoSync, div); lfo.Set(NodeInfo.LfoFeel, feel);
            var o = g.Add(NodeKind.Out);
            g.Connect(lfo, 0, o, 0);
            g.Connect(g.Add(NodeKind.Keys), 0, g.Add(NodeKind.Osc), 0);
            var host = new PatchHost(g, 1, Measure.Rate, LaneKind.Auto);
            host.Runtime.SetTransport(bpm, playing, beat);
            return host.Render(new[] { new NoteEvent(0, 69, 1f) }, frames).L;
        }

        static int UpCrossings(float[] x, int from)
        {
            int up = 0;
            for (int i = Math.Max(1, from); i < x.Length; i++) if (x[i - 1] < 0 && x[i] >= 0) up++;
            return up;
        }

        [Test]
        public void ASyncedPatchLfoCyclesAtTheTempoWhetherThePlayheadRunsOrNot()
        {
            // 1/16 triplet (about 8 to 15 Hz) is too slow for the output's DC blocker, so listen to the shortest divisions: their cycles are heard whole.
            int checkedN = 0;
            foreach (double bpm in Tempos)
                foreach (int feel in new[] { 0, 1, 2, 3 })
                    foreach (bool playing in new[] { true, false })
                    {
                        int div = 10;                                  // 1/64
                        double hz = 1.0 / (Division[div] * FeelFactor[feel] * 60.0 / bpm);
                        const int frames = 96000;
                        var x = PatchLfo(div, feel, bpm, playing, 0, frames);
                        int up = UpCrossings(x, 4800);
                        double want = hz * (frames - 4800) / Measure.Rate;
                        Assert.That(up, Is.EqualTo(want).Within(2), $"{bpm} BPM feel {feel} playing {playing}: {hz:F2} Hz");
                        checkedN++;
                    }
            Measure.Report($"Neo Patch LFO: {checkedN} runs of 1/64 at 90, 120 and 174 BPM, four feels, playing and stopped, count the helper's cycles");
        }

        [Test]
        public void ASyncedPatchLfoLocksToTheSongPositionWhilePlayingAndRunsFreeWhileStopped()
        {
            const int frames = 24000;
            // One bar is four beats: a render that starts a whole cycle later is the same render; one that starts a quarter cycle later is not.
            var a = PatchLfo(4, 0, 120, true, 0, frames);
            var wholeBar = PatchLfo(4, 0, 120, true, 4, frames);
            var shifted = PatchLfo(4, 0, 120, true, 1, frames);
            var a64 = PatchLfo(10, 0, 120, true, 0.0625 * 7.25, frames);
            Assert.That(wholeBar, Is.EqualTo(a).Within(1e-5), "locked: the song position is the phase");
            Assert.That(shifted.Zip(a, (p, q) => Math.Abs(p - q)).Max(), Is.GreaterThan(0.05), "a quarter bar later is another phase");
            Assert.That(a64.Length, Is.EqualTo(frames));
            // Stopped: the position is not the phase.
            var s0 = PatchLfo(4, 0, 120, false, 0, frames);
            var s1 = PatchLfo(4, 0, 120, false, 1, frames);
            Assert.That(s1, Is.EqualTo(s0).Within(1e-6), "stopped: runs free");
            // A retriggered, per-voice LFO is not locked (a note restarts it).
            var r0 = PatchLfo(4, 0, 120, true, 0, frames, retrig: true);
            var r1 = PatchLfo(4, 0, 120, true, 1, frames, retrig: true);
            Assert.That(r1, Is.EqualTo(r0).Within(1e-6), "a note restarts a retriggered LFO: it is not locked");
        }

        [Test]
        public void ASyncedPatchLfoCarriesOnFromItsPhaseWhenTheFeelOrTheTempoChanges()
        {
            foreach (bool changeFeel in new[] { true, false })
            {
                var g = new PatchGraph();
                var lfo = g.Add(NodeKind.Lfo);
                lfo.Set(NodeInfo.LfoDepth, 1); lfo.Set(NodeInfo.LfoRetrig, 0); lfo.Global = true; lfo.Set(NodeInfo.LfoSync, 10);
                g.Connect(lfo, 0, g.Add(NodeKind.Out), 0);
                g.Connect(g.Add(NodeKind.Keys), 0, g.Add(NodeKind.Osc), 0);
                var rt = new PatchRuntime(48000) { Voices = 1 };
                Assert.That(rt.SetGraph(g), Is.Null);
                rt.NoteOn(0, 69, 1f);
                var l = new float[64]; var r = new float[64];
                var y = new List<float>();
                double beat = 0;
                for (int b = 0; b < 600; b++)
                {
                    if (b == 300) { if (changeFeel) lfo.Set(NodeInfo.LfoFeel, 2); }
                    double bpm = !changeFeel && b >= 300 ? 174 : 120;
                    rt.SetTransport(bpm, true, beat);
                    rt.ProcessBlock(l, r);
                    y.AddRange(l);
                    beat += 64 * bpm / (60.0 * 48000);
                }
                var x = y.ToArray();
                double steady = 0, around = 0;
                for (int i = 4800; i < x.Length; i++)
                {
                    double d = Math.Abs(x[i] - x[i - 1]);
                    if (i >= 300 * 64 - 128 && i < 300 * 64 + 256) around = Math.Max(around, d); else steady = Math.Max(steady, d);
                }
                // A 40 Hz sine moves by about 2 pi f / sr = 0.005 a sample; after a tempo or Feel change it is a faster or slower sine, never a step.
                Assert.That(around, Is.LessThanOrEqualTo(steady * (changeFeel ? 1.6 : 1.9) + 1e-4), changeFeel ? "Feel" : "tempo");
            }
        }

        // ------------------------------------------------------------------------------------------ old state loads Free and sounds the same

        [Test]
        public void AnOldSongOfEachMachineLoadsFreeAndStraightWithEveryOldValueUnchanged()
        {
            foreach (var (name, chain, table, sync, feel) in new (string, StateMigrations, ParamDef[], int, int)[]
            {
                ("Keys", NeoBuzz.Keys.KeysMigrations.Chain, NeoBuzz.Keys.Params.Table, NeoBuzz.Keys.P.TremSync, NeoBuzz.Keys.P.TremFeel),
                ("Mallet", NeoBuzz.Mallet.MalletMigrations.Chain, NeoBuzz.Mallet.Params.Table, NeoBuzz.Mallet.P.TremSync, NeoBuzz.Mallet.P.TremFeel),
                ("FM6", NeoBuzz.Fm6.Fm6Migrations.Chain, NeoBuzz.Fm6.Params.Table, NeoBuzz.Fm6.P.LfoTime, NeoBuzz.Fm6.P.LfoFeel),
                ("Verb", NeoBuzz.Verb.VerbMigrations.Chain, NeoBuzz.Verb.Params.Table, NeoBuzz.Verb.P.PreSync, NeoBuzz.Verb.P.PreFeel),
                ("Space", NeoBuzz.Space.SpaceMigrations.Chain, NeoBuzz.Space.Params.Table, NeoBuzz.Space.P.PreSync, NeoBuzz.Space.P.PreFeel),
            })
            {
                Assert.That(chain.Validate(), Is.Empty, name);
                // The old song held every parameter but the last two, as the old table had them.
                var keys = chain.Layout(0);
                int later = name == "Mallet" ? 3 : name == "FM6" ? NeoBuzz.Fm6.P.Count - NeoBuzz.Fm6.P.PegEnv : 0;   // AI1b: Neo Mallet's Source, Mix and Amount come after the pair; #360: Neo FM6's drawn envelopes do
                Assert.That(keys.Length, Is.EqualTo(table.Length - 2 - later), name + ": the old layout is the table without the pair");
                var old = new Dictionary<string, int>();
                for (int i = 0; i < keys.Length; i++) old[keys[i]] = (i * 7 + 3) % (table[i].Max - table[i].Min + 1) + table[i].Min;
                var back = chain.Migrate(0, old);
                foreach (var k in keys) Assert.That(back[k], Is.EqualTo(old[k]), $"{name} {k}");
                Assert.That(back[table[sync].Id], Is.EqualTo(0), name + " Free");
                Assert.That(back[table[feel].Id], Is.EqualTo(0), name + " Straight");
            }
        }

        [Test]
        public void ANeoPatchGraphSavedBeforeSyncLoadsFreeAndSoundsTheSame()
        {
            // The text an older build saved: the LFO, Sample and hold and Delay nodes with only their old controls.
            string old = "neopatch 1;name Old;n 1 Keys 0 0 0;n 2 Lfo 0 0 0 0 3 1 0 0 0 1;n 3 SampleHold 0 0 0 4 0;n 4 Delay 0 0 0 250 0.3 0.5 8000 0;n 5 Out 0 0 0 0;";
            var g = PatchText.Load(old);
            Assert.That(g, Is.Not.Null);
            foreach (var n in g.Nodes)
            {
                if (!PatchTiming.TryGet(n.Kind, out var t)) continue;
                Assert.That(n.Controls[t.Sync], Is.EqualTo(0), n.Kind + " loads Free");
                Assert.That(n.Controls[t.Feel], Is.EqualTo(0), n.Kind + " loads Straight");
                Assert.That(PatchTiming.IsFree(n), Is.True);
            }
            // Render a graph in each of its two forms: the old text, and that text saved again by this build. They are the same bits.
            var again = PatchText.Load(PatchText.Save(g));
            var a = new PatchHost(g, 1, Measure.Rate, LaneKind.Auto).Render(new[] { new NoteEvent(0, 60, 1f) }, 20000);
            var b = new PatchHost(again, 1, Measure.Rate, LaneKind.Auto).Render(new[] { new NoteEvent(0, 60, 1f) }, 20000);
            Assert.That(b.L, Is.EqualTo(a.L));
            // The transport does nothing to a Free graph.
            var h = new PatchHost(again, 1, Measure.Rate, LaneKind.Auto);
            h.Runtime.SetTransport(174, true, 3.3);
            Assert.That(h.Render(new[] { new NoteEvent(0, 60, 1f) }, 20000).L, Is.EqualTo(a.L), "Free ignores the song's clock");
        }

        // ------------------------------------------------------------------------------------------ nothing allocated

        static void Notes(Action<int, int, float> on) { on(1, 48, 0.9f); on(2, 55, 0.8f); on(3, 64, 0.7f); }

        [Test]
        public void SyncOnAtAllFourFeelsAllocatesNothingWhileTheTempoAndFeelMove()
        {
            var l = Measure.PinkNoise(Block, 0.2, 1);
            var r = Measure.PinkNoise(Block, 0.2, 2);
            for (int feel = 0; feel < 4; feel++)
            {
                int ff = feel;
                var kv = new ParamValues(NeoBuzz.Keys.Params.Table); kv.Set(NeoBuzz.Keys.P.TremSync, 6); kv.Set(NeoBuzz.Keys.P.TremFeel, ff); kv.Set(NeoBuzz.Keys.P.TremDepth, 800);
                var ke = new KeysEngine(kv); ke.SetSampleRate(48000); Notes(ke.NoteOn);
                var mv = new ParamValues(NeoBuzz.Mallet.Params.Table); mv.Set(NeoBuzz.Mallet.P.TremSync, 6); mv.Set(NeoBuzz.Mallet.P.TremFeel, ff); mv.Set(NeoBuzz.Mallet.P.TremDepth, 800);
                var me = new MalletEngine(mv); me.SetSampleRate(48000); Notes(me.NoteOn);
                var fv = new ParamValues(NeoBuzz.Fm6.Params.Table); fv.Set(NeoBuzz.Fm6.P.LfoTime, 6); fv.Set(NeoBuzz.Fm6.P.LfoFeel, ff);
                var fe = new FmEngine(fv); fe.SetSampleRate(48000); Notes(fe.NoteOn);
                var vv = new ParamValues(NeoBuzz.Verb.Params.Table); vv.Set(NeoBuzz.Verb.P.PreSync, 7); vv.Set(NeoBuzz.Verb.P.PreFeel, ff);
                var ve = new VerbEngine(vv); ve.SetSampleRate(48000);
                var sv = Values(x => { Wet(x); Room(x, "Small room"); x.Set(NeoBuzz.Space.P.PreSync, 7); x.Set(NeoBuzz.Space.P.PreFeel, ff); });
                var se = Engine(sv, null, 48000);
                var bl = new float[256]; var br = new float[256];
                void Tempo(int b)
                {
                    double bpm = b >= Blocks / 2 ? 137.5 : 120;
                    if (b == Blocks / 2) { ke.Tempo = me.Tempo = fe.Tempo = ve.Tempo = bpm; kv.Set(NeoBuzz.Keys.P.TremFeel, (ff + 1) % 4); fv.Set(NeoBuzz.Fm6.P.LfoFeel, (ff + 1) % 4); vv.Set(NeoBuzz.Verb.P.PreFeel, (ff + 1) % 4); }
                }
                foreach (var (name, run) in new (string, Action<int>)[]
                {
                    ("Keys", b => { Tempo(b); Array.Copy(l, bl, Block); Array.Copy(r, br, Block); ke.Process(bl, br, Block); }),
                    ("Mallet", b => { Tempo(b); Array.Copy(l, bl, Block); Array.Copy(r, br, Block); me.Process(bl, br, Block); }),
                    ("FM6", b => { Tempo(b); Array.Copy(l, bl, Block); Array.Copy(r, br, Block); fe.Process(bl, br, Block); }),
                    ("Verb", b => { Tempo(b); Array.Copy(l, bl, Block); Array.Copy(r, br, Block); ve.Process(bl, br, Block); }),
                    ("Space", b => { Array.Copy(l, bl, Block); Array.Copy(r, br, Block); se.Process(bl, br, Block); }),
                })
                {
                    var (bytes, why) = AllocationCheck.Run(Blocks, run);
                    Assert.That(bytes, Is.EqualTo(0), $"{name} feel {ff}: {why}");
                }
            }
        }

        [Test]
        public void ASyncedPatchWithATempoAndFeelChangeAllocatesNothing()
        {
            var g = new PatchGraph();
            var keys = g.Add(NodeKind.Keys); var osc = g.Add(NodeKind.Osc);
            var lfo = g.Add(NodeKind.Lfo); lfo.Set(NodeInfo.LfoSync, 8); lfo.Global = true; lfo.Set(NodeInfo.LfoRetrig, 0);
            var sh = g.Add(NodeKind.SampleHold); sh.Set(NodeInfo.ShSync, 9);
            var dl = g.Add(NodeKind.Delay); dl.Set(NodeInfo.DelaySync, 7);
            var o = g.Add(NodeKind.Out);
            g.Connect(keys, 0, osc, 0); g.Connect(osc, 0, dl, 0); g.Connect(dl, 0, o, 0); g.Connect(lfo, 0, sh, 0); g.Connect(sh, 0, o, 0);
            var rt = new PatchRuntime(48000) { Voices = 2 };
            Assert.That(rt.SetGraph(g), Is.Null);
            rt.NoteOn(0, 57, 1f);
            var l = new float[64]; var r = new float[64];
            for (int feel = 0; feel < 4; feel++)
            {
                int ff = feel;
                var (bytes, why) = AllocationCheck.Run(Blocks, b =>
                {
                    if (b % 400 == 0) { lfo.Set(NodeInfo.LfoFeel, (ff + b / 400) % 4); dl.Set(NodeInfo.DelayFeel, (ff + b / 400) % 4); }
                    rt.SetTransport(b >= Blocks / 2 ? 137.5 : 120, true, b * 64 * 120.0 / (60 * 48000));
                    rt.ProcessBlock(l, r);
                });
                Assert.That(bytes, Is.EqualTo(0), $"feel {ff}: {why}");
            }
        }

        // ------------------------------------------------------------------------------------------ no click

        static double MaxSecondDifference(float[] x, int from, int to)
        {
            double m = 0;
            for (int i = Math.Max(2, from); i < Math.Min(to, x.Length); i++) m = Math.Max(m, Math.Abs(x[i] - 2.0 * x[i - 1] + x[i - 2]));
            return m;
        }

        static (float[] Plain, float[] Moved) Twice(Func<bool, float[]> render) => (render(false), render(true));

        [Test]
        public void ATempoOrFeelChangeInSyncMakesNoClickInEachInstrumentAndReverb()
        {
            const int frames = 96000, at = 48000;
            foreach (var (name, make) in new (string, Func<bool, float[]>)[]
            {
                ("Keys", moved =>
                {
                    var v = new ParamValues(NeoBuzz.Keys.Params.Table); v.Set(NeoBuzz.Keys.P.TremSync, 7); v.Set(NeoBuzz.Keys.P.TremDepth, 1000);
                    var e = new KeysEngine(v) { Tempo = 120 }; e.SetSampleRate(48000); e.NoteOn(1, 57, 0.8f);
                    return RenderBlocks(frames, at, (b) => { if (moved) { e.Tempo = 174; v.Set(NeoBuzz.Keys.P.TremFeel, 2); } }, (l, r, n) => e.Process(l, r, n));
                }),
                ("Mallet", moved =>
                {
                    var v = new ParamValues(NeoBuzz.Mallet.Params.Table); v.Set(NeoBuzz.Mallet.P.TremSync, 7); v.Set(NeoBuzz.Mallet.P.TremDepth, 1000);
                    var e = new MalletEngine(v) { Tempo = 120 }; e.SetSampleRate(48000); e.NoteOn(1, 57, 0.8f);
                    return RenderBlocks(frames, at, (b) => { if (moved) { e.Tempo = 174; v.Set(NeoBuzz.Mallet.P.TremFeel, 2); } }, (l, r, n) => e.Process(l, r, n));
                }),
                ("FM6", moved =>
                {
                    var v = new ParamValues(NeoBuzz.Fm6.Params.Table); v.Set(NeoBuzz.Fm6.P.LfoTime, 7);
                    var e = new FmEngine(v) { Tempo = 120 }; e.SetSampleRate(48000); e.NoteOn(1, 57, 0.8f);
                    return RenderBlocks(frames, at, (b) => { if (moved) { e.Tempo = 174; v.Set(NeoBuzz.Fm6.P.LfoFeel, 2); } }, (l, r, n) => e.Process(l, r, n));
                }),
                // The reverb's pre-delay is a delay line: moving it is a glide by design (the Pre-delay knob does it under automation too). So the reference is
                // the same move made with the knob, Free, and the synced move must be no harsher than that.
                ("Verb", moved =>
                {
                    var v = new ParamValues(NeoBuzz.Verb.Params.Table); v.Set(NeoBuzz.Verb.P.Mix, 1000);
                    var e = new VerbEngine(v) { Tempo = 120 }; e.SetSampleRate(48000);
                    if (!moved) { v.Set(NeoBuzz.Verb.P.PreDelay, NeoBuzz.Verb.Params.Table[NeoBuzz.Verb.P.PreDelay].Raw(125)); }
                    else { v.Set(NeoBuzz.Verb.P.PreSync, 8); }
                    return RenderBlocks(frames, at, (b) =>
                    {
                        if (!moved) v.Set(NeoBuzz.Verb.P.PreDelay, NeoBuzz.Verb.Params.Table[NeoBuzz.Verb.P.PreDelay].Raw(57.5));
                        else { e.Tempo = 174; v.Set(NeoBuzz.Verb.P.PreFeel, 2); }
                    }, (l, r, n) => e.Process(l, r, n), sine: true);
                }),
            })
            {
                var (plain, moved) = Twice(make);
                // The second difference around the change, against the loudest the same render reaches anywhere with nothing changed.
                double steady = name == "Verb" ? MaxSecondDifference(plain, at - 64, at + 24000) : MaxSecondDifference(plain, 4800, frames), around = MaxSecondDifference(moved, at - 64, at + 24000);
                Measure.Report($"{name}: second difference {around:E2} around a tempo and Feel change, {steady:E2} at most with none");
                Assert.That(around, Is.LessThanOrEqualTo(steady * 1.5 + 1e-6), name + ": no click at the change");
            }
        }

        [Test]
        public void ATempoOrFeelChangeInSyncMakesNoClickInSpace()
        {
            const int frames = 96000, at = 48000, blk = 128;
            float[] Go(bool synced)
            {
                var v = Values(x => { Wet(x); Room(x, "Small room"); if (synced) x.Set(NeoBuzz.Space.P.PreSync, 8); else Set(x, NeoBuzz.Space.P.PreDelay, 125); });
                var e = new SpaceEngine(v, null) { Tempo = 120 };
                e.SetSampleRate(48000); e.BuildNow();
                var x = new float[frames]; for (int i = 0; i < frames; i++) x[i] = (float)(0.3 * Math.Sin(2 * Math.PI * 220 * i / 48000.0));
                var (y, _) = Run(e, x, x, blk, b =>
                {
                    if (b * blk != at) return;
                    if (synced) { e.Tempo = 174; v.Set(NeoBuzz.Space.P.PreFeel, 2); } else Set(v, NeoBuzz.Space.P.PreDelay, 57.5);
                    e.Poll(); e.BuildNow();
                });
                return y;
            }
            double free = MaxSecondDifference(Go(false), at - 64, at + 24000), sync = MaxSecondDifference(Go(true), at - 64, at + 24000);
            Measure.Report($"Space: second difference {sync:E2} around a synced tempo and Feel change, {free:E2} for the same move with the knob");
            Assert.That(sync, Is.LessThanOrEqualTo(free * 1.25 + 1e-6));
        }

        static float[] RenderBlocks(int frames, int changeAt, Action<int> change, Action<float[], float[], int> process, bool sine = false)
        {
            var y = new float[frames];
            var l = new float[256]; var r = new float[256];
            for (int pos = 0; pos < frames; pos += 128)
            {
                if (pos == changeAt) change(pos);
                for (int i = 0; i < 128; i++) { float s = sine ? (float)(0.3 * Math.Sin(2 * Math.PI * 220 * (pos + i) / 48000.0)) : 0; l[i] = s; r[i] = s; }
                process(l, r, 128);
                Array.Copy(l, 0, y, pos, 128);
            }
            return y;
        }
    }
}
