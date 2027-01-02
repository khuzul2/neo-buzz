// Fork (docs/specs/daw-modes.md AR1): the Sequence tab's Arrangement mode, headless: tracks with
// lanes and clips drawn, moved, copied, trimmed, looped, split, joined and made unique with the
// mouse and keys; the lane roles; and the exit test, an 8-bar song built by mouse that renders as
// the equivalent plain events and, but for the trims, as upstream ReBuzz plays its events.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Threading;
using BuzzGUI.Interfaces;
using NUnit.Framework;
using ReBuzz.Audio;
using ReBuzz.Core;
using NeoBuzz.TestSupport;
using ReBuzz.Core.Session;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Views.Sequence;

namespace ReBuzz.Studio.Tests
{
    public class ArrangementViewTests
    {
        const int TB = ClipEvent.TimeBase;

        static ReBuzzCore Core => Studio.Host.Core;

        /// <summary>Control, or Command on a Mac: the copy-drag.</summary>
        static RawInputModifiers Cmd => OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

        static void Settle()
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }

        internal sealed class Rig : IDisposable
        {
            public MainWindow Window { get; }
            public SequenceView View { get; }
            public ArrangementCanvas Canvas => View.Arrangement;
            readonly bool looping;

            public Rig(params string[] machines)
            {
                Dialogs.Responder = (m, c, b) => UserAnswer.No;
                looping = Core.Looping;
                Core.ExecuteCommand(BuzzCommand.Stop);
                Core.Modified = false;
                Core.ExecuteCommand(BuzzCommand.NewFile);
                Settle();
                foreach (var name in machines) Machine(name);
                Window = new MainWindow(Studio.Host) { Width = 1280, Height = 800 };
                ToolTip.SetServiceEnabled(Window, false);
                Window.Show();
                var tab = Window.Tabs.Items.Cast<TabItem>().Single(t => (string)t.Header == "Arrangement");
                tab.IsSelected = true;
                Settle();
                View = (SequenceView)tab.Content!;
                Settle();
            }

            public static MachineCore Machine(string name)
            {
                var song = Core.SongCore;
                song.CreateMachine("Neo Poly", null, name, null, null, null, -1, -0.3f + 0.2f * song.MachinesList.Count, 0.3f);
                var machine = song.MachinesList.Last(m => m.Name == name);
                var master = song.MachinesList.First(m => m.DLL.Info.Type == MachineType.Master);
                song.ConnectMachines(machine, master, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                song.AddSequence(machine, song.SequencesList.Count);
                machine.ParameterGroupsList[1].ParametersList.First(q => q.Name == "Drift").SetValue(0, 0);   // analog drift is random per voice: off, so renders compare
                return machine;
            }

            public ISequence Lane(string machine, int index = 0) => Core.Song.Sequences.Where(s => s.Machine.Name == machine).ElementAt(index);

            public Point Of(Avalonia.Controls.Control c) => c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), Window)!.Value;

            /// <summary>A tick on a lane in window pixels (dx pixels right of it, fy down the lane).</summary>
            public Point At(ISequence lane, int tick, double dx = 0, double fy = 0.55)
            {
                Settle();
                var row = Canvas.RowOf(lane);
                Assert.That(row, Is.Not.Null, "the lane has a row");
                var geo = Canvas.Geometry;
                var p = Canvas.TranslatePoint(new Point(geo.XOf(tick) + dx, Canvas.YOf(row) + fy * row.Height), Window);
                Assert.That(p, Is.Not.Null);
                return p!.Value;
            }

            public void Click(Point p, MouseButton button = MouseButton.Left, RawInputModifiers mods = RawInputModifiers.None)
            {
                Window.MouseMove(p, mods);
                Window.MouseDown(p, button, mods);
                Window.MouseUp(p, button, mods);
                Settle();
            }

            /// <summary>#372: a command of the ruler's right-click menu.</summary>
            public void RulerMenu(string item)
            {
                Click(Canvas.TranslatePoint(new Point(SequenceGeometry.HeaderWidth + 400, SequenceGeometry.LoopLaneHeight + 6), Window)!.Value, MouseButton.Right);
                Pick(View.OpenMenu, item);
            }

            /// <summary>#372: a command of a track header's right-click menu.</summary>
            public void HeaderMenu(string machine, string item)
            {
                Click(HeaderName(machine), MouseButton.Right);
                Pick(View.Headers.OpenedMenu, item);
            }

            /// <summary>The middle of a track's name in its header.</summary>
            public Point HeaderName(string machine)
            {
                Settle();
                var row = Canvas.Rows.First(r => r.IsFirstLane && r.Machine?.Name == machine);
                return Canvas.TranslatePoint(new Point(40, Canvas.YOf(row) + 9), Window)!.Value;
            }

            static void Pick(ContextMenu menu, string item)
            {
                Assert.That(menu, Is.Not.Null, "the menu is open");
                var found = menu.Items.OfType<MenuItem>().SelectMany(m => new[] { m }.Concat(m.Items.OfType<MenuItem>())).FirstOrDefault(m => TextOf(m) == item);
                Assert.That(found, Is.Not.Null, item + " is in the menu: " + string.Join(", ", menu.Items.OfType<MenuItem>().Select(TextOf)));
                found!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
                menu.Close();
                Settle();
            }

            static string TextOf(MenuItem m) => m.Header as string ?? (m.Header as Panel)?.Children.OfType<TextBlock>().Last().Text ?? "";

