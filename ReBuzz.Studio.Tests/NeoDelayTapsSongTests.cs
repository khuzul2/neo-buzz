// EXT2 (docs/specs/neo-delay.md): what the taps' core changes do in a song, at studio level: a new Neo Delay has no track and sounds as main's does,
// a song saved with no taps (as main writes it) opens with none, a song with taps saves and reopens with them, a preset sets the track count only
// when it carries one, and the snapshot restore keeps the taps.
// The hash below is the render of NeoDelaySongRender on main (064129651), made with the same code on a build of main.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Headless.NUnit;
using BuzzGUI.Common.InterfaceExtensions;
using BuzzGUI.Common.Presets;
using BuzzGUI.Interfaces;
using NeoBuzz.TestSupport;
using NUnit.Framework;
using ReBuzz.Core;

namespace ReBuzz.Studio.Tests
{
    /// <summary>The studio-level render the song tests compare: a Neo Delay machine's own Work over 120 blocks of 256 (noise for 20, then silence), hashed.</summary>
    internal static class NeoDelaySongRender
    {
        internal static void Work(MachineCore m, Buzz.MachineInterface.Sample[] output, Buzz.MachineInterface.Sample[] input) =>
            m.ManagedMachine.GetType().GetMethod("Work")!.Invoke(m.ManagedMachine, new object[] { output, input, output.Length, Buzz.MachineInterface.WorkModes.WM_READWRITE });

        /// <summary>The taps read the input summed to mono: <paramref name="correlated"/> feeds both sides the same noise (the main render feeds them opposite, so the taps hear nothing).</summary>
        internal static float[] Render(MachineCore m, bool correlated = false)
        {
            var rng = new Random(5);
            var input = new Buzz.MachineInterface.Sample[256];
            var output = new Buzz.MachineInterface.Sample[256];
            var all = new List<float>();
            for (int block = 0; block < 120; block++)
            {
                for (int i = 0; i < 256; i++)
                {
                    float s = block < 20 ? (float)(rng.NextDouble() - 0.5) * 16000 : 0;
                    input[i] = new Buzz.MachineInterface.Sample(s, correlated ? s : -s);
                }
                Work(m, output, input);
                foreach (var o in output) { all.Add(o.L); all.Add(o.R); }
            }
            return all.ToArray();
        }

        internal static string Hash(float[] x)
        {
            var bytes = new byte[x.Length * 4];
            Buffer.BlockCopy(x, 0, bytes, 0, bytes.Length);
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        }

        /// <summary>The song every test starts from: a Neo Delay with Mix 60 % and Feedback and Time moved a little, so the render is clearly an echo.</summary>
        internal static void Shape(MachineCore m)
        {
            var g = m.ParameterGroups.First(p => p.Type == ParameterGroupType.Global).Parameters;
            g.First(p => p.Name == "Mix").SetValue(0, 600);
            g.First(p => p.Name == "Feedback").SetValue(0, g.First(p => p.Name == "Feedback").GetValue(0) + 100);
        }
    }

    public class NeoDelayTapsSongTests
    {
        /// <summary>SHA-256 of NeoDelaySongRender's render of a Neo Delay shaped by Shape, on main.</summary>
        const string MainHash = "32A9357C4E90D7205C43B8EC2F621BAB863D257E51A728B2895AFD3BB3468B08";

        /// <summary>
        /// The render is main's on Linux, the platform the hash was made on (floating-point libraries differ a few bits between operating systems: the Windows
        /// runner's render of main's Neo Delay has another hash, so no hash from one platform stands for another). Elsewhere the same code must give the same
        /// render as <paramref name="again"/>, a second machine made the same way.
        /// </summary>
        static void AssertAsMainsRender(float[] x, Func<float[]> again, string why)
        {
            if (OperatingSystem.IsLinux()) Assert.That(NeoDelaySongRender.Hash(x), Is.EqualTo(MainHash), why + ": the same samples as main's Neo Delay");
            else Assert.That(x, Is.EqualTo(again()), why + ": the same samples as a second Neo Delay made the same way");
        }

        static ReBuzzCore Core => Studio.Host.Core;
        static readonly string[] TapNames = { "Tap sync", "Tap feel", "Tap time", "Tap level", "Tap pan", "Tap feedback", "Tap tone", "Tap on" };

        static MachineCore Add(string machine, string name)
        {
            Core.SongCore.CreateMachine(machine, null, name, null, null, null, -1, 0.3f, 0.3f);
            return Core.SongCore.MachinesList.First(m => m.Name == name);
        }

        static IParameter TapParam(IMachine m, string name) => m.ParameterGroups.First(g => g.Type == ParameterGroupType.Track).Parameters.First(p => p.Name == name);

