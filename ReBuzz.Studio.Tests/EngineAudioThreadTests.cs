// AUD2 CR2 (#306): tempo, transport and locks on the audio thread. One test for each gate of the task:
//  - a tempo change that leaves the position past the end of a stretched tick (ENG-3) no longer freezes the engine;
//  - every lock the audio or render threads wait on is a plain monitor: a waiter that has to wait for it allocates nothing (ENG-4);
//  - a scene launched with a tempo, and a song end, allocate nothing on the audio thread (ENG-5, ENG-16, ENG-24);
//  - reopening the audio device during a long note sends the note's note-off (ENG-7);
//  - the tempo set on a host with no audio running reaches the machines made after it, whatever the sample rate (ENG-10, AGT-18);
//  - File > New starts at the master level and tempo nudge of a new song (ENG-11, AGT-19, UI-34); File > New also turns Loop off, and File > Open leaves all three as they were (CR10).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using Avalonia.Headless.NUnit;
using BuzzGUI.Interfaces;
using NUnit.Framework;
using ReBuzz.Audio;
using ReBuzz.Audio.Engine;
using ReBuzz.Core;
using ReBuzz.Core.Session;
using static ReBuzz.Studio.Tests.AudioHygieneTests;

namespace ReBuzz.Studio.Tests
{
    public class EngineAudioThreadTests
    {
        const int TB = ClipEvent.TimeBase;

        static ReBuzzCore Core => AudioHygieneTests.Core;

        /// <summary>What a test leaves: the tempo, rate, nudge and looping of a song from scratch.</summary>
        static IDisposable Restore()
        {
            int rate = Core.SelectedAudioDriverSampleRate;
            bool looping = Core.Looping;
            return Studio.AfterTest(() =>
            {
                lock (ReBuzzCore.AudioLock) Core.Playing = false;
                Core.Modified = false;
                NewSong();
                Core.SelectedAudioDriverSampleRate = rate;
                Core.TempoNudge = 1f;
                Core.Looping = looping;
            });
        }

        /// <summary>The engine rendering on the test's own thread (as UxP3hTests does), with the work manager's return value in sight.</summary>
        sealed class Direct : IDisposable
        {
            readonly WorkManager work = Studio.Own(new WorkManager(Core, new WorkThreadEngine(1), 0, Core.EngineSettings));
            readonly float[] buffer = new float[512];

            public int Fill() => work.MainAudioFillBuffer(buffer, 0, buffer.Length);

            public void Dispose() => work.Stop();
        }

        // ------------------------------------------------------------------ ENG-3

        [AvaloniaTest]
        public void ATempoChangeLeavingThePositionPastAStretchedTicksEndDoesNotFreezeTheEngine()
        {
            using var restore = Restore();
            NewSong();
            Core.SelectedAudioDriverSampleRate = 44100;
            Core.BPM = 140;
            var mi = ReBuzzCore.masterInfo;

            using var engine = new Direct();
            lock (ReBuzzCore.AudioLock) Core.Playing = true;
            for (int i = 0; i < 60 && !Core.Playing; i++)
                Assert.That(engine.Fill(), Is.EqualTo(512));
            Assert.That(Core.Playing, Is.True, "the transport starts on a tick");
            Assert.That(mi.SamplesPerTick, Is.EqualTo(4725).Within(1), "a tick at 140 BPM, 4 a beat, 44.1 kHz");

            // A tick stretched to 6615 samples (a nudge down, a groove, a followed clock), 6000 samples in: the tempo goes to 100, whose tick is
            // 6615 samples, and the position scales with the tempo (6000 x 6615 / 4725 = 8400): past the end of the tick.
            mi.SamplesPerTick = 6615;
            mi.PosInTick = 6000;
            int tick = Core.SongCore.PlayPosition;
            Core.BPM = 100;
            TestContext.Out.WriteLine($"[notice] tick {mi.SamplesPerTick}, position in it {mi.PosInTick} after the tempo change");

            var inTick = new List<int>();
            for (int i = 0; i < 10; i++)
            {
                Assert.That(engine.Fill(), Is.EqualTo(512), $"buffer {i} is rendered whole (it returned 0, for ever, before)");
                inTick.Add(mi.PosInTick);
            }
            TestContext.Out.WriteLine($"[notice] position in the tick after each of 10 buffers: {string.Join(", ", inTick)}; the tick before: {tick}, after: {Core.SongCore.PlayPosition}");
            for (int i = 1; i < inTick.Count; i++)
                Assert.That(inTick[i], Is.EqualTo(inTick[i - 1] + 256), $"the position advances a buffer ({i})");
            Assert.That(Core.SongCore.PlayPosition, Is.GreaterThan(tick), "the tick ended and the play position moved on");
        }

