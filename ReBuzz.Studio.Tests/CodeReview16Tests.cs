// Fork (code review CR16, findings MAC-12, MAC-13, MAC-14): Neo Plug and a sample that is not a number.
//   MAC-12: a host rate that differs from the plug-in's posts one re-activation to PlugMain, not one closure and one queue lock per block.
//   MAC-13: a NaN or infinity from one machine does not stay in the state of every Neo effect after it (NeoMachineBase.Split), nor come out of a
//           hosted plug-in (PlugCore.Render).
//   MAC-14: while blocks come in, the plug-in's own window flushing a value does not take the gate from the audio thread (a zeroed block); a state
//           save that holds the gate repeats the last block once.
// The Neo Plug tests need the plug-in host's library and test plug-ins for the render loops (tools/ci-plugin-host.sh) and are skipped without them.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using Avalonia.Headless.NUnit;
using Buzz.MachineInterface;
using BuzzGUI.Interfaces;
using NUnit.Framework;
using ReBuzz.Core;
using static ReBuzz.Studio.Tests.AudioHygieneTests;

namespace ReBuzz.Studio.Tests
{
    public class CodeReview16Tests
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        static ReBuzzCore Core => AudioHygieneTests.Core;

        static MachineCore Add(string gear, string instrument, string name)
        {
            Core.SongCore.CreateMachine(gear, instrument, name, null, null, null, -1, 0.3f, 0.3f);
            var machine = Core.SongCore.MachinesList.FirstOrDefault(m => m.Name == name);
            Assert.That(machine, Is.Not.Null, $"{gear} loads");
            return machine!;
        }

        /// <summary>The PlugCore a Neo Plug machine holds (internal to its assembly, so by reflection).</summary>
        static object PlugCoreOf(MachineCore m)
        {
            var core = m.ManagedMachine.GetType().GetField("core", Any)?.GetValue(m.ManagedMachine);
            Assert.That(core, Is.Not.Null, "the machine's PlugCore");
            return core!;
        }

        static T Field<T>(object o, string name) => (T)o.GetType().GetField(name, Any)!.GetValue(o)!;

        static TDelegate Method<TDelegate>(object o, string name) where TDelegate : Delegate =>
            (TDelegate)Delegate.CreateDelegate(typeof(TDelegate), o, o.GetType().GetMethod(name, Any)!);

        // ------------------------------------------------------------------ MAC-12

        [AvaloniaTest]
        public void AHostRateThatDiffersPostsOneReactivationAndAllocatesNothingFor100Blocks()
        {
            NewSong();
            var m = Add("Neo Plug", null, "CR16 Rate Plug");
            try
            {
                var core = PlugCoreOf(m);
                int posts = 0;
                Action first = null;
                core.GetType().GetField("Poster", Any)!.SetValue(core, (Action<Action>)(job => { posts++; first ??= job; }));
                var request = Method<Func<int, bool>>(core, "RequestReactivate");
                int hostRate = Field<int>(core, "rate") + 1000;

                Assert.That(request(hostRate), Is.True, "the first block of a mismatch asks");
                long before = GC.GetAllocatedBytesForCurrentThread();
                int asked = 0;
                for (int block = 0; block < 100; block++)
                    if (request(hostRate)) asked++;
                long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                TestContext.Out.WriteLine($"[cr16] 100 blocks of rate mismatch: {bytes} B allocated, {posts} job(s) posted, {asked} more asked");
                Assert.That(bytes, Is.EqualTo(0), "no closure per block");
                Assert.That(posts, Is.EqualTo(1), "the queue holds one job (queue length <= 1)");
                Assert.That(asked, Is.EqualTo(0));

                first!();   // PlugMain has run it: the next mismatch asks again
                Assert.That(request(hostRate), Is.True, "once the job has run, a mismatch that is still there asks again");
                Assert.That(posts, Is.EqualTo(2));
                Assert.That(request(Field<int>(core, "rate")), Is.False, "no mismatch, no job");
            }
            finally { NewSong(); }
        }

