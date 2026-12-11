// AUD2 CR10 (#314, ENG-6): the song's Speed setting is gone. It resampled every device buffer with new arrays (an allocation on the audio
// thread in every callback) and with no state across buffers (a click at each edge), and renders and exports ignored it. The gates:
//  - a song saved with Speed -10 (the old RBSG section) opens and plays as it does without it;
//  - 2000 blocks of such a song allocate 0 bytes on the audio thread;
//  - a new save holds no song-settings section;
//  - song_set(speed=...) is a clear error, and studio_status no longer reports speed.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Headless.NUnit;
using BuzzGUI.Interfaces;
using NUnit.Framework;
using ReBuzz.Audio;
using ReBuzz.Core;
using ReBuzz.Core.Notes;
using ReBuzz.Core.Session;
using BuzzGUI.Common;
using ReBuzz.FileOps.Nbl;
using ReBuzz.Studio.Shell;
using static ReBuzz.Studio.Tests.AudioHygieneTests;

namespace ReBuzz.Studio.Tests
{
    public class SongSpeedRemovedTests
    {
        const int TB = ClipEvent.TimeBase;
        const string OldId = "GSBR";

        static ReBuzzCore Core => AudioHygieneTests.Core;

        /// <summary>A song that sounds: a Neo Poly playing eight notes on a 16-tick clip, arranged, not looping.</summary>
        static void SoundingSong()
        {
            NewSong();
            var m = AddPoly("CR10 Poly");
            m.CreateClip("00", 16);
            var clip = m.Clips.First(p => p.Name == "00");
            var notes = Enumerable.Range(0, 8).Select(i => new ClipNote(i * 2 * TB, 2 * TB, 48 + (i * 5) % 17, 100)).ToArray();
            Assert.That(SongNotes.For(Core, clip)!.Edit(null, notes), Is.Null);
            Pump();
            Arrange(m, clip);
            Core.Looping = false;
        }

        /// <summary>Plays the song from the start on the test's thread, as the device's callback reads it, and hashes every sample.</summary>
        static (string Hash, int Samples, float Peak, double Rms) Render(int buffers)
        {
            var buffer = new float[512];
            using var sha = SHA256.Create();
            float peak = 0;
            double sum = 0;
            int total = 0;
            var work = Studio.Own(new WorkManager(Core, new WorkThreadEngine(1), 0, Core.EngineSettings));
            try
            {
                Core.SongCore.PlayPosition = 0;
                lock (ReBuzzCore.AudioLock) Core.Playing = true;
                for (int i = 0; i < buffers; i++)
                {
                    int n = work.MainAudioFillBuffer(buffer, 0, buffer.Length);
                    total += n;
                    for (int k = 0; k < n; k++) { peak = Math.Max(peak, Math.Abs(buffer[k])); sum += (double)buffer[k] * buffer[k]; }
                    var bytes = new byte[n * 4];
                    Buffer.BlockCopy(buffer, 0, bytes, 0, bytes.Length);
                    sha.TransformBlock(bytes, 0, bytes.Length, null, 0);
                }
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            }
            finally { lock (ReBuzzCore.AudioLock) Core.Playing = false; work.Stop(); }
            return (Convert.ToHexString(sha.Hash!), total, peak, Math.Sqrt(sum / Math.Max(1, total)));
        }

        /// <summary>The ids of the core sections in a song file's manifest ("GSBR" is the old song-settings section, RBSG read backwards).</summary>
        static List<string> CoreSectionIds(string path)
        {
            using var r = new NblContainer.Reader(path);
            var manifest = JsonNode.Parse(r.Manifest)!.AsObject();
            return manifest["core"]!["sections"]!.AsArray().Select(x => (string)x!["id"]!).ToList();
        }

        /// <summary>The song file with the section added to its core, as a build that still had Speed wrote it.</summary>
        static void AddCoreSection(string path, string id, byte[] data)
        {
            using var r = new NblContainer.Reader(path);
            var manifest = JsonNode.Parse(r.Manifest)!.AsObject();
            var blobs = new NblBlobSet();
            foreach (var hash in r.Hashes)
            {
                var (codec, stored) = r.GetStored(hash);
                blobs.AddStored(hash, codec, stored);
            }
            var chunks = new JsonArray();
            foreach (var c in blobs.AddChunked(data)) chunks.Add(new JsonObject { ["blob"] = c.Hash, ["size"] = c.Size });
            manifest["core"]!["sections"]!.AsArray().Add(new JsonObject { ["id"] = id, ["size"] = data.Length, ["chunks"] = chunks });
            r.Dispose();
            NblContainer.WriteAtomic(path, Encoding.UTF8.GetBytes(manifest.ToJsonString()), blobs);
        }

