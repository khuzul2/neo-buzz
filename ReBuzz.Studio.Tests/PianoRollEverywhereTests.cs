// Fork (docs/specs/daw-modes.md AR2): the piano roll everywhere, headless. A clip opened in the Arrangement mode shows its notes in a
// roll under the timeline, drawn with the mouse; the Clip tab's roll shows and edits the same notes; the edits are steps of the
// song's history; velocity and controller lanes, key and scale, fold, step input and the ghosts of other clips; and the exit test:
// a bass line drawn in the arrangement's roll plays in its session clip, as the same notes written to a clip by the session do.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Threading;
using BuzzGUI.Common;
using BuzzGUI.Interfaces;
using NUnit.Framework;
using ReBuzz.Audio;
using ReBuzz.Core;
using ReBuzz.Core.Notes;
using ReBuzz.Core.Session;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Views;
using ReBuzz.Studio.Views.Detail;
using ReBuzz.Studio.Views.Sequence;
using ReBuzz.Studio.Views.Session;

namespace ReBuzz.Studio.Tests
{
    public class PianoRollEverywhereTests
    {
        const int TB = ClipNotes.TimeBase;

        static ReBuzzCore Core => Studio.Host.Core;

        static RawInputModifiers Cmd => OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

        static void Settle()
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }

        sealed class Rig : IDisposable
        {
            public MainWindow Window { get; }
            public SequenceView View { get; }
            public ArrangementRollPanel Panel => View.RollPanel;
            public TrackerRoll Roll => Panel.Roll;
            public PianoRoll Notes => Roll.Roll;
            readonly bool looping;

            public Rig(params (string Gear, string Name)[] machines)
            {
                Dialogs.Responder = (m, c, b) => UserAnswer.No;
                looping = Core.Looping;
                Core.ExecuteCommand(BuzzCommand.Stop);
                Core.Modified = false;
                Core.ExecuteCommand(BuzzCommand.NewFile);
                Settle();
                foreach (var (gear, name) in machines) Machine(gear, name);
                Window = new MainWindow(Studio.Host) { Width = 1280, Height = 900 };
                ToolTip.SetServiceEnabled(Window, false);
                Window.Show();
                var tab = Window.Tabs.Items.Cast<TabItem>().Single(t => (string)t.Header == "Arrangement");
                tab.IsSelected = true;
                Settle();
                View = (SequenceView)tab.Content!;
                Click(Of(View.ArrangementModeButton));
                Assert.That(View.IsArrangementMode, Is.True);
                Settle();
            }

            public static MachineCore Machine(string gear, string name)
            {
                var song = Core.SongCore;
                song.CreateMachine(gear, null, name, null, null, null, -1, -0.3f + 0.2f * song.MachinesList.Count, 0.3f);
                var machine = song.MachinesList.Last(m => m.Name == name);
                var master = song.MachinesList.First(m => m.DLL.Info.Type == MachineType.Master);
                song.ConnectMachines(machine, master, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                song.AddSequence(machine, song.SequencesList.Count);
                if (machine.ParameterGroupsList[1].ParametersList.FirstOrDefault(q => q.Name == "Drift") is { } drift) drift.SetValue(0, 0);      // random per voice: off, so renders compare
                return machine;
            }

            public ISequence Lane(string machine, int index = 0) => Core.Song.Sequences.Where(s => s.Machine.Name == machine).ElementAt(index);

            public Point Of(Avalonia.Controls.Control c) => c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), Window)!.Value;

