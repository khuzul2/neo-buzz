// Fork (docs/specs/machines.md, "how to append a parameter safely"): a song saved with a machine's first version opens with its second. The tests'
// Growing Test generator (TestMachines/GrowingTest) has two versions with one name; the second appends one global parameter (Spare) and one track
// parameter (Extra) to the ends of the lists. Appending a global moves the flat number of every track parameter, and appending a track parameter
// widens each track's row, so each place a song names a parameter by its position gets a test: a song saved with version 1 holds the clip rows (PATT),
// automation, a Session clip and the rest, and opens with version 2 with every value in its own column, the new columns empty, and the same sound.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Avalonia.Headless.NUnit;
using BuzzGUI.Common;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Core.Session;
using ReBuzz.FileOps;
using ReBuzz.Midi.Mapping;
using ReBuzz.Studio.Shell;
using NeoBuzz.TestSupport;
using static ReBuzz.Studio.Tests.AudioHygieneTests;

namespace ReBuzz.Studio.Tests
{
    public class AppendedParameterTests
    {
        const string Gear = "Growing Test";
        const int NoWord = 65535, NoByte = 255;

        static ReBuzzCore Core => AudioHygieneTests.Core;

        // ------------------------------------------------------------------ the two versions

        static string firstVersion;

        /// <summary>Makes the machine the song's next instance of the given version: its library points at version 1 (Gear/Generators) or 2 (Gear/Growing2).</summary>
        static void Use(int version)
        {
            var dll = (MachineDLL)Core.MachineDLLs[Gear];
            firstVersion ??= dll.Path;
            dll.Path = version == 1 ? firstVersion : Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(firstVersion)), "Growing2", Path.GetFileName(firstVersion));
            Assert.That(File.Exists(dll.Path), Is.True, dll.Path);
        }

        static MachineCore Add(string name, int tracks = 2)
        {
            Core.SongCore.CreateMachine(Gear, null, name, null, null, null, tracks, 0.5f, 0.5f);
            return Core.SongCore.MachinesList.Last(m => m.Name == name);
        }

        static MachineCore Machine(string name) => Core.SongCore.MachinesList.Single(m => m.Name == name);

        static ParameterCore Param(MachineCore m, int group, string name) => m.ParameterGroupsList[group].ParametersList.First(p => p.Name == name);

        static void Open(string path)
        {
            Core.Modified = false;
            Dialogs.Responder = (m, c, b) => UserAnswer.No;
            Core.OpenSongFile(path);
            Pump();
        }

        /// <summary>Builds a song with version 1, saves it, and opens it with version 2 (version 1 again afterwards, and a new song).</summary>
        static void Grow(Action build, Action<string> check, Action<string> afterSave = null)
        {
            string path = TestTemp.Path("appended-" + Guid.NewGuid().ToString("N") + ".nbl");
            try
            {
                Use(1);
                NewSong();
                build();
                Core.SaveSongCopy(path);
                afterSave?.Invoke(path);
                Use(2);
                Open(path);
                check(path);
            }
            finally
            {
                Use(1);
                Dialogs.Responder = null;
                try { File.Delete(path); } catch (IOException) { }
                NewSong();
            }
        }

        /// <summary>
        /// The song file as a build wrote it before the clips' lanes were in the store (format 2, no XTAP: the section whose id reads "PATX"). Every
        /// clip then belongs to the built-in editor, so the clips' rows (PATT) are what the song holds of them, and opening it moves them into the store.
        /// </summary>
        static void AsAnOlderSong(string path)
        {
            System.Text.Json.Nodes.JsonObject manifest;
            var set = new ReBuzz.FileOps.Nbl.NblBlobSet();
            using (var r = new ReBuzz.FileOps.Nbl.NblContainer.Reader(path))
            {
                manifest = (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse(r.Manifest);
                foreach (var h in r.Hashes) { var (codec, stored) = r.GetStored(h); set.AddStored(h, codec, stored); }
            }
            var sections = manifest["core"]["sections"].AsArray();
            sections.Remove(sections.Single(x => (string)x["id"] == "PATX"));
            manifest["formatVersion"] = 2;
            ReBuzz.FileOps.Nbl.NblContainer.WriteAtomic(path, System.Text.Encoding.UTF8.GetBytes(manifest.ToJsonString()), set);
        }

        static int[] Globals(MachineCore m) => m.ParameterGroupsList[1].ParametersList.Select(p => p.GetValue(0)).ToArray();

        static int[] Track(MachineCore m, int track) => m.ParameterGroupsList[2].ParametersList.Select(p => p.GetValue(track)).ToArray();

        static string[] Names(MachineCore m, int group) => m.ParameterGroupsList[group].ParametersList.Select(p => p.Name).ToArray();

        static ClipContent Content(string machine, int length, params ClipLane[] lanes)
        {
            var content = new ClipContent { Name = "A", Length = length };
            content.Lanes.AddRange(lanes);
            return content;
        }

        static ClipLane Lane(string machine, int group, int index, int track, params (int Time, int Value)[] events)
        {
            var lane = new ClipLane { Kind = ClipLaneKind.Parameter, Machine = machine, Group = group, Index = index, Track = track };
            foreach (var e in events) lane.Events.Add(new ClipEvent(e.Time, e.Value));
            return lane;
        }

        const int TB = ClipEvent.TimeBase;

        // ------------------------------------------------------------------ the layouts

        [AvaloniaTest]
        public void VersionTwoAppendsOneGlobalAndOneTrackParameterToTheEnds()
        {
            try
            {
                Use(1);
                NewSong();
                var one = Add("One");
                Use(2);
                var two = Add("Two");
                Assert.That(Names(one, 1), Is.EqualTo(new[] { "Gain", "Bias", "Mode" }));
                Assert.That(Names(two, 1), Is.EqualTo(new[] { "Gain", "Bias", "Mode", "Spare" }));
                Assert.That(Names(one, 2), Is.EqualTo(new[] { "Level", "Shift" }));
                Assert.That(Names(two, 2), Is.EqualTo(new[] { "Level", "Shift", "Extra" }));
                Assert.That(one.TrackCount, Is.EqualTo(2));
            }
            finally
            {
                Use(1);
                NewSong();
            }
        }

        // ------------------------------------------------------------------ the song's saved parameter values (by the layout in PARA)

        [AvaloniaTest]
        public void SavedValuesStayInTheirColumnsAndTheNewParametersKeepTheirDefaults()
        {
            Grow(() =>
            {
                var gt = Add("GT");
                Param(gt, 1, "Gain").SetValue(0, 321);
                Param(gt, 1, "Bias").SetValue(0, 654);
                Param(gt, 1, "Mode").SetValue(0, 3);
                Param(gt, 2, "Level").SetValue(0, 111);
                Param(gt, 2, "Level").SetValue(1, 222);
                Param(gt, 2, "Shift").SetValue(0, 33);
                Param(gt, 2, "Shift").SetValue(1, 44);
            }, _ =>
            {
                var gt = Machine("GT");
                Assert.That(Globals(gt), Is.EqualTo(new[] { 321, 654, 3, 7 }), "Spare keeps its default");
                Assert.That(Track(gt, 0), Is.EqualTo(new[] { 111, 33, 11 }));
                Assert.That(Track(gt, 1), Is.EqualTo(new[] { 222, 44, 11 }), "Extra keeps its default on each track");
            });
        }

        // ------------------------------------------------------------------ PATT: the clips' rows (BuiltInClip)

        [AvaloniaTest]
        public void PattRowsAreReadByTheLayoutTheyWereSavedWithAndTheNewColumnsAreEmpty()
        {
            Grow(() =>
            {
                var gt = Add("GT");
                gt.CreateClip("A", 4);
                var clip = gt.ClipsList.Single(p => p.Name == "A");
                clip.BuiltInData = new BuiltInClip
                {
                    // Gain, Bias, Mode
                    Global = new[] { new[] { 321, NoWord, 3 }, new[] { NoWord, 654, NoByte }, new[] { NoWord, NoWord, NoByte }, new[] { 100, NoWord, NoByte } },
                    Tracks = new[]
                    {
                        // Level, Shift
                        new[] { new[] { 111, 33 }, new[] { NoWord, NoByte }, new[] { 222, 44 }, new[] { NoWord, NoByte } },
                        new[] { new[] { NoWord, NoByte }, new[] { 333, 55 }, new[] { NoWord, NoByte }, new[] { 444, NoByte } },
                    },
                };
            }, _ =>
            {
                var gt = Machine("GT");
                var clip = gt.ClipsList.Single(p => p.Name == "A");
                var rows = clip.BuiltInData;
                // The rows stay on the clip when the host has no clip editor; the lanes below are the clip either way.

                var lanes = ClipStore.Read(clip).Lanes.ToDictionary(l => l.Key, l => l.Events.Select(e => (e.Time / TB, e.Value)).ToArray());
                Assert.That(lanes["GT|1.0.0"], Is.EqualTo(new[] { (0, 321), (3, 100) }), "Gain");
                Assert.That(lanes["GT|1.1.0"], Is.EqualTo(new[] { (1, 654) }), "Bias");
                Assert.That(lanes["GT|1.2.0"], Is.EqualTo(new[] { (0, 3) }), "Mode");
                Assert.That(lanes["GT|2.0.0"], Is.EqualTo(new[] { (0, 111), (2, 222) }), "Level, track 0");
                Assert.That(lanes["GT|2.1.0"], Is.EqualTo(new[] { (0, 33), (2, 44) }), "Shift, track 0");
                Assert.That(lanes["GT|2.0.1"], Is.EqualTo(new[] { (1, 333), (3, 444) }), "Level, track 1");
                Assert.That(lanes["GT|2.1.1"], Is.EqualTo(new[] { (1, 55) }), "Shift, track 1");
                Assert.That(lanes.Where(kv => kv.Key.StartsWith("GT|1.3.") || kv.Key.StartsWith("GT|2.2.")).All(kv => kv.Value.Length == 0), Is.True, "Spare and Extra: columns with no events");
                Assert.That(lanes.Count(kv => kv.Value.Length > 0), Is.EqualTo(7), "and nothing else has any");

                if (rows != null)
                {
                    Assert.That(rows.Global.Select(r => r.Length).Distinct(), Is.EqualTo(new[] { 4 }), "a row has a column for Spare");
                    Assert.That(rows.Global.Select(r => r[3]), Is.EqualTo(new[] { NoWord, NoWord, NoWord, NoWord }), "Spare: no value");
                    Assert.That(rows.Global.Select(r => r[0]), Is.EqualTo(new[] { 321, NoWord, NoWord, 100 }));
                    Assert.That(rows.Tracks.Select(t => t[0].Length).Distinct(), Is.EqualTo(new[] { 3 }), "a track's row has a column for Extra");
                    Assert.That(rows.Tracks[1].Select(r => r[2]), Is.EqualTo(new[] { NoWord, NoWord, NoWord, NoWord }), "Extra: no value");
                    Assert.That(rows.Tracks[1].Select(r => r[1]), Is.EqualTo(new[] { NoByte, 55, NoByte, NoByte }));
                }
            }, path => AsAnOlderSong(path));
        }

        // ------------------------------------------------------------------ the clip editor's data (PatternXP, the Modern Pattern Editor)

        [AvaloniaTest]
        public void TheClipEditorsColumnsAreMappedToTheCurrentLayout([Values(false, true)] bool mpe)
        {
            try
            {
                Use(1);
                NewSong();
                var saved = Add("One");
                Use(2);
                var now = Add("Two");

                // As version 1's editor wrote them: a global is its place (Bias 1), a track parameter its place after the 3 globals (Level 3, Shift 4).
                var blob = BlobFor("Two", mpe, (1, 0), (3, 0), (4, 1), (4, 0));
                var mapped = EditorBlobLayout.Map(blob, name => name == "Two" ? new EditorBlobLayout.Machine(saved, now) : null);
                Assert.That(mapped, Is.Not.Null, "the track parameters moved: there is a fourth global now");
                var after = ClipBlob.Parse(mapped).Clips.Single().Columns.Select(c => (c.ParamIndex, c.Track)).ToArray();
                Assert.That(after, Is.EqualTo(new[] { (1, 0), (4, 0), (5, 1), (5, 0) }), "globals stay; Level 3 to 4, Shift 4 to 5");

                // What the converter makes of them against the machine now: the lanes of the parameters they named.
                var result = ClipMigration.FromBlob(mapped, ClipStore.Machines(Core.SongCore), _ => 8, new ClipLog(), "Two");
                var keys = result.Clips.Single().Lanes.Select(l => l.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray();
                Assert.That(keys, Is.EqualTo(new[] { "Two|1.1.0", "Two|2.0.0", "Two|2.1.0", "Two|2.1.1" }));
                Assert.That(result.EventsDropped, Is.EqualTo(0));

                // A blob of a machine that did not change is not touched.
                Use(1);
                var same = Add("Three");
                Assert.That(EditorBlobLayout.Map(BlobFor("Three", mpe, (1, 0), (3, 0), (4, 1)), name => new EditorBlobLayout.Machine(saved, same)), Is.Null);
            }
            finally
            {
                Use(1);
                NewSong();
            }
        }

        static byte[] BlobFor(string machine, bool mpe, params (int Index, int Track)[] columns)
        {
            var cols = columns.Select(c => new BlobColumn
            {
                Machine = machine, ParamIndex = c.Index, Track = c.Track,
                Events = { new ClipEvent(0, 5), new ClipEvent(TB, 6) },
                BeatRows = mpe ? new List<int> { 4, 4 } : new List<int>(),
            }).ToList();
            var clip = new BlobClip { Name = "A", Beats = 2, RowsPerBeat = 4, Columns = cols };
            return mpe ? ClipBlobWriter.WriteMpe(new[] { clip }) : ClipBlobWriter.WritePxp(new[] { clip });
        }

        /// <summary>The loader's side of the test above: a song's editor keeps the view of its clips' columns, numbered as its machine had its parameters.</summary>
        [AvaloniaTest]
        public void TheClipEditorOfASongOpenedWithTheNewVersionViewsTheSameParameters()
        {
            string Columns(MachineCore gt) =>
                string.Join(" ", ClipBlob.Parse(gt.ClipEditorData).Clips.SelectMany(c => c.Columns).Select(c => $"{c.ParamIndex}.{c.Track}").OrderBy(x => x, StringComparer.Ordinal));
            string before = null;
            Grow(() =>
            {
                var gt = Add("GT");
                gt.CreateClip("A", 16);
                var clip = gt.ClipsList.Single(p => p.Name == "A");
                var lanes = new[] { Lane("GT", 1, 1, 0, (0, 500)), Lane("GT", 2, 1, 1, (0, 20)), Lane("GT", 2, 0, 0, (2 * TB, 700)) };
                foreach (var l in lanes) l.Meta[ClipColumnCore.SessionAutomationKey] = "1";
                ClipStore.Write(clip, Content("GT", 16, lanes), Core.SongCore, new ClipLog());
                Pump();
                before = Columns(gt);
            }, _ =>
            {
                var gt = Machine("GT");
                var clip = gt.ClipsList.Single(p => p.Name == "A");
                // The song's own columns are right (TAP2); the editor's view of them is what its blob numbers: Level 3 and Shift 4 in version 1,
                // 4 and 5 now (a fourth global).
                Assert.That(clip.ColumnsList.Select(c => c.Parameter.Name), Is.EqualTo(new[] { "Bias", "Shift", "Level" }));
                Assert.That(before, Is.EqualTo("0.0 1.0 2.0 3.0 3.1 4.0 4.1"), "version 1: three globals, then Level and Shift on both tracks");
                Assert.That(Columns(gt), Is.EqualTo("0.0 1.0 2.0 4.0 4.1 5.0 5.1"), "now: the track parameters' numbers moved by the fourth global; none names Spare or Extra");
            });
        }

        // ------------------------------------------------------------------ TAP2: a clip's columns, which hold the automation

        [AvaloniaTest]
        public void AClipsAutomationColumnsKeepTheirParametersAndItsEnvelopeReadsThem()
        {
            Grow(() =>
            {
                var gt = Add("GT");
                gt.CreateClip("A", 16);
                var clip = gt.ClipsList.Single(p => p.Name == "A");
                var lanes = new[] { Lane("GT", 1, 1, 0, (0, 500), (4 * TB, 900)), Lane("GT", 2, 1, 1, (0, 20), (8 * TB, 150)), Lane("GT", 2, 0, 0, (2 * TB, 700)) };
                foreach (var l in lanes) l.Meta[ClipColumnCore.SessionAutomationKey] = "1";       // marked: the engine plays it, and the envelope reads it
                ClipStore.Write(clip, Content("GT", 16, lanes), Core.SongCore, new ClipLog());
            }, _ =>
            {
                var clip = Machine("GT").ClipsList.Single(p => p.Name == "A");
                var lanes = ClipStore.Read(clip).Lanes;
                Assert.That(lanes.Select(l => l.Key), Is.EqualTo(new[] { "GT|1.1.0|auto", "GT|2.1.1|auto", "GT|2.0.0|auto" }), "the columns, in the order saved, on the parameters they were on");
                Assert.That(clip.ColumnsList.Select(c => c.Parameter.Name), Is.EqualTo(new[] { "Bias", "Shift", "Level" }));
                var bias = ClipEnvelopes.Read(clip, new ColumnKey(1, 1, 0));
                Assert.That(bias.Engine.Points.Select(p => p.Value), Is.EqualTo(new[] { 500, 900 }));
                Assert.That(ClipEnvelopes.Read(clip, new ColumnKey(2, 1, 1)).Engine.Points.Select(p => p.Value), Is.EqualTo(new[] { 20, 150 }));
                Assert.That(ClipEnvelopes.Read(clip, new ColumnKey(1, 3, 0)).Engine.Points, Is.Empty, "Spare has no envelope");
                Assert.That(ClipEnvelopes.Read(clip, new ColumnKey(2, 2, 0)).Engine.Points, Is.Empty, "Extra has no envelope");
            });
        }

        // ------------------------------------------------------------------ the Session View's clip

        [AvaloniaTest]
        public void ASessionClipKeepsItsSlotAndItsLanes()
        {
            Grow(() =>
            {
                var gt = Add("GT");
                Core.SessionLayout.AddTrackFor(gt);
                var clip = (ClipCore)Core.SessionLayout.CreateClip(0, 1);
                ClipStore.Write(clip, Content("GT", clip.Length, Lane("GT", 2, 0, 1, (0, 300), (4 * TB, 600)), Lane("GT", 1, 0, 0, (0, 250))), Core.SongCore, new ClipLog());
            }, _ =>
            {
                var clip = (ClipCore)Core.SessionLayout.ClipAt(0, 1);
                Assert.That(clip, Is.Not.Null, "the slot holds its clip");
                Assert.That(clip.Machine.Name, Is.EqualTo("GT"));
                var lanes = ClipStore.Read(clip).Lanes.ToDictionary(l => l.Key, l => l.Events.Select(e => e.Value).ToArray());
                Assert.That(lanes["GT|2.0.1"], Is.EqualTo(new[] { 300, 600 }), "Level on track 1");
                Assert.That(lanes["GT|1.0.0"], Is.EqualTo(new[] { 250 }), "Gain");
                Assert.That(lanes.Count, Is.EqualTo(2));
            });
        }

        // ------------------------------------------------------------------ the Arrangement's parameter lanes, the envelope lanes of a clip

        [AvaloniaTest]
        public void TheArrangementsParameterLanesAndAClipsEnvelopeLanesKeepTheirParameters()
        {
            Grow(() =>
            {
                var gt = Add("GT");
                gt.CreateClip("A", 16);
                Core.Arrangement.AddParameterLane("GT", new ColumnKey(2, 1, 1));
                Core.Arrangement.AddParameterLane("GT", new ColumnKey(1, 2, 0));
                Core.Arrangement.SetEnvelopeChoice("GT", new ColumnKey(2, 0, 0));
                var state = Core.EnvelopeLanes.StateOf(gt.ClipsList.Single(p => p.Name == "A"));
                state.Added.Add(new ColumnKey(2, 1, 0));
                state.Collapsed.Add(new ColumnKey(1, 1, 0));
            }, _ =>
            {
                var gt = Machine("GT");
                Assert.That(Core.Arrangement.ParameterLanes.Select(l => (l.Machine, l.Key)), Is.EqualTo(new[] { ("GT", new ColumnKey(2, 1, 1)), ("GT", new ColumnKey(1, 2, 0)) }));
                Assert.That(AutomationParams.Find(gt, new ColumnKey(2, 1, 1)).Parameter.Name, Is.EqualTo("Shift"));
                Assert.That(AutomationParams.Find(gt, new ColumnKey(1, 2, 0)).Parameter.Name, Is.EqualTo("Mode"));
                Assert.That(Core.Arrangement.EnvelopeChoice("GT"), Is.EqualTo(new ColumnKey(2, 0, 0)));
                Assert.That(AutomationParams.Find(gt, new ColumnKey(2, 0, 0)).Parameter.Name, Is.EqualTo("Level"));
                var state = Core.EnvelopeLanes.StateOf(gt.ClipsList.Single(p => p.Name == "A"));
                Assert.That(state.Added, Is.EqualTo(new[] { new ColumnKey(2, 1, 0) }));
                Assert.That(state.Collapsed, Is.EqualTo(new[] { new ColumnKey(1, 1, 0) }));
                Assert.That(AutomationParams.Find(gt, new ColumnKey(2, 1, 0)).Parameter.Name, Is.EqualTo("Shift"));
            });
        }

        // ------------------------------------------------------------------ MIDI: the song's bindings (MIDI and MID2), the map (version 1 and 2)

        [AvaloniaTest]
        public void MidiBindingsFollowTheirParametersAfterAGlobalIsAppended()
        {
            Grow(() =>
            {
                var gt = Add("GT");
                Core.MidiControllerAssignments.BindParameter(Param(gt, 1, "Bias"), 0, 3, 21);
                Core.MidiControllerAssignments.BindParameter(Param(gt, 2, "Level"), 1, 4, 22);
                Core.MidiControllerAssignments.BindParameter(Param(gt, 2, "Shift"), 0, 5, 23);
            }, _ =>
            {
                var bound = Core.MidiControllerAssignments.ContollerBindings
                    .Select(b => (b.Parameter.Name, b.Parameter.Group.Type, b.Track, b.MidiChannel, b.MidiController)).OrderBy(b => b.MidiController).ToArray();
                Assert.That(bound, Is.EqualTo(new[]
                {
                    ("Bias", ParameterGroupType.Global, 0, 3, 21),
                    ("Level", ParameterGroupType.Track, 1, 4, 22),
                    ("Shift", ParameterGroupType.Track, 0, 5, 23),
                }), "each binding is on the parameter it was on: a track parameter's number moved by one");
            });
        }

        [AvaloniaTest]
        public void AMidiMapsTargetsAreNamesSoTheyResolveOnTheNewLayout()
        {
            Grow(() => Add("GT"), _ =>
            {
                var map = Core.MidiMapping;
                Assert.That(map.Validate(MapTarget.Parameter("GT", "Gain")), Is.Null);
                Assert.That(map.Validate(MapTarget.Parameter("GT", "Spare")), Is.Null, "a map can name the appended one");
                Assert.That(map.Validate(MapTarget.Parameter("GT", MapTarget.TrackPrefix + "Shift", 1)), Is.Null);
                Assert.That(map.Validate(MapTarget.Parameter("GT", MapTarget.TrackPrefix + "Extra", 1)), Is.Null);
                Assert.That(map.Validate(MapTarget.Parameter("GT", MapTarget.TrackPrefix + "Level", 2)), Is.Not.Null, "the machine has 2 tracks");

                // A target written by a build that saved version 1 reads back as written: a name, a track, nothing about a place.
                var xml = new System.Xml.Linq.XElement("Target");
                MapTarget.Parameter("GT", MapTarget.TrackPrefix + "Shift", 1).Write(xml);
                Assert.That(MapTarget.Read(xml), Is.EqualTo(MapTarget.Parameter("GT", MapTarget.TrackPrefix + "Shift", 1)));
                Assert.That(xml.ToString(), Does.Not.Contain("index"));
            });
        }

        // ------------------------------------------------------------------ the canvas modulators' targets (by name, then by place in the group)

        [AvaloniaTest]
        public void AModulatorFindsItsTargetByNameWhereverItIsNow()
        {
            try
            {
                NewSong();
                Core.SongCore.CreateMachine("Neo LFO", null, "Mod", null, null, null, -1, 0.1f, 0.1f);
                var neo = Machine("Mod").ManagedMachine.GetType().Assembly;
                var find = neo.GetType("NeoBuzz.Machine.ModResolver").GetMethod("Find", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                IParameter Find(IMachine m, bool track, string name, int index) => (IParameter)find.Invoke(null, new object[] { m, track, name, index });

                Use(2);
                var gt = Add("GT");
                // As a modulator saved them with version 1: Shift was the track parameter at place 1, Mode the global at place 2, Level at place 0.
                Assert.That(Find(gt, true, "Shift", 1).Name, Is.EqualTo("Shift"));
                Assert.That(Find(gt, false, "Mode", 2).Name, Is.EqualTo("Mode"));
                Assert.That(Find(gt, true, "Level", 0).Name, Is.EqualTo("Level"));
                Assert.That(Find(gt, true, "Gone", 1).Name, Is.EqualTo("Shift"), "a name that is gone falls back to the place in the group, which an append does not move");
                Assert.That(Find(gt, false, "Spare", 3).Name, Is.EqualTo("Spare"));
            }
            finally
            {
                Use(1);
                NewSong();
            }
        }

        // ------------------------------------------------------------------ the history's snapshots (a restore names parameters by their place in a group)

        [AvaloniaTest]
        public void ASnapshotTakenWithVersionOneRestoresIntoASongThatHasVersionTwo()
        {
            using var untitled = SnapshotTests.Untitled(out _);
            try
            {
                Use(1);
                NewSong();
                var gt = Add("GT");
                Param(gt, 1, "Gain").SetValue(0, 321);
                Param(gt, 1, "Mode").SetValue(0, 3);
                Param(gt, 2, "Level").SetValue(1, 222);
                Param(gt, 2, "Shift").SetValue(1, 44);
                Core.Snapshots.Bind(null);
                var snap = Core.Snapshots.Capture("v1");
                Core.Snapshots.Flush();

                // The song as it is now has version 2's machine, with other values.
                Use(2);
                Core.SongCore.DeleteMachines(new[] { (IMachine)Machine("GT") });
                Pump();
                var two = Add("GT");
                Param(two, 1, "Gain").SetValue(0, 10);
                Param(two, 1, "Spare").SetValue(0, 900);
                Param(two, 2, "Extra").SetValue(1, 800);

                Core.Snapshots.Restore(snap);
                Pump();
                var back = Machine("GT");
                Assert.That(Names(back, 1).Length, Is.EqualTo(4), "version 2's machine");
                Assert.That(Globals(back).Take(3), Is.EqualTo(new[] { 321, 100, 3 }), "the snapshot's values, each in its column");
                Assert.That(Track(back, 1).Take(2), Is.EqualTo(new[] { 222, 44 }));
                Assert.That(Globals(back)[3], Is.Not.EqualTo(321).And.Not.EqualTo(222), "Spare is not another parameter's value");
            }
            finally
            {
                Use(1);
                NewSong();
            }
        }

        // ------------------------------------------------------------------ the sound

        [AvaloniaTest]
        public void ASongSavedWithVersionOneRendersTheSameWithVersionTwoToTheBit()
        {
            string path = TestTemp.Path("appended-render-" + Guid.NewGuid().ToString("N") + ".nbl");
            try
            {
                Use(1);
                NewSong();
                var gt = Add("GT");
                var master = Core.SongCore.MachinesList.First(m => m.DLL.Info.Type == MachineType.Master);
                Core.SongCore.ConnectMachines(gt, master, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                Core.SongCore.AddSequence(gt, Core.SongCore.SequencesList.Count);
                Param(gt, 1, "Gain").SetValue(0, 400);
                Param(gt, 1, "Mode").SetValue(0, 2);
                Param(gt, 2, "Level").SetValue(1, 150);
                gt.CreateClip("A", 8);
                gt.CreateClip("B", 8);
                var a = gt.ClipsList.Single(p => p.Name == "A");
                var b = gt.ClipsList.Single(p => p.Name == "B");
                a.BuiltInData = new BuiltInClip      // PATT: rows
                {
                    Global = Enumerable.Range(0, 8).Select(i => new[] { i == 0 ? 600 : NoWord, i == 4 ? 300 : NoWord, NoByte }).ToArray(),
                    Tracks = new[]
                    {
                        Enumerable.Range(0, 8).Select(i => new[] { i == 2 ? 250 : NoWord, i == 6 ? 90 : NoByte }).ToArray(),
                        Enumerable.Range(0, 8).Select(i => new[] { i == 5 ? 800 : NoWord, i == 1 ? 120 : NoByte }).ToArray(),
                    },
                };
                ClipStore.Write(b, Content("GT", 8, Lane("GT", 2, 0, 0, (0, 100), (4 * TB, 500)), Lane("GT", 2, 1, 1, (2 * TB, 60)), Lane("GT", 1, 2, 0, (6 * TB, 4))), Core.SongCore, new ClipLog());
                var lane = Core.SongCore.SequencesList.First(s => s.Machine == gt);
                lane.SetEvent(0, new SequenceEvent(SequenceEventType.PlayClip, a));
                lane.SetEvent(8, new SequenceEvent(SequenceEventType.PlayClip, b));
                Core.SongCore.SongEnd = 16;
                Core.SaveSongCopy(path);
                AsAnOlderSong(path);            // the clips' rows (PATT) are what the song holds of clip A

                Use(1);
                Open(path);
                var first = AutomationLaneTests.Render(16);
                Assert.That(Names(Machine("GT"), 1).Length, Is.EqualTo(3));

                Use(2);
                Open(path);
                Assert.That(Names(Machine("GT"), 1).Length, Is.EqualTo(4), "version 2 is the machine now");
                var second = AutomationLaneTests.Render(16);

                Assert.That(first.Distinct().Count(), Is.GreaterThan(4), "the clips play: the output changes");
                Assert.That(first.Any(v => v != 0), Is.True);
                Assert.That(second.Length, Is.EqualTo(first.Length));
                Assert.That(second.SequenceEqual(first), Is.True, "bit for bit");
            }
            finally
            {
                Use(1);
                Dialogs.Responder = null;
                try { File.Delete(path); } catch (IOException) { }
                NewSong();
            }
        }
    }
}
