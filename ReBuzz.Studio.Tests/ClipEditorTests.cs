// Fork (docs/specs/studio-mvp.md S6): the Modern Pattern Editor in the studio's Clip tab, headless:
// keyboard entry of notes and automation, the editor's data in the engine, edit commands (transpose,
// interpolate, copy and paste), undo, playing the clip through the engine, and screenshots.

using System;
using System.Linq;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using ReBuzz.Studio.Shell.Design;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Threading;
using BuzzGUI.Common;
using BuzzGUI.Interfaces;
using ReBuzz.Audio;
using ReBuzz.Core;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Views;
using NeoBuzz.TestSupport;

namespace ReBuzz.Studio.Tests
{
    using Control = Avalonia.Controls.Control;

    public class ClipEditorTests
    {
        const int Row = ClipEvent.TimeBase;      // a row at 4 rows a beat

        sealed class Setup
        {
            public MainWindow Window;
            public MachineCore Machine;
            public IClip Clip;
            public Control EditorView;
        }

        static void Pump()
        {
            for (int i = 0; i < 3; i++)
            {
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
        }

        /// <summary>A Neo Poly with an empty 4-beat clip, shown in the Clip tab with the keyboard on its grid.</summary>
        static Setup Open(string name)
        {
            // Keyboard entry of values is checked in hex, Buzz's (the decimal entry is UxP3cTests'); the studio's default is decimal.
            ValueDisplay.Base = ValueBase.Hex;
            var core = Studio.Host.Core;
            core.SongCore.CreateMachine("Neo Poly", null, name, null, null, null, -1, 0.3f, 0.3f);
            var machine = core.SongCore.MachinesList.First(m => m.Name == name);
            machine.CreateClip("00", 16);
            var clip = machine.Clips.First(p => p.Name == "00");

            var window = new MainWindow(Studio.Host) { Width = 1280, Height = 800 };
            window.Show();
            Pump();
            window.Detail.Show(true);       // the Tracker over the whole window, as the tab was: the tests click its grid
            ClipView.Edit(clip);
            Pump();
            var page = ClipView.Page;
            Assert.That(page, Is.Not.Null, "the Clip tab is there");
            Assert.That(page.Clip, Is.EqualTo(clip), "it shows the clip");
            var view = page.EditorControl;
            Assert.That(view, Is.Not.Null, "the Modern Pattern Editor's view is in the tab");
            dynamic dview = view;
            ((Control)dview.TrackerGrid.Body).Focus();
            Pump();
            return new Setup { Window = window, Machine = machine, Clip = clip, EditorView = view };
        }

        static void Close(Setup s)
        {
            ValueDisplay.Base = ValueDisplay.Default;
            Studio.Host.Core.Modified = false;      // else closing asks to save, and the window stays open
            s.Window.Close();
            Pump();
            Studio.Host.Core.SongCore.DeleteMachines(new[] { s.Machine });
        }

        static void Key(Setup s, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            s.Window.KeyPressQwerty(key, modifiers);
            s.Window.KeyReleaseQwerty(key, modifiers);
            Pump();
        }

        static void Keys(Setup s, params PhysicalKey[] keys)
        {
            foreach (var k in keys) Key(s, k);
        }

        /// <summary>The editor's events for a parameter (by name) and track: (time, value).</summary>
        static (int Time, int Value)[] Events(IClip clip, string parameter, int track = 0)
        {
            var columns = clip.ClipEditorMachineEvents.ToList();
            var machine = clip.Machine;
            int found = 0;
            foreach (var c in columns)
            {
                if (c.Parameter.Name != parameter) continue;
                if (found++ == track)
                    return c.Events.Select(e => (e.Time, e.Value)).OrderBy(e => e.Time).ToArray();
            }
            return null;
        }

        /// <summary>
        /// Puts the cursor on a column by its name, at its first row and first digit, showing it first when + Automation hides it
        /// (the nth column of that name, tracks and globals in the order shown).
        /// </summary>
        static void GoTo(Setup s, string label, int nth = 0) => EditorNav.GoTo(s.EditorView, label, Pump, nth);

        static dynamic Grid(Setup s) => ((dynamic)s.EditorView).TrackerGrid;

        static Control Body(Setup s) => (Control)Grid(s).Body;

        /// <summary>Types C, E, G and a note off on track 0's Note column, from row 0.</summary>
        static void TypeChord(Setup s)
        {
            // The cursor starts on track 0's Note column: the notes' columns come first (ux-overhaul.md P3c).
            Keys(s, PhysicalKey.Z, PhysicalKey.C, PhysicalKey.B, PhysicalKey.Digit1);
        }

        [AvaloniaTest]
        public void NotesAndAutomationTypedOnTheKeyboardAreTheEditorsData()
        {
            var s = Open("PE Keys");
            try
            {
                Studio.Screenshot(s.Window, "clip-editor-empty");

                // Tab: from the globals to track 0, its Note column. Z, C, B: C, E, G at the base octave.
                TypeChord(s);
                Studio.Screenshot(s.Window, "clip-editor-notes");
                var notes = Events(s.Clip, "Note");
                Assert.That(notes, Is.EqualTo(new[] { (0, BuzzNote.Parse("C-4")), (Row, BuzzNote.Parse("E-4")), (2 * Row, BuzzNote.Parse("G-4")), (3 * Row, BuzzNote.Off) }),
                    "notes at the base octave (4), then 1 for a note off, a row each");

                // The globals' first column (Voice mode, hidden while it is empty): row 4, the low digit, 2.
                GoTo(s, "Voice mode");
                Keys(s, PhysicalKey.ArrowDown, PhysicalKey.ArrowDown, PhysicalKey.ArrowDown, PhysicalKey.ArrowDown, PhysicalKey.ArrowRight, PhysicalKey.Digit2);
                Assert.That(Events(s.Clip, "Voice mode"), Is.EqualTo(new[] { (4 * Row, 2) }), "automation of a global parameter");

                // A word: Uni detune (the fourth column), its second digit: 3 → 0300. (Home keeps the
                // digit, as in WPF: from Voice mode's second digit, six to the right.)
                GoTo(s, "Uni detune");
                Key(s, PhysicalKey.ArrowRight);
                Key(s, PhysicalKey.Digit3);
                Assert.That(Events(s.Clip, "Uni detune"), Is.EqualTo(new[] { (0, 0x300) }), "a word's second digit");
                Studio.Screenshot(s.Window, "clip-editor-typed");

                // The editor's data (what songs save) has them too.
                var data = s.Machine.EditorMachine != null ? Studio.Host.Core.MachineManager.GetMachineData(s.Machine.EditorMachine) : null;
                Assert.That(data, Is.Not.Null.And.Length.GreaterThan(10));
                Assert.That(data[0], Is.EqualTo(255), "the Modern Pattern Editor's own format, as on Windows");

                // Period clears a value; Delete deletes the row (the rows below move up).
                GoTo(s, "Note");
                Key(s, PhysicalKey.Period);
                Assert.That(Events(s.Clip, "Note").Select(e => e.Time), Is.EqualTo(new[] { Row, 2 * Row, 3 * Row }), "period clears C-4");
                Key(s, PhysicalKey.ArrowUp);
                Key(s, PhysicalKey.Delete);
                Assert.That(Events(s.Clip, "Note").Select(e => e.Time), Is.EqualTo(new[] { 0, Row, 2 * Row }), "delete moves the rows up");
            }
            finally
            {
                Close(s);
            }
        }

        [AvaloniaTest]
        public void NotesShowAndTypeAsPreferencesNameThem()
        {
            // Fork (ux-overhaul.md §3.5): Preferences ▸ General ▸ Note names names the tracker's notes (three characters in each
            // naming) and its base octaves; an octave typed is the octave shown. The clip's values are Buzz's, unchanged.
            var naming = NoteNames.Naming;
            var s = Open("PE Names");
            try
            {
                TypeChord(s);       // Buzz's C-4, E-4, G-4 (MIDI 48, 52, 55) and an off
                dynamic vm = ((dynamic)s.EditorView).Editor.SelectedMachine.SelectedClip;
                string[] NoteColumn()
                {
                    System.Collections.Generic.Dictionary<string, string[]> shown = Shown(vm);
                    return shown.Where(kv => kv.Key.EndsWith("/Note")).Select(kv => kv.Value).First();
                }
                string FirstOctave() => ((System.Collections.Generic.IEnumerable<string>)((dynamic)s.EditorView).OctaveTexts).First();
                foreach (var (n, want, lowest) in new[]
                {
                    (NoteNaming.Buzz, new[] { "C-4", "E-4", "G-4", "off" }, "0"),
                    (NoteNaming.Scientific, new[] { "C-3", "E-3", "G-3", "off" }, "-1"),
                    (NoteNaming.C3, new[] { "C-2", "E-2", "G-2", "off" }, "-2"),
                })
                {
                    NoteNames.Naming = n;
                    Pump();
                    Assert.That(NoteColumn(), Is.EqualTo(want), $"{n}: the Note column");
                    Assert.That(FirstOctave(), Is.EqualTo(lowest), $"{n}: the base octaves");
                }
                var values = new[] { BuzzNote.Parse("C-4"), BuzzNote.Parse("E-4"), BuzzNote.Parse("G-4"), BuzzNote.Off };
                Assert.That(Events(s.Clip, "Note").Select(e => e.Value), Is.EqualTo(values), "the clip's values don't change");
                Studio.Screenshot(s.Window, "clip-editor-note-names");

                // 5 typed on the first note's octave digit (C3 naming): C-5 as shown, Buzz's C-7.
                Key(s, PhysicalKey.PageUp);
                Key(s, PhysicalKey.ArrowRight);
                Key(s, PhysicalKey.Digit5);
                Assert.That(Events(s.Clip, "Note")[0].Value, Is.EqualTo(BuzzNote.Parse("C-7")), "the octave shown is the octave typed");
                Assert.That(NoteColumn()[0], Is.EqualTo("C-5"));
                // 9 is past Buzz's highest octave in C3 naming (its 11): nothing changes.
                Key(s, PhysicalKey.PageUp);
                Key(s, PhysicalKey.Digit9);
                Assert.That(Events(s.Clip, "Note")[0].Value, Is.EqualTo(BuzzNote.Parse("C-7")), "an octave Buzz doesn't have is refused");
            }
            finally
            {
                NoteNames.Naming = naming;
                Close(s);
            }
        }

        [AvaloniaTest]
        public void TransposeInterpolateCopyPasteAndUndo()
        {
            var s = Open("PE Edits");
            var core = Studio.Host.Core;
            int songActions = core.SongCore.ActionStack.Actions.Count();
            try
            {
                TypeChord(s);
                // Select the chord (rows 0–2): back to row 0, Shift+Down twice. Shift+Add: up a semitone.
                Keys(s, PhysicalKey.ArrowUp, PhysicalKey.ArrowUp, PhysicalKey.ArrowUp, PhysicalKey.ArrowUp);
                Key(s, PhysicalKey.ArrowDown, RawInputModifiers.Shift);
                Key(s, PhysicalKey.ArrowDown, RawInputModifiers.Shift);
                Key(s, PhysicalKey.NumPadAdd, RawInputModifiers.Shift);
                Assert.That(Events(s.Clip, "Note").Select(e => BuzzNote.TryToString(e.Value)), Is.EqualTo(new[] { "C#4", "F-4", "G#4", "off" }), "transposed a semitone");
                Key(s, PhysicalKey.NumPadAdd, RawInputModifiers.Control | RawInputModifiers.Shift);
                Assert.That(Events(s.Clip, "Note").Select(e => BuzzNote.TryToString(e.Value)), Is.EqualTo(new[] { "C#5", "F-5", "G#5", "off" }), "and an octave");

                // Copy the selection (the Edit menu's Copy, through the page), paste at row 8 (Ctrl+V).
                Assert.That(((IStudioEditTarget)ClipView.Page).Copy(), Is.True, "Copy goes to the editor");
                Key(s, PhysicalKey.ArrowUp, RawInputModifiers.None);
                Keys(s, PhysicalKey.ArrowUp, PhysicalKey.ArrowUp);
                for (int i = 0; i < 8; i++) Key(s, PhysicalKey.ArrowDown);
                Key(s, PhysicalKey.V, RawInputModifiers.Control);
                Studio.Screenshot(s.Window, "clip-editor-pasted");
                Assert.That(Events(s.Clip, "Note").Select(e => (e.Time, BuzzNote.TryToString(e.Value))),
                    Is.EqualTo(new[] { (0, "C#5"), (Row, "F-5"), (2 * Row, "G#5"), (3 * Row, "off"), (8 * Row, "C#5"), (9 * Row, "F-5"), (10 * Row, "G#5") }), "pasted at row 8");

                // Interpolate: Uni detune 0000 at row 0 and 0300 at row 8, select them, Alt+I.
                GoTo(s, "Uni detune");
                Key(s, PhysicalKey.Digit0);
                for (int i = 0; i < 7; i++) Key(s, PhysicalKey.ArrowDown);
                Key(s, PhysicalKey.ArrowRight);
                Key(s, PhysicalKey.Digit3);
                Assert.That(Events(s.Clip, "Uni detune"), Is.EqualTo(new[] { (0, 0), (8 * Row, 0x300) }));
                Key(s, PhysicalKey.PageUp);
                for (int i = 0; i < 8; i++) Key(s, PhysicalKey.ArrowDown, RawInputModifiers.Shift);
                Key(s, PhysicalKey.I, RawInputModifiers.Alt);
                var ramp = Events(s.Clip, "Uni detune");
                Assert.That(ramp.Select(e => e.Time), Is.EqualTo(Enumerable.Range(0, 9).Select(i => i * Row)), "a value on every row between");
                Assert.That(ramp.Select(e => e.Value), Is.Ordered.Ascending);
                Assert.That(ramp[4].Value, Is.EqualTo((int)(769 * 0.5)), "linear, as the WPF editor computes it");
                Studio.Screenshot(s.Window, "clip-editor-interpolated");

                // Undo (the editor's own stack, as on Windows) takes the interpolation back, then the second digit.
                Key(s, PhysicalKey.Z, RawInputModifiers.Control);
                Assert.That(Events(s.Clip, "Uni detune"), Is.EqualTo(new[] { (0, 0), (8 * Row, 0x300) }), "undo");
                Key(s, PhysicalKey.Z, RawInputModifiers.Control);
                Assert.That(Events(s.Clip, "Uni detune"), Is.EqualTo(new[] { (0, 0) }), "undo again");
                Key(s, PhysicalKey.Y, RawInputModifiers.Control);
                Assert.That(Events(s.Clip, "Uni detune"), Is.EqualTo(new[] { (0, 0), (8 * Row, 0x300) }), "redo");
                // The page's hooks for the shell's Edit menu reach the same stack.
                var page = ClipView.Page;
                Assert.That(page.CanUndo, Is.True);
                page.Undo();
                Assert.That(Events(s.Clip, "Uni detune"), Is.EqualTo(new[] { (0, 0) }), "the page's undo");
                page.Redo();
                Assert.That(Events(s.Clip, "Uni detune"), Is.EqualTo(new[] { (0, 0), (8 * Row, 0x300) }), "the page's redo");
                Assert.That(core.SongCore.ActionStack.Actions.Count(), Is.EqualTo(songActions), "the song's own undo stack isn't touched");
            }
            finally
            {
                Close(s);
            }
        }

        [AvaloniaTest]
        public void TheClipPlaysThroughTheEngineAndTheCursorFollows()
        {
            var s = Open("PE Play");
            var core = Studio.Host.Core;
            var song = core.SongCore;
            ISequence seq = null;
            try
            {
                TypeChord(s);
                GoTo(s, "Voice mode");
                Keys(s, PhysicalKey.ArrowDown, PhysicalKey.ArrowDown, PhysicalKey.ArrowRight, PhysicalKey.Digit1);
                Assert.That(Events(s.Clip, "Voice mode"), Is.EqualTo(new[] { (2 * Row, 1) }));
                var voiceMode = s.Machine.ParameterGroups[1].Parameters.First(p => p.Name == "Voice mode");
                Assert.That(voiceMode.GetValue(0), Is.EqualTo(0));

                var master = song.Machines.First(m => m.DLL.Info.Type == MachineType.Master);
                if (!s.Machine.Outputs.Any(c => c.Destination == master))
                    song.ConnectMachines(s.Machine, master, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                song.AddSequence(s.Machine, song.Sequences.Count);
                seq = song.Sequences.Last();
                seq.SetEvent(0, new SequenceEvent(SequenceEventType.PlayClip, s.Clip));

                var (peak, played) = Render(core, untilTick: 8);
                Assert.That(played, Is.GreaterThanOrEqualTo(8));
                // The play cursor: the clip plays at tick 8 now (row 8).
                Grid(s).TimerUpdate();
                Pump();
                Studio.Screenshot(s.Window, "clip-editor-playing");
                var (peak2, _) = Render(core, untilTick: 16, continuing: true);
                Assert.That(Math.Max(peak, peak2), Is.GreaterThan(0.01f), "the notes sound (Neo Poly through the Master)");
                Assert.That(voiceMode.GetValue(0), Is.EqualTo(1), "the automation reached the machine");
            }
            finally
            {
                lock (ReBuzzCore.AudioLock) core.Playing = false;
                if (seq != null) song.RemoveSequence(seq);
                Close(s);
            }
        }

        /// <summary>
        /// Renders the song (the agent's offline render: a WorkManager on this thread, under the
        /// audio lock) from tick 0 until the song reaches a tick; returns the peak and the tick reached.
        /// </summary>
        static (float Peak, int Tick) Render(ReBuzzCore core, int untilTick, bool continuing = false)
        {
            var song = core.SongCore;
            var buffer = new float[512];
            float peak = 0;
            lock (ReBuzzCore.AudioLock)
            {
                var wm = Studio.Own(new WorkManager(core, new WorkThreadEngine(1), 0, core.EngineSettings));
                if (!continuing)
                {
                    core.Playing = false;
                    core.Looping = false;
                    song.LoopStart = 0;
                    song.LoopEnd = 16;
                    song.SongEnd = 16;
                    song.PlayPosition = 0;
                    ReBuzzCore.masterInfo.PosInTick = 0;
                    var sub = ReBuzzCore.subTickInfo;
                    sub.PosInSubTick = 0;
                    sub.CurrentSubTick = 0;
                    sub.SubTickReminderCounter = 0;
                    core.Playing = true;
                    var info = ReBuzzCore.masterInfo;
                    for (int guard = 0; !core.Playing && guard < 100000; guard++)
                    {
                        int pos = info.PosInTick;
                        int n = pos == 0 ? 1 : Math.Clamp(info.SamplesPerTick - pos, 1, 256);
                        wm.MainAudioFillBuffer(buffer, 0, n * 2);
                    }
                }
                Assert.That(core.Playing, Is.True, "playing");
                for (int blocks = 0; blocks < 20000 && core.Playing && song.PlayPosition < untilTick; blocks++)
                {
                    wm.MainAudioFillBuffer(buffer, 0, 512);
                    foreach (var x in buffer) peak = Math.Max(peak, Math.Abs(x));
                }
            }
            return (peak, song.PlayPosition);
        }

        [AvaloniaTest]
        public void TheChoosersAndTheApiPickWhatTheTabEdits()
        {
            var s = Open("PE Choose");
            var core = Studio.Host.Core;
            try
            {
                var page = ClipView.Page;
                // A second clip, made by the editor's Ctrl+Return (as on Windows), is shown.
                Key(s, PhysicalKey.Enter, RawInputModifiers.Control);
                var second = s.Machine.Clips.FirstOrDefault(p => p.Name == "01");
                Assert.That(second, Is.Not.Null, "Ctrl+Return made clip 01");
                Assert.That(page.Clip, Is.EqualTo(second), "and the tab shows it");

                // The API other views use: another tab in front, then Edit(clip) brings the Clip tab back.
                var detail = s.Window.Detail;
                detail.Close();
                Pump();
                ClipView.Edit(s.Clip);
                Pump();
                Assert.That(page.Clip, Is.EqualTo(s.Clip));
                Assert.That(detail.IsOpen, Is.True, "the Tracker is open");

                // As the Session View opens a double-clicked clip: the engine's clip editor clip,
                // then ActiveView. The tab follows both.
                detail.Close();
                Pump();
                core.SetClipEditorClip(second);
                core.ActiveView = BuzzView.ClipView;
                Pump();
                Assert.That(page.Clip, Is.EqualTo(second), "SetClipEditorClip picks the clip");
                Assert.That(detail.IsOpen, Is.True, "ActiveView = ClipView opens the Tracker");
                ClipView.Edit(s.Clip);
                Pump();
                Assert.That(core.ClipEditorClip, Is.EqualTo(s.Clip), "the engine's clip editor clip");

                // Another machine, without clips: the tab says so and offers New clip.
                core.SongCore.CreateMachine("Neo Wave", null, "PE Empty", null, null, null, -1, 0.5f, 0.5f);
                var other = core.SongCore.MachinesList.First(m => m.Name == "PE Empty");
                ClipView.Edit(other);
                Pump();
                Assert.That(page.Machine, Is.EqualTo(other));
                Assert.That(page.EditorControl, Is.Null, "no editor yet: the machine has no clips");
                Studio.Screenshot(s.Window, "clip-editor-no-clips");
                var button = page.GetLogicalDescendants().OfType<Button>().First(b => b.Content as string == "New clip");
                button.Command?.Execute(null);
                button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Pump();
                Assert.That(other.Clips.Count, Is.EqualTo(1), "New clip made one");
                Assert.That(page.EditorControl, Is.Not.Null, "and its editor is shown");
                Assert.That(page.Clip, Is.EqualTo(other.Clips[0]));
                // The shell's Edit menu: the new editor has nothing to undo, so the song's history takes Undo.
                IStudioEditTarget target = page;
                Assert.That(target.Undo(), Is.False, "nothing to undo in this editor");
                Assert.That(target.Copy(), Is.False, "nothing selected to copy");
                core.SongCore.DeleteMachines(new[] { (MachineCore)other });
                Pump();
            }
            finally
            {
                Close(s);
            }
        }

        [AvaloniaTest]
        public void TheHeadersStayOverTheirColumnsInView()
        {
            // Gallery mac-051 cut "Closed hat tune" at the left, mac-052 the set label "Pad / Track" at the right.
            var s = Open("PE Headers");
            try
            {
                var grid = Grid(s);
                // Every parameter's column shown (the empty ones wait behind + Automation), as a set wider than the view needs.
                ((dynamic)s.EditorView).ShowAllAutomation();
                Pump();
                double view = (double)grid.HeaderWidth;
                int wide = -1;
                for (int i = 0; i < (int)grid.ColumnSetCount && wide < 0; i++)
                {
                    var span = ((double Left, double Right))grid.SetSpan(i);
                    if (span.Right - span.Left > view + 300) wide = i;
                }
                Assert.That(wide, Is.GreaterThanOrEqualTo(0), "Neo Poly's parameters make a set wider than the view");

                // Scrolled into the middle of that set: its label is over the part in view.
                var start = ((double Left, double Right))grid.SetSpan(wide);
                grid.ScrollSideways(start.Left + 150);
                Pump();
                var label = (Rect)grid.SetLabelBounds(wide);
                Assert.That(label.Left, Is.GreaterThanOrEqualTo(0), "the set label starts in view");
                Assert.That(label.Right, Is.LessThanOrEqualTo(view), "and ends in view");
                Assert.That(label.Center.X, Is.EqualTo(view / 2).Within(view / 4), "centred over the part in view");

                // A column half scrolled out at the left: a column is as wide as its two-line name now (ux-overhaul.md P3c), so the
                // name can't leave its column; it stays whole inside it, and is two lines of 11 pt at most.
                int column = 3;
                double cw = (double)grid.ColumnWidth(wide, column);
                double contentX = (double)grid.ColumnX(wide, column) + (double)grid.SidewaysOffset;
                grid.ScrollSideways(contentX + cw * 0.4);                 // its left 40% out of view
                Pump();
                double cx = (double)grid.ColumnX(wide, column);
                Assert.That(cx, Is.LessThan(0), "the column starts out of view");
                var name = (Rect)grid.ColumnLabelBounds(wide, column);
                Assert.That(name.Left, Is.GreaterThanOrEqualTo(cx - 0.01), "its name starts inside its column");
                Assert.That(name.Right, Is.LessThanOrEqualTo(cx + cw + 0.01), "and ends inside it");
                Assert.That(name.Height, Is.LessThanOrEqualTo(2 * 11 * 1.5), "on two lines of 11 pt at most");
                Studio.Screenshot(s.Window, "clip-editor-headers-scrolled");
            }
            finally
            {
                Close(s);
            }
        }

        [AvaloniaTest]
        public void TheMouseMovesTheCursorAndSelects()
        {
            var s = Open("PE Mouse");
            try
            {
                var grid = Grid(s);
                var body = Body(s);
                // Track 0's Note column is the first column set's first column (the notes come first): row 5.
                Point at = grid.FieldCenter(0, 0, 1, 1);
                grid.MakeVisible(new Rect(at.X - 200, at.Y, 400, 1));      // well inside the view, clear of the scroll bar
                Pump();
                var p = body.TranslatePoint(at, s.Window).Value;
                s.Window.MouseDown(p, MouseButton.Left);
                s.Window.MouseUp(p, MouseButton.Left);
                Pump();
                dynamic cursor = grid.Cursor;
                Assert.That(((int)cursor.ColumnSet, (int)cursor.Column, (int)cursor.Beat, (int)cursor.RowInBeat), Is.EqualTo((0, 0, 1, 1)), "a click puts the cursor there");

                // Drag down three rows: a selection. (The click centred its row, so the points are worked out again.)
                p = body.TranslatePoint(at, s.Window).Value;
                Point qAt = grid.FieldCenter(0, 1, 2, 0);
                var q = body.TranslatePoint(qAt, s.Window).Value;
                s.Window.MouseDown(p, MouseButton.Left);
                s.Window.MouseMove(q);
                s.Window.MouseUp(q, MouseButton.Left);
                Pump();
                var selection = ((dynamic)s.EditorView).Editor.Control.CurrentClip.Selection;
                Assert.That((bool)selection.Active, Is.True, "dragging selects");
                Studio.Screenshot(s.Window, "clip-editor-selection");
            }
            finally
            {
                Close(s);
            }
        }

        [AvaloniaTest]
        public void ClipPropertiesAddColumnsAndRowsPerBeat()
        {
            var s = Open("PE Props");
            try
            {
                dynamic editor = ((dynamic)s.EditorView).Editor;
                var lanes = ((System.Collections.Generic.IEnumerable<IParameter>)editor.ColumnChoices(s.Machine)).ToList();
                Assert.That(lanes.Any(p => p.Name.StartsWith("MIDI ")), Is.False, "the editor has no MIDI lanes of its own to add: a clip's notes are its Notes lane in the store");
                // The track's columns and Volume.
                var chosen = lanes.Where(p => p.Group.Type == ParameterGroupType.Track || p.Name == "Volume").ToList();
                editor.ApplyClipProperties(8, 8, "verse", chosen);
                Pump();
                Assert.That(s.Clip.Name, Is.EqualTo("verse"), "renamed");
                Assert.That(s.Clip.Length, Is.EqualTo(32), "8 beats");
                // Notes typed in the track's Note column, at 8 rows a beat: the events are a lane of the clip's columns in the store.
                GoTo(s, "Note");
                Keys(s, PhysicalKey.Z, PhysicalKey.X);
                var events = s.Clip.ClipEditorMachineEvents.First(c => c.Parameter.Name == "Note").Events.Select(e => (e.Time, e.Value)).ToArray();
                Assert.That(events, Is.EqualTo(new[] { (0, BuzzNote.Parse("C-4")), (ClipEvent.TimeBase / 2, BuzzNote.Parse("D-4")) }), "half a tick a row");
                var lane = s.Clip.Columns.Single(c => c.Type == ClipColumnType.Parameter && c.Parameter.Name == "Note" && c.Track == 0 && !c.Metadata.ContainsKey(ClipMeta.SessionAutomation));
                Assert.That(lane.GetEvents(int.MinValue, int.MaxValue).Select(e => (e.Time, e.Value)).ToArray(), Is.EqualTo(events), "the editor shows the store's lane, nothing of its own");
                var columns = s.Clip.ClipEditorMachineEvents.Select(c => c.Parameter.Name).ToList();
                Assert.That(columns, Does.Contain("Note").And.Contain("Volume"), "the columns chosen, beside the track's own");
                Studio.Screenshot(s.Window, "clip-editor-columns");
            }
            finally
            {
                Close(s);
            }
        }

        [AvaloniaTest]
        public void ASongsEditorDataSavesAndOpensUnchanged()
        {
            var s = Open("PE Song");
            var core = Studio.Host.Core;
            string dir = TestTemp.Path("rebuzz-studio-pe-" + System.Environment.ProcessId);
            System.IO.Directory.CreateDirectory(dir);
            try
            {
                TypeChord(s);
                byte[] before = core.MachineManager.GetMachineData(s.Machine.EditorMachine);
                SongFiles.Picker = save => null;
                Dialogs.Responder = (m, c, b) => UserAnswer.No;
                foreach (var ext in new[] { ".nbl" })
                {
                    string path = System.IO.Path.Combine(dir, "editor data" + ext);
                    SongFiles.Picker = save => path;
                    Assert.That(SongFiles.SaveAs().Result, Is.True);
                    Assert.That(SongFiles.Open(path).Result, Is.True);
                    Pump();
                    var machine = core.SongCore.MachinesList.First(m => m.Name == "PE Song");
                    Assert.That(machine.EditorMachine, Is.Not.Null, ext + ": the machine has its editor again");
                    Assert.That(core.MachineManager.GetMachineData(machine.EditorMachine), Is.EqualTo(before), ext + ": the editor's data, byte for byte");
                    Assert.That(Events(machine.Clips.First(), "Note").Length, Is.EqualTo(4), ext + ": the notes");
                    s.Machine = machine;
                    s.Clip = machine.Clips.First();
                }
                ClipView.Edit(s.Clip);
                Pump();
                Studio.Screenshot(s.Window, "clip-editor-reopened");
            }
            finally
            {
                SongFiles.Picker = null;
                Dialogs.Responder = null;
                Close(s);
                SongFiles.New().Wait();
            }
        }

        [AvaloniaTest]
        public void TheGridDrawsQuickly()
        {
            var s = Open("PE Speed");
            try
            {
                var window = s.Window;
                var body = Body(s);
                var times = new System.Collections.Generic.List<double>();
                for (int i = 0; i < 10; i++)
                {
                    body.InvalidateVisual();
                    window.CaptureRenderedFrame();
                    times.Add(((TimeSpan)Grid(s).LastRenderTime).TotalMilliseconds);
                }
                times.Sort();
                TestContext.Out.WriteLine($"Neo Poly's grid ({s.Machine.ParameterGroups[1].Parameters.Count} globals): median {times[5]:F1} ms to draw the beats in view");
                Assert.That(times[5], Is.LessThan(100), "a frame of beats draws in well under 100 ms");
            }
            finally
            {
                Close(s);
            }
        }

        [AvaloniaTest]
        public void TheToolbarsNumberBoxesShowTheirLargestValueWhole()
        {
            // Fork (ui-gallery.md, bug 6): Beats was a fixed 96-point box whose spinner left room for one digit and a half,
            // so a 32-beat clip showed "3:" (mac-053). UX20 (PA-2): the toolbar's boxes are the studio's number field; each is as
            // wide as its largest value in its own font.
            var s = Open("PE Boxes");
            try
            {
                s.Window.UpdateLayout();
                var boxes = s.EditorView.GetVisualDescendants().OfType<ReBuzz.Studio.Shell.Design.StudioNumberField>().Where(b => b.IsEffectivelyVisible).ToList();      // the keyboard mapping's are hidden
                Assert.That(boxes.Select(b => ToolTip.GetTip(b) as string), Does.Contain("Beats").And.Contain("Tracks"));
                Assert.That(s.EditorView.GetVisualDescendants().OfType<NumericUpDown>(), Is.Empty, "no stock spinners in the tracker");
                foreach (var box in boxes)
                {
                    Assert.That(box.Box.Bounds.Width, Is.GreaterThanOrEqualTo(box.TextWidthNeeded),
                        $"{ToolTip.GetTip(box)}: room for \"{box.Maximum}\" ({box.TextWidthNeeded:F1} pt) in its text ({box.Box.Bounds.Width:F1} pt)");
                }
                var beats = boxes.First(b => ToolTip.GetTip(b) as string == "Beats");
                beats.BeginEdit();
                beats.Box.Text = "32";           // a 32-beat clip, as the gallery's Arp
                beats.Commit();
                Pump();
                Assert.That(((dynamic)s.EditorView).Editor.SelectedMachine.SelectedClip.BeatCount, Is.EqualTo(32), "typing it changes the clip");
                Studio.Screenshot(s.Window, "clip-editor-beats-32");
            }
            finally
            {
                Close(s);
            }
        }

        /// <summary>The controls of the tracker's toolbar that are shown: buttons, toggles, boxes and combos above the grid.</summary>
        static System.Collections.Generic.List<Control> ToolbarControls(Setup s)
        {
            var grid = (Control)Grid(s);
            return s.EditorView.GetVisualDescendants().OfType<Control>()
                .Where(c => c.IsEffectivelyVisible && c.Bounds.Height > 0
                            && ((c is Button && c is not RepeatButton) || c is ComboBox || c is CheckBox || c is ReBuzz.Studio.Shell.Design.StudioNumberField || c is Slider)
                            && !grid.IsVisualAncestorOf(c) && c.GetVisualAncestors().OfType<ComboBox>().FirstOrDefault() == null && c.GetVisualAncestors().OfType<ReBuzz.Studio.Shell.Design.StudioNumberField>().FirstOrDefault() == null
                            && c.GetVisualAncestors().OfType<Button>().FirstOrDefault() == null && c.GetVisualAncestors().OfType<Slider>().FirstOrDefault() == null)
                .ToList();
        }

        /// <summary>How many rows the toolbar's controls make (their vertical centres more than 12 points apart), and where they are.</summary>
        static int RowsOf(Setup s, out string what)
        {
            var controls = ToolbarControls(s);
            var tops = controls.Select(c => c.TranslatePoint(new Point(0, c.Bounds.Height / 2), s.Window)!.Value.Y).OrderBy(y => y).ToList();
            var rows = new System.Collections.Generic.List<double>();
            foreach (var y in tops) if (rows.Count == 0 || y - rows[^1] > 12) rows.Add(y);
            what = "rows at y " + string.Join(", ", rows.Select(r => r.ToString("F0"))) + ": " + string.Join("; ", controls.Select(c =>
                $"{c.GetType().Name} {(c as ContentControl)?.Content} {c.TranslatePoint(new Point(0, 0), s.Window)!.Value.X:F0},{c.TranslatePoint(new Point(0, 0), s.Window)!.Value.Y:F0} {c.Bounds.Width:F0}x{c.Bounds.Height:F0}"));
            return rows.Count;
        }

        [AvaloniaTest]
        public void TheTrackerToolbarIsTwoRowsOfNamedStandardControls()
        {
            // UX20 (PA-4, A-047): at most two rows, in a window the size of the tests', with the keyboard mapping shown too; buttons that say
            // what they do (not C, K, + and -); the same combo for the base octave as for the others.
            var s = Open("PE Toolbar");
            try
            {
                s.Window.UpdateLayout();
                var texts = ToolbarControls(s).OfType<Button>().Select(b => b.Content as string).ToList();
                Assert.That(texts, Does.Contain("New").And.Contain("Clone").And.Contain("Delete").And.Contain("Keyboard"));
                Assert.That(texts, Has.None.EqualTo("C").And.None.EqualTo("K").And.None.EqualTo("+").And.None.EqualTo("-").And.None.EqualTo("−"), "no one-letter buttons");
                Assert.That(s.EditorView.GetVisualDescendants().OfType<NumericUpDown>(), Is.Empty);

                Assert.That(RowsOf(s, out var what), Is.LessThanOrEqualTo(2), "two rows at 1280 points: " + what);
                s.Window.Width = 1600;          // the keyboard mapping's controls make the second row about 1200 points wide
                ((dynamic)s.EditorView).Editor.IsKeyboardMappingVisible = true;
                Pump(); Pump();
                s.Window.UpdateLayout();
                var controls = ToolbarControls(s);
                Assert.That(controls.Count, Is.GreaterThan(15), "the mapping's controls are there too");
                Assert.That(RowsOf(s, out what), Is.LessThanOrEqualTo(2), "two rows at 1600 points with the mapping: " + what);
                var octave = controls.OfType<ComboBox>().First(c => c.ItemCount == 10);
                var wave = controls.OfType<ComboBox>().First(c => c.Width == 140);
                Assert.That(octave.Height, Is.EqualTo(wave.Height), "Base Octave is a combo like the wave's");
                Studio.Screenshot(s.Window, "clip-editor-toolbar-ux20");
            }
            finally
            {
                Close(s);
            }
        }

        [AvaloniaTest]
        public void MiddleCIsNamedAsThePreferenceSaysInTheBaseOctaveAndTheCells()
        {
            // UX15's one note naming, in the tracker: MIDI 60 (Buzz octave 5) is octave 5 in Buzz's naming, 3 in C3 naming and 4 in
            // scientific naming, in the base octave list; its cell keeps three characters in each ("C-5", "C-3", "C-4").
            var s = Open("PE Naming");
            var was = NoteNames.Naming;
            try
            {
                dynamic view = s.EditorView;
                foreach (var (naming, octave, cell) in new[] { (NoteNaming.Buzz, "5", "C-5"), (NoteNaming.C3, "3", "C-3"), (NoteNaming.Scientific, "4", "C-4") })
                {
                    NoteNames.Naming = naming;
                    Pump(); Pump();
                    var texts = ((System.Collections.Generic.IEnumerable<string>)view.OctaveTexts).ToList();
                    Assert.That(texts[5], Is.EqualTo(octave), naming + ": the base octave of MIDI 60");
                    string name = NoteNames.TryTracker(BuzzNote.FromMIDINote(60), naming);
                    Assert.That(name, Is.EqualTo(cell), naming + ": its cell");
                    Assert.That(name.Length, Is.EqualTo(3), "three characters in every naming");
                    Assert.That(NoteNames.Name(60, naming), Does.StartWith("C").And.EndWith(octave));
                }
            }
            finally
            {
                NoteNames.Naming = was;
                Close(s);
            }
        }

        [AvaloniaTest]
        public void AtTheDefaultDetailHeightEightRowsShow()
        {
            // UX20 (A-047): the docked tracker showed 3.5 rows at the panel's default height (the toolbar was three rows and a blank band).
            var s = Open("PE Docked");
            try
            {
                s.Window.Detail.Show(false);
                s.Window.Height = 800;
                Pump(); Pump();
                s.Window.UpdateLayout();
                Assert.That(s.Window.Detail.IsMaximised, Is.False, "docked");
                Assert.That(s.Window.Detail.PanelHeight, Is.EqualTo(ReBuzz.Studio.Views.Detail.DetailPanel.DefaultHeight), "at the default height");
                dynamic grid = Grid(s);
                Assert.That((double)grid.RowsInView, Is.GreaterThanOrEqualTo(8.0), "rows in view: " + (double)grid.RowsInView + ", the view is " + (double)grid.ViewHeight + " points");
                Assert.That((bool)grid.ClipFits, Is.False, "the 16 rows are more than the view shows");
                Assert.That((double)grid.Pad, Is.EqualTo(0.0), "a view this short isn't centred: no blank band above row 0");
                Assert.That((double)grid.ScrollY, Is.EqualTo(0.0), "row 0 is at the top");
                Studio.Screenshot(s.Window, "clip-editor-docked-ux20");
            }
            finally
            {
                Close(s);
            }
        }

        [AvaloniaTest]
        public void TheTrackerHelpIsOnTheHouseStyleAndNamesKeysAsTheHostDoes()
        {
            // UX20 (A-012): token surfaces (no white sheet), the platform's key text, no row only a numeric keypad can type on a Mac,
            // "Arrangement" for the view Return goes to.
            var s = Open("PE Help");
            try
            {
                dynamic view = s.EditorView;
                var rows = ((System.Collections.Generic.IReadOnlyList<string[]>)view.HelpTable).ToList();
                bool mac = OperatingSystem.IsMacOS();
                Assert.That(rows.Any(r => r[1] == "Switch to Arrangement"), "Arrangement, not the sequence editor");
                Assert.That(rows.Any(r => r[1].Contains("sequence editor")), Is.False);
                if (mac)
                {
                    Assert.That(rows.Any(r => r[0].Contains("numpad")), Is.False, "no numpad-only row on a Mac");
                    Assert.That(rows.Single(r => r[1] == "Undo/Redo")[0], Is.EqualTo("⌘Z or ⇧⌘Z or ⌘Y"));
                    Assert.That(rows.Single(r => r[1] == "Select keyboard base octave")[0], Is.EqualTo("⌥B"));
                }
                else
                {
                    Assert.That(rows.Single(r => r[1] == "Undo/Redo")[0], Is.EqualTo("Ctrl+Z or Ctrl+Y"));
                    Assert.That(rows.Any(r => r[0].Contains("numpad")), "a PC keeps the keypad's rows");
                }
                // the same rows as a table for each platform, from the editor's own table
                var type = ((object)view).GetType();
                var help = type.GetMethod("HelpRows", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!;
                var host = BuzzGUI.Common.ClipEditorHost.Provider;
                var onMac = ((System.Collections.Generic.IEnumerable<string[]>)help.Invoke(null, new object[] { true, host })!).ToList();
                Assert.That(onMac.Any(r => r[0].Contains("numpad")), Is.False, "no numpad-only row on a Mac");
                Assert.That(onMac.Single(r => r[1] == "Select keyboard base octave")[0], Is.EqualTo(host.KeyText("Alt+B")));
                Assert.That(onMac.Single(r => r[1] == "Create clip")[0], Is.EqualTo(host.KeyText("Cmd+Return")));
                Assert.That(onMac.Single(r => r[1] == "Undo/Redo")[0], Is.EqualTo(host.KeyText("Cmd+Z|Shift+Cmd+Z|Cmd+Y")));
                Assert.That(onMac.Single(r => r[1] == "Beat subdivision")[0], Does.StartWith("⌥"), "keys without a table entry are written with the Mac's glyphs");

                view.Editor.IsHelpVisible = true;
                Pump(); Pump();
                var panel = ((Control)view).GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "Keyboard Commands");
                var surface = panel.GetVisualAncestors().OfType<Border>().First(b => b.Width == 360);
                var back = ((Avalonia.Media.ISolidColorBrush)surface.Background!).Color;
                Assert.That(back, Is.Not.EqualTo(Avalonia.Media.Colors.White), "not a white sheet");
                var text = panel.GetVisualAncestors().OfType<Border>().First(b => b.Width == 360).GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "Undo/Redo");
                Assert.That(StudioTokens.Contrast(((Avalonia.Media.ISolidColorBrush)text.Foreground!).Color, back), Is.GreaterThanOrEqualTo(4.5));
                Studio.Screenshot(s.Window, "clip-editor-help-ux20");
            }
            finally
            {
                Close(s);
            }
        }

        [AvaloniaTest]
        public void TheTrackersColoursAreTokensAndLegibleInBothThemes()
        {
            // UX20 (A-048): pitch colours 4.5:1 on the grid (with its beat shades), empty-cell dots 3:1, in both themes; the
            // surfaces are the token ramp's.
            var type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("WDE.ModernPatternEditor.AvaloniaView.ClipTheme", false)).FirstOrDefault(t => t != null);
            if (type == null) Assert.Ignore("the clip editor's view isn't loaded in this run");
            var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            Avalonia.Media.Color Of(string name) => ((Avalonia.Media.ISolidColorBrush)type.GetField(name, flags)!.GetValue(null)!).Color;
            Avalonia.Media.Color Over(Avalonia.Media.Color back, Avalonia.Media.Color front) => Avalonia.Media.Color.FromRgb(
                (byte)Math.Round(back.R * (1 - front.A / 255.0) + front.R * front.A / 255.0),
                (byte)Math.Round(back.G * (1 - front.A / 255.0) + front.G * front.A / 255.0),
                (byte)Math.Round(back.B * (1 - front.A / 255.0) + front.B * front.A / 255.0));
            bool was = NeoBuzz.Editor.Tokens.IsLight;
            try
            {
                foreach (bool light in new[] { false, true })
                {
                    NeoBuzz.Editor.Tokens.SetLight(light);
                    StudioLook.Light = light;
                    string theme = light ? "light" : "dark";
                    var grid = Of("ElementBackground");
                    var grounds = new[] { grid, Over(grid, Of("Beat")), Over(grid, Of("BeatDark")) };
                    Assert.That(grid, Is.EqualTo(StudioTokens.SurfacePanel), theme + ": the grid is the panel surface");
                    Assert.That(Of("Background"), Is.EqualTo(StudioTokens.SurfaceView), theme + ": the editor is the view surface");
                    Assert.That(Of("Text"), Is.EqualTo(StudioTokens.TextPrimary), theme);
                    var notes = (Avalonia.Media.IBrush[])type.GetField("NoteBrushes", flags)!.GetValue(null)!;
                    for (int i = 0; i < notes.Length; i++)
                        foreach (var ground in grounds)
                            Assert.That(StudioTokens.Contrast(((Avalonia.Media.ISolidColorBrush)notes[i]).Color, ground), Is.GreaterThanOrEqualTo(4.5), $"{theme}: pitch colour {i} on the grid");
                    foreach (var ground in grounds)
                    {
                        Assert.That(StudioTokens.Contrast(Of("NoValue"), ground), Is.GreaterThanOrEqualTo(3.0), theme + ": the empty cells' dots");
                        Assert.That(StudioTokens.Contrast(Of("Text"), ground), Is.GreaterThanOrEqualTo(4.5), theme + ": values");
                        Assert.That(StudioTokens.Contrast(Of("RowNumber"), ground), Is.GreaterThanOrEqualTo(4.5), theme + ": row numbers");
                        Assert.That(StudioTokens.Contrast(Of("BeatRule"), ground), Is.GreaterThanOrEqualTo(3.0), theme + ": beat rules");
                    }
                    Assert.That(StudioTokens.Contrast(Of("ColumnLabel"), Of("ElementBackground")), Is.GreaterThanOrEqualTo(4.5), theme + ": header text");
                    Assert.That(StudioTokens.Contrast(Of("StatusText"), Of("ToolbarBackground")), Is.GreaterThanOrEqualTo(4.5), theme + ": status text");
                }
            }
            finally
            {
                NeoBuzz.Editor.Tokens.SetLight(was);
                StudioLook.Light = was;
            }
        }