            public Point At(ISequence lane, int tick, double dx = 0, double fy = 0.55)
            {
                Settle();
                var row = View.Arrangement.RowOf(lane);
                Assert.That(row, Is.Not.Null);
                var p = View.Arrangement.TranslatePoint(new Point(View.Arrangement.Geometry.XOf(tick) + dx, View.Arrangement.YOf(row) + fy * row.Height), Window);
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

            public void DoubleClick(Point p)
            {
                MachineViewTests.DoubleClick(Window, p);
                Settle();
            }

            public void Drag(Point from, Point to)
            {
                Window.MouseMove(from);
                Window.MouseDown(from, MouseButton.Left);
                for (int i = 1; i <= 4; i++)
                    Window.MouseMove(from + (to - from) * (i / 4.0), RawInputModifiers.LeftMouseButton);
                Window.MouseUp(to, MouseButton.Left);
                Settle();
            }

            public void Key(PhysicalKey key, RawInputModifiers mods = RawInputModifiers.None)
            {
                Window.KeyPressQwerty(key, mods);
                Window.KeyReleaseQwerty(key, mods);
                Settle();
            }

            /// <summary>A clip drawn on a lane at a tick (a double click on empty space), then opened (a double click on it): the roll shows its clip.</summary>
            public IClip DrawAndOpen(ISequence lane, int tick)
            {
                DoubleClick(At(lane, tick, 2));
                var clip = View.Arrangement.ItemsOf(lane).First(i => i.Time == tick);
                DoubleClick(At(lane, tick, 6));
                Assert.That(Panel.IsVisible, Is.True, "a double click on a clip opens its piano roll");
                Assert.That(Panel.Clip, Is.SameAs(clip.Clip));
                Settle();
                return clip.Clip;
            }

            /// <summary>The point of a cell of the arrangement's roll in window pixels, with the roll scrolled so that it shows.</summary>
            public Point Cell(int time, int note)
            {
                var r = Notes;
                Roll.Scroll.Offset = new Vector(Roll.Scroll.Offset.X, Math.Max(0, r.Y(note) - 40));
                Settle();
                var p = r.TranslatePoint(r.PointOf(time, note), Window);
                Assert.That(p, Is.Not.Null);
                return p!.Value;
            }

            public void DrawNote(int tick, int note) => DoubleClick(Cell(tick * TB, note));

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

        static ClipNote N(int tick, int note, int ticks = 1, int velocity = 100) => new ClipNote(tick * TB, ticks * TB, note, velocity);

        static int Undos => Core.SongCore.ActionStack.Actions.Count();

        static int Listeners(INoteSource source)
        {
            for (var t = source.GetType(); t != null; t = t.BaseType)
                if (t.GetField("Changed", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly)?.GetValue(source) is Delegate d)
                    return d.GetInvocationList().Length;
            return 0;
        }

        // ------------------------------------------------------------------ rendering

        static void ResetMachines()
        {
            foreach (var m in Core.SongCore.MachinesList)
            {
                Core.MachineManager.Stop(m);
                var target = m.ManagedMachine;
                target?.GetType().GetMethod("ResetForRender", Type.EmptyTypes)?.Invoke(target, null);
            }
            var sub = ReBuzzCore.subTickInfo;
            sub.PosInSubTick = 0; sub.CurrentSubTick = 0; sub.SubTickReminderCounter = 0;
            Core.Looping = false;
            Core.SongCore.PlayPosition = 0;
            ReBuzzCore.masterInfo.PosInTick = 0;
        }

        /// <summary>Plays a clip as a session clip from the start and returns the audio.</summary>
        static float[] RenderClip(ISequence lane, IClip clip, int ticks)
        {
            Core.SessionCore.Stop(lane, immediate: true);
            ResetMachines();
            int blocks = (int)Math.Ceiling(ticks * (double)ReBuzzCore.masterInfo.SamplesPerTick / 256) + 200;
            var work = Studio.Own(new WorkManager(Core, new WorkThreadEngine(1), 0, Core.EngineSettings));
            var all = new float[blocks * 512];
            var buffer = new float[512];
            Core.Playing = true;
            Core.Session.Launch(lane, clip);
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
            Core.SessionCore.Stop(lane, immediate: true);
            return all;
        }

        static float Peak(float[] audio) => audio.Length == 0 ? 0 : audio.Max(Math.Abs);

        // ------------------------------------------------------------------ the exit test

        [AvaloniaTest]
        public void ABassLineDrawnInTheArrangementsPianoRollPlaysInItsSessionClip()
        {
            using var rig = new Rig(("Neo Poly", "Bass"));
            var lane = rig.Lane("Bass");
            var clip = rig.DrawAndOpen(lane, 0);
            var machine = (MachineCore)clip.Machine;
            Assert.That(rig.Roll.IsSongLane, Is.True, "the arrangement's roll is on the song's notes");
            Assert.That(rig.Roll.Message, Is.Null);
            int undos = Undos;

            // A bass line: C2 C2 G2 F2 on four beats, drawn by double clicks on the roll.
            var line = new[] { (0, 36), (2, 36), (4, 43), (6, 41) };
            foreach (var (tick, note) in line) rig.DrawNote(tick, note);
            Assert.That(rig.Notes.Notes.Select(n => (n.Time / TB, n.Note)), Is.EqualTo(line), "four notes");
            Assert.That(Undos, Is.EqualTo(undos + 4), "each on the song's history");

            // They are the clip's MIDI column: what the session clip (and the sequence) plays.
            var session = Core.SessionLayout.NotesOf(clip);
            Assert.That(session, Is.EqualTo(rig.Notes.Notes.ToList()), "the Session View's clip has the notes");
            Assert.That(new MidiColumnNotes(Core, clip).Notes(), Is.EqualTo(session));

            // The same four notes written to another clip by the session itself.
            machine.CreateClip("Reference", clip.Length);
            var reference = machine.ClipsList.Single(p => p.Name == "Reference");
            Core.SessionLayout.EditNotes(reference, null, session.ToArray());
            machine.CreateClip("Other", clip.Length);
            var other = machine.ClipsList.Single(p => p.Name == "Other");
            Core.SessionLayout.EditNotes(other, null, new[] { N(0, 48), N(2, 50) });

            var drawn = RenderClip(lane, clip, 48);
            var written = RenderClip(lane, reference, 48);
            var different = RenderClip(lane, other, 48);
            Assert.That(Peak(drawn), Is.GreaterThan(0.001f), "the clip sounds");
            Assert.That(drawn, Is.EqualTo(written), "it plays as the same notes written by the session do");
            Assert.That(drawn, Is.Not.EqualTo(different), "and other notes sound otherwise");
            rig.Notes.Focus();
            Studio.Screenshot(rig.Window, "ar2-bass-line-drawn");
        }

        [AvaloniaTest]
        public void AMachineThatTakesNotesInItsTracksGetsThemInItsNoteColumns()
        {
            using var rig = new Rig(("Keys Test", "Acid"));
            var lane = rig.Lane("Acid");
            var clip = rig.DrawAndOpen(lane, 0);
            Assert.That(rig.Roll.IsSongLane, Is.True);
            Assert.That(rig.Notes.Source, Is.InstanceOf<TrackerColumnNotes>(), "a machine that takes notes in its Note track parameter only");
            rig.DrawNote(0, 36);
            rig.DrawNote(4, 43);
            Assert.That(rig.Notes.Notes.Select(n => n.Note), Is.EqualTo(new[] { 36, 43 }));
            var column = clip.Columns.First(c => c.Parameter?.Type == ParameterType.Note && c.Track == 0);
            Assert.That(column.GetEvents(0, int.MaxValue).Select(e => e.Value).Where(v => v != BuzzNote.Off), Is.EqualTo(new[] { BuzzNote.FromMIDINote(36), BuzzNote.FromMIDINote(43) }), "Buzz notes on track 0");
            Assert.That(new MidiColumnNotes(Core, clip).Notes(), Is.Empty, "nothing in the MIDI column, which this machine would not play");
            Assert.That(rig.Roll.LowerBox.Items.Count, Is.EqualTo(1), "no controllers for a machine that takes no MIDI");
            var audio = RenderClip(lane, clip, 48);
            Assert.That(Peak(audio), Is.GreaterThan(0.001f), "and it sounds");
        }

        // ------------------------------------------------------------------ the Clip tab

        [AvaloniaTest]
        public void TheClipTabsRollEditsTheSameNotesAndUndoIsTheSongs()
        {
            using var rig = new Rig(("Neo Poly", "Lead"));
            var lane = rig.Lane("Lead");
            var clip = rig.DrawAndOpen(lane, 0);
            rig.DrawNote(0, 60);
            rig.DrawNote(2, 64);
            Assert.That(rig.Notes.Notes.Count, Is.EqualTo(2));

            // The Clip tab's toggle between the Tracker and the roll: it shows the notes the arrangement's roll drew.
            Core.SetClipEditorClip(clip);
            rig.Window.ShowPianoRoll();
            Settle();
            var page = ClipView.Page;
            Assert.That(page, Is.Not.Null);
            page.Edit(clip);
            Settle();
            Assert.That(page.IsRollMode, Is.True);
            var tabRoll = page.Roll;
            Assert.That(tabRoll.IsSongLane, Is.True, "the song's notes, the one store the Tracker shows");
            Assert.That(tabRoll.Notes().Select(n => n.Note), Is.EqualTo(new[] { 60, 64 }), "the same notes");

            // An edit there is a step of the song's history and shows in the arrangement's roll.
            int undos = Undos;
            tabRoll.Roll.AddNote(4 * TB, 67);
            Assert.That(Undos, Is.EqualTo(undos + 1));
            Assert.That(new MidiColumnNotes(Core, clip).Notes().Select(n => n.Note), Is.EqualTo(new[] { 60, 64, 67 }));
            rig.Roll.Poll();
            Assert.That(rig.Notes.Notes.Select(n => n.Note), Is.EqualTo(new[] { 60, 64, 67 }), "the arrangement's roll follows");

            // Undo and redo, from the keys, are the song's: the tab's roll and the arrangement's both follow.
            rig.Key(PhysicalKey.Z, Cmd);
            Assert.That(new MidiColumnNotes(Core, clip).Notes().Select(n => n.Note), Is.EqualTo(new[] { 60, 64 }));
            tabRoll.Poll();
            Assert.That(tabRoll.Notes().Count, Is.EqualTo(2));
            if (OperatingSystem.IsMacOS()) rig.Key(PhysicalKey.Z, Cmd | RawInputModifiers.Shift);
            else rig.Key(PhysicalKey.Y, Cmd);
            Assert.That(new MidiColumnNotes(Core, clip).Notes().Select(n => n.Note), Is.EqualTo(new[] { 60, 64, 67 }), "redo");
        }

        [AvaloniaTest]
        public void UndoAndRedoOfDrawnNotesAreOnTheSongsHistoryAndTheKeysInTheRollAreTheRollsNotTheClips()
        {
            using var rig = new Rig(("Neo Poly", "Lead"));
            var lane = rig.Lane("Lead");
            var clip = rig.DrawAndOpen(lane, 0);
            rig.DrawNote(0, 60);
            rig.DrawNote(1, 62);
            Assert.That(rig.Notes.Notes.Count, Is.EqualTo(2));

            // The keys typed in the roll are the roll's, not the clips' under it: S would split a clip, Delete would delete it.
            string clips = string.Join(" ", rig.View.Arrangement.ItemsOf(lane).Select(i => $"{i.Time}-{i.End}"));
            rig.Notes.Focus();
            rig.Key(PhysicalKey.S);
            rig.Key(PhysicalKey.Delete);
            Assert.That(string.Join(" ", rig.View.Arrangement.ItemsOf(lane).Select(i => $"{i.Time}-{i.End}")), Is.EqualTo(clips), "the clips are as they were");
            Assert.That(rig.Notes.Notes.Count, Is.EqualTo(1), "Delete took the selected note (the one just drawn)");
            rig.Key(PhysicalKey.Z, Cmd);
            rig.Roll.Poll();
            Assert.That(rig.Notes.Notes.Count, Is.EqualTo(2), "and undo brings it back");
            rig.Key(PhysicalKey.Z, Cmd);
            rig.Key(PhysicalKey.Z, Cmd);
            rig.Roll.Poll();
            Assert.That(rig.Notes.Notes, Is.Empty);
            if (OperatingSystem.IsMacOS()) rig.Key(PhysicalKey.Z, Cmd | RawInputModifiers.Shift);
            else rig.Key(PhysicalKey.Y, Cmd);
            rig.Roll.Poll();
            Assert.That(rig.Notes.Notes.Select(n => n.Note), Is.EqualTo(new[] { 60 }), "redo brings the first back");
            Assert.That(Core.SessionLayout.NotesOf(clip).Select(n => n.Note), Is.EqualTo(new[] { 60 }), "and the session's clip has it");
        }

        // ------------------------------------------------------------------ velocity and controller lanes

        [AvaloniaTest]
        public void TheVelocityLaneSetsAVelocityAndAControllerLaneDrawsAndEditsACcOnTheSongsHistory()
        {
            using var rig = new Rig(("Neo Poly", "Lead"));
            var clip = rig.DrawAndOpen(rig.Lane("Lead"), 0);
            rig.DrawNote(0, 60);
            var velocity = rig.Roll.Velocities;
            Assert.That(velocity, Is.Not.Null);
            var note = rig.Notes.Notes[0];
            int undos = Undos;
            rig.Drag(velocity.TranslatePoint(velocity.BarPoint(note), rig.Window)!.Value, velocity.TranslatePoint(new Point(velocity.BarPoint(note).X, velocity.YOfVelocity(40)), rig.Window)!.Value);
            Assert.That(rig.Notes.Notes[0].Velocity, Is.InRange(38, 42), "the velocity lane's drag");
            Assert.That(Undos, Is.EqualTo(undos + 1));

            // Controller lanes: the mod wheel, offered always for a machine that takes MIDI.
            var items = rig.Roll.LowerBox.Items.Cast<string>().ToList();
            Assert.That(items, Does.Contain(ControllerPoint.NameOf(1)));
            Assert.That(items, Does.Contain("Pitch bend"));
            rig.Roll.LowerBox.SelectedIndex = items.IndexOf(ControllerPoint.NameOf(1));
            Settle();
            var lane = rig.Roll.Controller;
            Assert.That(lane, Is.Not.Null, "the lane replaces the velocity lane");
            Assert.That(velocity.IsVisible, Is.False);
            var store = new MidiControllers(Core, clip);
            undos = Undos;
            rig.Click(lane.TranslatePoint(lane.At(2 * TB, 100), rig.Window)!.Value);
            Assert.That(store.Points(), Is.EqualTo(new[] { new ControllerPoint(2 * TB, 1, 100) }), "a click adds a point");
            Assert.That(Undos, Is.EqualTo(undos + 1));
            Assert.That(new MidiColumnNotes(Core, clip).Notes().Count, Is.EqualTo(1), "the notes are not touched");
            var point = lane.Points[0];
            rig.Drag(lane.TranslatePoint(lane.PointOf(point), rig.Window)!.Value, lane.TranslatePoint(new Point(lane.PointOf(point).X, lane.PointOf(point with { Value = 30 }).Y), rig.Window)!.Value);
            Assert.That(store.Points().Single().Value, Is.InRange(28, 32), "a drag moves its value");
            Assert.That(store.Points().Single().Time, Is.EqualTo(2 * TB));
            rig.Key(PhysicalKey.Z, Cmd);
            Assert.That(store.Points().Single().Value, Is.EqualTo(100), "undone");
            rig.Roll.Poll();
            rig.DoubleClick(lane.TranslatePoint(lane.PointOf(store.Points().Single()), rig.Window)!.Value);
            Assert.That(store.Points(), Is.Empty, "a double click deletes it");

            // The pitch bend: 14 bits, centred at 8192.
            rig.Roll.LowerBox.SelectedIndex = items.IndexOf("Pitch bend");
            Settle();
            var bend = rig.Roll.Controller;
            Assert.That(bend.Controller, Is.EqualTo(ControllerPoint.PitchBend));
            Assert.That(store.Edit(null, new[] { new ControllerPoint(0, ControllerPoint.PitchBend, 12000) }), Is.Null);
            Assert.That(store.Points().Single().Value, Is.EqualTo(12000));
            Assert.That(new MidiColumnNotes(Core, clip).Notes().Count, Is.EqualTo(1));
            rig.Roll.Poll();
            Assert.That(bend.Points.Single().Value, Is.EqualTo(12000), "the lane follows the column");
        }

        [Test]
        public void ControllersAreMidiEventsAndPitchBendHoldsFourteenBits()
        {
            foreach (var p in new[] { new ControllerPoint(10, 7, 99, 2), new ControllerPoint(0, 74, 0), new ControllerPoint(5, ControllerPoint.PitchBend, 16383, 1), new ControllerPoint(5, ControllerPoint.PitchBend, 8192) })
            {
                Assert.That(ControllerPoint.TryFrom(p.ToEvent(), out var back), Is.True);
                Assert.That(back, Is.EqualTo(p));
            }
            Assert.That(ControllerPoint.TryFrom(new ClipNote(0, TB, 60, 100).ToEvent(), out _), Is.False, "a note-on is no controller");
            Assert.That(ClipNote.TryFrom(new ControllerPoint(0, 1, 64).ToEvent(), out _), Is.False, "and a controller is no note");
        }

        // ------------------------------------------------------------------ scale and fold

        [Test]
        public void AScaleSnapsAndFoldsToTheRowsItKeeps()
        {
            var cMajor = new NoteScale(0, ReBuzz.Agent.Model.Scale.Major);
            Assert.That(Enumerable.Range(60, 12).Where(cMajor.Contains), Is.EqualTo(new[] { 60, 62, 64, 65, 67, 69, 71 }));
            Assert.That(cMajor.IsRoot(72) && !cMajor.IsRoot(71), Is.True);
            Assert.That(new[] { 61, 63, 66 }.Select(cMajor.Snap), Is.EqualTo(new[] { 60, 62, 65 }), "the lower of two equally near");
            Assert.That(cMajor.Snap(64), Is.EqualTo(64));
            var aMinor = new NoteScale(9, ReBuzz.Agent.Model.Scale.Minor);
            Assert.That(aMinor.Contains(60) && aMinor.Contains(69) && !aMinor.Contains(61), Is.True, "A minor has C and A");
            Assert.That(NoteScale.Rows(FoldMode.Used, new[] { 48, 60, 48, 55 }, null), Is.EqualTo(new[] { 60, 55, 48 }), "highest first");
            Assert.That(NoteScale.Rows(FoldMode.Used, Array.Empty<int>(), null), Is.Null, "nothing used: all rows");
            var scaleRows = NoteScale.Rows(FoldMode.Scale, new[] { 61 }, cMajor);
            Assert.That(scaleRows, Does.Contain(61).And.Contain(60).And.Not.Contain(63), "the scale's pitches and those used");
            Assert.That(scaleRows, Is.Ordered.Descending);
            Assert.That(NoteScale.Rows(FoldMode.Off, new[] { 60 }, cMajor), Is.Null);
        }

        [AvaloniaTest]
        public void TheRollHighlightsFoldsAndSnapsToAScale()
        {
            using var rig = new Rig(("Neo Poly", "Lead"));
            rig.DrawAndOpen(rig.Lane("Lead"), 0);
            var roll = rig.Roll;
            Core.SessionLayout.EditNotes(rig.Notes.Clip, null, new[] { N(0, 48), N(2, 55), N(4, 61) });
            roll.Poll();
            Assert.That(rig.Notes.Notes.Count, Is.EqualTo(3));
            Assert.That(rig.Notes.Rows, Is.Null, "all rows to begin with");

            roll.FoldBox.SelectedIndex = 1;
            Settle();
            Assert.That(rig.Notes.Rows, Is.EqualTo(new[] { 61, 55, 48 }), "folded to the notes used");
            // A cell of the folded roll is a used pitch: a double click on an empty cell of the 55's row adds a note there.
            rig.DrawNote(6, 55);
            Assert.That(rig.Notes.Notes.Select(n => n.Note), Is.EqualTo(new[] { 48, 55, 61, 55 }), "the new note is on the row it was drawn on");
            Assert.That(rig.Notes.Rows, Is.EqualTo(new[] { 61, 55, 48 }));

            roll.KeyBox.SelectedIndex = 1;      // C
            roll.ScaleBox.SelectedIndex = 0;    // major
            roll.FoldBox.SelectedIndex = 2;
            Settle();
            Assert.That(rig.Notes.Scale, Is.Not.Null);
            Assert.That(rig.Notes.Rows, Does.Contain(61), "a pitch used stays even if it is off the scale");
            Assert.That(rig.Notes.Rows, Does.Not.Contain(63));
            Assert.That(rig.Notes.Rows.Count, Is.InRange(75, 82), "the scale's pitches over ten octaves, and the one used");

            roll.FoldBox.SelectedIndex = 0;
            roll.SnapBox.IsChecked = true;
            Settle();
            Assert.That(rig.Notes.SnapToScale, Is.True);
            int before = rig.Notes.Notes.Count;
            rig.Notes.AddNote(8 * TB, 61);
            Assert.That(rig.Notes.Notes.Count, Is.EqualTo(before + 1));
            Assert.That(rig.Notes.Notes.Last(n => n.Time == 8 * TB).Note, Is.EqualTo(60), "C# snaps to C in C major");
            roll.SnapBox.IsChecked = false;
            roll.KeyBox.SelectedIndex = 0;
            Settle();
            Assert.That(rig.Notes.Scale, Is.Null);
        }

        // ------------------------------------------------------------------ step input

        [AvaloniaTest]
        public void StepInputWritesTheKeysAtTheCursorAndStepsOnByTheGridAndHeldKeysMakeAChord()
        {
            using var rig = new Rig(("Neo Poly", "Lead"));
            var clip = rig.DrawAndOpen(rig.Lane("Lead"), 0);
            var roll = rig.Roll;
            roll.StepBox.IsChecked = true;
            Settle();
            Assert.That(rig.Notes.StepInput, Is.True);
            rig.Notes.StepOctave = 4;
            rig.Notes.StepTime = 0;
            int undos = Undos;

            // Z is the octave's C; a key down and up writes a note and the cursor steps by the grid (a row: a tick here).
            rig.Key(PhysicalKey.Z);
            rig.Key(PhysicalKey.X);
            Assert.That(rig.Notes.Notes.Select(n => (n.Time / TB, n.Note, n.Duration / TB)), Is.EqualTo(new[] { (0, 48, 1), (1, 50, 1) }), "C then D, a step each");
            Assert.That(rig.Notes.StepTime, Is.EqualTo(2 * TB));
            Assert.That(Undos, Is.EqualTo(undos + 2));

            // Right rests, Left steps back (Space is the transport's).
            rig.Key(PhysicalKey.ArrowRight);
            Assert.That(rig.Notes.StepTime, Is.EqualTo(3 * TB));
            rig.Key(PhysicalKey.ArrowLeft);
            Assert.That(rig.Notes.StepTime, Is.EqualTo(2 * TB));
            Assert.That(rig.Notes.Notes.Count, Is.EqualTo(2), "the arrows move the cursor, not the notes, in step input");

            // Held keys are a chord: Z and C (E) pressed together at the cursor, released, and then it steps once.
            rig.Window.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.None);
            rig.Window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.None);
            Settle();
            Assert.That(rig.Notes.StepTime, Is.EqualTo(2 * TB), "the cursor waits while keys are held");
            rig.Window.KeyReleaseQwerty(PhysicalKey.Z, RawInputModifiers.None);
            rig.Window.KeyReleaseQwerty(PhysicalKey.C, RawInputModifiers.None);
            Settle();
            Assert.That(rig.Notes.Notes.Where(n => n.Time == 2 * TB).Select(n => n.Note).OrderBy(n => n), Is.EqualTo(new[] { 48, 52 }), "a chord");
            Assert.That(rig.Notes.StepTime, Is.EqualTo(3 * TB));