        /// <summary>Gives the first <paramref name="count"/> tracks their own tap values; returns them.</summary>
        static int[,] SetTaps(MachineCore m, int count, int seed)
        {
            m.TrackCount = count;
            var rng = new Random(seed);
            var values = new int[count, TapNames.Length];
            for (int t = 0; t < count; t++)
                for (int k = 0; k < TapNames.Length; k++)
                {
                    var p = TapParam(m, TapNames[k]);
                    int v = TapNames[k] == "Tap on" ? 1 : rng.Next(p.MinValue, p.MaxValue + 1);
                    if (TapNames[k] == "Tap feedback") v = Math.Min(v, 60);
                    if (TapNames[k] == "Tap level") v = Math.Max(v, 90);   // audible
                    if (TapNames[k] == "Tap sync") v = 0;                    // Free, with a time of about 50, 100 and 200 ms (the render is 0.64 s long)
                    if (TapNames[k] == "Tap time") v = 4600 + 800 * t;
                    p.SetValue(t, v);
                    values[t, k] = v;
                }
            return values;
        }

        static void AssertTaps(MachineCore m, int[,] expected, string why)
        {
            Assert.That(m.TrackCount, Is.EqualTo(expected.GetLength(0)), why + ": the taps are back");
            Assert.Multiple(() =>
            {
                for (int t = 0; t < expected.GetLength(0); t++)
                    for (int k = 0; k < TapNames.Length; k++)
                        Assert.That(TapParam(m, TapNames[k]).GetValue(t), Is.EqualTo(expected[t, k]), $"{why}: tap {t}: {TapNames[k]}");
            });
        }

        static MachineCore SaveAndOpen(MachineCore m, string name)
        {
            string path = TestTemp.Path("neo-delay-song-" + Guid.NewGuid().ToString("N") + ".nbl");
            try
            {
                Core.SaveSongCopy(path);
                Core.Modified = false;
                ReBuzz.Studio.Shell.Dialogs.Responder = (mm, c, b) => UserAnswer.No;
                Core.OpenSongFile(path);
                AudioHygieneTests.Pump();
            }
            finally
            {
                ReBuzz.Studio.Shell.Dialogs.Responder = null;
                try { File.Delete(path); } catch (IOException) { }
            }
            var opened = Core.SongCore.MachinesList.Single(x => x.Name == name);
            Assert.That(opened, Is.Not.SameAs(m), "the song was opened");
            return opened;
        }

        // (a)
        [AvaloniaTest]
        public void ANewNeoDelayInASongHasNoTrackAndRendersBitForBitAsMainsDoes()
        {
            AudioHygieneTests.NewSong();
            var m = Add("Neo Delay", "Song Delay");
            try
            {
                Assert.That(m.TrackCount, Is.EqualTo(0), "no tap in a new Neo Delay");
                NeoDelaySongRender.Shape(m);
                var x = NeoDelaySongRender.Render(m);
                Assert.That(x.Any(v => v != 0), Is.True, "there is a sound");
                AssertAsMainsRender(x, () =>
                {
                    var second = Add("Neo Delay", "Song Delay 2");
                    NeoDelaySongRender.Shape(second);
                    return NeoDelaySongRender.Render(second);
                }, "a new Neo Delay");
            }
            finally { AudioHygieneTests.NewSong(); }
        }

        // (b)
        [AvaloniaTest]
        public void ASongWithANeoDelayWrittenWithNoTrackAsMainWritesItOpensWithNoTapAndSoundsTheSame()
        {
            AudioHygieneTests.NewSong();
            try
            {
                var m = Add("Neo Delay", "Old Song Delay");
                NeoDelaySongRender.Shape(m);
                var before = NeoDelaySongRender.Render(m);
                var opened = SaveAndOpen(m, "Old Song Delay");
                Assert.That(opened.TrackCount, Is.EqualTo(0), "no tap");
                Assert.That(TapParam(opened, "Tap level").Group.TrackCount, Is.EqualTo(0), "and no track values");
                AssertAsMainsRender(NeoDelaySongRender.Render(opened), () => before, "the opened song");
            }
            finally { AudioHygieneTests.NewSong(); }
        }

        // (c)
        [AvaloniaTest]
        public void ASongWithThreeTapsSavesToNblAndOpensWithThreeTapsAndTheSameRender()
        {
            AudioHygieneTests.NewSong();
            try
            {
                var m = Add("Neo Delay", "Three Taps");
                NeoDelaySongRender.Shape(m);
                var expected = SetTaps(m, 3, 191);
                var before = NeoDelaySongRender.Render(m, true);
                var plain = Add("Neo Delay", "Plain Delay");
                NeoDelaySongRender.Shape(plain);
                Assert.That(NeoDelaySongRender.Hash(before), Is.Not.EqualTo(NeoDelaySongRender.Hash(NeoDelaySongRender.Render(plain, true))), "the taps are heard");
                var opened = SaveAndOpen(m, "Three Taps");
                AssertTaps(opened, expected, "after opening");
                Assert.That(NeoDelaySongRender.Render(opened, true), Is.EqualTo(before), "the same render");
            }
            finally { AudioHygieneTests.NewSong(); }
        }