        [AvaloniaTest]
        public void AClipThatFitsStartsAtTheTopWithNoBlankBandAndTracksCountFromOne()
        {
            // UX20 (A-047, PA-4): with Centre on, a clip whose rows all fit has nothing to scroll: row 0 is at the top of the grid.
            var s = Open("PE Fits");
            try
            {
                dynamic grid = Grid(s);
                Assert.That(s.EditorView.GetVisualDescendants().OfType<ToggleButton>().First(t => t.Content as string == "Center").IsChecked, Is.True, "Center is on (the setting)");
                Assert.That((bool)grid.ClipFits, Is.True, "four beats fit the window's grid");
                Assert.That((double)grid.Pad, Is.EqualTo(0.0), "no blank band above or below the rows");
                Assert.That((double)grid.ScrollY, Is.EqualTo(0.0));
                var gridType = ((object)grid).GetType();
                var one = gridType.Assembly.GetTypes().Select(t => t.GetMethod("OneBased", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)).First(m => m != null);
                Assert.That(one.Invoke(null, new object[] { "Poly\nTrack 0" }), Is.EqualTo("Poly\nTrack 1"));
                Assert.That(one.Invoke(null, new object[] { "Poly\nTrack 11" }), Is.EqualTo("Poly\nTrack 12"));
                Assert.That(one.Invoke(null, new object[] { "Notes\nVoice 1" }), Is.EqualTo("Notes\nVoice 1"));
                Assert.That(one.Invoke(null, new object[] { null }), Is.EqualTo(""));
            }
            finally
            {
                Close(s);
            }
        }

