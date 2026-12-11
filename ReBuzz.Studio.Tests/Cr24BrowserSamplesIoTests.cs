// Fork (global code review, CR24): the Browser and the Samples view don't read files on the UI thread. An idle browser's timer builds no
// rows (no ItemsOf call, so no file reads), the Samples waveform reads a long wave on a worker, and the old binary .prs presets are gone.

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using BuzzGUI.Common.Presets;
using BuzzGUI.Interfaces;
using NUnit.Framework;
using ReBuzz.Agent.Browser;
using ReBuzz.Core;
using ReBuzz.Studio.Views.Browser;
using ReBuzz.Studio.Views.Samples;
using static ReBuzz.Studio.Tests.MachineViewTests;

namespace ReBuzz.Studio.Tests
{
    public class Cr24BrowserSamplesIoTests
    {
        static ReBuzzCore Core => Studio.Host.Core;

        static MachineBrowserModel Model => MachineBrowserModel.For(Core, Studio.Host.Registry);

        static void PutBack()
        {
            var r = Studio.Host.Registry;
            r.Write(BrowserPanel.OpenKey, false, BrowserPanel.RegistrySection);
            r.Write(BrowserPanel.SourceKey, BrowserSource.All, BrowserPanel.RegistrySection);
            r.Write(BrowserLibrary.PlacesKey, "", BrowserPanel.RegistrySection);
            Model.Library.Reload();
        }

        // ------------------------------------------------------------------ gate: twenty unchanged Refresh() calls make 0 ItemsOf calls

        [AvaloniaTest]
        [TestCase("cat:presets")]
        [TestCase("gear:samples")]
        [TestCase("cat:clips")]
        public void TwentyUnchangedRefreshCallsMakeNoItemsOfCalls(string source)
        {
            PutBack();
            Studio.Host.Registry.Write(BrowserPanel.SourceKey, source, BrowserPanel.RegistrySection);
            var (window, view) = OpenEmpty();
            try
            {
                var panel = window.Browser;
                panel.Open();
                Settle();
                panel.Refresh();
                int before = Model.ItemsOfCalls;
                Assert.That(before, Is.GreaterThan(0), "the first look built the rows");
                for (int i = 0; i < 20; i++) panel.Refresh();
                Assert.That(Model.ItemsOfCalls - before, Is.EqualTo(0), "twenty timer ticks with nothing changed read nothing");

                string dir = NeoBuzz.TestSupport.TestTemp.Path("cr24-" + Guid.NewGuid().ToString("N")[..8], "places");
                Directory.CreateDirectory(dir);
                Model.Library.AddPlace(dir);
                Settle();
                Assert.That(Model.ItemsOfCalls, Is.GreaterThan(before), "a real change (a place was added) still builds the rows");
            }
            finally { Close(window); PutBack(); }
        }

        // ------------------------------------------------------------------ gate: Show on a 20-minute layer returns in under 50 ms

        sealed class LongLayer : IWaveLayer
        {
            public int Reads;
            public float Level = 0.5f;
            public string Path => "";
            public IntPtr RawSamples => IntPtr.Zero;
            public WaveFormat Format => WaveFormat.Float32;
            public int SampleCount => 20 * 60 * 48000;
            public int RootNote { get; set; }
            public int SampleRate { get; set; } = 48000;
            public int LoopStart { get; set; }
            public int LoopEnd { get; set; }
            public int ChannelCount => 2;
            public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged { add { } remove { } }

            public void GetDataAsFloat(float[] output, int outoffset, int outstride, int channel, int offset, int count)
            {
                Interlocked.Increment(ref Reads);
                Thread.Sleep(1);                                  // a slow disk-backed wave
                for (int i = 0; i < count; i++) output[outoffset + i * outstride] = Level;
            }

            public void SetDataAsFloat(float[] input, int inoffset, int instride, int channel, int offset, int count) { }
            public void InvalidateData() { }
        }

