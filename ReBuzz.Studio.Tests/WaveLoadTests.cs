// Fork (AUD2 CR38, UI-18 and the second half of ENG-25): a file loads into a wave slot without holding the audio lock while it is read, and
// the studio's UI thread only places the finished wave; and the file preview reads no file on the audio thread.
//  - a 20-minute stereo file: the audio lock is held at most 10 ms in one stretch (a probe thread asks for the lock all the time and
//    keeps its longest wait), and the UI thread's longest slice is under 50 ms (a synchronisation context times every callback);
//  - the loaded wave is byte for byte what the old way (AllocateWave, then SetDataAsFloat in 4096-frame steps) made, mono and stereo,
//    16-bit and float;
//  - undo gives back the previous wave exactly (the same layers), redo loads the new one again; both without the audio lock for long;
//  - a file preview plays from decoded samples: the file can be gone and no file is opened while it plays; the mix allocates 0 bytes per
//    buffer; a short file previews exactly as the linear mix of its samples.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.NUnit;
using BuzzGUI.Common;
using BuzzGUI.Interfaces;
using libsndfile;
using ReBuzz.Agent;
using ReBuzz.Audio;
using ReBuzz.Core;
using ReBuzz.Studio.Views.Samples;

namespace ReBuzz.Studio.Tests
{
    public class WaveLoadTests
    {
        static ReBuzzCore Core => Studio.Host.Core;
        static WavetableCore Table => Core.SongCore.WavetableCore;

        // ------------------------------------------------------------------ files