        [AvaloniaTest]
        public void ClipPropertiesListsAndDrawsTheColumns()
        {
            // Fork (ui-gallery.md, bug 6): the gallery's Clip Properties (mac-056) showed an empty column list, and so
            // does the app: skipping the hidden clip editors' names (U+0001 first) by the culture's StartsWith, which
            // ignores control characters, skipped every machine on macOS and Linux.
            var s = Open("PE Props List");
            Window dialog = null;
            int boxes = 0, drawn = 0, wholeRows = 0;
            string notes = null, problems = null;
            using var handler = Window.WindowOpenedEvent.AddClassHandler<Window>((w, e) =>
            {
                if (w is MainWindow) return;
                Dispatcher.UIThread.Post(() =>
                {
                    try
                    {
                        Pump();
                        dialog = w;
                        var checks = w.GetVisualDescendants().OfType<CheckBox>().ToList();
                        boxes = checks.Count;
                        drawn = checks.Count(c => c.IsEffectivelyVisible && c.Bounds.Height > 0 && c.TranslatePoint(new Point(0, 0), w) is { } at && at.Y >= 0 && at.Y < w.Bounds.Height);
                        notes = string.Join(", ", checks.Take(6).Select(c => $"{c.Content} {c.Bounds}"));
                        // UI-29: the list is a heading row and 8 parameter rows high: 8 boxes in view whole, none cut.
                        var list = w.GetVisualDescendants().OfType<ScrollViewer>().First(v => v.Content is StackPanel);
                        wholeRows = checks.Count(c => c.TranslatePoint(new Point(0, 0), list) is { } at && at.Y >= -0.5 && at.Y + c.Bounds.Height <= list.Bounds.Height + 0.5);
                        problems = string.Join(", ", ReBuzz.Studio.Shell.Design.StudioDialog.Problems(w));
                        Studio.Screenshot(w, "clip-properties-dialog");
                    }
                    finally
                    {
                        w.Close();
                    }
                }, DispatcherPriority.Background);
            }, Avalonia.Interactivity.RoutingStrategies.Direct, handledEventsToo: true);
            try
            {
                Key(s, PhysicalKey.Backspace, RawInputModifiers.Control);
                for (int i = 0; i < 20 && dialog == null; i++) Pump();
                Assert.That(dialog, Is.Not.Null, "Ctrl+Backspace opened Clip Properties");
                TestContext.Out.WriteLine($"{boxes} boxes, {drawn} in view: {notes}");
                Assert.That(boxes, Is.GreaterThan(10), "a box per column the clip can have");
                Assert.That(drawn, Is.GreaterThan(3), "the first of them in view, laid out");
                Assert.That(wholeRows, Is.EqualTo(8), "the list shows 8 parameter rows (the machine's heading is the 9th row, not one of them)");
                Assert.That(problems, Is.Empty, "built by StudioDialog.Compose: a title in the body, one default, a cancel");
                TestContext.Out.WriteLine($"UI-29 gate: {wholeRows} whole parameter rows in the list");
            }
            finally
            {
                Close(s);
            }
        }