        [AvaloniaTest]
        public void ShowOnATwentyMinuteLayerReturnsInUnderFiftyMillisecondsAndThePeaksArriveLater()
        {
            var view = new WaveformView();
            var layer = new LongLayer();
            view.Show(layer, false);                              // warm up the type and the thread pool
            view.Computing.Wait(20000);
            layer.Reads = 0;
            var watch = Stopwatch.StartNew();
            view.Show(layer, false);
            watch.Stop();
            TestContext.Out.WriteLine($"CR24: Show on a 20-minute layer returned in {watch.Elapsed.TotalMilliseconds:0.00} ms");
            Assert.That(watch.Elapsed.TotalMilliseconds, Is.LessThan(50), "Show doesn't read the wave");
            Assert.That(view.HasSignal, Is.False, "the peaks are not there yet");
            Assert.That(view.Computing.Wait(30000), Is.True, "the worker finishes");
            Settle();
            Assert.That(view.Peaks, Is.EqualTo(1024));
            Assert.That(view.HasSignal, Is.True, "the peaks arrived afterwards");
            Assert.That(layer.Reads, Is.GreaterThan(0), "the worker read the wave");
        }

        [AvaloniaTest]
        public void ANewerShowCancelsTheOlderOneAndItsPeaksAreNeverDrawn()
        {
            var view = new WaveformView();
            var first = new LongLayer { Level = 0.9f };
            view.Show(first, false);
            Thread.Sleep(20);
            view.Show(null, false);                               // the slot was emptied before the first read finished
            Assert.That(view.Computing.Wait(10000), Is.True);
            int reads = first.Reads;
            Thread.Sleep(100);
            Settle();
            Assert.That(view.HasSignal, Is.False, "the cancelled wave's peaks are not drawn");
            // A read the old worker had already begun when the cancel came may still count once; no read starts after that.
            Assert.That(first.Reads, Is.InRange(reads, reads + 1).And.LessThan(2048), "the worker stopped early");
        }

        // ------------------------------------------------------------------ gate: a .prs file is ignored

        [Test]
        public void ABinaryPrsFileBesideTheMachineIsIgnored()
        {
            string oldRoot = PresetStore.RootFolder;
            string id = Guid.NewGuid().ToString("N")[..8];
            string gear = NeoBuzz.TestSupport.TestTemp.Path("cr24-" + id, "Gear", "Effects");
            Directory.CreateDirectory(gear);
            PresetStore.RootFolder = NeoBuzz.TestSupport.TestTemp.Path("cr24-" + id, "settings");
            try
            {
                const string dll = "Neo Test";
                var d = new PresetDictionary { ["Bass"] = new Preset { Machine = dll, Comment = "x", Parameters = new(), Attributes = new() } };
                d.Save(Path.Combine(gear, dll + ".prs.xml"));
                string prs = Path.Combine(gear, dll + ".prs");
                File.WriteAllBytes(prs, new byte[] { 1, 2, 3, 4 });
                var presets = PresetStore.For(gear, dll);
                Assert.That(presets.Names, Is.EqualTo(new[] { "Bass" }));
                Assert.That(presets.Problems, Is.Empty, "the .prs file is not even opened");
                int version = PresetStore.Version;
                File.WriteAllBytes(prs, new byte[] { 9, 9, 9, 9, 9 });
                File.SetLastWriteTimeUtc(prs, DateTime.UtcNow.AddMinutes(5));
                presets = PresetStore.For(gear, dll);
                Assert.That(PresetStore.Version, Is.EqualTo(version), "a changed .prs file reloads nothing");
                File.Delete(prs);
                File.Delete(Path.Combine(gear, dll + ".prs.xml"));
                File.WriteAllBytes(prs, new byte[] { 1 });
                Assert.That(PresetStore.For(gear, dll).Names, Is.Empty, "a .prs file alone gives no presets");
            }
            finally { PresetStore.RootFolder = oldRoot; }
        }
    }
}