        // ------------------------------------------------------------------ ENG-4

        /// <summary>A thread that waits for locks other threads hold, and says what each wait allocated on it.</summary>
        sealed class Waiter : IDisposable
        {
            readonly Thread thread;
            readonly SemaphoreSlim go = new SemaphoreSlim(0), done = new SemaphoreSlim(0);
            readonly ManualResetEventSlim waiting = new ManualResetEventSlim();
            object target;
            long bytes;
            volatile bool quit;

            public Waiter()
            {
                thread = new Thread(() =>
                {
                    while (true)
                    {
                        go.Wait();
                        if (quit) return;
                        waiting.Set();
                        long before = GC.GetAllocatedBytesForCurrentThread();
                        lock (target) { }
                        bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                        done.Release();
                    }
                }) { IsBackground = true, Name = "test waiter" };
                thread.Start();
            }

            /// <summary>Bytes allocated by the waiter's first wait for <paramref name="lockObject"/>, held on another thread for the while.</summary>
            public long Contended(object lockObject)
            {
                using var held = new ManualResetEventSlim();
                using var release = new ManualResetEventSlim();
                var holder = new Thread(() => { lock (lockObject) { held.Set(); release.Wait(); } }) { IsBackground = true };
                holder.Start();
                held.Wait();
                target = lockObject;
                waiting.Reset();
                go.Release();
                waiting.Wait();
                Thread.Sleep(100);          // the waiter is blocked on the monitor by now
                release.Set();
                done.Wait();
                holder.Join();
                return bytes;
            }

            public void Dispose()
            {
                quit = true;
                go.Release();
                thread.Join();
            }
        }