        /// <summary>
        /// The labels of the shown clip's columns and, for each, the values its beats show (the grid's model), as
        /// "label: values" with empty rows left out.
        /// </summary>
        static System.Collections.Generic.Dictionary<string, string[]> Shown(dynamic clipVM)
        {
            var shown = new System.Collections.Generic.Dictionary<string, string[]>();
            int beats = clipVM.BeatCount;
            int set = 0;
            foreach (dynamic cs in (System.Collections.IEnumerable)clipVM.ColumnSets)
            {
                foreach (dynamic column in (System.Collections.IEnumerable)cs.Columns)
                {
                    var values = new System.Collections.Generic.List<string>();
                    for (int b = 0; b < beats; b++)
                    {
                        object beat = column.FetchBeat(b);       // a private class: its interface's rows, by reflection
                        var rows = (System.Collections.IEnumerable)beat.GetType().GetInterfaces().First(i => i.Name == "IBeat").GetProperty("Rows")!.GetValue(beat)!;
                        foreach (object row in rows)
                        {
                            string v = (string)row.GetType().GetField("ValueString")!.GetValue(row)!;
                            if (!v.All(c => c == '.')) values.Add(v);
                        }
                    }
                    shown[$"{set}/{(string)column.Label}"] = values.ToArray();
                }
                set++;
            }
            return shown;
        }

