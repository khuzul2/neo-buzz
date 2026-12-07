// Fork (CR14, ENG-17; docs/specs/native-format.md): a save streams the file to the disk. The container's header, manifest,
// index and blobs go straight to the temporary file through a running SHA-256: no whole-file buffer, no copy, no 2 GB limit.
// The bytes are those of the old whole-file writer, kept here as the reference.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using BuzzGUI.Interfaces;
using NUnit.Framework;
using NeoBuzz.TestSupport;
using ReBuzz.Core;
using ReBuzz.FileOps.Nbl;
using ReBuzz.Gallery;
using ReBuzz.Studio.Shell;

namespace ReBuzz.Studio.Tests
{
    public class NblStreamingSaveTests
    {
        static string Work(string name)
        {
            string dir = TestTemp.Path($"nbl-stream-{Environment.ProcessId}");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, name);
        }

        /// <summary>The writer as it was before CR14: the whole file in a MemoryStream, hashed, copied out.</summary>
        static byte[] OldBuild(byte[] manifest, NblBlobSet blobs)
        {
            var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, Encoding.UTF8, true))
            {
                w.Write(NblContainer.Magic);
                w.Write((uint)NblContainer.Version);
                w.Write((uint)0);
                w.Write((ulong)manifest.Length);
                w.Write((ulong)blobs.Count);
                w.Write(manifest);
                foreach (var b in blobs.All)
                {
                    w.Write(Convert.FromHexString(b.Key));
                    w.Write(b.Value.Codec);
                    w.Write((ulong)b.Value.Stored.Length);
                }
                foreach (var b in blobs.All)
                    w.Write(b.Value.Stored);
            }
            ms.Write(SHA256.HashData(ms.GetBuffer().AsSpan(0, (int)ms.Length)));
            return ms.ToArray();
        }

        /// <summary>The blobs and manifest of a saved file, as a set again.</summary>
        static (byte[] Manifest, NblBlobSet Blobs) Reopen(string path)
        {
            using var r = new NblContainer.Reader(path);
            var set = new NblBlobSet();
            foreach (var h in r.Hashes)
            {
                var (codec, stored) = r.GetStored(h);
                set.AddStored(h, codec, stored);
            }
            return (r.Manifest, set);
        }

        [AvaloniaTest]
        public void TheStreamingWriterMakesTheOldWritersBytesForEveryKindOfBlob()
        {
            var set = new NblBlobSet();
            var rnd = new Random(14);
            var noise = new byte[400_000];
            rnd.NextBytes(noise);
            set.AddChunked(noise);                                              // stored raw, in chunks
            set.Add(Encoding.UTF8.GetBytes(new string('q', 90_000)));           // deflated
            set.Add(Array.Empty<byte>());                                       // empty
            var manifest = Encoding.UTF8.GetBytes("{\"format\":\"t\",\"n\":\"é\"}");

            byte[] old = OldBuild(manifest, set);
            Assert.That(NblContainer.Build(manifest, set), Is.EqualTo(old), "Build");
            string path = Work("synthetic.nbl");
            NblContainer.WriteAtomic(path, manifest, set);
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(old), "WriteAtomic");
            TestContext.Out.WriteLine($"[cr14] synthetic: {old.Length} bytes, {set.Count} blobs, identical to the old writer");

            string none = Work("empty.nbl");
            NblContainer.WriteAtomic(none, Array.Empty<byte>(), new NblBlobSet());
            Assert.That(File.ReadAllBytes(none), Is.EqualTo(OldBuild(Array.Empty<byte>(), new NblBlobSet())), "a file with no blobs");
        }

        [AvaloniaTest]
        public void TheGallerySongSavesToTheOldWritersBytes()
        {
            var core = Studio.Host.Core;
            var restore = Studio.AfterTest(() => { Dialogs.Responder = null; });
            using (restore)
            {
                Dialogs.Responder = (mm, c, b) => UserAnswer.No;
                core.Modified = false;
                core.ExecuteCommand(BuzzCommand.NewFile);
                Dispatcher.UIThread.RunJobs();
                var built = GallerySong.Build(core);
                Dispatcher.UIThread.RunJobs();
                Assert.That(built.Problems, Is.Empty, "the gallery song built whole");
                string path = Work(GallerySong.Title + ".nbl");
                core.SongCore.SongName = path;
                Assert.That(core.SaveSongFile(path), Is.True, "the song saved");
                var (manifest, set) = Reopen(path);
                byte[] saved = File.ReadAllBytes(path);
                Assert.That(saved, Is.EqualTo(OldBuild(manifest, set)), "the file is the old writer's, byte for byte");
                TestContext.Out.WriteLine($"[cr14] gallery song: {saved.Length} bytes, {set.Count} blobs, identical to the old writer");
                core.Modified = false;
                core.ExecuteCommand(BuzzCommand.NewFile);
            }
        }

        [AvaloniaTest]
        public void SixHundredMegabytesOfAudioSaveWithoutCopyingTheFile()
        {
            const int chunk = 4 << 20, chunks = 150;                            // 600 MiB of audio, every chunk its own blob
            long baseline = GC.GetTotalMemory(true);                            // the test host holds other tests' garbage: count only this test's own
            var set = new NblBlobSet();
            var buffer = new byte[chunk];
            var rnd = new Random(600);
            long total = 0;
            for (int i = 0; i < chunks; i++)
            {
                rnd.NextBytes(buffer);
                var stored = (byte[])buffer.Clone();
                set.AddStored(Convert.ToHexString(SHA256.HashData(stored)).ToLowerInvariant(), 0, stored);
                total += stored.Length;
            }
            Assert.That(set.Count, Is.EqualTo(chunks));
            Assert.That(total, Is.EqualTo(600L << 20));
            var manifest = Encoding.UTF8.GetBytes("{\"format\":\"t\"}");

            string path = Work("big.nbl");
            buffer = null;
            long resident = GC.GetTotalMemory(true) - baseline;
            long before = GC.GetAllocatedBytesForCurrentThread();
            NblContainer.WriteAtomic(path, manifest, set);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            long peak = resident + allocated;                                   // what the process holds at most: the blobs, plus what the save asked for

            TestContext.Out.WriteLine($"[cr14] 600 MiB save: blobs resident {resident >> 20} MiB, the save allocated {allocated >> 10} KiB, peak {peak >> 20} MiB (cap 1536 MiB), file {new FileInfo(path).Length >> 20} MiB");
            Assert.That(allocated, Is.LessThan(8L << 20), "the save buffers a few blocks, never the file");
            Assert.That(peak, Is.LessThan(1536L << 20), "under the 1.5 GB cap");
            Assert.That(new FileInfo(path).Length, Is.EqualTo(HeaderAndIndex(manifest.Length, chunks) + total + 32));
            using (var r = new NblContainer.Reader(path))                       // the trailer checksum is verified as the file opens
            {
                var first = set.All.First();
                Assert.That(r.Get(first.Key), Is.EqualTo(first.Value.Stored), "a blob comes back");
            }
            Assert.That(Directory.GetFiles(Path.GetDirectoryName(path), ".*tmp-*"), Is.Empty, "no temporary file is left");
            File.Delete(path);
        }

        static long HeaderAndIndex(int manifestLength, int blobs) => 8 + 4 + 4 + 8 + 8 + manifestLength + 41L * blobs;
    }
}
