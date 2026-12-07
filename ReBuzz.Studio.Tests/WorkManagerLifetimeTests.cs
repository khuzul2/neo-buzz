// Fork (AUD2 CR12, ENG-12, ENG-14, ENG-25 and AGT-19): a work manager is let go when it is done (it no longer listens for topology
// changes), only the audio device's manager plays the previews (an offline render has none of them in it), the wave preview reads from
// the start of its own scratch buffer wherever the device buffer's block begins, and the guard that runs after every test (StudioGuard)
// sees the shared engine as a new song leaves it.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Avalonia.Headless.NUnit;
using BuzzGUI.Interfaces;
using ReBuzz.Agent;
using ReBuzz.Audio;
using ReBuzz.Core;
using ReBuzz.Studio.Shell;

namespace ReBuzz.Studio.Tests
{
    public class WorkManagerLifetimeTests
    {
        static ReBuzzCore Core => Studio.Host.Core;

        static int Listeners() => Studio.Listeners(Core);

        static string Sine(string name, double seconds)
        {
            string path = NeoBuzz.TestSupport.TestTemp.Path("cr12-" + name + "-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(path);
            string file = Path.Combine(path, "Tone.wav");
            int rate = 44100, frames = (int)(seconds * rate);
            using (var w = new BinaryWriter(File.Create(file)))
            {
                w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + frames * 2); w.Write(Encoding.ASCII.GetBytes("WAVE"));
                w.Write(Encoding.ASCII.GetBytes("fmt ")); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
                w.Write(Encoding.ASCII.GetBytes("data")); w.Write(frames * 2);
                for (int i = 0; i < frames; i++) w.Write((short)(Math.Sin(2 * Math.PI * 440 * i / rate) * 20000));
            }
            return file;
        }

        [AvaloniaTest]
        public void AWorkManagerListensUntilItIsDisposedAndOnlyThen()
        {
            int before = Listeners();
            Assert.That(before, Is.EqualTo(Studio.BaselineListeners), "the test starts with the managers the engine started with");
            var a = Studio.Own(new WorkManager(Core, new WorkThreadEngine(1), 0, Core.EngineSettings));
            var b = Studio.Own(new WorkManager(Core, new WorkThreadEngine(1), 0, Core.EngineSettings));
            Assert.That(Listeners(), Is.EqualTo(before + 2), "each manager listens to PrebuildWorkOrder");
            a.Dispose();
            Assert.That(Listeners(), Is.EqualTo(before + 1), "a disposed one no longer does");
            a.Dispose();
            Assert.That(Listeners(), Is.EqualTo(before + 1), "disposing twice changes nothing");
            Assert.That(a.IsStopped, Is.True);
            using (var c = new WorkManager(Core, new WorkThreadEngine(1), 0, Core.EngineSettings))
                Assert.That(Listeners(), Is.EqualTo(before + 2), "a using block's manager listens inside it");
            Assert.That(Listeners(), Is.EqualTo(before + 1), "and not after it");
            TestContext.Out.WriteLine($"[cr12] PrebuildWorkOrder handlers: {before} at the start, {before + 2} with two managers, {before + 1} after one dispose, then the guard's {before} after the test");
            Assert.That(b.IsStopped, Is.False);
        }

        [AvaloniaTest]
        public void ThePrebuildWorkOrderHasNoStrayHandlersAfterTheTestsBefore()
        {
            // The guard (StudioGuard) stopped what each test before this one made, when this one asked for the engine: it is back to what it started with.
            Assert.That(Listeners(), Is.EqualTo(Studio.BaselineListeners));
            // A manager the test owns (Studio.Own) is stopped for it, silently; one it made outside Studio.Own, and left, is found and named.
            Studio.Own(new WorkManager(Core, new WorkThreadEngine(1), 0, Core.EngineSettings));
            Assert.That(Studio.CheckNow(), Is.Empty);
            Assert.That(Listeners(), Is.EqualTo(Studio.BaselineListeners), "the owned one is stopped");
            var stray = new WorkManager(Core, new WorkThreadEngine(1), 0, Core.EngineSettings);
            var found = Studio.CheckNow();
            Assert.That(Listeners(), Is.EqualTo(Studio.BaselineListeners + 1));
            Assert.That(found, Has.Count.EqualTo(1));
            Assert.That(found[0], Does.Contain("1 work manager(s) still listening"), found[0]);
            stray.Dispose();
            Assert.That(Studio.CheckNow(), Is.Empty);
            TestContext.Out.WriteLine($"[cr12] PrebuildWorkOrder handlers now: {Listeners()} (the engine's own: {Studio.BaselineListeners})");
        }