        // ------------------------------------------------------------------ MAC-14

        [AvaloniaTest]
        public void ThePlugInsOwnWindowFlushesOnlyWhenNoBlockHasComeInForAMoment()
        {
            NewSong();
            var m = Add("Neo Plug", null, "CR16 Flush Plug");
            try
            {
                var core = PlugCoreOf(m);
                var due = Method<Func<long, bool>>(core, "FlushDue");
                long now = Environment.TickCount64;
                core.GetType().GetField("lastRender", Any)!.SetValue(core, now);
                Assert.That(due(now), Is.False, "a block has just come in");
                Assert.That(due(now + 100), Is.False, "audio is running");
                Assert.That(due(now + 250), Is.True, "no block for 250 ms: the audio has stopped, the flush applies the edit");
            }
            finally { NewSong(); }
        }

        static string PlugName(string gear, string contains) =>
            Core.Instruments.FirstOrDefault(i => i.MachineDLL?.Name == gear && i.Name != null && i.Name.Contains(contains))?.Name;

        static Sample[] Sine(int n, int at)
        {
            var s = new Sample[n];
            for (int i = 0; i < n; i++) s[i] = new Sample(12000f * MathF.Sin((at + i) * 2f * MathF.PI * 440f / 44100f));
            return s;
        }

        static bool Zeroed(Sample[] x, int n)
        {
            for (int i = 0; i < n; i++) if (x[i].L != 0 || x[i].R != 0) return false;
            return true;
        }

