// CR17 (AUD2, #321): the host calls Dispose on a machine it deletes, so what a machine owns must be behind IDisposable, and every machine that has a
// Dispose declares it. Measured on the real machines (the Gear folder's DLLs, a real song): a deleted Neo Looper's pool thread ends and its engine is
// collected, a deleted Audio to MIDI or Voice to MIDI leaves no calibration timer, and two seconds of Work with a MIDI device that is missing allocate
// nothing (the device and the song's key are looked up on a timer, never on the audio thread). The engine-side gates (the waveform while recording, no
// mutable statics) are in NeoBuzz.MachineTests/MachineReleaseTests.cs.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using Buzz.MachineInterface;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Studio.Platform;
using ReBuzz.Studio.Shell;
using NeoBuzz.TestSupport;

namespace ReBuzz.Studio.Tests
{
    public class MachineReleaseTests
    {
        static ReBuzzCore Core => Studio.Host.Core;
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        static void Pump()
        {
            for (int i = 0; i < 3; i++)
            {
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
        }

        static void NewSong()
        {
            Dialogs.Responder = (m, c, b) => UserAnswer.No;
            Core.ExecuteCommand(BuzzCommand.Stop);
            Core.Modified = false;
            SongFiles.New().Wait();
            Pump();
        }

        static MachineCore Add(string gear, string name)
        {
            Core.SongCore.CreateMachine(gear, null, name, null, null, null, -1, 0.3f, 0.3f);
            var machine = Core.SongCore.MachinesList.FirstOrDefault(m => m.Name == name);
            Assert.That(machine, Is.Not.Null, gear + " loads");
            return machine!;
        }

        static void Delete(MachineCore m) => Core.SongCore.DeleteMachines(new[] { (IMachine)m });

        static void Collect()
        {
            for (int i = 0; i < 4; i++)
            {
                Pump();
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }

        static T Field<T>(object o, string name) => (T)o.GetType().GetField(name, Any)!.GetValue(o)!;

        // ------------------------------------------------------------------------------------------------------------ every machine type

        static IEnumerable<Type> MachineTypes()
        {
            string gear = Path.Combine(AppContext.BaseDirectory, "Gear");
            if (!Directory.Exists(gear)) Assert.Ignore("the Neo machines are not in this run's Gear folder");
            foreach (var dll in Directory.GetFiles(gear, "*.NET.dll", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
            {
                Type[] types;
                try { types = Assembly.LoadFrom(dll).GetTypes(); }
                catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray()!; }
                catch (Exception) { continue; }
                foreach (var t in types)
                    if (t.IsClass && !t.IsAbstract && t.GetInterface("Buzz.MachineInterface.IBuzzMachine") != null) yield return t;
            }
        }

        static bool IsTimerOrThread(Type t) => t == typeof(Thread) || t == typeof(System.Threading.Timer) || t == typeof(System.Timers.Timer);

        /// <summary>Whether <paramref name="t"/> owns a Timer or a Thread in an instance field, or through the objects its fields hold (two levels, in its own assembly).</summary>
        static string Owns(Type t, int depth, HashSet<Type> seen)
        {
            if (!seen.Add(t)) return null;
            for (var c = t; c != null && c != typeof(object); c = c.BaseType)
                foreach (var f in c.GetFields(Any | BindingFlags.DeclaredOnly))
                {
                    if (f.IsStatic) continue;
                    if (IsTimerOrThread(f.FieldType)) return $"{t.Name}.{f.Name}";
                    if (depth > 0 && f.FieldType.IsClass && f.FieldType.Assembly == t.Assembly && f.FieldType != typeof(string))
                    {
                        var inner = Owns(f.FieldType, depth - 1, seen);
                        if (inner != null) return $"{t.Name}.{f.Name} > {inner}";
                    }
                }
            return null;
        }

        /// <summary>Machines that own a thread and are not disposable yet, in code outside CR17's paths (reported on #321): the list only shrinks.</summary>
        static readonly Dictionary<string, string> NotYet = new()
        {
            ["NeoPatchMachine"] = "its PatchRuntime starts a compiler thread and has a Dispose that nothing calls (Machines/NeoPatch)",
        };

        [Test]
        public void EveryMachineWithADisposeOrATimerOrAThreadIsDisposable()
        {
            var types = MachineTypes().ToList();
            Assert.That(types.Count, Is.GreaterThan(40), "the Neo machines were found: " + types.Count);
            var problems = new List<string>();
            var stale = new List<string>(NotYet.Keys);
            foreach (var t in types)
            {
                bool disposable = typeof(IDisposable).IsAssignableFrom(t);
                var dispose = t.GetMethod("Dispose", BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                if (dispose != null && !disposable) problems.Add($"{t.Name} has a public Dispose() but is not IDisposable: the host never calls it");
                string owned = Owns(t, 2, new HashSet<Type>());
                if (owned != null && !disposable)
                {
                    if (NotYet.ContainsKey(t.Name)) stale.Remove(t.Name);
                    else problems.Add($"{t.Name} owns a Timer or Thread ({owned}) but is not IDisposable: it runs on after the machine is deleted");
                }
            }
            TestContext.Out.WriteLine($"{types.Count} machine types checked; not yet: {string.Join(", ", NotYet.Keys)}");
            Assert.That(problems, Is.Empty);
            Assert.That(stale, Is.Empty, "an entry of NotYet that is disposable now (or owns nothing) is removed from the list");
        }

        // ------------------------------------------------------------------------------------------------------------ Neo Looper

        [MethodImpl(MethodImplOptions.NoInlining)]
        static (WeakReference Engine, Thread Worker) LooperCycle()
        {
            var m = Add("Neo Looper", "Release Looper");
            var inst = m.ManagedMachine!;
            var engine = inst.GetType().GetProperty("Engine", Any)!.GetValue(inst)!;
            var worker = Field<Thread>(engine, "worker");
            Assert.That(worker, Is.Not.Null, "the machine started its pool's worker");
            Assert.That(worker.IsAlive, "the worker runs while the machine is in the song");
            var weak = new WeakReference(engine);
            Delete(m);
            return (weak, worker);
        }

        [AvaloniaTest]
        public void ADeletedNeoLooperEndsItsWorkerAndIsCollected()
        {
            NewSong();
            var (weak, worker) = LooperCycle();
            Assert.That(worker.Join(5000), Is.True, "the pool's worker thread ends once the machine is deleted");
            Add("Neo Poly", "Release Next");   // the undo history now holds a newer step than the Looper's
            Collect();
            Assert.That(weak.IsAlive, Is.False, "the Looper's engine and its pool (up to 320 MB) are collected after the machine is deleted");
        }

        // ------------------------------------------------------------------------------------------------------------ the MIDI machines

        sealed class Rig
        {
            public MachineCore Machine = null!;
            public object Instance = null!;
            public Func<Sample[], Sample[], int, WorkModes, bool> Work = null!;
            public readonly Sample[] Input = new Sample[256], Output = new Sample[256];
            int phase;

            public static Rig Make(string gear, string name)
            {
                var r = new Rig { Machine = Add(gear, name) };
                r.Instance = r.Machine.ManagedMachine!;
                r.Work = (Func<Sample[], Sample[], int, WorkModes, bool>)r.Instance.GetType().GetMethod("Work")!.CreateDelegate(typeof(Func<Sample[], Sample[], int, WorkModes, bool>), r.Instance);
                return r;
            }

            /// <summary>One block of a steady 220 Hz tone at about a third of full scale, through Work.</summary>
            public void Block()
            {
                for (int i = 0; i < Input.Length; i++)
                {
                    float x = (float)(10000 * Math.Sin(2 * Math.PI * 220 * phase++ / 48000.0));
                    Input[i].L = x;
                    Input[i].R = x;
                }
                Work(Output, Input, Input.Length, WorkModes.WM_READWRITE);
            }
        }

        [AvaloniaTest]
        [TestCase("Neo Audio to MIDI")]
        [TestCase("Neo Voice to MIDI")]
        public void TwoSecondsOfWorkWithAMissingDeviceAllocateNothing(string gear)
        {
            NewSong();
            var rig = Rig.Make(gear, "Release Midi");
            try
            {
                rig.Instance.GetType().GetMethod("SetDevice")!.Invoke(rig.Instance, new object[] { "A MIDI device that is not plugged in" });
                for (int i = 0; i < 600; i++) rig.Block();          // the first notes, the JIT
                var clock = Stopwatch.StartNew();
                long before = GC.GetAllocatedBytesForCurrentThread();
                int blocks = 0;
                // Two seconds on the clock, as the audio thread has them: the once-a-second look for the device and the song's key falls in them twice.
                while (clock.ElapsedMilliseconds < 2100)
                {
                    rig.Block();
                    blocks++;
                    Thread.Sleep(2);
                }
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                TestContext.Out.WriteLine($"{gear}: {blocks} blocks of Work over {clock.ElapsedMilliseconds} ms with a missing device: {allocated} bytes allocated on the audio thread");
                Assert.That(allocated, Is.Zero, "Work looks up neither the device nor the song's key itself");
            }
            finally
            {
                Delete(rig.Machine);
            }
        }

        [AvaloniaTest]
        [TestCase("Neo Audio to MIDI", "StartCalibration")]
        [TestCase("Neo Voice to MIDI", "StartTraining")]
        public void ADeletedMidiMachineLeavesNoPassTimerBehind(string gear, string start)
        {
            NewSong();
            var rig = Rig.Make(gear, "Release Pass");
            var m = rig.Instance;
            m.GetType().GetMethod(start)!.Invoke(m, new object[] { 0 });
            Assert.That(Field<object>(m, "pump"), Is.Not.Null, "a pass is running: its 200 ms timer exists");
            Delete(rig.Machine);
            Assert.That(m.GetType().GetField("pump", Any)!.GetValue(m), Is.Null, "the timer is gone with the machine");
            m.GetType().GetMethod(start)!.Invoke(m, new object[] { 0 });
            Assert.That(m.GetType().GetField("pump", Any)!.GetValue(m), Is.Null, "a pass started on a released machine does not make a new timer");
            ((IDisposable)m).Dispose();    // twice is harmless
        }

        // ------------------------------------------------------------------------------------------------------------ wording

        [Test]
        public void NoSensAbbreviationInTheMidiMachinesTexts()
        {
            string root = null!;
            for (var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "ReBuzz.sln"))) { root = dir.FullName; break; }
            if (root == null) Assert.Inconclusive("the repository isn't beside the tests");
            var found = new List<string>();
            var quoted = new Regex("\"[^\"\\n]*\\bSens\\b[^\"\\n]*\"");
            foreach (var name in new[] { "NeoVoiceToMidi", "NeoAudioToMidi" })
                foreach (var file in Directory.GetFiles(Path.Combine(root, "Machines", name), "*", SearchOption.TopDirectoryOnly)
                    .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".def", StringComparison.Ordinal) || f.EndsWith("Presets.txt", StringComparison.Ordinal)))
                {
                    var lines = File.ReadAllLines(file);
                    for (int i = 0; i < lines.Length; i++)
                        if (quoted.IsMatch(lines[i])) found.Add($"{Path.GetFileName(file)}:{i + 1}: {lines[i].Trim()}");
                }
            Assert.That(found, Is.Empty, "write Sensitivity, or let the pad be the column header: no \"Sens 1\" labels");
        }
    }
}