        [AvaloniaTest]
        public void ALoopingPreviewIsNotInARenderOfSilence()
        {
            Dialogs.Responder = (m, c, b) => UserAnswer.No;
            var preview = new BrowserPreview();
            try
            {
                SongFiles.New().Wait();
                Core.Modified = false;
                Assert.That(preview.Load(Sine("loop", 1.0), 0), Is.True);
                preview.Play(Core, sync: false, loop: true);
                Assert.That(BrowserPreview.Active, Is.SameAs(preview), "the preview plays, looping");
                var probe = new float[512];
                BrowserPreview.MixInto(Core, probe, 0, 256);
                Assert.That(probe.Max(Math.Abs), Is.GreaterThan(1000f), "it would be heard at the device");

                var clock = System.Diagnostics.Stopwatch.StartNew();
                var (master, _) = RenderTools.Render(Core, null, 0, 16, 0.0, new HashSet<MachineCore>(), new HashSet<MachineCore>(), Array.Empty<MachineCore>(),
                    CancellationToken.None, null, new List<string>());
                double ms = clock.Elapsed.TotalMilliseconds;
                float peak = Math.Max(master.Left.Max(Math.Abs), master.Right.Max(Math.Abs));
                TestContext.Out.WriteLine($"[cr12] render of an empty song with a looping preview playing: {master.Left.Length} frames, peak {peak}, {ms:0} ms");
                Assert.That(master.Left.Length, Is.GreaterThan(0));
                Assert.That(peak, Is.EqualTo(0f), "digital silence: the preview is not in the file");
                Assert.That(BrowserPreview.Active, Is.SameAs(preview), "and the render left the preview playing for the user");
            }
            finally
            {
                preview.Stop();
                Dialogs.Responder = null;
                Core.Modified = false;
            }
        }

        [AvaloniaTest]
        public void TheDevicesManagerMixesAPreviewAndAnyOtherManagerDoesNot()
        {
            var preview = new BrowserPreview();
            try
            {
                Assert.That(preview.Load(Sine("device", 1.0), 0), Is.True);
                preview.Play(Core, sync: false, loop: true);
                var other = Studio.Own(new WorkManager(Core, new WorkThreadEngine(1), 0, Core.EngineSettings));
                var device = Studio.Own(new WorkManager(Core, new WorkThreadEngine(1), 0, Core.EngineSettings) { MixesPreviews = true });
                var a = new float[512];
                var b = new float[512];
                lock (ReBuzzCore.AudioLock)
                {
                    other.MainAudioFillBuffer(a, 0, 512);
                    device.MainAudioFillBuffer(b, 0, 512);
                }
                float peakOther = a.Max(Math.Abs), peakDevice = b.Max(Math.Abs);
                TestContext.Out.WriteLine($"[cr12] preview playing: another manager's block peak {peakOther}, the device's {peakDevice}");
                Assert.That(peakOther, Is.EqualTo(0f), "a manager that is not the device's has no preview in it");
                Assert.That(peakDevice, Is.GreaterThan(0.1f), "the device's manager mixes it");
            }
            finally { preview.Stop(); }
        }

        [AvaloniaTest]
        public void AWavePreviewReadsFromTheStartOfItsOwnBufferWhateverTheDeviceBlocksOffset()
        {
            Dialogs.Responder = (m, c, b) => UserAnswer.No;
            var wavetable = Core.SongCore.WavetableCore;
            try
            {
                SongFiles.New().Wait();
                Core.Modified = false;
                // The wave preview resamples to the device's rate with r8brain, a native library (Windows: r8bsrc64.dll) that the Linux and
                // Mac test hosts don't have: there the preview can't start, and the test says so rather than pass without testing.
                try { new ReBuzz.Audio.RealTimeResampler().Reset(Core.SelectedAudioDriverSampleRate, 44100, 1); }
                catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
                { Assert.Ignore("the r8brain native library is not on this host: " + e.GetType().Name); }
                wavetable.PlayWave(Sine("wave", 1.0));
                Assert.That(wavetable.IsPlayingWave(), Is.True, "a wave previews");
                var device = Studio.Own(new WorkManager(Core, new WorkThreadEngine(1), 0, Core.EngineSettings) { MixesPreviews = true });
                var buffer = new float[1024];
                int written = 0;
                lock (ReBuzzCore.AudioLock)
                    written = device.MainAudioFillBuffer(buffer, 512, 512);    // the block starts at 512: the scratch buffer holds 512 floats
                float peak = buffer.Skip(512).Max(Math.Abs);
                TestContext.Out.WriteLine($"[cr12] wave preview into a block at offset 512: {written} floats, peak {peak}");
                Assert.That(peak, Is.GreaterThan(0.1f), "the preview is in the block, at the block's own offset");
            }
            finally
            {
                wavetable.StopPlayingWave();
                Dialogs.Responder = null;
                Core.Modified = false;
            }
        }

        /// <summary>The guard itself: what a test may leave, and what it names when a test leaves more.</summary>
        [AvaloniaTest]
        public void TheGuardNamesWhatATestLeftAndPutsItBack()
        {
            Core.MasterVolume = 0.5;
            Core.Looping = true;
            Core.SetBPMFromEngine(140);
            var found = string.Join("; ", Studio.CheckNow());
            Assert.That(found, Does.Contain("master volume 0.5").And.Contain("tempo 140").And.Contain("looping on"), found);
            Assert.That(Core.MasterVolume, Is.EqualTo(1.0));
            Assert.That(Core.BPM, Is.EqualTo(126));
            Assert.That(Core.Looping, Is.False);
            Assert.That(Studio.CheckNow(), Is.Empty, "put back, the guard is quiet");
        }
    }
}
