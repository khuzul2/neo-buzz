// Fork (global code review, CR24b): a read of a wave layer and its release never overlap. CR24 moved the waveform's peak read onto a worker;
// a clear, replace or undo of the sample released the layer under it and the read crashed on a null pointer.

using System;
using System.Collections.Concurrent;
using System.Threading;
using BuzzGUI.Interfaces;
using NUnit.Framework;
using ReBuzz.Core;
using ReBuzz.Studio.Views.Samples;

namespace ReBuzz.Studio.Tests
{
    public class Cr24bPeaksReleaseTests
    {
        const int Samples = 100_000;

        static WaveLayerCore Make(WaveFormat format = WaveFormat.Int16, int samples = Samples)
        {
            int size16 = format == WaveFormat.Int16 ? samples : 2 * samples + 4;
            var layer = new WaveLayerCore(null, "", format, 60, true, size16);
            Fill(layer, samples);
            return layer;
        }

        static void Fill(WaveLayerCore layer, int samples)
        {
            var data = new float[samples];
            Array.Fill(data, 0.5f);
            for (int ch = 0; ch < 2; ch++) layer.SetDataAsFloat(data, 0, 1, ch, 0, samples);
        }

        [Test]
        public void ReadsAndReleasesOfOneLayerNeverOverlapInTwoThousandRounds()
        {
            var layer = Make();
            var errors = new ConcurrentQueue<Exception>();
            int stop = 0, reads = 0, torn = 0;
            var reader = new Thread(() =>
            {
                try
                {
                    var buffer = new float[WaveformView.ChunkSamples];
                    while (Volatile.Read(ref stop) == 0)
                    {
                        WaveformView.ReadPeaks(layer, Samples, CancellationToken.None);
                        for (int off = 0; off < Samples && Volatile.Read(ref stop) == 0; off += buffer.Length)
                        {
                            layer.GetDataAsFloat(buffer, 0, 1, off % 2, off, buffer.Length);
                            Interlocked.Increment(ref reads);
                            foreach (float f in buffer) if (f != 0f && f != 0.5f) Interlocked.Increment(ref torn);
                        }
                    }
                }
                catch (Exception e) { errors.Enqueue(e); }
            }) { IsBackground = true };
            reader.Start();
            try
            {
                for (int round = 0; round < 2000; round++)
                {
                    layer.Release();
                    Assert.That(layer.IsReleased, Is.True);
                    var probe = new float[16];
                    Array.Fill(probe, 7f);
                    layer.GetDataAsFloat(probe, 0, 1, 0, 0, 16);
                    Assert.That(probe, Is.All.EqualTo(7f), "a read of a released layer touches nothing");
                    layer.CreateBuffer();
                    Assert.That(layer.IsReleased, Is.False);
                    Fill(layer, Samples);
                    if (round % 100 == 0) Thread.Yield();
                }
            }
            finally
            {
                Volatile.Write(ref stop, 1);
                Assert.That(reader.Join(30000), Is.True, "the reader finishes");
            }
            TestContext.Out.WriteLine($"CR24b: 2000 release/refill rounds, {reads} chunk reads alongside, {torn} odd values, {errors.Count} errors");
            Assert.That(errors, Is.Empty, "no exception escapes the reader");
            Assert.That(reads, Is.GreaterThan(0));
            Assert.That(torn, Is.EqualTo(0), "a read sees silence or the written wave, never anything else");
        }

        [Test]
        public void AReaderWorkerSurvivesTheLayerBeingResizedAndCleared()
        {
            var layer = Make();
            var errors = new ConcurrentQueue<Exception>();
            int stop = 0;
            var reader = new Thread(() =>
            {
                try { while (Volatile.Read(ref stop) == 0) WaveformView.ReadPeaks(layer, Samples, CancellationToken.None); }
                catch (Exception e) { errors.Enqueue(e); }
            }) { IsBackground = true };
            reader.Start();
            try
            {
                for (int round = 0; round < 500; round++)
                {
                    int size = round % 3 == 0 ? 0 : (round % 3 == 1 ? Samples / 2 : Samples);
                    layer.Init("", WaveFormat.Int16, 60, true, size);
                    if (size > 0) Fill(layer, size);
                }
            }
            finally
            {
                Volatile.Write(ref stop, 1);
                Assert.That(reader.Join(30000), Is.True);
            }
            Assert.That(errors, Is.Empty);
        }

        [Test]
        public void ReadPeaksOfAReleasedLayerStopsQuietly()
        {
            var layer = Make();
            Assert.That(WaveformView.ReadPeaks(layer, Samples, CancellationToken.None).lo, Is.Not.Null);
            layer.Release();
            Assert.That(WaveformView.ReadPeaks(layer, Samples, CancellationToken.None).lo, Is.Null);
            var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            layer.CreateBuffer();
            Assert.That(WaveformView.ReadPeaks(layer, Samples, cancelled.Token).lo, Is.Null);
        }

        [TestCase(WaveFormat.Int16)]
        [TestCase(WaveFormat.Float32)]
        public void ReadsAreUnchangedAndAllocateNothing(WaveFormat format)
        {
            var layer = Make(format, 4096);
            var output = new float[4096];
            layer.GetDataAsFloat(output, 0, 1, 1, 0, 4096);                       // warm up
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++) layer.GetDataAsFloat(output, 0, 1, 1, 0, 4096);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            TestContext.Out.WriteLine($"CR24b: GetDataAsFloat ({format}) allocated {allocated} B over 100 reads");
            Assert.That(allocated, Is.EqualTo(0));
            Assert.That(output, Is.All.EqualTo(0.5f), "the samples read back as written");
        }
    }
}