        /// <summary>A WAV written in pieces (a 20-minute file never sits in memory): 16-bit PCM or 32-bit float, mono or stereo, a different sine in each channel.</summary>
        static string Write(string name, int frames, int channels, bool floats, int rate = 22050)
        {
            string dir = NeoBuzz.TestSupport.TestTemp.Path("cr38-" + name + "-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, name + ".wav");
            int bytes = floats ? 4 : 2;
            long data = (long)frames * channels * bytes;
            using (var w = new BinaryWriter(File.Create(file), Encoding.ASCII))
            {
                w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write((int)(36 + data)); w.Write(Encoding.ASCII.GetBytes("WAVE"));
                w.Write(Encoding.ASCII.GetBytes("fmt ")); w.Write(16); w.Write((short)(floats ? 3 : 1)); w.Write((short)channels);
                w.Write(rate); w.Write(rate * channels * bytes); w.Write((short)(channels * bytes)); w.Write((short)(bytes * 8));
                w.Write(Encoding.ASCII.GetBytes("data")); w.Write((int)data);
                var chunk = new byte[4096 * channels * bytes];
                for (int at = 0; at < frames; at += 4096)
                {
                    int n = Math.Min(4096, frames - at), o = 0;
                    for (int i = 0; i < n; i++)
                        for (int c = 0; c < channels; c++)
                        {
                            double x = 0.6 * Math.Sin(2 * Math.PI * (220 + 110 * c) * (at + i) / rate);
                            if (floats) { BitConverter.TryWriteBytes(chunk.AsSpan(o), (float)x); o += 4; }
                            else { BitConverter.TryWriteBytes(chunk.AsSpan(o), (short)(x * 32767)); o += 2; }
                        }
                    w.Write(chunk, 0, o);
                }
            }
            return file;
        }

        static void Empty(params int[] slots)
        {
            foreach (int i in slots)
                if (Table.WavesList[i] != null) Table.LoadWave(i, null, null, false);
        }

        // ------------------------------------------------------------------ probes

        /// <summary>Asks for the audio lock as often as it can and keeps the longest wait: the longest stretch anyone else held it.</summary>
        sealed class LockProbe : IDisposable
        {
            readonly Thread thread;
            volatile bool stop;
            long maxTicks, asked;

            public LockProbe()
            {
                thread = new Thread(() =>
                {
                    while (!stop)
                    {
                        long t = Stopwatch.GetTimestamp();
                        lock (ReBuzzCore.AudioLock) { }
                        long waited = Stopwatch.GetTimestamp() - t;
                        if (waited > Interlocked.Read(ref maxTicks)) Interlocked.Exchange(ref maxTicks, waited);
                        Interlocked.Increment(ref asked);
                        Thread.Sleep(1);                       // the probe must not take a CPU from the load it watches (the runner has two)
                    }
                }) { IsBackground = true, Name = "cr38 lock probe" };
                thread.Start();
            }

            public double LongestMs => Interlocked.Read(ref maxTicks) * 1000.0 / Stopwatch.Frequency;
            public long Asked => Interlocked.Read(ref asked);
            public void Reset() => Interlocked.Exchange(ref maxTicks, 0);
            public void Dispose() { stop = true; thread.Join(); }
        }

        /// <summary>
        /// Wraps the current context: every callback posted back to it is timed, so the longest slice the UI thread spent on the load is known.
        /// A slice is its time less what the runtime paused every thread for meanwhile (a garbage collection is not the load's work); both are kept.
        /// </summary>
        sealed class SliceTimer : SynchronizationContext
        {
            readonly SynchronizationContext inner;
            public double LongestMs, LongestRawMs;
            public readonly List<string> Slices = new List<string>();

            public SliceTimer(SynchronizationContext inner) => this.inner = inner;

            public override void Post(SendOrPostCallback d, object state) =>
                inner.Post(s =>
                {
                    long t = Stopwatch.GetTimestamp();
                    var paused = GC.GetTotalPauseDuration();
                    d(s);
                    Note(t, paused, "continuation");
                }, state);

            public void Note(long start, TimeSpan pausedBefore, string what)
            {
                double raw = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
                double net = raw - (GC.GetTotalPauseDuration() - pausedBefore).TotalMilliseconds;
                LongestRawMs = Math.Max(LongestRawMs, raw);
                LongestMs = Math.Max(LongestMs, net);
                Slices.Add($"{what} {raw:0.000} ms ({net:0.000} without collections)");
            }
        }

        // ------------------------------------------------------------------ the 20-minute file

        [AvaloniaTest]
        public async Task ATwentyMinuteFileLoadsWithoutHoldingTheAudioLockOrTheUiThread()
        {
            using var guard = Studio.NewSongAfter();
            Empty(0);
            const int rate = 22050, frames = rate * 60 * 20;
            string file = Write("twenty-minutes", frames, 2, floats: false, rate);
            string warm = Write("warm-up", 2000, 2, floats: false, rate);
            var original = SynchronizationContext.Current;
            try
            {
                // One small load, undone and redone first, so the load under test meets compiled code (a first call's JIT is not the lock's cost).
                Assert.That((await WaveEdits.LoadAsync(Core, warm, 1, null, false)).Refusal, Is.Null);
                Core.SongCore.ActionStack.Undo();
                Core.SongCore.ActionStack.Redo();
                Empty(1);

                // Three loads of the file (the first into the empty slot, the others replacing it). A runner can stall the UI thread for a
                // hundred milliseconds at any moment (on the Windows one, a stall in the first call after a 100 MB file was written: 0.4 ms in one run,
                // 146 ms in the next, with no collection in it), and a stall only ever adds: code that read the file on the UI thread would show it in
                // every run. So the gate is the best run's longest slice; every run's is printed. The lock gate holds for all of them.
                using var probe = new LockProbe();
                var runs = new List<(double Longest, double Raw, string Slices, double Total)>();
                var layers = new List<WaveLayerCore>();
                for (int run = 0; run < 3; run++)
                {
                    var timer = new SliceTimer(original);
                    SynchronizationContext.SetSynchronizationContext(timer);
                    long start = Stopwatch.GetTimestamp();
                    var paused = GC.GetTotalPauseDuration();
                    var task = WaveEdits.LoadAsync(Core, file, 0, null, run > 0);
                    SynchronizationContext.SetSynchronizationContext(original);   // the load has taken the timing context for its continuations; the test's own go the usual way
                    timer.Note(start, paused, "the call up to its first await");
                    var (refusal, placed) = await task;
                    runs.Add((timer.LongestMs, timer.LongestRawMs, string.Join("; ", timer.Slices), (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency));

                    Assert.That(refusal, Is.Null);
                    Assert.That(placed, Is.EqualTo(0));
                    var layer = Table.WavesList[0].LayersList[0];
                    layers.Add(layer);
                    Assert.That(layer.SampleCount, Is.EqualTo(frames), "the whole file is in the wave");
                    Assert.That(layer.ChannelCount, Is.EqualTo(2));
                    var last = new float[1];
                    layer.GetDataAsFloat(last, 0, 1, 0, frames - 1, 1);
                    float expected = (short)(0.6 * Math.Sin(2 * Math.PI * 220 * (frames - 1) / rate) * 32767) / 32768f;
                    Assert.That(last[0], Is.EqualTo(expected).Within(1e-6), "and its last frame");
                }

                Thread.Sleep(100);
                double lockLoad = probe.LongestMs;
                double best = runs.Min(r => r.Longest);
                TestContext.Out.WriteLine($"[cr38] 20-minute stereo file ({frames} frames, 16-bit), three loads: the audio lock was held at most {lockLoad:0.000} ms in one stretch " +
                                          $"(the probe asked {probe.Asked} times); the UI thread's longest slice per run: {string.Join(", ", runs.Select(r => $"{r.Longest:0.000} ms"))} (best {best:0.000})");
                for (int i = 0; i < runs.Count; i++)
                    TestContext.Out.WriteLine($"[cr38]   run {i + 1}: the load took {runs[i].Total:0} ms; raw longest {runs[i].Raw:0.000} ms; slices: {runs[i].Slices}");
                Assert.That(probe.Asked, Is.GreaterThan(20), "the probe really ran through the loads (it asks about every 1 to 15 ms: Windows rounds a 1 ms sleep up)");
                Assert.That(lockLoad, Is.LessThanOrEqualTo(10.0), "the audio lock is held at most 10 ms in one stretch (the probe sees a hold of any length it overlaps; Publish, the only code that takes the lock, is timed by the undo and redo below)");
                Assert.That(best, Is.LessThan(50.0), "the UI thread's longest slice is under 50 ms");

                // Undo and redo are swaps too.
                probe.Reset();
                long u = Stopwatch.GetTimestamp();
                Core.SongCore.ActionStack.Undo();
                double undoMs = (Stopwatch.GetTimestamp() - u) * 1000.0 / Stopwatch.Frequency;
                Assert.That(Table.WavesList[0]?.LayersList[0], Is.SameAs(layers[1]), "undo gives back the wave the last load replaced, the same layer");
                u = Stopwatch.GetTimestamp();
                Core.SongCore.ActionStack.Redo();
                double redoMs = (Stopwatch.GetTimestamp() - u) * 1000.0 / Stopwatch.Frequency;
                Assert.That(Table.WavesList[0]?.LayersList[0], Is.SameAs(layers[2]), "redo puts the same decoded layer back; nothing is read again");
                Thread.Sleep(100);
                TestContext.Out.WriteLine($"[cr38] undo took {undoMs:0.000} ms, redo {redoMs:0.000} ms; the audio lock was held at most {probe.LongestMs:0.000} ms in one stretch");
                Assert.That(probe.LongestMs, Is.LessThanOrEqualTo(10.0));
                Assert.That(undoMs, Is.LessThan(50.0));
                Assert.That(redoMs, Is.LessThan(50.0));
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(original);
                Empty(0, 1);
                foreach (var f in new[] { file, warm }) try { Directory.Delete(Path.GetDirectoryName(f)!, true); } catch (IOException) { }
            }
        }

        [AvaloniaTest]
        public void TheOldWayHeldTheLockForTheWholeReadAndTheNewWayDoesNot()
        {
            using var guard = Studio.NewSongAfter();
            Empty(0, 1);
            const int rate = 22050, frames = rate * 60 * 3;
            string file = Write("three-minutes", frames, 2, floats: false, rate);
            try
            {
                using var probe = new LockProbe();
                Thread.Sleep(20);
                probe.Reset();
                OldLoad(Table, 1, file, "Old");                           // the previous implementation, kept in this file as the oracle
                Thread.Sleep(100);                                        // the probe notes its wait once it has the lock
                double oldMs = probe.LongestMs;
                probe.Reset();
                Table.LoadWave(0, file, "New", false);                    // WavetableCore.LoadWave itself decodes before it takes the lock
                Thread.Sleep(100);
                double newMs = probe.LongestMs;
                TestContext.Out.WriteLine($"[cr38] 3-minute file: the old way held the audio lock for {oldMs:0.0} ms in one stretch, LoadWave now {newMs:0.000} ms");
                Assert.That(newMs, Is.LessThanOrEqualTo(10.0));
                Assert.That(oldMs, Is.GreaterThan(newMs), "the probe can see a long hold");
                Assert.That(Table.WavesList[0].LayersList[0].GetRawByteData(), Is.EqualTo(Table.WavesList[1].LayersList[0].GetRawByteData()), "and both made the same wave");
            }
            finally
            {
                Empty(0, 1);
                try { Directory.Delete(Path.GetDirectoryName(file)!, true); } catch (IOException) { }
            }
        }

        // ------------------------------------------------------------------ the same wave as before

        /// <summary>The old WavetableCore.LoadWave for a new slot, as it was before CR38 (the decode inside the lock); the oracle.</summary>
        static void OldLoad(WavetableCore table, int index, string path, string name)
        {
            lock (ReBuzzCore.AudioLock)
            {
                using var sf = SoundFile.OpenRead(path);
                var subformat = sf.Format & Format.SF_FORMAT_SUBMASK;
                WaveFormat wf = subformat == Format.SF_FORMAT_FLOAT || subformat == Format.SF_FORMAT_DOUBLE ? WaveFormat.Float32
                              : subformat == Format.SF_FORMAT_PCM_32 ? WaveFormat.Int32
                              : subformat == Format.SF_FORMAT_PCM_24 ? WaveFormat.Int24 : WaveFormat.Int16;
                var inst = sf.Instrument;
                var root = BuzzNote.FromMIDINote(Math.Max(0, inst.basenote - 12));
                table.AllocateWave(index, path, name, (int)sf.FrameCount, wf, sf.ChannelCount == 2, root, false, false);
                var layer = table.Waves[index].Layers.Where(l => l.RootNote == root).Last();
                layer.SampleRate = sf.SampleRate;
                if (inst.loop_count > 0)
                {
                    table.WavesList[index].Flags |= WaveFlags.Loop;
                    layer.LoopStart = (int)inst.loops[0].start;
                    layer.LoopEnd = (int)inst.loops[0].end + 1;
                }
                else
                {
                    layer.LoopStart = 0;
                    layer.LoopEnd = layer.SampleCount;
                }
                var buffer = new float[4096 * sf.ChannelCount];
                long read = 0;
                while (read < sf.FrameCount)
                {
                    var n = sf.ReadFloat(buffer, 4096);
                    if (n <= 0) break;
                    for (int ch = 0; ch < sf.ChannelCount; ch++) layer.SetDataAsFloat(buffer, ch, sf.ChannelCount, ch, (int)read, (int)n);
                    read += n;
                }
            }
        }

        [AvaloniaTest]
        public void ALoadedWaveIsByteForByteWhatTheOldPathMade([Values(1, 2)] int channels, [Values(false, true)] bool floats)
        {
            using var guard = Studio.NewSongAfter();
            Empty(0, 1);
            string file = Write("same", 22050 * 2 + 123, channels, floats);            // not a multiple of the 4096-frame read
            try
            {
                OldLoad(Table, 1, file, "Same");
                Assert.That(WaveEdits.Load(Core, file, 0, "Same", false, out _), Is.Null);
                var a = Table.WavesList[0];
                var b = Table.WavesList[1];
                var la = a.LayersList.Single();
                var lb = b.LayersList.Single();
                Assert.That(la.Format, Is.EqualTo(floats ? WaveFormat.Float32 : WaveFormat.Int16));
                Assert.That(la.ChannelCount, Is.EqualTo(channels));
                Assert.That(la.SampleCount, Is.EqualTo(lb.SampleCount));
                Assert.That(la.SampleCount, Is.EqualTo(22050 * 2 + 123));
                Assert.That(la.SampleRate, Is.EqualTo(lb.SampleRate));
                Assert.That(la.RootNote, Is.EqualTo(lb.RootNote));
                Assert.That(la.LoopStart, Is.EqualTo(lb.LoopStart));
                Assert.That(la.LoopEnd, Is.EqualTo(lb.LoopEnd));
                Assert.That(a.Flags, Is.EqualTo(b.Flags));
                Assert.That(a.Volume, Is.EqualTo(b.Volume));
                Assert.That(a.FileName, Is.EqualTo(b.FileName));
                var rawA = la.GetRawByteData();
                var rawB = lb.GetRawByteData();
                Assert.That(rawA.Length, Is.EqualTo(rawB.Length));
                Assert.That(rawA.AsSpan().SequenceEqual(rawB), Is.True, "the buffers are identical, header and samples");
                TestContext.Out.WriteLine($"[cr38] {(channels == 1 ? "mono" : "stereo")} {(floats ? "float" : "16-bit")}: {la.SampleCount} frames, {rawA.Length} bytes, identical to the old path's wave");
            }
            finally
            {
                Empty(0, 1);
                try { Directory.Delete(Path.GetDirectoryName(file)!, true); } catch (IOException) { }
            }
        }

        // ------------------------------------------------------------------ undo and redo

        [AvaloniaTest]
        public void UndoGivesBackThePreviousWaveExactlyAndRedoLoadsTheNewOneAgain()
        {
            using var guard = Studio.NewSongAfter();
            Empty(0);
            string a = Write("first", 22050, 1, floats: false), b = Write("second", 33000, 2, floats: true);
            try
            {
                Assert.That(WaveEdits.Load(Core, a, 0, "First", false, out _), Is.Null);
                Assert.That(WaveEdits.SetRoot(Core, 0, 72), Is.Null);
                Assert.That(WaveEdits.SetLoop(Core, 0, true, 100, 2000), Is.Null);
                var wave = Table.WavesList[0];
                var layer = wave.LayersList.Single();
                var raw = layer.GetRawByteData();
                int root = layer.RootNote, ls = layer.LoopStart, le = layer.LoopEnd;
                var flags = wave.Flags;

                int steps = Core.SongCore.ActionStack.Actions.Count();
                Assert.That(WaveEdits.Load(Core, b, 0, "Second", true, out _), Is.Null);
                Assert.That(Core.SongCore.ActionStack.Actions.Count() - steps, Is.EqualTo(1), "one undo step");
                var second = Table.WavesList[0].LayersList.Single();
                Assert.That(Table.WavesList[0].Name, Is.EqualTo("Second"));
                Assert.That(second.Format, Is.EqualTo(WaveFormat.Float32));
                Assert.That(second.ChannelCount, Is.EqualTo(2));
                Assert.That(second.SampleCount, Is.EqualTo(33000));
                var secondRaw = second.GetRawByteData();

                Core.SongCore.ActionStack.Undo();
                var back = Table.WavesList[0];
                Assert.That(back.Name, Is.EqualTo("First"));
                Assert.That(back.LayersList.Single(), Is.SameAs(layer), "the very layer that was there");
                Assert.That(layer.Wave, Is.SameAs(back));
                Assert.That(layer.GetRawByteData().AsSpan().SequenceEqual(raw), Is.True, "with its samples untouched");
                Assert.That(layer.Format, Is.EqualTo(WaveFormat.Int16), "and its own format (a copy through a float file made it float)");
                Assert.That(layer.ChannelCount, Is.EqualTo(1));
                Assert.That(layer.RootNote, Is.EqualTo(root));
                Assert.That(layer.LoopStart, Is.EqualTo(ls));
                Assert.That(layer.LoopEnd, Is.EqualTo(le));
                Assert.That(back.Flags, Is.EqualTo(flags));

                Core.SongCore.ActionStack.Redo();
                Assert.That(Table.WavesList[0].Name, Is.EqualTo("Second"));
                Assert.That(Table.WavesList[0].LayersList.Single(), Is.SameAs(second), "redo loads the new wave again");
                Assert.That(second.GetRawByteData().AsSpan().SequenceEqual(secondRaw), Is.True);

                // And a load into an empty slot: undo empties it, redo fills it.
                Empty(1);
                Assert.That(WaveEdits.Load(Core, a, 1, "Third", false, out _), Is.Null);
                Core.SongCore.ActionStack.Undo();
                Assert.That(Table.WavesList[1], Is.Null);
                Core.SongCore.ActionStack.Redo();
                Assert.That(Table.WavesList[1]?.Name, Is.EqualTo("Third"));
                TestContext.Out.WriteLine("[cr38] replace: undo gave back the same layer (Int16 mono, root, loop, samples), redo the new one; a load into an empty slot undoes to empty and redoes");
            }
            finally
            {
                Empty(0, 1);
                foreach (var f in new[] { a, b }) try { Directory.Delete(Path.GetDirectoryName(f)!, true); } catch (IOException) { }
            }
        }

        [AvaloniaTest]
        public void ALayerAddedToAFilledSlotUndoesToTheSlotAsItWas()
        {
            using var guard = Studio.NewSongAfter();
            Empty(0);
            string a = Write("layer-a", 22050, 2, floats: false), b = Write("layer-b", 11025, 2, floats: false);
            try
            {
                Assert.That(WaveEdits.Load(Core, a, 0, "Multi", false, out _), Is.Null);
                var first = Table.WavesList[0].LayersList.Single();
                var done = WaveTools.Import(Core, b, 1, null, 60, false, true, Array.Empty<string>());
                Assert.That(done.Layered, Is.True);
                Assert.That(Table.WavesList[0].LayersList.Count, Is.EqualTo(2));
                Assert.That(Table.WavesList[0].LayersList[0], Is.SameAs(first));
                Assert.That(Table.WavesList[0].LayersList[1].SampleCount, Is.EqualTo(11025));
                Core.SongCore.ActionStack.Undo();
                Assert.That(Table.WavesList[0].LayersList.Single(), Is.SameAs(first));
                Core.SongCore.ActionStack.Redo();
                Assert.That(Table.WavesList[0].LayersList.Count, Is.EqualTo(2));
            }
            finally
            {
                Empty(0);
                foreach (var f in new[] { a, b }) try { Directory.Delete(Path.GetDirectoryName(f)!, true); } catch (IOException) { }
            }
        }

        [AvaloniaTest]
        public async Task TheSamplesWindowSaysItIsLoadingAndHandsTheSlotBackWhenTheFileIsIn()
        {
            using var guard = Studio.NewSongAfter();
            Empty(0);
            string file = Write("window", 22050 * 5, 2, floats: false);
            var window = SamplesWindow.Open();
            try
            {
                window.Selected = 0;
                var task = window.LoadFileAsync(file);
                Assert.That(window.IsLoading || task.IsCompleted, Is.True);
                if (window.IsLoading)
                {
                    Assert.That(window.Message, Does.StartWith("Loading window.wav"));
                    Assert.That(window.LoadButton.IsEnabled, Is.False, "a second load waits for the first");
                    Assert.That(window.ClearButton.IsEnabled, Is.False);
                }
                string refusal = await task;
                Assert.That(refusal, Is.Null);
                Assert.That(window.IsLoading, Is.False);
                Assert.That(window.LoadButton.IsEnabled, Is.True);
                Assert.That(window.Message, Does.StartWith("Loaded window.wav into slot 1"));
                Assert.That(Table.WavesList[0]?.Name, Is.EqualTo("window"));
            }
            finally { window.Close(); Empty(0); try { Directory.Delete(Path.GetDirectoryName(file)!, true); } catch (IOException) { } }
        }

        // ------------------------------------------------------------------ the file preview

        static float[] Mix(int offset, int frames)
        {
            var buffer = new float[offset + frames * 2];
            BrowserPreview.MixInto(Core, buffer, offset, frames);
            return buffer;
        }

        [AvaloniaTest]
        public void AFilePreviewReadsNoFileOnTheAudioThreadAndAllocatesNothing()
        {
            using var guard = Studio.NewSongAfter();
            string file = Write("preview", 44100, 2, floats: true, rate: 44100);
            try
            {
                Table.PlayWave(file);
                Assert.That(Table.IsPlayingWave(), Is.True, "a file previews");
                File.Delete(file);                                               // the audio thread can only use what was decoded ahead
                long opened = BrowserPreview.FilesDecoded;
                var device = Studio.Own(new WorkManager(Core, new WorkThreadEngine(1), 0, Core.EngineSettings) { MixesPreviews = true });
                var block = new float[512];
                var core = Core;                                                    // (reading Studio.Host.Core itself allocates)
                float peak = 0;
                long bytes = 0;
                for (int i = 0; i < 40; i++)
                {
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    BrowserPreview.MixInto(core, block, 0, 256);
                    long cost = GC.GetAllocatedBytesForCurrentThread() - before;
                    if (i >= 5) bytes += cost;                                      // after its warm-up
                    peak = Math.Max(peak, block.Max(Math.Abs));
                }
                var fromDevice = new float[512];
                lock (ReBuzzCore.AudioLock) device.MainAudioFillBuffer(fromDevice, 0, 256);
                TestContext.Out.WriteLine($"[cr38] file preview with the file deleted: peak {peak}, files opened while mixing {BrowserPreview.FilesDecoded - opened}, " +
                                          $"{bytes} bytes allocated by 35 mixed buffers; the device manager's block peaks at {fromDevice.Max(Math.Abs)}");
                Assert.That(peak, Is.GreaterThan(0.1f * 32768f), "it plays from its decoded samples");
                Assert.That(BrowserPreview.FilesDecoded, Is.EqualTo(opened), "no file was opened while it played");
                Assert.That(bytes, Is.EqualTo(0), "the mixed preview allocates 0 bytes per buffer");
                Assert.That(fromDevice.Max(Math.Abs), Is.GreaterThan(0.1f), "the device's manager mixes it too (its output is scaled to 1.0 by then)");
            }
            finally { Table.StopPlayingWave(); try { Directory.Delete(Path.GetDirectoryName(file)!, true); } catch (IOException) { } }
        }

        [AvaloniaTest]
        public void AShortFilePreviewsAsTheLinearMixOfItsSamplesAndTheWavetablesPathMatchesTheBrowsersBitForBit()
        {
            using var guard = Studio.NewSongAfter();
            int outRate = ReBuzzCore.masterInfo.SamplesPerSec > 0 ? ReBuzzCore.masterInfo.SamplesPerSec : 44100;
            const int frames = 1500;
            string file = Write("short", frames, 2, floats: true, rate: outRate);   // at the output's rate the step is 1: each sample goes out as it is
            try
            {
                var viaTable = RunPreview(() => Table.PlayWave(file), () => Table.StopPlayingWave());
                var strip = new BrowserPreview();
                Assert.That(strip.Load(file, 0), Is.True);
                var viaStrip = RunPreview(() => strip.Play(Core, sync: false, loop: false), () => strip.Stop());
                Assert.That(viaTable.AsSpan().SequenceEqual(viaStrip), Is.True, "the wavetable's file preview is the browser's voice");

                // The reference: the samples as the file holds them (float WAV: exact), scaled to Buzz's range.
                for (int i = 0; i < frames - 1; i++)
                {
                    float l = (float)(0.6 * Math.Sin(2 * Math.PI * 220 * i / outRate)), r = (float)(0.6 * Math.Sin(2 * Math.PI * 330 * i / outRate));
                    Assert.That(viaTable[2 * i], Is.EqualTo(l * 32768f), $"left {i}");
                    Assert.That(viaTable[2 * i + 1], Is.EqualTo(r * 32768f), $"right {i}");
                }
                TestContext.Out.WriteLine($"[cr38] {frames - 1} frames of a short stereo float file: every sample of the preview equals the file's sample x 32768 exactly, through the wavetable and through the browser's voice");
            }
            finally { Table.StopPlayingWave(); try { Directory.Delete(Path.GetDirectoryName(file)!, true); } catch (IOException) { } }

            float[] RunPreview(Action start, Action stop)
            {
                start();
                var all = new float[2048 * 2];
                int done = 0;
                while (done < 2048)
                {
                    var block = Mix(0, 256);
                    Array.Copy(block, 0, all, done * 2, 512);
                    done += 256;
                }
                stop();
                return all;
            }
        }
    }
}
