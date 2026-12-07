// CR17 (AUD2, #321): what an engine owns is released with it, the Neo Looper's waveform shows while it records, and no engine keeps a mutable static
// that one instance or test could change for every other. The machine-level gates (a public Dispose() means IDisposable, a Timer or Thread owner
// is disposable, the host collects a deleted Looper, 2 s of Work with a missing device allocates nothing) are in ReBuzz.Studio.Tests/MachineReleaseTests.cs.

using System.Reflection;
using System.Runtime.CompilerServices;
using NeoBuzz.Dsp;
using NeoBuzz.Looper;

namespace NeoBuzz.MachineTests
{
    [TestFixture]
    public class MachineReleaseTests
    {
        // ------------------------------------------------------------------------------------------------------------ the Looper's engine

        [MethodImpl(MethodImplOptions.NoInlining)]
        static (WeakReference Engine, Thread Worker) MakeAndRelease()
        {
            var v = LooperRig.Fresh();
            var e = new LooperEngine(v);
            e.SetSampleRate(LooperRig.Rate);
            e.StartWorker();
            var worker = (Thread)typeof(LooperEngine).GetField("worker", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(e)!;
            Assert.That(worker.IsAlive, "the pool's worker runs once started");
            var weak = new WeakReference(e);
            e.Dispose();
            return (weak, worker);
        }

        [Test]
        public void AReleasedLooperEngineEndsItsWorkerAndIsCollected()
        {
            var (weak, worker) = MakeAndRelease();
            Assert.That(worker.Join(5000), Is.True, "the worker thread of a disposed engine ends");
            for (int i = 0; i < 4 && weak.IsAlive; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            Assert.That(weak.IsAlive, Is.False, "the engine and its pool (up to 320 MB) are collected once released: nothing roots them");
        }

        // ------------------------------------------------------------------------------------------------------------ the waveform while recording

        [Test]
        public void TheLoopersWaveShowsWhileItRecordsAndBeforeTheTakeCloses()
        {
            var v = LooperRig.Fresh();
            var e = LooperRig.Engine(v);
            int n = LooperRig.Rate;                     // one second, the take never closed
            var x = Measure.Sine(220, n, 0.5);
            var min = new float[64];
            var max = new float[64];
            Assert.That(e.Wave(0, 64, min, max), Is.False, "nothing recorded yet: no wave");
            LooperRig.Render(e, v, x, (float[])x.Clone(), ChopRig.Constant(120), 256, new[] { new LooperRig.Trig(0, P.Record) });
            Assert.That(e.State, Is.EqualTo(LooperState.Recording), "the take is still open");
            Assert.That(e.LoopFrames, Is.Zero, "the loop has no length yet");
            Assert.That(e.RecordedFrames, Is.GreaterThan(n - 512), "the frames recorded so far are readable");
            Assert.That(e.Wave(0, 64, min, max), Is.True, "Wave(0, ...) returns the peaks of what is recorded");
            float peak = 0;
            int filled = 0;
            for (int i = 0; i < 64; i++)
            {
                peak = Math.Max(peak, Math.Max(max[i], -min[i]));
                if (max[i] - min[i] > 0.1f) filled++;
            }
            TestContext.Out.WriteLine($"Wave while recording: {e.RecordedFrames} frames recorded, peak {peak:0.000}, {filled} of 64 columns filled");
            Assert.That(peak, Is.InRange(0.45f, 0.55f), "the peaks are those of the recorded sine");
            Assert.That(filled, Is.EqualTo(64), "every column has the signal in it");
        }

        // ------------------------------------------------------------------------------------------------------------ no mutable statics

        /// <summary>The mutable statics the engines may keep, with why: caches made once, the one worker of a builder, a per-thread scratch, and the two hooks the editor installs.</summary>
        static readonly Dictionary<string, string> Allowed = new()
        {
            ["NeoBuzz.Dsp.NoteText.<Source>k__BackingField"] = "the editor installs how a note is named, once",
            ["NeoBuzz.Sampler.SamplerText.<SongWaveName>k__BackingField"] = "the editor installs how a song wave is named, once",
            ["NeoBuzz.Sampler.SamplerText.installed"] = "set once with the hook above",
            ["NeoBuzz.Fm6.FmText.installed"] = "set once: the text hooks are installed once",
            ["NeoBuzz.Pulse.PulseText.installed"] = "set once: the text hooks are installed once",
            ["NeoBuzz.Pulse.PulseEngine.globalFreeSalt"] = "a counter that makes each engine's free-running seed different",
            ["NeoBuzz.RandomMachine.RandomEngine.autoSeedSeq"] = "a counter that makes each engine's automatic seed different",
            ["NeoBuzz.Sampler.BuiltIns.started"] = "the built-in waves are made once, by one thread",
            ["NeoBuzz.Sampler.BuiltIns.ready"] = "the built-in waves are made once, by one thread",
            ["NeoBuzz.Eq.EqDesign.scratch"] = "[ThreadStatic]: a design's scratch, one per thread",
            ["NeoBuzz.Amp.AmpBuilder.worker"] = "the one builder thread of every Amp",
            ["NeoBuzz.Space.SpaceBuilder.worker"] = "the one builder thread of every Space",
            ["NeoBuzz.DyeEssence.FxBuilder.worker"] = "the one builder thread of every Dye Essence",
            ["NeoBuzz.Patch.PatchEditModel.clipboard"] = "the editor's clipboard: one for the editor",
            // The evaluation tool (tools/PitchEval, Am1.cs) assigns these five from its own code. Making them fixed means changing that tool,
            // which CR17's paths do not cover: they stay until the paths are widened (reported on #321).
            ["NeoBuzz.AudioToMidi.AudioMidiEngine.CalConfidence"] = "set by tools/PitchEval (AM1_CONF)",
            ["NeoBuzz.AudioToMidi.AudioMidiEngine.Probe"] = "set by tools/PitchEval (the drum bands' probe)",
            ["NeoBuzz.AudioToMidi.AudioMidiEngine.EstimateProbe"] = "set by tools/PitchEval (the pitch estimate probe)",
            ["NeoBuzz.AudioToMidi.MelodyNotes.GateDb"] = "set by tools/PitchEval (AM1_GATE)",
            ["NeoBuzz.AudioToMidi.MelodyNotes.RiseRatio"] = "set by tools/PitchEval (AM1_RISE)",
        };

        static bool IsEngineNamespace(string ns) =>
            ns != null && ns.StartsWith("NeoBuzz", StringComparison.Ordinal)
            && !ns.StartsWith("NeoBuzz.MachineTests", StringComparison.Ordinal)
            && !ns.StartsWith("NeoBuzz.TestSupport", StringComparison.Ordinal)
            && !ns.StartsWith("NeoBuzz.Editor", StringComparison.Ordinal)
            && !ns.StartsWith("NeoBuzz.ManifestEditor", StringComparison.Ordinal);

        static IEnumerable<FieldInfo> MutableStatics()
        {
            const BindingFlags all = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            foreach (var t in typeof(LooperEngine).Assembly.GetTypes())
            {
                if (!IsEngineNamespace(t.Namespace) || t.IsDefined(typeof(CompilerGeneratedAttribute), false)) continue;
                for (var d = t.DeclaringType; d != null; d = d.DeclaringType)
                    if (d.IsDefined(typeof(CompilerGeneratedAttribute), false)) goto next;
                foreach (var f in t.GetFields(all))
                {
                    if (f.IsLiteral || f.IsInitOnly) continue;
                    yield return f;
                }
            next:;
            }
        }

        [Test]
        public void NoEngineKeepsAMutableStaticOutsideTheAllowList()
        {
            var found = MutableStatics().Select(f => f.DeclaringType!.FullName + "." + f.Name).OrderBy(s => s, StringComparer.Ordinal).ToList();
            TestContext.Out.WriteLine(found.Count + " mutable statics in the engine namespaces:\n  " + string.Join("\n  ", found));
            var extra = found.Where(f => !Allowed.ContainsKey(f)).ToList();
            Assert.That(extra, Is.Empty, "a mutable static is shared by every instance and every test: make it const or static readonly, or give the engine its own setting");
            Assert.That(Allowed.Keys.Where(k => !found.Contains(k)), Is.Empty, "an allow-list entry that no longer exists is removed from the list");
        }
    }
}