        [AvaloniaTest]
        public void NotesMovedOntoTheLanesOfAClipNeverShownShowWhenItIs()
        {
            // Fork (ui-gallery.md, bug 5; clips.md, CU4): the editor makes a view of each clip as it's created (and shows the newest),
            // with the columns the clip had then. Notes written into another clip (the store's MIDI column), before it
            // was ever shown, must show on its Notes lane when it is: the Clip View showed no lanes and no
            // notes until the song was saved and opened again. Both apps share this code (ClipEditor.Core.cs).
            var core = Studio.Host.Core;
            core.SongCore.CreateMachine("Neo Poly", null, "PE Unseen", null, null, null, 2, 0.3f, 0.3f);
            var machine = core.SongCore.MachinesList.First(m => m.Name == "PE Unseen");
            MainWindow window = null;
            try
            {
                machine.CreateClip("A", 16);
                machine.CreateClip("B", 16);                 // the newest: the one the editor shows
                var a = machine.Clips.First(p => p.Name == "A");
                core.SongCore.AddSequence(machine, core.SongCore.SequencesList.Count);
                var track = core.SongCore.SequencesList.First(q => q.Machine == machine);
                var layout = core.SessionLayout;
                layout.Ensure();
                const int TB = ClipEvent.TimeBase;
                var notes = new[] { new ReBuzz.Core.Session.ClipNote(0, TB, 60, 100), new ReBuzz.Core.Session.ClipNote(4 * TB, TB, 64, 100),
                                    new ReBuzz.Core.Session.ClipNote(8 * TB, TB, 67, 100), new ReBuzz.Core.Session.ClipNote(12 * TB, 2 * TB, 72, 100) };
                layout.EditNotes(a, null, notes);
                Assert.That(layout.NotesOf(a).Count, Is.EqualTo(4), "the clip has them");

                window = new MainWindow(Studio.Host) { Width = 1280, Height = 800 };
                window.Show();
                Pump();
                ClipView.Edit(a);
                Pump();
                Assert.That(ClipView.Page.Clip, Is.EqualTo(a), "the Clip View shows A");
                dynamic editor = ((dynamic)ClipView.Page.EditorControl).Editor;
                dynamic vm = editor.SelectedMachine.SelectedClip;
                Assert.That((IClip)vm.Clip, Is.EqualTo(a));
                System.Collections.Generic.Dictionary<string, string[]> shown = Shown(vm);
                // The Notes lane's voices are the sets with a Dly column beside their Note column (the notes are the clip's, the lane only shows them).
                var voiceSets = shown.Keys.Where(k => k.EndsWith("/Dly")).Select(k => k.Split('/')[0]).ToList();
                Assert.That(voiceSets, Is.Not.Empty, "A's view has its Notes lane (columns: " + string.Join(", ", shown.Keys) + ")");
                Assert.That(voiceSets.SelectMany(s => shown[s + "/Note"]).Where(v => v != "off").OrderBy(v => v), Is.EqualTo(new[] { "C-3", "C-4", "E-3", "G-3" }),
                    "and the notes on it (MIDI 60 is C-3 as Preferences name notes by default), as the song opened again would show them");
                Assert.That(shown.Keys.Any(k => k.EndsWith("/MIDI Note")), Is.False, "beside the Notes lane the editor's own empty MIDI Note column is not shown");
                Studio.Screenshot(window, "clip-editor-unseen-lanes");
            }
            finally
            {
                core.Modified = false;
                window?.Close();
                Pump();
                core.SongCore.DeleteMachines(new[] { machine });
            }
        }
    }
}
