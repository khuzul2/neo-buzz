using System.Diagnostics;
using NeoBuzz.Dsp;
using NeoBuzz.DyeEssence;
using NeoBuzz.Sampler;
using NeoBuzz.Patch;
using NeoBuzz.TestSupport;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// Neo Patch, the global code review (CR5, #309): the background compile reads the graph inside its lock, the compiler thread starts with the
    /// runtime and ends with it, the audio thread only signals, a note-off during a steal ends the note, Volume is smoothed, a compile that adopts
    /// state keeps whether it has run, and a voice reads the live sample rate.
    /// </summary>
    [TestFixture]
    public class NeoPatchReviewTests
    {
        const int Rate = Measure.Rate;

        static double PeakOf(PatchRuntime rt, int blocks)
        {
            var l = new float[PatchRuntime.Block];
            var r = new float[PatchRuntime.Block];
            double peak = 0;
            for (int b = 0; b < blocks; b++)
            {
                rt.ProcessBlock(l, r);
                for (int i = 0; i < l.Length; i++) peak = Math.Max(peak, Math.Max(Math.Abs(l[i]), Math.Abs(r[i])));
            }
            return peak;
        }

        static void WaitIdle(PatchRuntime rt)
        {
            var sw = Stopwatch.StartNew();
            while (rt.Compiling && sw.ElapsedMilliseconds < 30000) Thread.Sleep(0);
            Assert.That(rt.Compiling, Is.False, "the compile finished");
        }

        // ------------------------------------------------------------------ MAC-1 / AGT-5: the stale graph

        [Test]
        public void ABackgroundCompileNeverPublishesAGraphThatSetGraphReplacedMeanwhile()
        {
            // The worker is held where it used to read the graph (before the lock) until the main thread has set the preset: the patch that
            // ends up compiled and heard must be the preset, every time.
            for (int i = 0; i < 1000; i++) Loop(i);

            static void Loop(int i)
            {
                using var rt = new PatchRuntime(48000f, LaneKind.Auto, 16) { Voices = 16, Volume = 1f };
                var preset = PatchPresets.Build(0);
                rt.SetGraph(new PatchGraph());
                using var inHook = new SemaphoreSlim(0);
                using var go = new SemaphoreSlim(0);
                rt.TestBeforeRecompileLock = () => { inHook.Release(); go.Wait(); };
                rt.SetSampleRate(44100f);                              // asks the worker for a compile of the (still empty) graph
                Assert.That(inHook.Wait(30000), Is.True, $"loop {i}: the worker reached the hook");
                rt.SetGraph(preset);                                   // the main thread gets in between
                int nodes = rt.Current.Nodes;
                go.Release();
                WaitIdle(rt);
                Assert.That(rt.Current.Nodes, Is.EqualTo(nodes), $"loop {i}: the published patch is still the preset's");
                Assert.That(nodes, Is.EqualTo(preset.Nodes.Count), $"loop {i}: it is the preset");
                rt.NoteOn(0, 60, 0.8f);
                Assert.That(PeakOf(rt, 40), Is.GreaterThan(0.001), $"loop {i}: the preset sounds");
            }
        }

        // ------------------------------------------------------------------ MAC-6 / AGT-3: threads

        [Test]
        public void FiftyEnginesMadeAndDisposedLeaveNoCompilerThread()
        {
            var made = new List<PatchRuntime>();
            for (int i = 0; i < 50; i++)
            {
                var v = new ParamValues(NeoBuzz.Patch.Params.Table);
                v.Set(NeoBuzz.Patch.P.Voices, 16);
                var e = new PatchEngine(v, 44100f);
                e.SetGraph(PatchPresets.Build(0));
                e.Prepare();
                made.Add(e.Runtime);
                e.Dispose();
            }
            Assert.That(made.Count(r => r.WorkerRunning), Is.EqualTo(0), "compiler threads still alive after 50 engines were disposed");
        }

        [Test]
        public void ARuntimeNobodyDisposedEndsItsThreadWhenItIsCollected()
        {
            var threadOf = new List<WeakReference>();
            void Make() { for (int i = 0; i < 5; i++) threadOf.Add(new WeakReference(new PatchRuntime(Rate))); }
            Make();
            var sw = Stopwatch.StartNew();
            while (threadOf.Any(w => w.IsAlive) && sw.ElapsedMilliseconds < 10000) { GC.Collect(); GC.WaitForPendingFinalizers(); Thread.Sleep(10); }
            Assert.That(threadOf.Count(w => w.IsAlive), Is.EqualTo(0), "the compiler thread does not keep a runtime alive");
        }

        // ------------------------------------------------------------------ MAC-9 / AGT-4: the audio thread only signals

        [Test]
        public void TheFirstBlockAt44100AndAVoicesChangeAllocateNothingOnTheAudioThread()
        {
            var l = new float[128];
            var r = new float[128];
            long Cycle()
            {
                var v = new ParamValues(NeoBuzz.Patch.Params.Table);
                using var e = new PatchEngine(v, 48000f);
                e.SetGraph(PatchPresets.Build(0));
                var sw = Stopwatch.StartNew();
                while (e.Busy && sw.ElapsedMilliseconds < 30000) Thread.Sleep(1);
                e.NoteOn(0, 60, 0.8f);
                for (int b = 0; b < 300; b++) e.Process(l, r, 128);
                GC.Collect(); GC.WaitForPendingFinalizers();
                long before = GC.GetAllocatedBytesForCurrentThread();
                e.SetSampleRate(44100f);                                  // what the machine's first Work does at the host's rate
                e.Process(l, r, 128);
                v.Set(NeoBuzz.Patch.P.Voices, 16);                        // Voices 8 → 16
                e.Process(l, r, 128);
                long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                WaitIdle(e.Runtime);
                return bytes;
            }
            Cycle();                                                      // the process-wide first uses (JIT, statics) are not the engine's
            long best = long.MaxValue;
            for (int attempt = 0; attempt < 3 && best != 0; attempt++) best = Math.Min(best, Cycle());
            Measure.Report($"Neo Patch: first block at 44.1 kHz and Voices 8 -> 16 on the audio thread: {best} bytes");
            Assert.That(best, Is.EqualTo(0));
        }

        /// <summary>Keys → Osc → VCA(envelope with a release of <paramref name="release"/> s) → Out: a voice that sounds until its release is over.</summary>
        static PatchGraph Tone(float release = 0.3f, int shape = 0)
        {
            var g = new PatchGraph();
            var k = g.Add(NodeKind.Keys);
            var o = g.Add(NodeKind.Osc); o.Set(NodeInfo.OscShape, shape);
            var e = g.Add(NodeKind.Envelope); e.Set(NodeInfo.EnvA, 0.0005f); e.Set(NodeInfo.EnvS, 1f); e.Set(NodeInfo.EnvR, release);
            var v = g.Add(NodeKind.Vca);
            var s = g.Add(NodeKind.Out); s.Set(NodeInfo.OutLevel, 0.5f);
            g.Connect(k, 0, o, NodeInfo.OscInPitch);
            g.Connect(k, 1, e, NodeInfo.EnvInGate);
            g.Connect(o, 0, v, NodeInfo.VcaInAudio);
            g.Connect(e, 0, v, NodeInfo.VcaInCv);
            g.Connect(v, 0, s, 0);
            return g;
        }

        // ------------------------------------------------------------------ MAC-5: the stuck note

        [Test]
        public void ANoteOffDuringAStealFadeEndsTheNoteThatTheFadeLetsIn()
        {
            using var rt = new PatchRuntime(Rate, LaneKind.Auto, 16) { Voices = 16, Volume = 1f };
            rt.SetGraph(Tone(0.3f));
            for (int k = 0; k < 16; k++) rt.NoteOn(k, 48 + k, 0.8f);
            PeakOf(rt, 40);
            Assert.That(rt.ActiveVoices, Is.EqualTo(16), "16 voices sounding");
            for (int k = 0; k < 16; k++) rt.NoteOff(k);
            PeakOf(rt, 4);                                            // all 16 are in their release: none is free
            rt.NoteOn(16, 70, 0.8f);                                  // the 17th steals one, and ends in the same host block
            rt.NoteOff(16);
            PeakOf(rt, Rate / PatchRuntime.Block);                    // one second
            Assert.That(rt.ActiveVoices, Is.EqualTo(0), "the 17th note ended with its key: nothing sounds after 1 s");
            Assert.That(rt.HeldNotes, Is.EqualTo(0));
        }

        // ------------------------------------------------------------------ MAC-3: Volume

        /// <summary>Energy above 2 kHz relative to a 220 Hz sine, dB (Hann-windowed spectrum of the last 65536 samples).</summary>
        static double ZipperDb(float[] y)
        {
            int n = 1 << 16;
            var w = new float[n];
            for (int i = 0; i < n; i++) w[i] = (float)(y[y.Length - n + i] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / n)));
            var mag = Fft.Magnitudes(w, 0, n);
            int k220 = (int)Math.Round(220.0 * n / Rate), k2k = (int)Math.Round(2000.0 * n / Rate);
            double sine = 0, high = 0;
            for (int k = k220 - 40; k <= k220 + 40; k++) sine += mag[k] * mag[k];
            for (int k = k2k; k < mag.Length; k++) high += mag[k] * mag[k];
            return 10 * Math.Log10(high / sine);
        }

        [Test]
        public void VolumeSteppedEveryHostBlockMakesNoZipperNoise()
        {
            // A 220 Hz sine through the machine, Volume stepped between -40 dB and 0 dB at every host block (256 samples): the gain ramps over
            // 20 ms, so nothing reaches above 2 kHz (under -60 dB).
            var v = new ParamValues(NeoBuzz.Patch.Params.Table);
            var table = NeoBuzz.Patch.Params.Table[NeoBuzz.Patch.P.Volume];
            int low = table.Raw(-40.0), high = table.Raw(0.0);
            using var e = new PatchEngine(v, Rate);
            e.SetGraph(Tone(1f, shape: 2));
            e.NoteOn(0, 57, 1f);
            const int block = 256;
            var y = new float[8192 + (1 << 16)];
            var l = new float[block];
            var r = new float[block];
            for (int pos = 0, b = 0; pos < y.Length; pos += block, b++)
            {
                v.Set(NeoBuzz.Patch.P.Volume, b % 2 == 0 ? high : low);
                e.Process(l, r, block);
                Array.Copy(l, 0, y, pos, Math.Min(block, y.Length - pos));
            }
            double z = ZipperDb(y);
            Measure.Report($"Neo Patch, Volume -40 dB <-> 0 dB at every host block on a 220 Hz sine: energy above 2 kHz {z:F1} dB re the sine");
            Assert.That(z, Is.LessThan(-60));
        }

        // ------------------------------------------------------------------ MAC-21: a node that adopts state has not run yet

        static float PeakOf(float[] y) => y.Max(Math.Abs);

        static float[] RenderCompiledTimes(PatchGraph g, int compiles, int frames, SampleLayer user = null)
        {
            using var rt = new PatchRuntime(Rate, LaneKind.Auto, 16) { Voices = 8, Volume = 1f, UserSample = user };
            for (int i = 0; i < compiles; i++) Assert.That(rt.SetGraph(g), Is.Null);
            for (int k = 0; k < 3; k++) rt.NoteOn(k, 48 + 7 * k, 0.8f);
            var y = new float[frames];
            var l = new float[PatchRuntime.Block];
            var r = new float[PatchRuntime.Block];
            for (int pos = 0; pos < frames; pos += PatchRuntime.Block)
            {
                rt.ProcessBlock(l, r);
                Array.Copy(l, 0, y, pos, Math.Min(PatchRuntime.Block, frames - pos));
            }
            return y;
        }

        [Test]
        public void ACompileThatAdoptsFromAPatchThatNeverRanLeavesTheGlobalNodesTheirFirstRun()
        {
            // Two compiles before the first block (the normal start-up sequence): the second adopts the first's nodes, which have not run.
            // The render must equal that of a single compile, for every preset (the ones with a global LFO, filter or echo included).
            // A global Sample node plays from its first run; a Delay node starts its delay time from its first run.
            var own = Tone(0.3f);
            var smp = own.Add(NodeKind.Sample); smp.Global = true; smp.Set(NodeInfo.SampleSource, SampleSources.Count); smp.Set(NodeInfo.SampleLoop, 1f);
            var dly = own.Add(NodeKind.Delay); dly.Global = true;
            own.Connect(smp, 0, dly, 0);
            own.Connect(dly, 0, own.Nodes.First(n => n.Kind == NodeKind.Out), 0);
            var sine = new float[4800];
            for (int i = 0; i < sine.Length; i++) sine[i] = (float)Math.Sin(2 * Math.PI * 440 * i / Rate) * 0.5f;
            var layer = SampleSources.Layer("sine", sine, null, Rate);
            var one = RenderCompiledTimes(own, 1, 24000, layer);
            Assert.That(PeakOf(one), Is.GreaterThan(0.01f), "the global sample plays after one compile");
            Assert.That(RenderCompiledTimes(own, 2, 24000, layer).SequenceEqual(one), Is.True, "and after two");
            int withGlobal = 0;
            for (int i = 0; i < PatchPresets.Names.Length; i++)
            {
                var g = PatchPresets.Build(i);
                if (g.Nodes.Any(n => n.GlobalSetting)) withGlobal++;
                var once = RenderCompiledTimes(g, 1, 24000);
                var twice = RenderCompiledTimes(g, 2, 24000);
                Assert.That(twice.SequenceEqual(once), Is.True, $"{PatchPresets.Names[i]}: two compiles before the first block sound as one");
            }
            Measure.Report($"Neo Patch: {PatchPresets.Names.Length} presets, compiled twice before the first block, equal to one compile ({withGlobal} with a node set to global)");
        }

        // ------------------------------------------------------------------ MAC-22: the voice reads the live sample rate

        [TestCase(96000f)]
        [TestCase(44100f)]
        [TestCase(48000f)]
        public void TheStealFadeIsThreeMillisecondsAtTheRuntimesRate(float rate)
        {
            // The voice is made at 48 kHz (the constructor's rate) in a runtime that runs at <rate>: its fade must follow the runtime.
            var rt = new PatchRuntime(rate, LaneKind.Auto, 16);
            var voice = new PatchVoice(48000f, rt);
            var ctx = new PatchContext();
            voice.NoteOn(60f, 0.8f, 0, 1, float.NaN);
            voice.Prepare(ctx, 0, 1f);
            voice.Finish(ctx, 0);
            voice.NoteOn(64f, 0.8f, 0, 1, float.NaN);                 // a second note on a sounding voice: the steal fade
            int blocks = 0;                                            // blocks the fade took before the new note began
            for (; blocks < 100; blocks++)
            {
                voice.Prepare(ctx, 0, 1f);
                if (voice.Fresh) break;                                // this block began the new note
                voice.Finish(ctx, 0);
            }
            double ms = blocks * PatchContext.Block * 1000.0 / rate;
            double blockMs = PatchContext.Block * 1000.0 / rate;
            Measure.Report($"Neo Patch steal fade at {rate:F0} Hz: {ms:F2} ms in {blocks} blocks of {blockMs:F2} ms");
            Assert.That(ms, Is.EqualTo(3.0).Within(blockMs), $"steal fade at {rate} Hz");
            rt.Dispose();
        }

        // ------------------------------------------------------------------ MAC-29: the nodes' names in the presets' comments

        [Test]
        public void PresetCommentsNameTheNodesAsTheEditorDoes()
        {
            // A comment that names a node with more than one word ("Voice Sum", "Sample and Hold") writes it as the node's name is written.
            var names = Enum.GetValues<NodeKind>().Select(k => NodeInfo.For(k).Name).Where(n => n.Contains(' ')).Distinct().ToList();
            Assert.That(names, Does.Contain("Voice Sum"));
            for (int i = 0; i < PatchPresets.Comments.Length; i++)
                foreach (var n in names)
                    foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(PatchPresets.Comments[i], "\\b" + System.Text.RegularExpressions.Regex.Escape(n) + "\\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                        Assert.That(m.Value, Is.EqualTo(n), $"{PatchPresets.Names[i]}: the comment writes the \"{n}\" node's name differently");
        }
    }
}