        /// <summary>The old section: one item, "Speed", a 4-byte value (what the song-settings writer wrote before CR10).</summary>
        static byte[] OldSpeedSection(int speed)
        {
            var ms = new MemoryStream();
            ms.Write(BitConverter.GetBytes(1));
            ms.Write(Encoding.Latin1.GetBytes("Speed")); ms.WriteByte(0);
            ms.Write(BitConverter.GetBytes(4));
            ms.Write(BitConverter.GetBytes(speed));
            return ms.ToArray();
        }

        static void Open(string path)
        {
            Core.Modified = false;
            Dialogs.Responder = (m, c, b) => UserAnswer.No;
            try { Assert.That(Core.TryOpenSongFile(path), Is.True, "the song opens"); }
            finally { Dialogs.Responder = null; }
            Pump();
        }

        [AvaloniaTest]
        public void ASongSavedWithSpeedMinusTenOpensAndPlaysAsWithoutIt()
        {
            string clean = Path.Combine(Path.GetTempPath(), "cr10-clean-" + Guid.NewGuid().ToString("N") + ".nbl");
            string old = Path.Combine(Path.GetTempPath(), "cr10-old-" + Guid.NewGuid().ToString("N") + ".nbl");
            bool looping = Core.Looping;
            try
            {
                SoundingSong();
                Core.SaveSongCopy(clean);
                Assert.That(CoreSectionIds(clean), Does.Not.Contain(OldId), "a new save holds no song-settings section");

                File.Copy(clean, old);
                AddCoreSection(old, OldId, OldSpeedSection(-10));
                Assert.That(CoreSectionIds(old), Does.Contain(OldId), "the test file carries Speed -10");

                NewSong();
                Open(clean);
                var normal = Render(300);
                NewSong();
                Open(old);
                var legacy = Render(300);
                NewSong();
                Open(clean);
                var again = Render(300);

                // Neo Poly's voices start from random phases, so two renders of the same file differ in their samples (not in their length or level):
                // what is compared is how long the song plays and how loud it is, which a slow-down would change (Speed -10 is 2/3 of the pitch and 1.5 times the length).
                TestContext.Out.WriteLine($"[notice] without the section: {normal.Samples} samples, peak {normal.Peak:F4}, rms {normal.Rms:F5}; the same file again: {again.Samples}, {again.Peak:F4}, {again.Rms:F5}; with Speed -10: {legacy.Samples}, {legacy.Peak:F4}, {legacy.Rms:F5}");
                Assert.That(normal.Peak, Is.GreaterThan(0.01f), "the song sounds");
                Assert.That(legacy.Samples, Is.EqualTo(normal.Samples), "as many samples: no slow-down");
                Assert.That(again.Samples, Is.EqualTo(normal.Samples));
                double spread = Math.Abs(again.Rms / normal.Rms - 1);
                Assert.That(Math.Abs(legacy.Rms / normal.Rms - 1), Is.LessThanOrEqualTo(Math.Max(0.05, 3 * spread)), "as loud as the same song without the section (the same file twice differs by " + spread.ToString("P2") + ")");
            }
            finally
            {
                File.Delete(clean); File.Delete(old);
                NewSong();
                Core.Looping = looping;
            }
        }

        [AvaloniaTest]
        public void TwoThousandBlocksOfASongSavedWithSpeedMinusTenAllocateNothing()
        {
            string clean = Path.Combine(Path.GetTempPath(), "cr10-clean-" + Guid.NewGuid().ToString("N") + ".nbl");
            string old = Path.Combine(Path.GetTempPath(), "cr10-old-" + Guid.NewGuid().ToString("N") + ".nbl");
            bool looping = Core.Looping;
            try
            {
                SoundingSong();
                Core.SaveSongCopy(clean);
                File.Copy(clean, old);
                AddCoreSection(old, OldId, OldSpeedSection(-10));
                NewSong();
                Open(old);
                Core.Looping = true;                                      // the song keeps playing for all 2000 blocks

                using var audio = new AudioThread(0);
                lock (ReBuzzCore.AudioLock) Core.Playing = true;
                var cost = Steady(audio, 2000);
                TestContext.Out.WriteLine($"[notice] 2000 blocks of 256 frames: {cost.Bytes} bytes");
                Assert.That(Core.Playing, Is.True, "still playing");
                AssertNoAllocation(cost, "2000 blocks of a song saved with Speed -10");
            }
            finally
            {
                lock (ReBuzzCore.AudioLock) Core.Playing = false;
                File.Delete(clean); File.Delete(old);
                NewSong();
                Core.Looping = looping;
            }
        }
    }
}