            // The octave keys, then off: the keys are the roll's again.
            rig.Window.KeyTextInput("*");
            Settle();
            Assert.That(rig.Notes.StepOctave, Is.EqualTo(5));
            roll.StepBox.IsChecked = false;
            Settle();
            Assert.That(rig.Notes.StepInput, Is.False);
            Assert.That(Core.SessionLayout.NotesOf(clip).Count, Is.EqualTo(4));
        }

        // ------------------------------------------------------------------ ghosts

        [AvaloniaTest]
        public void TheNotesOfOtherClipsAreGhostsInTheRollAndNeverEdited()
        {
            using var rig = new Rig(("Neo Poly", "Lead"), ("Neo Poly", "Bass"));
            rig.Window.Height = 1000;      // UX19: the panel keeps its note grid and grows, so the third lane needs the room
            Settle();
            var lead = rig.Lane("Lead");
            var bass = rig.Lane("Bass");
            rig.DoubleClick(rig.At(lead, 0, 2));
            var leadClip = lead.Events.Values.First().Clip;
            Core.SessionLayout.EditNotes(leadClip, null, new[] { N(0, 72), N(4, 76) });
            var bassClip = rig.DrawAndOpen(bass, 0);
            Core.SessionLayout.EditNotes(bassClip, null, new[] { N(0, 36) });
            var roll = rig.Roll;
            roll.Poll();

            Assert.That(roll.GhostBox.SelectedIndex, Is.EqualTo(1), "this track's, by default");
            Assert.That(roll.Ghosts, Is.Empty, "no other clip on Bass's lane");
            roll.GhostBox.SelectedIndex = 2;
            Settle();
            Assert.That(roll.Ghosts.Select(g => (g.Time / TB, g.Note)), Is.EqualTo(new[] { (0, 72), (4, 76) }), "Lead's notes, where they lie in Bass's clip");
            Assert.That(rig.Notes.Notes.Select(n => n.Note), Is.EqualTo(new[] { 36 }), "they are not Bass's notes");
            int undos = Undos;
            rig.Notes.SelectAll();
            rig.Notes.DeleteSelected();
            Assert.That(new MidiColumnNotes(Core, leadClip).Notes().Count, Is.EqualTo(2), "editing leaves them alone");
            Assert.That(Undos, Is.EqualTo(undos + 1));

            // A clip on a second lane of the same machine is "this track's".
            Core.SongCore.AddSequence(bass.Machine, Core.SongCore.SequencesList.Count);
            Settle();
            var lane2 = rig.Lane("Bass", 1);
            rig.DoubleClick(rig.At(lane2, 0, 2));
            var secondClip = lane2.Events.Values.First().Clip;
            Core.SessionLayout.EditNotes(secondClip, null, new[] { N(2, 40) });
            Assert.That(rig.Panel.Clip, Is.SameAs(secondClip), "the open roll followed the clip just drawn");
            rig.Click(rig.At(bass, 4));
            Assert.That(rig.Panel.Clip, Is.SameAs(bassClip));
            roll.GhostBox.SelectedIndex = 1;
            Settle();
            Assert.That(string.Join(",", roll.Ghosts.Select(g => $"{g.Time / TB}:{g.Note}")), Is.EqualTo("2:40"), "this track's: the other lane's clip, not Lead's");
            roll.GhostBox.SelectedIndex = 0;
            Settle();
            Assert.That(roll.Ghosts, Is.Empty, "off: none");
        }

        // ------------------------------------------------------------------ the host

        [AvaloniaTest]
        public void TheRollPanelFollowsTheSelectedClipClosesAndLetsGo()
        {
            using var rig = new Rig(("Neo Poly", "Lead"));
            var lane = rig.Lane("Lead");
            var first = rig.DrawAndOpen(lane, 0);
            rig.DoubleClick(rig.At(lane, 32, 2));      // a second clip, on empty space
            rig.Click(rig.At(lane, 4));                // select the first again
            rig.DoubleClick(rig.At(lane, 34, 6));
            var second = rig.Panel.Clip;
            Assert.That(second, Is.Not.SameAs(first), "a double click on the second clip shows it");
            Assert.That(rig.Panel.TitleText, Does.Contain(second.Name));
            rig.Click(rig.At(lane, 4));
            Assert.That(rig.Panel.Clip, Is.SameAs(first), "the open roll follows the selected clip");

            // The Clip tab button of the panel asks for the clip editor (which opens DetailPanel and closes the inline roll).
            IClip asked = null;
            Action<IClip> handler = p => asked = p;
            SequenceTab.ClipChosen += handler;
            try
            {
                rig.Click(rig.Of(rig.Panel.EditorButton));
                Assert.That(asked, Is.SameAs(first));
            }
            finally
            {
                SequenceTab.ClipChosen -= handler;
            }

            // Reopen the inline roll and verify closing it lets go: the roll is dropped and nothing is left listening to the source.
            rig.DoubleClick(rig.At(lane, 4, 6));
            Assert.That(rig.Panel.IsVisible, Is.True);
            var source = rig.Notes.Source;
            Assert.That(Listeners(source), Is.GreaterThan(0), "the open roll listens to its source");
            rig.Click(rig.Of(rig.Panel.CloseButton));
            Assert.That(rig.Panel.IsVisible, Is.False);
            Assert.That(rig.Panel.Clip, Is.Null);
            Assert.That(rig.Roll.Roll, Is.Null);
            Assert.That(Listeners(source), Is.EqualTo(0), "the closed roll no longer listens to the song's notes");

            // Leaving the Arrangement mode closes it too.
            rig.DoubleClick(rig.At(lane, 2, 6));
            Assert.That(rig.Panel.IsVisible, Is.True);
            rig.Click(rig.Of(rig.View.TrackerModeButton));
            Assert.That(rig.Panel.IsVisible, Is.False, "the tracker mode has no roll");
        }

        [AvaloniaTest]
        public void TheRollPanelHasTheEnvelopeLanesThePianoRollViewHasAndAnEditIsOneStepOfTheHistory()
        {
            using var rig = new Rig(("Neo Poly", "Lead"));
            var clip = rig.DrawAndOpen(rig.Lane("Lead"), 0);
            var stack = rig.Roll.Envelopes;
            Assert.That(stack, Is.Not.Null, "the Arrangement's panel has the envelope lanes");
            var key = AutomationParams.List(clip.Machine).First(p => p.Name == AutomationLaneTests.Cutoff).Key;
            Assert.That(rig.Roll.Envelopes.IsVisible, Is.True, "the clip's machine has parameters, so the stack shows");
            var lane = stack.AddLane(key);
            Settle();
            Settle();      // the panel grows to keep the note grid its room: the lane's place settles on the second round
            Assert.That(lane, Is.Not.Null, "a lane is added from the panel");
            Assert.That(lane.IsEffectivelyVisible, Is.True);
            var param = AutomationParams.Find(clip.Machine, key);
            int undos = Undos;
            var p = lane.TranslatePoint(lane.At(4 * TB, param.ValueAt(0.5)), rig.Window)!.Value;
            rig.Click(p);
            Assert.That(ClipEnvelopes.Read(clip, key).Points.Count, Is.EqualTo(1), "a click in the lane adds a point");
            Assert.That(Undos, Is.EqualTo(undos + 1), "one step of the song's history");
            lane.Focus();
            rig.Key(PhysicalKey.Z, Cmd);
            Assert.That(ClipEnvelopes.Read(clip, key).Points.Count, Is.EqualTo(0));
            Assert.That(stack.HintText, Does.Contain("Alt"), "the hint names the no-snap gesture");
            Studio.Screenshot(rig.Window, "fu2b-arrangement-roll-lanes");
        }

        [AvaloniaTest]
        public void EveryControlOfThePanelIsOnTheKitsStyleAndHasAName()
        {
            using var rig = new Rig(("Neo Poly", "Lead"));
            rig.Window.Width = 1440;
            Settle();
            rig.DrawAndOpen(rig.Lane("Lead"), 0);
            var problems = new List<string>();
            var all = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(rig.Panel).OfType<Avalonia.Controls.Control>().Where(c => c.IsEffectivelyVisible && c.Bounds.Width > 0).ToList();
            foreach (var c in all)
            {
                if (c.GetType() == typeof(Button) || c.GetType() == typeof(ToggleButton))
                {
                    var b = (TemplatedControl)c;
                    bool icon = b.Classes.Contains("icon");
                    var padding = icon ? StudioStyles.IconPadding : StudioStyles.ButtonPadding;
                    double font = icon ? StudioStyles.IconFontSize : StudioTokens.FontBody;
                    if (b.Padding != padding) problems.Add($"padding {b.Padding}: {((ContentControl)b).Content}");
                    if (b.FontSize != font) problems.Add($"font {b.FontSize}: {((ContentControl)b).Content}");
                    if (b.Bounds.Height < StudioStyles.ControlHeight - 0.5) problems.Add($"{b.Bounds.Height:0} high: {((ContentControl)b).Content}");
                    if (icon && string.IsNullOrEmpty(Avalonia.Automation.AutomationProperties.GetName(b))) problems.Add("an icon button without a name");
                }
                if (c is ComboBox box && string.IsNullOrEmpty(Avalonia.Automation.AutomationProperties.GetName(box))) problems.Add("a combo box without a name");
            }
            Assert.That(problems, Is.Empty);
            foreach (var name in new[] { "Close piano roll", "Edit in the Clip tab", "Snap to scale", "Key", "Scale", "Fold", "Ghosts", "Lane under the roll", "More piano roll tools" })
                Assert.That(all.Any(c => Avalonia.Automation.AutomationProperties.GetName(c) == name), Is.True, name);
            // UX19: the rest is under the overflow, named too.
            var more = rig.Roll.Toolbar.Overflow.Select(c => Avalonia.Automation.AutomationProperties.GetName(c)).ToList();
            Assert.That(more, Is.SupersetOf(new[] { "Step input", "Follow playhead", "Slide", "Delete", "Zoom in", "Zoom out" }));
        }

        // ------------------------------------------------------------------ UX19: one toolbar row, a status text that moves nothing, a grid that keeps its room

        static List<(string Name, Rect Box)> Placed(Rig rig) =>
            rig.Roll.Toolbar.Main.Append(rig.Roll.Toolbar.MoreButton)
                .Select(c => (Avalonia.Automation.AutomationProperties.GetName(c), new Rect(c.TranslatePoint(new Point(0, 0), rig.Window)!.Value, c.Bounds.Size))).ToList();

        [AvaloniaTest]
        public void TheToolbarIsOneRowAt1440AndAt1024()
        {
            using var rig = new Rig(("Neo Poly", "Lead"));
            rig.DrawAndOpen(rig.Lane("Lead"), 0);
            foreach (double width in new[] { 1440.0, 1364.0, 1024.0 })   // the panel is 340 narrower than the window: 1364 is a 1024-wide panel
            {
                rig.Window.Width = width;
                Settle();
                var bar = rig.Roll.Toolbar;
                Assert.That(bar.Bounds.Height, Is.EqualTo(RollToolbar.RowHeight).Within(0.01), $"{width}: the row's height is fixed");
                var placed = Placed(rig);
                var names = new[] { "Grid", "Snap to scale", "Quantize", "Key", "Scale", "Fold", "Ghosts", "Lane under the roll" };
                var inRow = placed.Select(p => p.Name).Where(n => n != "More piano roll tools").ToList();
                Assert.That(inRow, Is.EqualTo(names.Take(inRow.Count)), $"{width}: the main controls in order, the last ones under the overflow when there is no room");
                Assert.That(inRow.Count, Is.GreaterThanOrEqualTo(width >= 1364 ? names.Length : 4), $"{width}: how many fit");
                Assert.That(bar.Overflow.Select(c => Avalonia.Automation.AutomationProperties.GetName(c)), Is.SupersetOf(names.Skip(inRow.Count)), "what does not fit is in the overflow");
                Assert.That(placed.Select(p => Math.Round(p.Box.Center.Y)).Distinct().Count(), Is.EqualTo(1), $"{width}: every control is on one row");
                var barBox = new Rect(bar.TranslatePoint(new Point(0, 0), rig.Window)!.Value, bar.Bounds.Size);
                foreach (var (name, box) in placed)
                {
                    Assert.That(box.Top, Is.GreaterThanOrEqualTo(barBox.Top - 0.5).And.LessThanOrEqualTo(barBox.Bottom), name);
                    Assert.That(box.Bottom, Is.LessThanOrEqualTo(barBox.Bottom + 0.5), name + " inside the row");
                    Assert.That(box.Right, Is.LessThanOrEqualTo(barBox.Right + 0.5), $"{width}: {name} fits in the row");
                }
                for (int i = 1; i < placed.Count; i++) Assert.That(placed[i].Box.Left, Is.GreaterThanOrEqualTo(placed[i - 1].Box.Right - 0.5), "no control overlaps another");
                // A combo is as wide as its longest item: none shows a cut-off choice.
                foreach (var box in new[] { rig.Roll.KeyBox, rig.Roll.ScaleBox, rig.Roll.FoldBox, rig.Roll.GhostBox, rig.Roll.GridBox })
                    Assert.That(box.Bounds.Width, Is.GreaterThanOrEqualTo(box.MinWidth - 0.01));
            }
        }

        [AvaloniaTest]
        public void SelectingANoteMovesNoControlAndTheStatusSitsRightInTheRulerRow()
        {
            using var rig = new Rig(("Neo Poly", "Lead"));
            rig.DrawAndOpen(rig.Lane("Lead"), 0);
            rig.DrawNote(0, 60);
            rig.DrawNote(2, 64);
            Settle();
            var before = Placed(rig);
            rig.Notes.SelectOnly(new[] { 0 });
            Settle();
            var one = rig.Roll.SummaryText;
            Assert.That(one, Does.Contain("1 of 2 selected"));
            Assert.That(Placed(rig), Is.EqualTo(before), "one note selected: nothing moved or resized");
            rig.Notes.SelectAll();
            Settle();
            Assert.That(rig.Roll.SummaryText, Is.Not.EqualTo(one));
            Assert.That(Placed(rig), Is.EqualTo(before), "all selected: nothing moved or resized");
            rig.Notes.SelectOnly(Array.Empty<int>());
            Settle();
            Assert.That(Placed(rig), Is.EqualTo(before), "none selected: nothing moved or resized");

            // The status text is in the ruler's row, at its right end, and not in the toolbar.
            var summary = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(rig.Roll).OfType<TextBlock>().First(t => Avalonia.Automation.AutomationProperties.GetName(t) == "Piano roll summary");
            Assert.That(Avalonia.VisualTree.VisualExtensions.GetVisualAncestors(summary).Contains(rig.Roll.Toolbar), Is.False, "not in the toolbar");
            var ruler = rig.Roll.Ruler;
            rig.Notes.SelectOnly(new[] { 0 });
            Settle();
            var s = new Rect(summary.TranslatePoint(new Point(0, 0), rig.Window)!.Value, summary.Bounds.Size);
            var r = new Rect(ruler.TranslatePoint(new Point(0, 0), rig.Window)!.Value, ruler.Bounds.Size);
            Assert.That(s.Top, Is.GreaterThanOrEqualTo(r.Top - 0.5));
            Assert.That(s.Bottom, Is.LessThanOrEqualTo(r.Bottom + 0.5), "in the ruler's row");
            Assert.That(r.Right - s.Right, Is.LessThan(16), "at the right end");
        }

        [AvaloniaTest]
        public void TheNoteGridKeepsAtLeast120PointsAndTheClipsNotesAreInView()
        {
            using var rig = new Rig(("Neo Poly", "Lead"));
            var clip = rig.DrawAndOpen(rig.Lane("Lead"), 0);
            rig.DrawNote(0, 84);
            rig.DrawNote(2, 88);
            Settle();
            Assert.That(rig.Roll.Scroll.Viewport.Height, Is.GreaterThanOrEqualTo(TrackerRoll.MinGridHeight - 0.5), "the panel as it opens");
            // With an envelope lane under the roll the panel grows rather than the grid shrinking.
            var key = AutomationParams.List(clip.Machine).First(p => p.Name == AutomationLaneTests.Cutoff).Key;
            rig.Roll.Envelopes.AddLane(key);
            Settle();
            Settle();
            Assert.That(rig.Roll.Scroll.Viewport.Height, Is.GreaterThanOrEqualTo(TrackerRoll.MinGridHeight - 0.5), "with an envelope lane");
            // Closed and opened again: the notes' rows are in the viewport.
            rig.Click(rig.Of(rig.Panel.CloseButton));
            rig.DoubleClick(rig.At(rig.Lane("Lead"), 0, 6));
            Settle();
            Settle();
            var scroll = rig.Roll.Scroll;
            double y = rig.Notes.Y(86);
            Assert.That(y, Is.GreaterThanOrEqualTo(scroll.Offset.Y - 0.5).And.LessThanOrEqualTo(scroll.Offset.Y + scroll.Viewport.Height), "the clip's notes are in view on open");
            Assert.That(scroll.Viewport.Height, Is.GreaterThanOrEqualTo(TrackerRoll.MinGridHeight - 0.5));
        }

        [AvaloniaTest]
        public void ThePanelDrawsInLightAndDark()
        {
            using var rig = new Rig(("Neo Poly", "Lead"));
            rig.DrawAndOpen(rig.Lane("Lead"), 0);
            rig.DrawNote(0, 60);
            var kind = StudioTheme.Kind;
            try
            {
                foreach (var theme in new[] { AppearanceTheme.Light, AppearanceTheme.Dark })
                {
                    StudioTheme.Kind = theme;
                    StudioTheme.Refresh();
                    Settle();
                    Studio.Screenshot(rig.Window, "ar2-roll-" + theme);
                }
            }
            finally
            {
                StudioTheme.Kind = kind;
                StudioTheme.Refresh();
                Settle();
            }
        }

        // ------------------------------------------------------------------ old songs

        [AvaloniaTest]
        public void AnOldSongRendersTheSameAfterTheRollsWereOpenedAndClosedWithoutAnEdit()
        {
            using var rig = new Rig(("Neo Poly", "Lead"));
            var lane = rig.Lane("Lead");
            rig.DoubleClick(rig.At(lane, 0, 2));
            var clip = lane.Events.Values.First().Clip;
            Core.SessionLayout.EditNotes(clip, null, new[] { N(0, 60), N(2, 64), N(4, 67) });
            Core.SongCore.SongEnd = 32;
            string before = Snapshot(clip);
            var first = RenderClip(lane, clip, 48);
            Assert.That(Peak(first), Is.GreaterThan(0.001f));

            rig.DoubleClick(rig.At(lane, 0, 6));          // the arrangement's roll
            rig.Roll.GhostBox.SelectedIndex = 2;
            rig.Roll.LowerBox.SelectedIndex = 1;
            Settle();
            rig.Roll.StepBox.IsChecked = true;
            rig.Roll.StepBox.IsChecked = false;
            rig.Window.ShowPianoRoll();                    // and the Clip tab's
            ClipView.Page!.Edit(clip);
            Settle();
            rig.Click(rig.Of(rig.Panel.CloseButton));
            Assert.That(Snapshot(clip), Is.EqualTo(before), "looking at the notes changes nothing of the clip");
            var second = RenderClip(lane, clip, 48);
            Assert.That(second, Is.EqualTo(first), "and the render is the same bits");
        }

        // ------------------------------------------------------------------ UX45: one piano roll (the Session's own roll window is gone)

        /// <summary>The studio window on its Session tab with a clip in the first slot (made by a double click on the empty slot).</summary>
        sealed class SessionRoll : IDisposable
        {
            public MainWindow Window { get; }
            public SessionView View { get; }
            public IClip Clip { get; }
            readonly bool looping;

            public SessionRoll()
            {
                Dialogs.Responder = (m, c, b) => UserAnswer.No;
                looping = Core.Looping;
                Core.ExecuteCommand(BuzzCommand.Stop);
                Core.Modified = false;
                Core.ExecuteCommand(BuzzCommand.NewFile);
                Settle();
                Rig.Machine("Neo Poly", "Lead");
                Core.SessionLayout.Ensure();
                Window = new MainWindow(Studio.Host) { Width = 1280, Height = 900 };
                ToolTip.SetServiceEnabled(Window, false);
                Window.Show();
                var tab = Window.Tabs.Items.Cast<TabItem>().Single(t => (string)t.Header == "Session");
                tab.IsSelected = true;
                Settle();
                View = (SessionView)tab.Content!;
                MachineViewTests.DoubleClick(Window, Of(View.SlotAt(0, 0), 0.85));      // an empty slot (not its ■): a new clip
                Settle();
                Clip = Core.SessionLayout.ClipAt(0, 0);
                Assert.That(Clip, Is.Not.Null);
            }

            public Point Of(Avalonia.Controls.Control c, double fx = 0.5) => c.TranslatePoint(new Point(c.Bounds.Width * fx, c.Bounds.Height / 2), Window)!.Value;

            /// <summary>⌘ + double-click on the clip's slot: its notes.</summary>
            public void OpenNotes()
            {
                MachineViewTests.DoubleClick(Window, Of(View.SlotAt(0, 0)), MouseButton.Left, Cmd);
                Settle();
            }

            public void Dispose()
            {
                foreach (var w in FloatingRoll.OpenWindows) w.Close();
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

        [AvaloniaTest]
        public void CommandDoubleClickOnASessionClipOpensTheDetailPanelsRollNotAWindowOfItsOwn()
        {
            using var rig = new SessionRoll();
            var detail = rig.Window.Detail;
            Assert.That(detail.IsPianoRoll, Is.False, "the Tracker is the page before");
            rig.OpenNotes();
            Assert.That(detail.IsOpen && detail.IsPianoRoll, Is.True, "the detail panel is open on its Piano Roll page");
            Assert.That(ClipView.Page!.Clip, Is.SameAs(rig.Clip), "on the clip that was double-clicked");
            Assert.That(ClipView.Page.Roll.Roll?.Clip, Is.SameAs(rig.Clip));
            Assert.That(FloatingRoll.OpenWindows, Is.Empty, "no second roll in a window of its own");

            // The slot's menu and the clip panel's button go the same way.
            detail.SetPage(false);
            rig.View.EditNotes(Core.SessionLayout.SequenceOf(0), rig.Clip);
            Assert.That(detail.IsPianoRoll, Is.True, "Edit Notes… opens the same page");
            Assert.That(FloatingRoll.OpenWindows, Is.Empty);
        }

        [AvaloniaTest]
        public void TheRollOfTheDetailPanelFloatsInAWindowAndBothFollowTheSameNotes()
        {
            using var rig = new SessionRoll();
            var detail = rig.Window.Detail;
            Assert.That(detail.FloatButton.IsVisible, Is.False, "the Float button belongs to the Piano Roll page");
            rig.OpenNotes();
            Assert.That(detail.FloatButton.IsVisible, Is.True);
            Assert.That(detail.FloatButton.IsEffectivelyEnabled, Is.True);

            var floated = detail.FloatRoll();
            Settle();
            Assert.That(floated, Is.Not.Null);
            Assert.That(FloatingRoll.OpenWindows.Single(), Is.SameAs(floated));
            Assert.That(floated.Roll.Roll!.Clip, Is.SameAs(rig.Clip));
            Assert.That(floated.Title, Does.Contain(rig.Clip.Name));
            Assert.That(detail.FloatRoll(), Is.SameAs(floated), "one window per clip: a second Float brings it forward");

            floated.Roll.Roll.AddNote(8 * TB, 72);
            Settle();
            ClipView.Page!.Roll.Poll();
            Assert.That(Core.SessionLayout.NotesOf(rig.Clip).Select(n => n.Note), Is.EqualTo(new[] { 72 }));
            Assert.That(ClipView.Page.Roll.Roll!.Notes.Select(n => n.Note), Is.EqualTo(new[] { 72 }), "the docked roll shows what the floated one wrote");

            floated.Close();
            Settle();
            Assert.That(FloatingRoll.OpenWindows, Is.Empty);
        }

        [AvaloniaTest]
        public void EveryEditTheSessionsOldRollWindowOfferedWorksInTheOneRollAndIsOneUndoStep()
        {
            using var rig = new SessionRoll();
            var clip = rig.Clip;
            rig.OpenNotes();
            var roll = ClipView.Page!.Roll;
            var notes = roll.Roll!;
            string State() => string.Join(";", Core.SessionLayout.NotesOf(clip).Select(n => $"{n.Time}.{n.Duration}.{n.Note}.{n.Velocity}"));

            // An edit changes the Session's clip and takes one step of the song's history; one undo puts it back, one redo again.
            void Step(string what, Action edit)
            {
                string before = State();
                int undos = Undos;
                var selected = notes.Selection.ToArray();
                edit();
                Settle();
                string after = State();
                Assert.That(after, Is.Not.EqualTo(before), what + ": it changed the clip");
                Assert.That(Undos, Is.EqualTo(undos + 1), what + ": one step");
                notes.Source.Undo();
                roll.Poll();
                Assert.That(State(), Is.EqualTo(before), what + ": one undo takes all of it back");
                Assert.That(Core.SongCore.ActionStack.CanRedo, Is.True, what + ": and it is redoable");
                notes.Source.Redo();
                roll.Poll();
                Assert.That(State(), Is.EqualTo(after), what + ": redo brings it back");
                notes.SelectOnly(selected.Where(i => i < notes.Notes.Count));       // an undo or redo leaves nothing selected: the next step goes on with what this one had
            }

            Step("draw a note", () => notes.AddNote(0, 60));
            Step("draw another", () => notes.AddNote(4 * TB, 64));
            Step("draw one off the grid", () => notes.AddNote(8 * TB + 37, 67, grid: 1));
            Assert.That(notes.Notes.Count, Is.EqualTo(3));

            notes.SelectAll();
            Assert.That(notes.Selection.Count, Is.EqualTo(3), "Select all");
            Step("softer", () => notes.ChangeVelocity(-8));
            Step("louder", () => notes.ChangeVelocity(8));
            Step("move", () => notes.MoveSelected(TB, 2));
            Step("resize", () => notes.ResizeSelected(TB));
            Step("arrow keys move the selection", () => Assert.That(notes.HandleKey(Key.Up, KeyModifiers.None), Is.True));
            Step("duplicate", () => notes.DuplicateSelected());
            notes.SelectOnly(new[] { notes.Notes.ToList().FindIndex(n => n.Time % TB != 0) });       // the note drawn off the grid
            Step("quantize", () => { notes.Grid = TB; notes.Quantize(); });
            Step("delete", () => notes.DeleteSelected());
            notes.SelectAll();
            Step("cut", () => Assert.That(notes.CutSelected(), Is.True));
            notes.DeselectAll();
            Assert.That(notes.Selection, Is.Empty, "Deselect all");

            // Keys: Ctrl+Z (Command on macOS) in the roll is that one step too.
            string pre = State();
            notes.AddNote(12 * TB, 70);
            Settle();
            Assert.That(notes.HandleKey(Key.Z, KeyModifiers.Control), Is.True);
            roll.Poll();
            Assert.That(State(), Is.EqualTo(pre));
        }

        [AvaloniaTest]
        public void TheOneRollHasTheFineGridStepsAndSelectAllOfTheOldWindow()
        {
            using var rig = new SessionRoll();
            rig.OpenNotes();
            var roll = ClipView.Page!.Roll;
            var labels = roll.GridBox.Items.Cast<object>().Select(o => o.ToString()).ToList();
            Assert.That(labels.Take(4), Is.EqualTo(new[] { "Grid: row", "Grid: beat", "Grid: bar", "Grid: off" }), "the first four are where they were");
            foreach (var (label, divisor) in new[] { ("Grid: 1/8", 2), ("Grid: 1/16", 4), ("Grid: 1/32", 8) })
            {
                roll.GridBox.SelectedIndex = labels.IndexOf(label);
                Settle();
                Assert.That(roll.Roll!.Grid, Is.EqualTo(4 * TB / divisor), label);
            }
            var all = roll.Toolbar.Overflow.Concat(roll.Toolbar.Main).OfType<Button>().Single(b => Equals(b.Content, "Select All"));
            roll.Roll!.AddNote(0, 60);
            roll.Roll.AddNote(4 * TB, 64);
            roll.Roll.DeselectAll();
            all.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.That(roll.Roll.Selection.Count, Is.EqualTo(2), "Select All (⌘A) is under More");
        }

        [AvaloniaTest]
        public void FoldGrowsTheLanesToFillTheViewUpToAReadableMaximumAndOffPutsThemBack()
        {
            using var rig = new SessionRoll();
            var clip = rig.Clip;
            Core.SessionLayout.EditNotes(clip, null, Enumerable.Range(0, 20).Select(i => N(i, 40 + 2 * i)).ToArray());
            rig.Window.Detail.ShowPage(true, true);
            ClipView.Edit(clip);
            Settle();
            var roll = ClipView.Page!.Roll;
            roll.Poll();
            var notes = roll.Roll!;
            double h = roll.Scroll.Viewport.Height;
            Assert.That(h, Is.GreaterThan(200), "a maximised page has room");
            Assert.That(notes.RowHeight, Is.EqualTo(TrackerRollRows), "all 128 keys: the standard rows");

            roll.FoldBox.SelectedIndex = 1;       // used
            Settle();
            int rows = notes.Rows!.Count;
            Assert.That(rows, Is.EqualTo(20));
            Assert.That(notes.RowHeight, Is.EqualTo(Math.Clamp(Math.Floor(h / rows), TrackerRollRows, 40)), "the lanes grow to fill the view");
            Assert.That(notes.RowHeight, Is.GreaterThan(TrackerRollRows));
            Assert.That(rows * notes.RowHeight, Is.LessThanOrEqualTo(h), "and fit in it");

            // Few lanes (a kit's seven): a readable maximum, not a wall.
            notes.SelectAll();
            notes.DeleteSelected();
            for (int i = 0; i < 3; i++) notes.AddNote(i * TB, 36 + i);
            roll.Poll();
            Settle();
            Assert.That(notes.Rows!.Count, Is.EqualTo(3));
            Assert.That(notes.RowHeight, Is.EqualTo(40), "the readable maximum");

            roll.FoldBox.SelectedIndex = 0;
            Settle();
            Assert.That(notes.RowHeight, Is.EqualTo(TrackerRollRows), "Fold off: the standard rows again");
        }

        const double TrackerRollRows = 13;

        static string Snapshot(IClip clip) =>
            string.Join(";", clip.Columns.Select(c => c.Parameter?.Name + "/" + c.Track + ":" + string.Join(",", c.GetEvents(int.MinValue, int.MaxValue).Select(e => $"{e.Time}.{e.Value}.{e.Duration}"))));
    }
}