            public void DoubleClick(Point p)
            {
                MachineViewTests.DoubleClick(Window, p);
                Settle();
            }

            public void Drag(Point from, Point to, RawInputModifiers mods = RawInputModifiers.None)
            {
                Window.MouseMove(from, mods);
                Window.MouseDown(from, MouseButton.Left, mods);
                for (int i = 1; i <= 4; i++)
                    Window.MouseMove(from + (to - from) * (i / 4.0), mods | RawInputModifiers.LeftMouseButton);
                Window.MouseUp(to, MouseButton.Left, mods);
                Settle();
            }

            public void Key(PhysicalKey key, RawInputModifiers mods = RawInputModifiers.None)
            {
                Window.KeyPressQwerty(key, mods);
                Window.KeyReleaseQwerty(key, mods);
                Settle();
            }

            /// <summary>The clips of a lane as text: "0-16 Name 0 +0" (start-end, clip, the part it starts with).</summary>
            public string Clips(ISequence lane) => string.Join(" | ", Canvas.ItemsOf(lane).Select(i => $"{i.Time}-{i.End} {i.Clip.Name} from {i.Spec.Start}{(i.Spec.Loop ? " loop" : "")}"));

            public void Dispose()
            {
                Core.ExecuteCommand(BuzzCommand.Stop);
                Window.Close();
                Settle();
                Dialogs.Responder = null;
                Core.Looping = looping;
                Core.Modified = false;
                Core.ExecuteCommand(BuzzCommand.NewFile);
                Settle();
            }
        }

        static void Notes(IClip p, int length)
        {
            var notes = Enumerable.Range(0, length / 2).Select(i => new ClipNote(i * 2 * TB, TB, 48 + 3 * (i % 7), 100)).ToArray();
            Core.SessionLayout.EditNotes(p, null, notes);
        }

        static string Events(ISequence s) => string.Join(" ", s.Events.OrderBy(e => e.Key).Select(e => $"{e.Key}:{e.Value.Clip?.Name}[{e.Value.Offset},{e.Value.End}]"));

        // ------------------------------------------------------------------ the mode

        [AvaloniaTest]
        public void TheArrangementHasATrackForEachMachineWithLanesAndMasterOnTop()
        {
            using var rig = new Rig("Lead", "Bass");
            var c = rig.Canvas;
            Assert.That(c.Rows.Any(r => r.Kind is ArrangementRowKind.Tempo or ArrangementRowKind.Markers), Is.False, "#372: a song with one tempo and no markers has no rows for them");
            rig.RulerMenu("Tempo Row");
            rig.RulerMenu("Markers Row");
            Assert.That(c.Rows.Select(r => r.Kind).Take(2), Is.EqualTo(new[] { ArrangementRowKind.Tempo, ArrangementRowKind.Markers }), "the Master's tempo and markers are on top");
            Assert.That(c.Rows.Count(r => r.Kind == ArrangementRowKind.Lane), Is.EqualTo(2));
            // A second lane for Lead: the header's menu.
            rig.HeaderMenu("Lead", "Add Lane");
            Assert.That(Core.Song.Sequences.Count(s => s.Machine.Name == "Lead"), Is.EqualTo(2), "it adds a sequence to the machine");
            Assert.That(c.Rows.Where(r => r.Lane != null).Select(r => (r.Machine.Name, r.LaneNumber)), Is.EqualTo(new[] { ("Lead", 1), ("Lead", 2), ("Bass", 1) }), "lanes sit under their machine");
            // Fold the track.
            rig.HeaderMenu("Lead", "Fold Track");
            Assert.That(Core.Arrangement.IsFolded("Lead"), Is.True);
            Assert.That(c.Rows.Count(r => r.Machine?.Name == "Lead"), Is.EqualTo(1), "a folded track is one row");
            Assert.That(rig.View.Headers.Find<Button>("Unfold Lead"), Is.Not.Null, "and has a button to unfold it");
            Assert.That(rig.View.Headers.Find<ToggleButton>("Mute Bass"), Is.Not.Null, "the header's icon buttons have names");
        }

        [AvaloniaTest]
        public void LaneRolesAndFoldsAreSavedWithTheSongAndOldSongsHaveNone([Values(".nbl")] string extension)
        {
            using var rig = new Rig("Lead", "Bass");
            Assert.That(Core.Arrangement.ToXml(), Is.Null, "nothing differs from the default: no subsection");
            Core.SongCore.AddSequence(Core.Song.Machines.First(m => m.Name == "Lead"), Core.Song.Sequences.Count);
            Settle();
            var lane = rig.Lane("Lead", 1);
            Core.Arrangement.SetRole(lane, LaneRole.Take);
            Core.Arrangement.SetFolded("Bass", true);
            string path = TestTemp.Path($"rebuzz-ar1-{Environment.ProcessId}{extension}");   // the song's .history folder lands there too
            try
            {
                Core.SaveSongCopy(path);
                Core.Modified = false;
                Core.OpenSongFile(path);
                Settle();
                Assert.That(Core.Arrangement.RoleOf(rig.Lane("Lead", 1)), Is.EqualTo(LaneRole.Take));
                Assert.That(Core.Arrangement.RoleOf(rig.Lane("Lead", 0)), Is.EqualTo(LaneRole.Main));
                Assert.That(Core.Arrangement.IsFolded("Bass"), Is.True);
            }
            finally
            {
                File.Delete(path);
            }
        }

        // ------------------------------------------------------------------ the gestures

        [AvaloniaTest]
        public void ADoubleClickDrawsAClipAndItsEdgesTrimAndRepeatIt()
        {
            using var rig = new Rig("Lead");
            var lane = rig.Lane("Lead");
            rig.DoubleClick(rig.At(lane, 0, 2));
            Assert.That(rig.Clips(lane), Is.EqualTo("0-16 00 from 0 loop"), "a clip of the session's clip length with a clip of its own");
            var clip = Core.Song.Machines.First(m => m.Name == "Lead").Clips.Single();
            Assert.That(clip.Length, Is.EqualTo(16));
            rig.Drag(rig.At(lane, 16, -2), rig.At(lane, 48));
            Assert.That(Events(lane), Is.EqualTo("0:00[0,0] 16:00[0,0] 32:00[0,0]"), "the right edge repeats a looping clip");
            Assert.That(rig.Clips(lane), Is.EqualTo("0-48 00 from 0 loop"));
            rig.Drag(rig.At(lane, 48, -2), rig.At(lane, 40));
            Assert.That(Events(lane), Is.EqualTo("0:00[0,0] 16:00[0,0] 32:00[0,8]"), "and trims it: the last repeat is cut with End");
            rig.Drag(rig.At(lane, 0, 2), rig.At(lane, 8));
            Assert.That(Events(lane), Is.EqualTo("8:00[8,0] 16:00[0,0] 32:00[0,8]"), "the left edge trims the start: what plays then plays on");
            // Undo is on the song's history, one step for each gesture.
            rig.Key(PhysicalKey.Z, Cmd);
            Assert.That(Events(lane), Is.EqualTo("0:00[0,0] 16:00[0,0] 32:00[0,8]"));
            rig.Key(PhysicalKey.Z, Cmd);
            Assert.That(Events(lane), Is.EqualTo("0:00[0,0] 16:00[0,0] 32:00[0,0]"));
            if (OperatingSystem.IsMacOS()) rig.Key(PhysicalKey.Z, Cmd | RawInputModifiers.Shift);
            else rig.Key(PhysicalKey.Y, Cmd);
            Assert.That(Events(lane), Is.EqualTo("0:00[0,0] 16:00[0,0] 32:00[0,8]"), "redo");
        }

        [AvaloniaTest]
        public void ACopyDragMakesAnIndependentCopyAnAltDragALinkedOneAndEachClipHasItsOwnId()
        {
            using var rig = new Rig("Lead");
            var lane = rig.Lane("Lead");
            rig.DoubleClick(rig.At(lane, 0, 2));
            var machine = Core.Song.Machines.First(m => m.Name == "Lead");
            Notes(machine.Clips.Single(), 16);
            int original = lane.Events[0].PlacementId;
            Assert.That(original, Is.Positive);

            rig.Drag(rig.At(lane, 4), rig.At(lane, 36), Cmd);
            Assert.That(machine.Clips.Count, Is.EqualTo(2), "a copy-drag makes a new clip");
            var copy = lane.Events[32].Clip;
            Assert.That(copy.Name, Is.Not.EqualTo(machine.Clips.First(p => p.Name == "00").Name));
            Assert.That(lane.Events[32].PlacementId, Is.Not.EqualTo(original), "and a clip id of its own");
            Assert.That(copy.Columns.Count, Is.EqualTo(machine.Clips.First(p => p.Name == "00").Columns.Count), "with the notes (the engine columns) copied");
            Assert.That(Events(lane), Is.EqualTo($"0:00[0,0] 32:{copy.Name}[0,0]"));

            rig.Drag(rig.At(lane, 4), rig.At(lane, 68), RawInputModifiers.Alt);
            Assert.That(machine.Clips.Count, Is.EqualTo(2), "an Alt-drag makes no clip");
            Assert.That(lane.Events[64].Clip.Name, Is.EqualTo("00"), "it is another place of the same clip");
            Assert.That(lane.Events[64].PlacementId, Is.Not.EqualTo(original).And.Not.EqualTo(lane.Events[32].PlacementId), "with its own id");
            Assert.That(rig.Canvas.UsesOf(machine.Clips.First(p => p.Name == "00")), Is.EqualTo(2), "the shared badge counts the places");

            // Make unique: the clip gets a clip of its own.
            rig.Click(rig.At(lane, 68));
            rig.Key(PhysicalKey.U);
            Assert.That(machine.Clips.Count, Is.EqualTo(3));
            Assert.That(lane.Events[64].Clip.Name, Is.Not.EqualTo("00"));
            Assert.That(rig.Canvas.UsesOf(machine.Clips.First(p => p.Name == "00")), Is.EqualTo(1));
            rig.Key(PhysicalKey.Z, Cmd);
            Assert.That(lane.Events[64].Clip.Name, Is.EqualTo("00"), "undo gives the shared clip back");
        }

        [AvaloniaTest]
        public void SplitCutsAtTheClickedBeatAndJoinPutsItBack()
        {
            using var rig = new Rig("Lead");
            var lane = rig.Lane("Lead");
            rig.DoubleClick(rig.At(lane, 0, 2));
            rig.Drag(rig.At(lane, 16, -2), rig.At(lane, 48));
            string before = Events(lane);
            rig.Click(rig.At(lane, 24));           // the click puts the cursor on the beat
            rig.Key(PhysicalKey.S);
            Assert.That(rig.Clips(lane), Is.EqualTo("0-24 00 from 0 loop | 24-48 00 from 8 loop"), "two clips, the second starting partway into the clip");
            Assert.That(lane.Events[0].PlacementId, Is.Not.EqualTo(lane.Events[24].PlacementId));
            rig.Click(rig.At(lane, 4));
            rig.Key(PhysicalKey.J);
            Assert.That(rig.Clips(lane), Is.EqualTo("0-48 00 from 0 loop"));
            Assert.That(Events(lane), Is.EqualTo(before), "the same events as before");
        }

        [AvaloniaTest]
        public void AClipPlacedOverOthersCutsThemAndALoopOffClipCannotBeRepeated()
        {
            using var rig = new Rig("Lead");
            var lane = rig.Lane("Lead");
            rig.DoubleClick(rig.At(lane, 0, 2));
            rig.Drag(rig.At(lane, 16, -2), rig.At(lane, 64));
            rig.Click(rig.At(lane, 8));
            rig.Key(PhysicalKey.L);                  // loop off: it plays its clip once
            Assert.That(rig.Clips(lane), Is.EqualTo("0-16 00 from 0"));
            rig.Drag(rig.At(lane, 16, -2), rig.At(lane, 48));
            Assert.That(rig.Clips(lane), Is.EqualTo("0-16 00 from 0"), "without a loop the right edge can't make it longer than its clip");
            rig.Click(rig.At(lane, 8));
            rig.Key(PhysicalKey.L);
            rig.Drag(rig.At(lane, 16, -2), rig.At(lane, 48));
            Assert.That(rig.Clips(lane), Is.EqualTo("0-48 00 from 0 loop"));
            // A second clip drawn on top of the repeats' end cuts the first.
            rig.DoubleClick(rig.At(lane, 60, 2));
            rig.Drag(rig.At(lane, 60, 2), rig.At(lane, 40), Cmd);
            var clips = rig.Canvas.ItemsOf(lane);
            Assert.That(clips.Select(i => i.Time).ToArray(), Is.Ordered.Ascending, "no overlaps: " + rig.Clips(lane));
            for (int i = 1; i < clips.Count; i++)
                Assert.That(clips[i].Time, Is.GreaterThanOrEqualTo(clips[i - 1].End), "no overlaps: " + rig.Clips(lane));
        }

        [AvaloniaTest]
        public void ALaneTheSessionHasTakenOverIsGreyedAndTheMeterGridFollowsTheBars()
        {
            using var rig = new Rig("Lead");
            var lane = rig.Lane("Lead");
            rig.DoubleClick(rig.At(lane, 0, 2));
            var clip = Core.Song.Machines.First(m => m.Name == "Lead").Clips.Single();
            Core.Session.Launch(lane, clip);
            Settle();
            rig.Canvas.InvalidateVisual();
            Settle();
            Core.SessionCore.Stop(lane, immediate: true);
            Settle();
            // Bars of 12 ticks (3/4): the canvas's bar numbers count them.
            Core.SongMeter.Set(0, 12);
            Settle();
            Assert.That(rig.Canvas.BarNumberAt(24), Is.EqualTo(3));
            Assert.That(rig.Canvas.BarBeat(14), Is.EqualTo("bar 2.1"));
        }

        // ------------------------------------------------------------------ the engine side of the clips

        [AvaloniaTest]
        public void AClipsEventsAreItsRegionRepeatedAndCutAtItsEnd()
        {
            using var rig = new Rig("Lead");
            var machine = Core.Song.Machines.First(m => m.Name == "Lead");
            machine.CreateClip("P", 16);
            var p = machine.Clips.Single();
            var spec = new ClipSpec(0, p, 8, 32, 4, 2, 12, true, 1.0);
            // Starts at 4, plays to 12 (8 ticks), then repeats 2..12 (10 ticks): 8 + 10 + 10 + 10 = 38, cut at 40.
            Assert.That(spec.Segments(), Is.EqualTo(new[] { new ClipSegment(8, 4, 8), new ClipSegment(16, 2, 10), new ClipSegment(26, 2, 10), new ClipSegment(36, 2, 4) }));
            Assert.That(spec.Events(1).Select(e => (e.Time, e.Event.Offset, e.Event.End)), Is.EqualTo(new[] { (8, 4, 12), (16, 2, 12), (26, 2, 12), (36, 2, 6) }));
            Assert.That(spec.ClipPositionAt(30), Is.EqualTo(6));
            var right = spec.CutLeft(30);
            Assert.That((right.Time, right.Start, right.Length), Is.EqualTo((30, 6, 10)));
            Assert.That((spec with { Loop = false }).Segments(), Is.EqualTo(new[] { new ClipSegment(8, 4, 8) }), "without a loop the region plays once");
        }

        // ------------------------------------------------------------------ the exit test

        static float[] Render(int blocks)
        {
            foreach (var m in Core.SongCore.MachinesList)
            {
                Core.MachineManager.Stop(m);
                // Each machine's own offline-render reset, as the agent's render does, so renders repeat.
                var target = m.ManagedMachine;
                target?.GetType().GetMethod("ResetForRender", Type.EmptyTypes)?.Invoke(target, null);
            }
            var sub = ReBuzzCore.subTickInfo;
            sub.PosInSubTick = 0; sub.CurrentSubTick = 0; sub.SubTickReminderCounter = 0;
            Core.Looping = false;
            Core.SongCore.PlayPosition = 0;
            ReBuzzCore.masterInfo.PosInTick = 0;
            var work = Studio.Own(new WorkManager(Core, new WorkThreadEngine(1), 0, Core.EngineSettings));
            var all = new float[blocks * 512];
            var buffer = new float[512];
            Core.Playing = true;
            lock (ReBuzzCore.AudioLock)
            {
                for (int i = 0; i < blocks; i++)
                {
                    work.MainAudioFillBuffer(buffer, 0, 512);
                    Array.Copy(buffer, 0, all, i * 512, 512);
                }
            }
            Core.Playing = false;
            Dispatcher.UIThread.RunJobs();
            return all;
        }

        static float[] RenderSong(IMachine muted = null)
        {
            if (muted != null) muted.IsMuted = true;
            try
            {
                int blocks = (int)Math.Ceiling(8 * 16 * (double)ReBuzzCore.masterInfo.SamplesPerTick / 256) + 200;
                return Render(blocks);
            }
            finally
            {
                if (muted != null) muted.IsMuted = false;
            }
        }

        [AvaloniaTest]
        public void AnEightBarSongBuiltByMouseRendersAsItsPlainEventsAndAsUpstreamPlaysItButForTheTrims()
        {
            using var rig = new Rig("Lead", "Bass");
            var lead = rig.Lane("Lead");
            var bass = rig.Lane("Bass");
            var leadMachine = lead.Machine;
            var bassMachine = bass.Machine;
            Core.Looping = false;
            Core.SongCore.LoopEnd = 128;
            Core.SongCore.SongEnd = 128;

            // Lead: a clip drawn at bar 1, repeated to bar 4 by its right edge, and copied (independently) to bar 5 by Ctrl/Cmd-drag.
            rig.DoubleClick(rig.At(lead, 0, 2));
            Notes(leadMachine.Clips.Single(), 16);
            rig.Drag(rig.At(lead, 16, -2), rig.At(lead, 64));
            rig.Drag(rig.At(lead, 8), rig.At(lead, 72), Cmd);

            // Bass: a clip at bar 1, its start trimmed by a beat, repeated to bar 3 and its end trimmed again;
            // and a second one at bar 6 that doesn't loop, trimmed to half.
            rig.DoubleClick(rig.At(bass, 0, 2));
            Notes(bassMachine.Clips.Single(), 16);
            rig.Drag(rig.At(bass, 0, 2), rig.At(bass, 4));
            rig.Drag(rig.At(bass, 16, -2), rig.At(bass, 48));
            rig.Drag(rig.At(bass, 48, -2), rig.At(bass, 40));
            rig.DoubleClick(rig.At(bass, 80, 2));
            var second = bassMachine.Clips.First(p => p.Name != bass.Events.OrderBy(e => e.Key).First().Value.Clip.Name);
            Notes(second, 16);
            rig.Click(rig.At(bass, 84));
            rig.Key(PhysicalKey.L);
            rig.Drag(rig.At(bass, 96, -2), rig.At(bass, 88));

            string leadName = lead.Events[0].Clip.Name, copyName = lead.Events[64].Clip.Name, bassName = bass.Events.OrderBy(e => e.Key).First().Value.Clip.Name;
            Assert.That(copyName, Is.Not.EqualTo(leadName), "the copy-drag made its own clip");
            Assert.That(Events(lead), Is.EqualTo($"0:{leadName}[0,0] 16:{leadName}[0,0] 32:{leadName}[0,0] 48:{leadName}[0,0] 64:{copyName}[0,0] 80:{copyName}[0,0] 96:{copyName}[0,0] 112:{copyName}[0,0]"),
                "Lead: two looped clips, as the mouse made them");
            Assert.That(Events(bass), Is.EqualTo($"4:{bassName}[4,0] 16:{bassName}[0,0] 32:{bassName}[0,8] 80:{second.Name}[0,8]"),
                "Bass: a trimmed looped clip and a trimmed one without a loop");
            Assert.That(rig.Canvas.ItemsOf(lead).Count, Is.EqualTo(2));
            Assert.That(rig.Canvas.ItemsOf(bass).Count, Is.EqualTo(2));
            Assert.That(rig.Canvas.ItemsOf(bass)[1].Spec.Loop, Is.False);

            // The render of the song as drawn...
            var drawn = RenderSong();
            var drawnLead = RenderSong(bassMachine);
            var again = RenderSong();
            Assert.That(again, Is.EqualTo(drawn), "baseline: a render repeats exactly");
            Assert.That(drawn.Max(Math.Abs), Is.GreaterThan(0.01f), "the song makes sound");

            // ...is the render of the same events written plain, with no clip ids, loops or arrangement data...
            var plain = new List<(ISequence Seq, int Time, IClip Clip, int Offset, int End)>();
            foreach (var seq in new[] { lead, bass })
                foreach (var kv in seq.Events.OrderBy(e => e.Key))
                    plain.Add((seq, kv.Key, kv.Value.Clip, kv.Value.Offset, kv.Value.End));
            foreach (var seq in new[] { lead, bass })
                foreach (int t in seq.Events.Keys.ToList()) seq.SetEvent(t, null);
            Core.Clips.Reset();
            foreach (var (seq, time, clip, offset, end) in plain)
                seq.SetEvent(time, new SequenceEvent(SequenceEventType.PlayClip, clip) { Offset = offset, End = end });
            Assert.That(rig.Canvas.Editor.Read(bass).Count, Is.GreaterThan(0));
            var asPlain = RenderSong();
            Assert.That(asPlain, Is.EqualTo(drawn), "the song drawn by mouse renders as the equivalent plain events");

            // ...and, but for the trims, as upstream ReBuzz plays it: upstream knows no Offset or End and plays each event whole.
            foreach (var (seq, time, clip, _, _) in plain)
                seq.SetEvent(time, new SequenceEvent(SequenceEventType.PlayClip, clip));
            var upstream = RenderSong();
            var upstreamLead = RenderSong(bassMachine);
            Assert.That(upstreamLead, Is.EqualTo(drawnLead), "Lead, whose clips aren't trimmed, plays the same as upstream plays it");
            Assert.That(upstream, Is.Not.EqualTo(drawn), "Bass, whose clips are trimmed, differs: upstream plays them whole");
        }

        // ------------------------------------------------------------------ UX17: the arrangement's frame (A-004, A-005, A-006, A-014, A-031)

        static IEnumerable<T> Named<T>(Avalonia.Controls.Control root, string name) where T : Avalonia.Controls.Control =>
            Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root).OfType<T>().Where(c => Avalonia.Automation.AutomationProperties.GetName(c) == name);

        /// <summary>The text of a button fits in its box (it is not cut to "Rec" or "Back t").</summary>
        static void AssertNotTrimmed(Avalonia.Controls.Control button, string what)
        {
            var tb = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(button).OfType<TextBlock>().First();
            var ft = new Avalonia.Media.FormattedText(tb.Text ?? "", System.Globalization.CultureInfo.InvariantCulture, Avalonia.Media.FlowDirection.LeftToRight,
                new Avalonia.Media.Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight), tb.FontSize, null);
            Assert.That(tb.Bounds.Width, Is.GreaterThanOrEqualTo(Math.Ceiling(ft.Width) - 0.5), $"{what}: \"{tb.Text}\" is not trimmed");
            Assert.That(button.Bounds.Width, Is.GreaterThan(0), what);
        }

        [AvaloniaTest]
        public void NoButtonOverTheHeadersIsTrimmed()
        {
            using var rig = new Rig("Lead");
            rig.View.BackButton.IsVisible = true;
            Settle();
            var names = new[] { "Add track", "Automation mode", "Back to arrangement" };
            foreach (var name in names)
            {
                var b = Named<Avalonia.Controls.Control>(rig.View, name).Single();
                AssertNotTrimmed(b, name);
            }
        }

        [AvaloniaTest]
        public void TheCornersToolbarFitsTheHeaderColumnSoTheRulersFirstNumberIsNotCovered()
        {
            using var rig = new Rig("Lead");
            var last = rig.View.AutomationButton;
            double right = last.TranslatePoint(new Point(last.Bounds.Width, 0), rig.View)!.Value.X;
            Assert.That(right, Is.LessThanOrEqualTo(SequenceGeometry.HeaderWidth), "Automation ends inside the header column, before the ruler's first bar");
            Assert.That(rig.View.Headers.Bounds.Width, Is.EqualTo(SequenceGeometry.HeaderWidth));
            // The tempo lane's value starts at the lane's padding, never under the header.
            Assert.That(rig.Canvas.Geometry.XOf(0), Is.EqualTo(SequenceGeometry.HeaderWidth));
        }

        [AvaloniaTest]
        public void BarOneIsVisibleAtScrollZero()
        {
            using var rig = new Rig("Lead", "Bass");
            Assert.That(rig.Canvas.Geometry.ScrollX, Is.EqualTo(0), "the arrangement opens at the start");
            Assert.That(rig.Canvas.Geometry.XOf(0), Is.EqualTo(SequenceGeometry.HeaderWidth), "bar 1 starts at the header's right edge");
        }

        [AvaloniaTest]
        public void AViewNotLaidOutYetDoesNotScrollTheTimelinesStartAway()
        {
            Core.ExecuteCommand(BuzzCommand.NewFile);
            Rig.Machine("Lead");
            Settle();
            var view = new SequenceView(Core);       // no window: its canvas has no size, a 1 px viewport
            view.Arrangement.MoveCursor(40, null);
            Assert.That(view.Arrangement.Geometry.ScrollX, Is.EqualTo(0));
        }

        [AvaloniaTest]
        public void TakeLanesThatOpenScrollIntoViewAndTheTrackAreaHasAScrollBar()
        {
            var names = Enumerable.Range(0, 18).Select(i => "T" + i).ToArray();      // #372: twice the tracks fit
            using var rig = new Rig(names);
            var last = Core.Song.Machines.First(m => m.Name == "T17");
            Core.SongCore.AddSequence(last, Core.Song.Sequences.Count);
            Settle();
            var lane = rig.Lane("T17", 1);
            Core.Arrangement.SetRole(lane, LaneRole.Take);
            Settle();
            var row = rig.Canvas.RowOf(lane);
            Assert.That(row, Is.Not.Null);
            double top = rig.Canvas.YOf(row), bottom = top + row.Height;
            Assert.That(top, Is.GreaterThanOrEqualTo(SequenceGeometry.RulerHeight - 0.5), "the take lane's top is in view");
            Assert.That(bottom, Is.LessThanOrEqualTo(rig.Canvas.Bounds.Height + 0.5), "and its bottom");
            Assert.That(rig.View.PageScrollBar.Maximum, Is.GreaterThan(0), "the track area scrolls");
            Assert.That(rig.View.PageScrollBar.AllowAutoHide, Is.False, "and its bar stays shown in the arrangement");
        }

        [AvaloniaTest]
        public void TheRulersMenuAndTheKeysZoom()
        {
            using var rig = new Rig("Lead");
            double before = rig.Canvas.Geometry.TickWidth;
            rig.RulerMenu("Zoom In");
            Assert.That(rig.Canvas.Geometry.TickWidth, Is.GreaterThan(before), "Zoom In");
            rig.RulerMenu("Zoom Out");
            Assert.That(rig.Canvas.Geometry.TickWidth, Is.EqualTo(before).Within(1e-9), "Zoom Out");
            Assert.That(rig.View.HandleKey(Avalonia.Input.Key.OemPlus, Avalonia.Input.KeyModifiers.None), Is.True);
            Assert.That(rig.Canvas.Geometry.TickWidth, Is.GreaterThan(before), "+");
            rig.RulerMenu("Reset Zoom");
            Assert.That(rig.Canvas.Geometry.TickWidth, Is.EqualTo(SequenceGeometry.DefaultTickWidth).Within(1e-9), "Reset Zoom");
        }

        // ------------------------------------------------------------------ headers that grow, Automation mode (#372, ux-overhaul.md SU5)

        [AvaloniaTest]
        public void ATracksHeaderShowsMoreWhenItIsClickedAndTheOneBeforeCloses()
        {
            using var rig = new Rig("Lead", "Bass");
            ArrangementRow Row(string m) => rig.Canvas.Rows.First(r => r.IsFirstLane && r.Machine?.Name == m);
            Assert.That(Row("Lead").Height, Is.EqualTo(ArrangementLayout.LaneHeight));
            Assert.That(rig.View.Headers.MixerStrips, Is.Empty, "no mixer row until a track is opened");
            foreach (var name in new[] { "Mute Lead", "Solo Lead", "Arm Lead for recording" })
                Assert.That(rig.View.Headers.Find<ToggleButton>(name), Is.Not.Null, name + " is there at every height");
            Assert.That(rig.View.Headers.Find<Views.Mixer.MeterBar>("Level of Lead"), Is.Not.Null, "and the level");

            rig.Click(rig.HeaderName("Lead"));
            Assert.That(rig.View.Headers.MixerStrips.Single().Machine.Name, Is.EqualTo("Lead"), "a click opens the header");
            Assert.That(rig.View.Headers.Find<Button>("Clip curve of Lead"), Is.Not.Null);
            Assert.That(rig.View.Headers.Cells.Any(c => Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(c).OfType<Views.Session.TrackInputView>().Any()), Is.True, "and its inputs");
            Assert.That(Core.Arrangement.ToXml(), Is.Null, "opening a header is not saved with the song");

            rig.Click(rig.HeaderName("Bass"));
            Assert.That(rig.View.Headers.MixerStrips.Single().Machine.Name, Is.EqualTo("Bass"));
            Assert.That(Row("Lead").Height, Is.EqualTo(ArrangementLayout.LaneHeight), "the one before is small again");

            // A click on a clip or the timeline selects the track and moves nothing.
            double y = rig.Canvas.YOf(Row("Lead"));
            rig.Click(rig.At(rig.Lane("Lead"), 8));
            Assert.That(rig.Canvas.CursorLane, Is.SameAs(rig.Lane("Lead")));
            Assert.That(rig.Canvas.YOf(Row("Lead")), Is.EqualTo(y));
            Assert.That(rig.Canvas.OpenTrack?.Name, Is.EqualTo("Bass"));
        }

        [AvaloniaTest]
        public void AHeadersBottomEdgeMakesTheTrackTallerAndTheHeightIsSavedWithTheSong()
        {
            using var rig = new Rig("Lead", "Bass");
            ArrangementRow Row(string m) => rig.Canvas.Rows.First(r => r.IsFirstLane && r.Machine?.Name == m);
            Point Edge(string m) => rig.Canvas.TranslatePoint(new Point(60, rig.Canvas.YOf(Row(m)) + Row(m).Height - 1), rig.Window)!.Value;
            rig.Drag(Edge("Lead"), Edge("Lead") + new Point(0, 30));
            Assert.That(Row("Lead").Height, Is.EqualTo(ArrangementLayout.LaneHeight + 29).Within(2));
            Assert.That(rig.View.Headers.MixerStrips.Single().Machine.Name, Is.EqualTo("Lead"), "room for the mixer row");
            rig.HeaderMenu("Bass", "Extra Large");
            Assert.That(Row("Bass").Height, Is.EqualTo(260));
            rig.RulerMenu("Tempo Row");

            string path = TestTemp.Path($"rebuzz-su5-{Environment.ProcessId}.nbl");
            try
            {
                double lead = Row("Lead").Height;
                Core.SaveSongCopy(path);
                Core.Modified = false;
                Core.OpenSongFile(path);
                Settle();
                Assert.That(Row("Lead").Height, Is.EqualTo(lead));
                Assert.That(Row("Bass").Height, Is.EqualTo(260));
                Assert.That(rig.Canvas.Rows[0].Kind, Is.EqualTo(ArrangementRowKind.Tempo), "the Tempo row too");
            }
            finally
            {
                File.Delete(path);
            }
            rig.DoubleClick(Edge("Lead"));
            Assert.That(Row("Lead").Height, Is.EqualTo(ArrangementLayout.LaneHeight), "a double click on the edge: as it was");
            rig.HeaderMenu("Bass", "Small");
            rig.RulerMenu("Tempo Row");
            Core.Arrangement.TempoRow = null;
            Assert.That(Core.Arrangement.ToXml(), Is.Null);
        }

        [AvaloniaTest]
        public void InAutomationModeEachTracksCurveIsEditedOverItsClipsOneUndoStepEach()
        {
            using var rig = new Rig("Lead", "Bass");
            var lane = rig.Lane("Lead");
            rig.Canvas.DrawAt(lane, 0);
            Settle();
            Assert.That(rig.Canvas.Editor.TrimRight(rig.Canvas.ItemsOf(lane).Single(), 8), Is.Null);      // not a whole bar, so a bar's length would show
            rig.Canvas.Changed();
            Settle();
            var item = rig.Canvas.ItemsOf(lane).Single();
            int length = item.End;
            rig.Canvas.Focus();
            rig.Key(PhysicalKey.A);
            Assert.That(rig.Canvas.AutomationMode, Is.True, "A");
            Assert.That(rig.View.AutomationButton.IsChecked, Is.True, "the button follows");
            ArrangementRow Row() => rig.Canvas.Rows.First(r => r.IsFirstLane && r.Machine?.Name == "Lead");
            Assert.That(rig.Canvas.Rows.Where(r => r.IsFirstLane).All(r => r.Param != null), Is.True, "every track has a curve");
            foreach (var name in new[] { "Mute Lead", "Solo Lead", "Arm Lead for recording" })
                Assert.That(rig.View.Headers.Find<ToggleButton>(name), Is.Not.Null, name + " stays");

            // The header says which parameter, and a click chooses another.
            rig.Click(rig.Of(rig.View.Headers.Find<Button>("Automation parameter of Lead")!));
            Assert.That(rig.View.Headers.LastCurvePicker.Choose("F1 cutoff"), Is.True);
            Settle();
            Assert.That(Row().Param.Name, Is.EqualTo("F1 cutoff"));

            List<AutoPoint> Points() => rig.Canvas.LaneOf(Row()).Segments.SelectMany(s => s.Points).ToList();
            Point In(int tick, double down) { var a = rig.Canvas.ParameterArea(Row()); return rig.Canvas.TranslatePoint(new Point(rig.Canvas.Geometry.XOf(tick), a.Y + down * a.Height), rig.Window)!.Value; }
            int Steps(Action edit)
            {
                edit();
                Settle();
                int n = 0;
                var before = string.Join(",", Points());
                while (Core.SongCore.ActionStack.CanUndo && n < 5 && string.Join(",", Points()) == before) { Core.SongCore.ActionStack.Undo(); Settle(); n++; }
                for (int i = 0; i < n; i++) Core.SongCore.ActionStack.Redo();
                Settle();
                Assert.That(string.Join(",", Points()), Is.EqualTo(before), "undo and redo");
                return n;
            }
            Assert.That(Steps(() => rig.Click(In(4, 0.5))), Is.EqualTo(1), "a click adds a point, one step");
            Assert.That(Points().Count, Is.EqualTo(1));
            var drawn = rig.Canvas.LaneOf(Row()).Segments.Single();
            Assert.That((drawn.Start / TB, drawn.End / TB), Is.EqualTo((item.Time, item.End)), "the first click starts a curve across the whole clip");
            int value = Points()[0].Value;
            Assert.That(Steps(() => rig.Click(In(length - 1, 0.2))), Is.EqualTo(1), "and another on the same curve");
            Assert.That(Points().Count, Is.EqualTo(2));
            var at = rig.Canvas.PointPosition(Row(), rig.Canvas.LaneOf(Row()).Segments.First(), 0);
            var from = rig.Canvas.TranslatePoint(at + new Point(3, 0), rig.Window)!.Value;      // bar 1 starts at the headers' edge: its right half
            Assert.That(Steps(() => rig.Drag(from, from + new Point(0, -12))), Is.EqualTo(1), "a drag moves it, one step");
            Assert.That(Points()[0].Value, Is.GreaterThan(value));
            at = rig.Canvas.PointPosition(Row(), rig.Canvas.LaneOf(Row()).Segments.First(), 0);
            Assert.That(Steps(() => rig.DoubleClick(rig.Canvas.TranslatePoint(at + new Point(3, 0), rig.Window)!.Value)), Is.EqualTo(1), "a double click deletes it, one step");
            Assert.That(Points().Count, Is.EqualTo(1));

            // The clip is still taken by its name.
            var r = rig.Canvas.ClipRect(rig.Canvas.ItemsOf(lane).Single());
            rig.Click(rig.Canvas.TranslatePoint(new Point(r.X + r.Width / 2, r.Y + 8), rig.Window)!.Value);
            Assert.That(rig.Canvas.Selected?.Sequence, Is.SameAs(lane), "its name selects the clip");
            Assert.That(Points().Count, Is.EqualTo(1), "and adds no point");

            rig.Key(PhysicalKey.A);
            Assert.That(rig.Canvas.AutomationMode, Is.False, "A again leaves");
            Assert.That(rig.Canvas.Rows.Any(x => x.Param != null), Is.False);
        }

        [AvaloniaTest]
        public void AtLeastTwiceAsManyTracksFitAsBefore()
        {
            using var rig = new Rig("Lead");
            var lead = Core.Song.Machines.First(m => m.Name == "Lead");
            const double before = 64 + 24 + 44;      // the one height a track that can be armed had
            Assert.That(before / ArrangementLayout.HeightOf(lead, Core.Arrangement, false, false, false), Is.GreaterThanOrEqualTo(2));
        }
    }
}