        static object FieldOf(object owner, Type type, string name) =>
            type.GetField(name, BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(owner)
            ?? throw new AssertionException($"{type.Name}.{name} is not there");

        [AvaloniaTest]
        public void EveryLockTheAudioThreadWaitsForIsAMonitorAndItsFirstWaitAllocatesNothing()
        {
            using var restore = Restore();
            NewSong();
            Core.SelectedAudioDriverSampleRate = 44100;
            var m = AddPoly("CR2 Locks");
            m.CreateClip("00", 16);
            var clip = m.ClipsList.Single();
            var column = new ClipColumnCore(ClipColumnType.Parameter, clip, m, null, 0, null, null);
            var provider = new CommonAudioProvider(Core, Core.EngineSettings, 44100, 2, 256, false, Studio.Host.Registry);
            var engine = new WorkThreadEngine(1);
            try
            {
                var locks = new (string Name, object Lock)[]
                {
                    ("ReBuzzCore.AudioLock", ReBuzzCore.AudioLock),
                    ("MachineCore.workLock", m.workLock),
                    ("UiEventQueue.gate", FieldOf(Core.UiEvents, typeof(UiEventQueue), "gate")),
                    ("ClipColumnCore.clipEventsLock", FieldOf(column, typeof(ClipColumnCore), "clipEventsLock")),
                    ("ClipCore.clipLock", FieldOf(clip, typeof(ClipCore), "clipLock")),
                    ("WavetableCore.PlayWaveLock", Core.SongCore.WavetableCore.PlayWaveLock),
                    ("CommonAudioProvider.bufferLock", FieldOf(provider, typeof(CommonAudioProvider), "bufferLock")),
                    ("WorkThreadEngine.workLock", FieldOf(engine, typeof(WorkThreadEngine), "workLock")),
                    ("ReBuzzCore.audioOutLock", FieldOf(Core, typeof(ReBuzzCore), "audioOutLock")),
                };
                using var waiter = new Waiter();
                for (int i = 0; i < 3; i++) waiter.Contended(new object());       // what a thread's first wait costs, apart from a lock's
                var failures = new List<string>();
                foreach (var (name, lockObject) in locks)
                {
                    Assert.That(lockObject, Is.Not.InstanceOf<System.Threading.Lock>(), name + " is a monitor, not a System.Threading.Lock (whose first wait on a thread allocates its wait event: 56 bytes)");
                    long bytes = waiter.Contended(lockObject);
                    TestContext.Out.WriteLine($"[notice] {name}: the first wait allocated {bytes} bytes");
                    if (bytes != 0) failures.Add($"{name}: {bytes} bytes");
                }
                Assert.That(failures, Is.Empty, "a thread that waits for a lock another holds allocates nothing");
            }
            finally
            {
                provider.Stop();
            }
        }

        // AUD2 CR13 (#317, from CR2): the MIDI engine's two locks and the work pool's are plain monitors too.
        [AvaloniaTest]
        public void TheMidiEnginesAndTheWorkPoolsLocksAreMonitorsAndTheirFirstWaitAllocatesNothing()
        {
            var midi = Core.MidiInOutEngine;
            using var pool = new Helios.Concurrency.DedicatedThreadPool(new Helios.Concurrency.DedicatedThreadPoolSettings(1, "CR13 pool"));
            var scheduler = new Helios.Concurrency.DedicatedThreadPoolTaskScheduler(pool);
            var locks = new (string Name, object Lock)[]
            {
                ("MidiEngine.midiInLock", FieldOf(midi, midi.GetType(), "midiInLock")),
                ("MidiEngine.midiOutLock", FieldOf(midi, midi.GetType(), "midiOutLock")),
                ("DedicatedThreadPoolTaskScheduler._tasksLock", FieldOf(scheduler, scheduler.GetType(), "_tasksLock")),
            };
            using var waiter = new Waiter();
            for (int i = 0; i < 3; i++) waiter.Contended(new object());       // what a thread's first wait costs, apart from a lock's
            var failures = new List<string>();
            foreach (var (name, lockObject) in locks)
            {
                Assert.That(lockObject, Is.Not.InstanceOf<System.Threading.Lock>(), name + " is a monitor, not a System.Threading.Lock (whose first wait on a thread allocates its wait event: 56 bytes)");
                long bytes = waiter.Contended(lockObject);
                TestContext.Out.WriteLine($"[notice] {name}: the first wait allocated {bytes} bytes");
                if (bytes != 0) failures.Add($"{name}: {bytes} bytes");
            }
            Assert.That(failures, Is.Empty, "a thread that waits for a lock another holds allocates nothing");
        }

        // ------------------------------------------------------------------ ENG-5, ENG-16, ENG-24

        [AvaloniaTest]
        public void ASceneLaunchedWithATempoAllocatesNothingOnTheAudioThreadAndTheTempoArrives()
        {
            using var restore = Restore();
            NewSong();
            Core.SelectedAudioDriverSampleRate = 44100;
            var m = AddPoly("CR2 Scene");
            m.CreateClip("00", 16);
            var clip = m.ClipsList.Single();
            var song = Core.SongCore;
            song.AddSequence(m, song.Sequences.Count);
            var track = song.Sequences.Last();
            var changed = new List<string>();
            int trackEvents = 0;
            Core.PropertyChanged += (s, e) => changed.Add(e.PropertyName);
            Core.SessionCore.TrackStateChanged += t => trackEvents++;
            Core.Looping = true;
            int n = 0;
            using var audio = new AudioThread(0);
            lock (ReBuzzCore.AudioLock) Core.Playing = true;
            var cost = Steady(audio, 600, () =>
            {
                // A scene with a tempo every 25 buffers (a tick is 20): the launch is made as the engine's own thread would be
                // asked to (the work it does when the tick comes is what is measured).
                if (n++ % 25 == 0)
                    Core.SessionCore.LaunchScene(new (ISequence, IClip, LaunchOptions)[] { (track, clip, null) },
                        new SceneOptions { Quantization = LaunchQuantization.None, Tempo = n % 50 == 1 ? 100 : 140 });
            });
            AssertNoAllocation(cost, "scene launches with a tempo (24 launches, 600 buffers)");
            Pump();
            TestContext.Out.WriteLine($"[notice] tempo {Core.BPM}; BPM events {changed.Count(c => c == "BPM")}; track events {trackEvents}");
            Assert.That(Core.BPM, Is.AnyOf(100, 140), "the scene's tempo was set");
            Assert.That(changed.Count(c => c == "BPM"), Is.GreaterThan(0), "and the listeners heard it, on the UI thread, through the event queue");
            Assert.That(trackEvents, Is.GreaterThan(0), "the session's listeners heard the launches");
        }

        [AvaloniaTest]
        public void ASongEndAllocatesNothingOnTheAudioThreadAndTheStopCompletesOnTheUiThread()
        {
            using var restore = Restore();
            NewSong();
            Core.SelectedAudioDriverSampleRate = 44100;
            var song = Core.SongCore;
            song.LoopStart = 0;
            song.LoopEnd = 4;
            song.SongEnd = 4;
            Core.Looping = false;
            var events = new List<string>();
            Core.PropertyChanged += (s, e) => events.Add(e.PropertyName);
            using var audio = new AudioThread(0);

            Cost Cycle()
            {
                lock (ReBuzzCore.AudioLock) { Core.Playing = false; song.PlayPosition = 0; Core.Playing = true; }
                var c = audio.Read(160);                 // 4 ticks and the song end: about 80 buffers
                Pump();
                return c;
            }
            Cycle();                                      // the first stop pays its one-time costs
            Assert.That(Core.Playing, Is.False, "the song ended");
            events.Clear();
            var cost = Measured(Cycle);
            Assert.That(Core.Playing, Is.False, "the song ended again");
            AssertNoAllocation(cost, "a song end");
            Assert.That(events, Does.Contain("Playing"), "the transport's listeners heard the stop, on the UI thread");
        }

        [AvaloniaTest]
        public void TheFirstBlockOfAMultiOutputMachineAllocatesNothing()
        {
            using var restore = Restore();
            NewSong();
            Core.SelectedAudioDriverSampleRate = 44100;
            var first = AddNeo("Multi Test", "CR2 Multi");
            var song = Core.SongCore;
            song.ConnectMachines(first, song.MachinesList[0], new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
            using var audio = new AudioThread(0);
            audio.Read(40);                               // the engine's own first blocks
            var added = AddNeo("Multi Test", "CR2 Multi 2");
            song.ConnectMachines(added, song.MachinesList[0], new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
            var cost = audio.Read(1);
            AssertNoAllocation(cost, "the first block after a multi-output machine is added");
            // The list the audio thread fills with a block's outputs has room for every output from the start.
            var instance = Core.MachineManager.GetMachineWorkInstance(added);
            var list = (System.Collections.IList)FieldOf(instance, instance.GetType(), "multiSamplesOut");
            Assert.That(((dynamic)list).Capacity, Is.GreaterThanOrEqualTo(64), "room for the 64 outputs a machine can have");
        }

        static MachineCore AddNeo(string gear, string name)
        {
            Core.SongCore.CreateMachine(gear, null, name, null, null, null, -1, 0.5f, 0.5f);
            return Core.SongCore.MachinesList.Last(x => x.Name == name);
        }

        // ------------------------------------------------------------------ ENG-7

        sealed class NoteRecorder : INoteTap
        {
            public int On, Off, LastOff = -1;
            public void TapNoteOn(int note, int velocity) => Interlocked.Increment(ref On);
            public void TapNoteOff(int note) { LastOff = note; Interlocked.Increment(ref Off); }
        }

        [AvaloniaTest]
        public void ReopeningTheDeviceDuringASixteenBeatNoteSendsTheNoteOff()
        {
            using var restore = Restore();
            NewSong();
            Core.SelectedAudioDriverSampleRate = 44100;
            var m = AddPoly("CR2 Note");
            m.CreateClip("00", 128);
            var clip = m.ClipsList.Single();
            // 16 beats at 4 ticks a beat: 64 ticks, in a clip of 128.
            Assert.That(ReBuzz.Core.Notes.SongNotes.For(Core, clip)!.Edit(null, new[] { new ClipNote(0, 64 * TB, 60, 100) }), Is.Null, "the note is in the clip");
            Arrange(m, clip);
            var tap = new NoteRecorder();
            m.AddNoteTap(tap);
            try
            {
                var audio = new AudioThread(0);
                lock (ReBuzzCore.AudioLock) Core.Playing = true;
                for (int i = 0; i < 40 && tap.On == 0; i++) audio.Read(10);
                Assert.That(tap.On, Is.EqualTo(1), "the note sounds");
                Assert.That(tap.Off, Is.EqualTo(0), "and is far from its end");
                audio.Dispose();                                  // the device is closed: its work manager stops
                Assert.That(tap.Off, Is.EqualTo(1), "the machine got the note's note-off when the device was reopened");
                Assert.That(tap.LastOff, Is.EqualTo(60));
                // A new device, a new manager: the transport goes on and the note is not sent twice.
                using var again = new AudioThread(0);
                again.Read(100);
                Assert.That(tap.Off, Is.EqualTo(1), "no second note-off");
            }
            finally
            {
                m.RemoveNoteTap(tap);
            }
        }

        // ------------------------------------------------------------------ ENG-10, AGT-18

        [AvaloniaTest]
        public void TheTempoSetOnAHostWithNoAudioReachesAMachineMadeAfterIt()
        {
            using var restore = Restore();
            NewSong();
            Core.SelectedAudioDriverSampleRate = 44100;

            double Echo(int bpm)
            {
                NewSong();
                Core.BPM = bpm;                                   // no block has been rendered since: the engine's tempo must be this at once
                Assert.That(ReBuzzCore.masterInfo.BeatsPerMin, Is.EqualTo(bpm), "the engine's own tempo");
                var delay = AddNeo("Neo Delay", "CR2 Delay " + bpm);
                var g = delay.ParameterGroups.First(p => p.Type == ParameterGroupType.Global).Parameters;
                g.First(p => p.Name == "Mix").SetValue(0, 1000);   // the echo alone
                g.First(p => p.Name == "Feedback").SetValue(0, 0);
                var input = new Buzz.MachineInterface.Sample[256];
                var output = new Buzz.MachineInterface.Sample[256];
                int at = -1;
                float best = 0;
                for (int block = 0; block < 400; block++)
                {
                    for (int i = 0; i < 256; i++) input[i] = block == 0 && i == 0 ? new Buzz.MachineInterface.Sample(16000, 16000) : new Buzz.MachineInterface.Sample(0, 0);
                    NeoDelaySongRender.Work(delay, output, input);
                    for (int i = 0; i < 256; i++)
                    {
                        float v = Math.Abs(output[i].L) + Math.Abs(output[i].R);
                        if (block * 256 + i > 2000 && v > best) { best = v; at = block * 256 + i; }       // after the direct sound
                    }
                }
                TestContext.Out.WriteLine($"[notice] {bpm} BPM: the loudest sample is {at} ({best}); the delay's parameters: " + string.Join(", ", g.Where(p => p.Name is "Sync" or "Time" or "Mix" or "Feedback" or "Amount" or "Mode").Select(p => $"{p.Name} {p.GetValue(0)}")));
                Assert.That(best, Is.GreaterThan(100), $"there is an echo at {bpm} BPM");
                return at;
            }

            double slow = Echo(90), fast = Echo(126);
            TestContext.Out.WriteLine($"[notice] the echo at 90 BPM: sample {slow}; at 126 BPM: sample {fast}; ratio {slow / fast:0.0000} (126 / 90 = {126.0 / 90:0.0000})");
            Assert.That(slow, Is.EqualTo(22050).Within(220), "the echo at 90 BPM is a dotted eighth: 0.5 s at 44.1 kHz");
            Assert.That(slow / fast, Is.EqualTo(126.0 / 90).Within(0.015), "the echo time follows the tempo that was set: 90 BPM's is longer in proportion");
        }

        [AvaloniaTest]
        public void TheTempoIsStoredWhateverTheSampleRate()
        {
            using var restore = Restore();
            NewSong();
            Core.SelectedAudioDriverSampleRate = 0;                // no audio device and no rate yet: a headless host before its first render
            Core.BPM = 77;
            Core.TPB = 6;
            Assert.That(ReBuzzCore.masterInfo.BeatsPerMin, Is.EqualTo(77), "the host's tempo");
            Assert.That(ReBuzzCore.masterInfo.TicksPerBeat, Is.EqualTo(6), "and its ticks a beat");
            NewSong();
            Assert.That(ReBuzzCore.masterInfo.BeatsPerMin, Is.EqualTo(126), "a new song has the default tempo, in the engine too");
            Assert.That(ReBuzzCore.masterInfo.TicksPerBeat, Is.EqualTo(4));
        }

        // ------------------------------------------------------------------ ENG-11, AGT-19, UI-34

        [AvaloniaTest]
        public void FileNewResetsTheMasterVolumeAndTheTempoNudge()
        {
            using var restore = Restore();
            NewSong();
            var master = Core.SongCore.MachinesList[0];
            var volume = master.ParameterGroups[1].Parameters[0];
            Core.MasterVolume = 0.1;                               // -20 dB
            Core.TempoNudge = 0.96f;
            Assert.That(volume.GetValue(0), Is.Not.EqualTo(0), "the master is turned down");

            Core.Modified = false;
            Core.ExecuteCommand(BuzzCommand.NewFile);
            Pump();

            Assert.That(Core.MasterVolume, Is.EqualTo(1.0), "the master volume is back to 0 dB");
            Assert.That(volume.GetValue(0), Is.EqualTo(0), "and the master's own parameter");
            Assert.That(Core.TempoNudge, Is.EqualTo(1f), "and the tempo nudge");
        }

        [AvaloniaTest]
        public void FileNewTurnsLoopOff()
        {
            using var restore = Restore();
            NewSong();
            Core.Looping = true;
            Assert.That(Core.Looping, Is.True);

            Core.Modified = false;
            Core.ExecuteCommand(BuzzCommand.NewFile);
            Pump();

            Assert.That(Core.Looping, Is.False, "Loop on, File > New, Loop off");
        }

        [AvaloniaTest]
        public void FileOpenKeepsLoop()
        {
            using var restore = Restore();
            NewSong();
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cr10-open-" + Guid.NewGuid().ToString("N") + ".nbl");
            try
            {
                Core.SaveSongCopy(path);
                Core.Looping = true;
                Core.TempoNudge = 0.96f;
                Core.Modified = false;
                Assert.That(Core.TryOpenSongFile(path), Is.True, "the song opens");
                Pump();
                Assert.That(Core.Looping, Is.True, "File > Open leaves Loop on (Loop is not in a song file)");
                Assert.That(Core.TempoNudge, Is.EqualTo(0.96f), "and the tempo nudge");
            }
            finally { System.IO.File.Delete(path); }
        }
    }
}