        // (d) Neo Pulse has no track parameter (its track count can't change); Neo Chip's can (1 to 4), so it stands for the machines with a variable count.
        [AvaloniaTest]
        public void AFactoryPresetWithNoTrackCountLeavesTheTracksAloneAndAUserPresetSavedWithThreeTracksRestoresThree()
        {
            AudioHygieneTests.NewSong();
            try
            {
                var pulse = Add("Neo Pulse", "Song Pulse");
                int pulseTracks = pulse.TrackCount;
                foreach (var name in pulse.GetPresetNames().Take(3)) pulse.GetPreset(name).Apply(pulse, true);
                Assert.That(pulse.TrackCount, Is.EqualTo(pulseTracks), "Neo Pulse's presets leave its tracks alone");

                var chip = Add("Neo Chip", "Song Chip");
                chip.TrackCount = 3;
                var factory = chip.GetPresetNames().ToList();
                Assert.That(factory, Is.Not.Empty);
                foreach (var name in factory.Take(4))
                {
                    var p = chip.GetPreset(name);
                    Assert.That(p.Tracks, Is.EqualTo(-1), name + " carries no track count");
                    p.Apply(chip, true);
                    Assert.That(chip.TrackCount, Is.EqualTo(3), name + " leaves the track count alone");
                }
                chip.TrackCount = 2;
                chip.GetPreset(factory[0]).Apply(chip, true);
                Assert.That(chip.TrackCount, Is.EqualTo(2), "and again at 2 tracks");

                chip.TrackCount = 3;
                var user = new Preset(chip, false, false);
                Assert.That(user.Tracks, Is.EqualTo(3), "a preset saved now carries its three tracks");
                chip.TrackCount = 1;
                user.Apply(chip, true);
                Assert.That(chip.TrackCount, Is.EqualTo(3), "applying it restores three");

                // and as it is stored: through its XML
                var xml = new System.Xml.Serialization.XmlSerializer(typeof(Preset));
                var sw = new StringWriter();
                xml.Serialize(sw, user);
                var back = (Preset)xml.Deserialize(new StringReader(sw.ToString()))!;
                chip.TrackCount = 1;
                back.Apply(chip, true);
                Assert.That(chip.TrackCount, Is.EqualTo(3), "also after the preset is written and read");
            }
            finally { AudioHygieneTests.NewSong(); }
        }

        // (e)
        [AvaloniaTest]
        public void TheSnapshotRestoreKeepsTheTapsOfAMachineItRebuildsAndOneItBringsBack()
        {
            using var untitled = SnapshotTests.Untitled(out _);
            using var rig = SnapshotTests.Song("Lead");
            var shaped = rig.Add("Neo Delay", "Echo", track: false);
            var gone = rig.Add("Neo Delay", "Echo Gone", track: false);
            var expected = SetTaps(shaped, 3, 7);
            var expectedGone = SetTaps(gone, 5, 8);
            var core = rig.Core;
            core.Snapshots.Bind(null);
            var snap = core.Snapshots.Capture("taps");
            core.Snapshots.Flush();
            shaped.TrackCount = 0;                                                    // its shape changed since: it is rebuilt, with its taps
            core.SongCore.DeleteMachines(new[] { (IMachine)gone });                    // deleted since: it comes back with its taps
            core.Playing = true;
            rig.RunTicks(2);
            using var restore = Studio.AfterTest(() => SnapshotTests.Silence(core));
            var r = core.Snapshots.Restore(snap);
            Assert.That(r.Mode, Is.EqualTo("live"), r.Reason);
            for (int i = 0; i < 200 && core.Snapshots.LiveActive; i++)
            {
                rig.RunTicks(1);
                core.Snapshots.Pump();
                System.Threading.Thread.Sleep(2);
            }
            Assert.That(core.Snapshots.LiveActive, Is.False, "the restore finished");
            var nowShaped = rig.Machine("Echo");
            Assert.That(nowShaped, Is.Not.SameAs(shaped), "the machine was rebuilt");
            AssertTaps(nowShaped, expected, "rebuilt machine");
            AssertTaps(rig.Machine("Echo Gone"), expectedGone, "machine brought back");
            Assert.That(core.Snapshots.Diff(snap, null), Is.Empty);
        }
    }
}
