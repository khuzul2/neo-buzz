// Fork (global code review CR4, #308): the Hard Disk Recorder survives a full disk and long takes. A writer over a stream that fails
// like a full disk leaves the process alive, Stop returns and the window names the error; the wave header's sizes are unsigned 32 bit
// and a take ends under 4 GB; the elapsed text carries hours.

using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Headless.NUnit;
using NUnit.Framework;
using ReBuzz.Core;
using ReBuzz.Studio.Shell.Tools;
using static ReBuzz.Studio.Tests.MachineViewTests;
using static ReBuzz.Studio.Tests.UxP4aTests;

namespace ReBuzz.Studio.Tests
{
    public class MasterRecorderTests
    {
        static ReBuzzCore Core => Studio.Host.Core;

        /// <summary>A stream that throws like a full disk once more than <c>capacity</c> bytes have been written.</summary>
        sealed class FullDiskStream : MemoryStream
        {
            readonly long capacity;
            public FullDiskStream(long capacity) { this.capacity = capacity; }
            public override void Write(byte[] buffer, int offset, int count)
            {
                if (Position + count > capacity) throw new IOException("There is not enough space on the disk.");
                base.Write(buffer, offset, count);
            }
            public override void Write(ReadOnlySpan<byte> buffer)
            {
                if (Position + buffer.Length > capacity) throw new IOException("There is not enough space on the disk.");
                base.Write(buffer);
            }
        }

        static void Feed(MasterRecorder rec, int blocks)
        {
            var block = new float[512];
            Array.Fill(block, 8000f);
            var time = new BuzzGUI.Interfaces.SongTime { CurrentTick = 3 };
            for (int i = 0; i < blocks; i++)
            {
                rec.OnTap(block, true, time);
                if (i % 20 == 19) System.Threading.Thread.Sleep(10);
            }
        }

        [AvaloniaTest]
        public void AFullDiskEndsTheTakeWithoutEndingTheProcessAndTheWindowNamesTheError()
        {
            var window = SongWith("Neo Poly", 8);
            string folder = Path.Combine(Path.GetTempPath(), "cr4-full-" + Guid.NewGuid().ToString("N"));
            using var restore = Studio.AfterTest(() => { Restore(window, null); try { Directory.Delete(folder, true); } catch (Exception) { } });
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, "take.wav");
            var w = HardDiskRecorderWindow.Open(Studio.Host, window);
            Settle();
            var rec = new MasterRecorder(Core, loop: false);
            // 44 header bytes + 300000 bytes of data, then the "disk" is full (the header write at the end fails too).
            rec.Start(path, new WavStreamWriter(new FullDiskStream(300044), 48000, 2, WavFormat.Float32));
            w.Attach(rec);
            Feed(rec, 400);                       // 400 blocks of 512 samples = 800 KB offered to a 300 KB disk
            for (int i = 0; i < 200 && !rec.Ended; i++) System.Threading.Thread.Sleep(10);
            Assert.That(rec.Ended, Is.True, "the take ended by itself");
            Assert.That(rec.Error, Does.Contain("not enough space"));
            w.Tick();                              // the window finishes the take
            Assert.That(w.Recorder, Is.Null);
            Assert.That(w.Status.Text, Does.StartWith("Recording stopped: There is not enough space on the disk."));
            Assert.That(rec.Bytes, Is.LessThanOrEqualTo(300000), "only what fit was written");
            Assert.That(rec.Bytes, Is.GreaterThan(0));
            var stopped = Task.Run(rec.Stop);
            Assert.That(stopped.Wait(5000), Is.True, "Stop returns, a second time too");
            w.Close();
            Settle();
        }

        [AvaloniaTest]
        public void StopReturnsWhenTheHeaderCantBeWrittenEither()
        {
            var window = SongWith("Neo Poly", 8);
            string folder = Path.Combine(Path.GetTempPath(), "cr4-head-" + Guid.NewGuid().ToString("N"));
            using var restore = Studio.AfterTest(() => { Restore(window, null); try { Directory.Delete(folder, true); } catch (Exception) { } });
            Directory.CreateDirectory(folder);
            var rec = new MasterRecorder(Core, loop: false);
            rec.Start(Path.Combine(folder, "take.wav"), new WavStreamWriter(new FullDiskStream(44), 48000, 2, WavFormat.Pcm16));
            Feed(rec, 20);
            var stopped = Task.Run(rec.Stop);
            Assert.That(stopped.Wait(5000), Is.True, "Stop returns although nothing could be written");
            Assert.That(rec.Error, Does.Contain("not enough space"));
            Assert.That(rec.Now, Is.EqualTo(MasterRecorder.State.Stopped));
        }

        [Test]
        public void ThreeGigabytesOfDataReadBackAsAnUnsignedHeaderAndATakeEndsUnder4Gb()
        {
            const long threeGb = 3L * 1024 * 1024 * 1024;
            var ms = new MemoryStream(new byte[44]);
            WavStreamWriter.WriteSizes(ms, threeGb);
            var data = ms.ToArray();
            Assert.That(BitConverter.ToUInt32(data, 4), Is.EqualTo((uint)(36 + threeGb)), "RIFF size as uint");
            Assert.That(BitConverter.ToUInt32(data, 40), Is.EqualTo((uint)threeGb), "data size as uint");

            ms = new MemoryStream(new byte[44]);
            WavStreamWriter.WriteSizes(ms, long.MaxValue);
            data = ms.ToArray();
            Assert.That(BitConverter.ToUInt32(data, 40), Is.EqualTo((uint)WavStreamWriter.MaxDataBytes), "clamped to the limit");
            Assert.That(WavStreamWriter.MaxDataBytes + 36, Is.LessThanOrEqualTo(uint.MaxValue));
            Assert.That(WavStreamWriter.MaxDataBytes, Is.GreaterThan(4_000_000_000L).And.LessThan(uint.MaxValue));
            Assert.That(WavStreamWriter.MaxDataBytes % 8, Is.EqualTo(0), "a whole number of frames in every format");
        }

        [Test]
        public void TheWriterEndsTheTakeAtItsLimitOnAWholeFrame()
        {
            var ms = new MemoryStream();
            var w = new WavStreamWriter(ms, 48000, 2, WavFormat.Pcm24) { LimitBytes = 100 };      // 6 bytes a frame: 16 frames = 96 bytes
            w.Write(new float[64], 0, 64);                                                         // 32 frames offered
            Assert.That(w.DataBytes, Is.EqualTo(96));
            Assert.That(w.Full, Is.True);
            w.Write(new float[64], 0, 64);
            Assert.That(w.DataBytes, Is.EqualTo(96), "nothing more after the limit");
            w.Dispose();
            Assert.That(BitConverter.ToUInt32(ms.ToArray(), 40), Is.EqualTo(96u));
        }

        [Test]
        public void TheElapsedTextCarriesHoursInsteadOfWrappingAtOne()
        {
            Assert.That(HardDiskRecorderWindow.Elapsed(TimeSpan.FromSeconds(75.34)), Is.EqualTo("01:15.3"));
            Assert.That(HardDiskRecorderWindow.Elapsed(TimeSpan.FromSeconds(3599.9)), Is.EqualTo("59:59.9"));
            Assert.That(HardDiskRecorderWindow.Elapsed(TimeSpan.FromSeconds(3600 + 125.4)), Is.EqualTo("1:02:05.4"));
            Assert.That(HardDiskRecorderWindow.Elapsed(TimeSpan.FromHours(26) + TimeSpan.FromSeconds(1)), Is.EqualTo("26:00:01.0"));
        }
    }
}