        /// <summary>A Neo Plug FX hosting the test gain, opened; its PlugCore. Ignores the test without the plug-in host.</summary>
        static (MachineCore Machine, object Core) HostedGain()
        {
            string gain = PlugName("Neo Plug FX", "NeoPlug Test Gain");
            if (gain == null) Assert.Ignore("the plug-in host's library or test plug-ins aren't here");
            var m = Add("Neo Plug FX", gain, "CR16 Gain Plug");
            var core = PlugCoreOf(m);
            var isOpen = core.GetType().GetProperty("IsOpen", Any)!;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!(bool)isOpen.GetValue(core)! && clock.ElapsedMilliseconds < 20000) Thread.Sleep(20);
            Assert.That((bool)isOpen.GetValue(core)!, Is.True, "the test gain opened");
            return (m, core);
        }

        [AvaloniaTest]
        public void NoBlockIsZeroedWhileThePlugInsWindowFlushesAndAStateSaveRepeatsTheLastBlock()
        {
            NewSong();
            var (m, core) = HostedGain();
            try
            {
                var render = Method<Func<Sample[], Sample[], Sample[], int, bool>>(core, "Render");
                var gate = Field<object>(core, "Gate");
                var due = Method<Func<long, bool>>(core, "FlushDue");
                const int N = 256;
                var output = new Sample[N];
                int at = 0;
                // Warm up past the plug-in's own latency (64 samples), so every block after it carries sound.
                for (int b = 0; b < 8; b++) { render(Sine(N, at), null, output, N); at += N; }

                // The pump's flush path on another thread, as PlugCore.Pump runs it each time the plug-in's window changes a value.
                int flushes = 0, zeroed = 0;
                using var stop = new CancellationTokenSource();
                var pump = new Thread(() =>
                {
                    while (!stop.IsCancellationRequested)
                    {
                        if (due(Environment.TickCount64)) { lock (gate) { Interlocked.Increment(ref flushes); Thread.Sleep(3); } }
                        Thread.Sleep(1);
                    }
                }) { IsBackground = true };
                pump.Start();
                for (int b = 0; b < 400; b++)
                {
                    render(Sine(N, at), null, output, N);
                    at += N;
                    if (Zeroed(output, N)) zeroed++;
                    Thread.Sleep(1);
                }
                stop.Cancel();
                pump.Join();
                TestContext.Out.WriteLine($"[cr16] 400 blocks while the flush path ran: {zeroed} zeroed, {flushes} flushes taken");
                Assert.That(zeroed, Is.EqualTo(0), "no block zeroed while audio runs");
                Assert.That(flushes, Is.EqualTo(0), "the flush waited for the audio to stop");

                // A state save holds the gate: the block is the last one again, once; the next is silent.
                render(Sine(N, at), null, output, N); at += N;
                var last = (Sample[])output.Clone();
                bool again, next;
                var again1 = new Sample[N];
                var again2 = new Sample[N];
                using (var held = new ManualResetEventSlim())
                using (var release = new ManualResetEventSlim())
                {
                    var saver = new Thread(() => { lock (gate) { held.Set(); release.Wait(5000); } }) { IsBackground = true };
                    saver.Start();
                    Assert.That(held.Wait(5000), Is.True);
                    again = render(Sine(N, at), null, again1, N);
                    next = render(Sine(N, at + N), null, again2, N);
                    release.Set();
                    saver.Join();
                }
                Assert.That(again, Is.True);
                Assert.That(again1.SequenceEqual(last), Is.True, "the last block is repeated once");
                Assert.That(Zeroed(again2, N), Is.True, "and then silence");
                Assert.That(next, Is.False);
            }
            finally
            {
                Core.SongCore.DeleteMachines(new[] { (IMachine)m });
                NewSong();
            }
        }

        // ------------------------------------------------------------------ MAC-13

        /// <summary>The names of the effects that take a main input and give a made output (meters, analysers and routers pass audio unchanged, and are exempt).</summary>
        static List<string> Effects() => Core.MachineDLLs.Values
            .Where(d => d?.Info != null && d.Info.Type == MachineType.Effect && d.Name.StartsWith("Neo "))
            .Select(d => d.Name)
            .Where(n => !new[] { "Analyzer", "Scope", "Follow", "Split", "Plug", "to MIDI", "Audio" }.Any(x => n.Contains(x)))
            .OrderBy(n => n).ToList();

        /// <summary>Calls the machine's Work on one block, whichever of the two shapes it has; whether it says it has sound.</summary>
        static bool Work(object machine, Sample[] input, Sample[] output, int n)
        {
            foreach (var w in machine.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public).Where(x => x.Name == "Work"))
            {
                var p = w.GetParameters();
                if (p.Length != 4 || p[3].ParameterType != typeof(WorkModes)) continue;
                if (p[0].ParameterType == typeof(Sample[]) && p[1].ParameterType == typeof(Sample[]))
                    return (bool)w.Invoke(machine, new object[] { output, input, n, WorkModes.WM_READWRITE })!;
                if (p[0].ParameterType == typeof(IList<Sample[]>) && p[1].ParameterType == typeof(IList<Sample[]>))
                    return (bool)w.Invoke(machine, new object[] { new List<Sample[]> { output }, new List<Sample[]> { input }, n, WorkModes.WM_READWRITE })!;
            }
            throw new InvalidOperationException(machine.GetType().Name + " has no Work with an input");
        }

        /// <summary>One second of a sine through a new machine; with <paramref name="poison"/> the first block holds a NaN and two infinities. Returns (all finite, energy of the last half second).</summary>
        static (bool Finite, double Energy) Run(string gear, bool poison)
        {
            string name = "CR16 " + gear + (poison ? " poisoned" : " clean");
            var m = Add(gear, null, name);
            var machine = m.ManagedMachine;
            const int N = 256;
            int blocks = 44100 / N + 1;
            bool finite = true;
            double energy = 0;
            var output = new Sample[N];
            for (int b = 0; b < blocks; b++)
            {
                var input = Sine(N, b * N);
                if (poison && b == 0) { input[5].L = float.NaN; input[9].R = float.PositiveInfinity; input[12].L = float.NegativeInfinity; }
                Array.Clear(output, 0, N);
                Work(machine, input, output, N);
                for (int i = 0; i < N; i++)
                {
                    if (!float.IsFinite(output[i].L) || !float.IsFinite(output[i].R)) finite = false;
                    if (b >= blocks / 2 && float.IsFinite(output[i].L) && float.IsFinite(output[i].R)) energy += (double)output[i].L * output[i].L + (double)output[i].R * output[i].R;
                }
            }
            Core.SongCore.DeleteMachines(new[] { (IMachine)m });
            return (finite, energy);
        }

        [AvaloniaTest]
        public void SplitKeepsEveryFiniteSampleBitForBitAndZeroesTheOthers()
        {
            // The null for the sound: a finite input gives exactly what it gave before (the same product), so no preset moves.
            NewSong();
            var m = Add("Neo Verb", null, "CR16 Split Probe");
            try
            {
                var split = m.ManagedMachine.GetType().BaseType!.GetMethod("Split", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public, null, new[] { typeof(Sample[]), typeof(float[]), typeof(float[]), typeof(int) }, null)!;
                const int N = 4096;
                var rng = new Random(16);
                var input = new Sample[N];
                for (int i = 0; i < N; i++)
                    input[i] = new Sample { L = (float)((rng.NextDouble() * 2 - 1) * 40000), R = i % 7 == 0 ? 1e-30f : (float)((rng.NextDouble() * 2 - 1) * 1e-3) };
                input[1].L = 32768f; input[2].R = -32768f; input[3].L = 0f; input[4].R = float.Epsilon;
                var left = new float[N]; var right = new float[N];
                split.Invoke(null, new object[] { input, left, right, N });
                int different = 0;
                for (int i = 0; i < N; i++)
                    if (BitConverter.SingleToInt32Bits(left[i]) != BitConverter.SingleToInt32Bits(input[i].L * (1f / 32768f)) ||
                        BitConverter.SingleToInt32Bits(right[i]) != BitConverter.SingleToInt32Bits(input[i].R * (1f / 32768f))) different++;
                TestContext.Out.WriteLine($"[cr16] Split of {N} finite samples: {different} bits differ from the plain product");
                Assert.That(different, Is.EqualTo(0));
                input[10].L = float.NaN; input[11].R = float.PositiveInfinity; input[12].L = float.NegativeInfinity;
                split.Invoke(null, new object[] { input, left, right, N });
                Assert.That(new[] { left[10], right[11], left[12] }, Is.All.EqualTo(0f));
            }
            finally { Core.SongCore.DeleteMachines(new[] { (IMachine)m }); NewSong(); }
        }

        [AvaloniaTest]
        public void OneNaNIntoEachEffectThenASecondOfSineGivesFiniteOutputThatIsNotSilent()
        {
            NewSong();
            var effects = Effects();
            Assert.That(effects.Count, Is.GreaterThan(20), "the Neo effects are installed: " + string.Join(", ", effects));
            var report = new List<string>();
            var bad = new List<string>();
            try
            {
                foreach (string gear in effects)
                {
                    var clean = Run(gear, false);
                    var poisoned = Run(gear, true);
                    report.Add($"{gear}: finite {poisoned.Finite}, energy {poisoned.Energy:0.##e+0} (a clean run: {clean.Energy:0.##e+0})");
                    if (!clean.Finite) bad.Add(gear + " is not finite even on clean input");
                    else if (!poisoned.Finite) bad.Add(gear + " puts out a NaN or infinity");
                    else if (clean.Energy > 1 && poisoned.Energy < clean.Energy * 0.25) bad.Add($"{gear} is (nearly) silent after the NaN: {poisoned.Energy:0.##e+0} against {clean.Energy:0.##e+0}");
                }
            }
            finally { NewSong(); }
            foreach (var line in report) TestContext.Out.WriteLine("[cr16] " + line);
            Assert.That(bad, Is.Empty, string.Join("\n", bad));
        }
    }
}
