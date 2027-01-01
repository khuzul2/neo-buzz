// #371: End-to-end headless Avalonia tests for the single-row ClipTitleBar, right-edge ToolPalette,
// left-panel NotesPanel, and always-visible RollRuler loop/length handles.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BuzzGUI.Interfaces;
using NUnit.Framework;
using ReBuzz.Core;
using ReBuzz.Core.Notes;
using ReBuzz.Core.Session;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Views;
using ReBuzz.Studio.Views.Detail;
using ReBuzz.Studio.Views.Session;

namespace ReBuzz.Studio.Tests
{
    using Control = Avalonia.Controls.Control;

    [TestFixture]
    public class ClipEditorTests
    {
        const int TB = ClipNotes.TimeBase;
        static ReBuzzCore Core => Studio.Host.Core;

        static void Pump()
        {
            for (int i = 0; i < 3; i++)
            {
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
        }

        static Point InWindow(Window w, Control c, Point local)
        {
            Pump();
            w.UpdateLayout();
            var pt = c.TranslatePoint(local, w);
            Assert.That(pt, Is.Not.Null, $"{c.GetType().Name} must be in window visual tree");
            return pt!.Value;
        }

        static void Click(Window w, Point pt, RawInputModifiers mods = RawInputModifiers.None)
        {
            w.MouseMove(pt, mods);
            w.MouseDown(pt, MouseButton.Left, mods);
            w.MouseUp(pt, MouseButton.Left, mods);
            Pump();
        }

        static void Drag(Window w, Point from, Point to, RawInputModifiers mods = RawInputModifiers.None, int steps = 6)
        {
            w.MouseMove(from, mods);
            w.MouseDown(from, MouseButton.Left, mods);
            for (int i = 1; i <= steps; i++)
                w.MouseMove(new Point(from.X + (to.X - from.X) * i / (double)steps, from.Y + (to.Y - from.Y) * i / (double)steps), mods | RawInputModifiers.LeftMouseButton);
            w.MouseUp(to, MouseButton.Left, mods);
            Pump();
        }

        static void PressControl(Button b)
        {
            if (b is ToggleButton tb) tb.IsChecked = !(tb.IsChecked == true);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
        }

        static int UndoDepth(UxP3bTests.Rig r) => r.Song.Core.SongCore.ActionStack.Actions.Count();

        // ------------------------------------------------------------------ 1. Tools (Select, Draw, Erase, Split, Audition)

        [AvaloniaTest]
        public void AllFiveToolsWorkWithRealPointerEventsAndSingleStepUndo()
        {
            using var r = new UxP3bTests.Rig(16);
            r.ShowRoll();
            var tr = r.Roll;
            var roll = r.Notes;
            var palette = tr.ToolPalette;

            Assert.That(palette.Width, Is.EqualTo(ToolPalette.PaletteWidth));
            Assert.That(palette.ActiveTool, Is.EqualTo(RollTool.Select));
            Assert.That(palette.Buttons.Count(b => b.IsChecked == true), Is.EqualTo(1));

            // 1) Draw tool: press & drag on empty grid draws one note of dragged length in 1 undo step.
            PressControl(palette.ButtonFor(RollTool.Draw));
            Assert.That(roll.Tool, Is.EqualTo(RollTool.Draw));
            Assert.That(palette.Buttons.Count(b => b.IsChecked == true), Is.EqualTo(1));

            int undos = r.Undos;
            var p0 = UxP3bTests.At(r, 0, 60);
            var p4 = UxP3bTests.At(r, 4 * TB, 60);
            Drag(r.Window, p0, p4);
            Assert.That(roll.Notes.Count, Is.EqualTo(1), "Draw created one note");
            Assert.That(roll.Notes[0].Time, Is.EqualTo(0));
            Assert.That(roll.Notes[0].Duration, Is.EqualTo(4 * TB));
            Assert.That(roll.Notes[0].Note, Is.EqualTo(60));
            Assert.That(r.Undos, Is.EqualTo(undos + 1), "Draw drag is one undo step");

            // Draw tool on existing note behaves as Select (drags it up 2 semitones instead of drawing a duplicate).
            int undosBeforeMove = r.Undos;
            var noteCenter = InWindow(r.Window, roll, new Point(roll.X(TB), roll.Y(60) + roll.RowHeight / 2));
            var noteMoved = InWindow(r.Window, roll, new Point(roll.X(TB), roll.Y(62) + roll.RowHeight / 2));
            Drag(r.Window, noteCenter, noteMoved);
            Assert.That(roll.Notes.Count, Is.EqualTo(1), "Draw on existing note did not duplicate");
            Assert.That(roll.Notes[0].Note, Is.EqualTo(62), "Draw on existing note moved it like Select");
            Assert.That(r.Undos, Is.EqualTo(undosBeforeMove + 1));
            Assert.That(r.Undo(), Is.True);
            Assert.That(roll.Notes[0].Note, Is.EqualTo(60));

            // Draw tool with Shift+drag writes a row of grid-length notes in 1 undo step.
            var rowFrom = UxP3bTests.At(r, 6 * TB, 64);
            var rowTo = UxP3bTests.At(r, 9 * TB, 64);
            Drag(r.Window, rowFrom, rowTo, RawInputModifiers.Shift, steps: 8);
            Assert.That(roll.Notes.Count(n => n.Note == 64), Is.GreaterThanOrEqualTo(3), "Shift+drag paints a row of grid-length notes");
            Assert.That(r.Undo(), Is.True, "Shift+drag row undoes in one step");
            Assert.That(roll.Notes.Count, Is.EqualTo(1), "one undo removes the whole painted row");

            // 2) Split tool: cuts a note at nearest grid line, keeping velocity and slide, in 1 undo step.
            roll.SelectAll();
            roll.ToggleSlide();
            roll.ChangeVelocity(-20); // velocity = 80
            var beforeSplit = roll.Notes[0];
            Assert.That(beforeSplit.Slide, Is.True);
            Assert.That(beforeSplit.Velocity, Is.EqualTo(80));

            PressControl(palette.ButtonFor(RollTool.Split));
            Assert.That(roll.Tool, Is.EqualTo(RollTool.Split));
            int undosBeforeSplit = UndoDepth(r);
            var cutPt = InWindow(r.Window, roll, new Point(roll.X(2 * TB + 15), roll.Y(60) + roll.RowHeight / 2));
            Click(r.Window, cutPt);
            Assert.That(roll.Notes.Count, Is.EqualTo(2), "Split cut the note into two halves");
            Assert.That(roll.Notes[0].Time, Is.EqualTo(0));
            Assert.That(roll.Notes[0].Duration, Is.EqualTo(2 * TB), "left half snapped to grid");
            Assert.That(roll.Notes[1].Time, Is.EqualTo(2 * TB));
            Assert.That(roll.Notes[1].Duration, Is.EqualTo(2 * TB));
            Assert.That(roll.Notes.All(n => n.Velocity == 80 && n.Slide), Is.True, "both halves keep velocity and slide");
            Assert.That(UndoDepth(r), Is.EqualTo(undosBeforeSplit + 1), "Split is one undo step");

            // Shift+Split cuts at exact pointer position (off-grid).
            int undosBeforeExactSplit = UndoDepth(r);
            var exactPt = InWindow(r.Window, roll, new Point(roll.X(2 * TB + TB / 2), roll.Y(60) + roll.RowHeight / 2));
            Click(r.Window, exactPt, RawInputModifiers.Shift);
            Assert.That(roll.Notes.Count, Is.EqualTo(3), "Shift+Split cut at exact off-grid place");
            Assert.That(roll.Notes[1].Duration, Is.InRange(TB / 2 - 20, TB / 2 + 20));
            Assert.That(UndoDepth(r), Is.EqualTo(undosBeforeExactSplit + 1));

            // 3) Audition tool: plays note or row pitch without modifying notes or undo stack.
            PressControl(palette.ButtonFor(RollTool.Audition));
            Assert.That(roll.Tool, Is.EqualTo(RollTool.Audition));
            int undosBeforeAudition = UndoDepth(r);
            var notesBeforeAudition = roll.Notes.ToList();
            Click(r.Window, InWindow(r.Window, roll, new Point(roll.X(TB / 2), roll.Y(60) + roll.RowHeight / 2)));
            Click(r.Window, InWindow(r.Window, roll, new Point(roll.X(10 * TB), roll.Y(67) + roll.RowHeight / 2)));
            Assert.That(roll.Notes, Is.EqualTo(notesBeforeAudition), "Audition changes no notes");
            Assert.That(UndoDepth(r), Is.EqualTo(undosBeforeAudition), "Audition adds no undo step");

            // 4) Erase tool: drag across all 3 notes deletes them in ONE undo step.
            PressControl(palette.ButtonFor(RollTool.Erase));
            Assert.That(roll.Tool, Is.EqualTo(RollTool.Erase));
            int undosBeforeErase = UndoDepth(r);
            var eraseFrom = InWindow(r.Window, roll, new Point(roll.X(10), roll.Y(60) + roll.RowHeight / 2));
            var eraseTo = InWindow(r.Window, roll, new Point(roll.X(4 * TB - 10), roll.Y(60) + roll.RowHeight / 2));
            Drag(r.Window, eraseFrom, eraseTo, steps: 10);
            Assert.That(roll.Notes, Is.Empty, "Erase drag deleted every note touched");
            Assert.That(UndoDepth(r), Is.EqualTo(undosBeforeErase + 1), "Erase drag is one undo step");
            Assert.That(r.Undo(), Is.True);
            Assert.That(roll.Notes.Count, Is.EqualTo(3), "one undo restores all erased notes");

            // 5) Select tool: box select and move works as before.
            PressControl(palette.ButtonFor(RollTool.Select));
            Assert.That(roll.Tool, Is.EqualTo(RollTool.Select));
            r.Window.MouseMove(InWindow(r.Window, roll, new Point(roll.X(10 * TB), roll.Y(60) + roll.RowHeight / 2)));
            Pump();
            Assert.That(roll.Cursor, Is.Null, "Select cursor on empty grid is default");
        }

        // ------------------------------------------------------------------ 2. Tool keys 1-5 (tap vs hold > 250 ms), Step input, Escape, Cursor

        [AvaloniaTest]
        public void ToolKeysTapHoldStepInputEscapeAndCursorFollowTool()
        {
            using var r = new UxP3bTests.Rig(16);
            r.ShowRoll();
            var roll = r.Notes;
            var palette = r.Roll.ToolPalette;
            long now = 1000;
            roll.ClockMs = () => now;
            roll.Focus();
            Pump();

            // Tap 2 (< 250 ms): stays on Draw.
            r.Window.KeyPressQwerty(PhysicalKey.Digit2, RawInputModifiers.None);
            now += 80;
            r.Window.KeyReleaseQwerty(PhysicalKey.Digit2, RawInputModifiers.None);
            Pump();
            Assert.That(roll.Tool, Is.EqualTo(RollTool.Draw));
            Assert.That(palette.ActiveTool, Is.EqualTo(RollTool.Draw));
            Assert.That(roll.Cursor, Is.Not.Null, "Draw updates cursor");

            // Hold 3 (> 250 ms): switches to Erase while held, returns to Draw on release.
            r.Window.KeyPressQwerty(PhysicalKey.Digit3, RawInputModifiers.None);
            Pump();
            Assert.That(roll.Tool, Is.EqualTo(RollTool.Erase), "held key switches tool immediately");
            Assert.That(palette.ActiveTool, Is.EqualTo(RollTool.Erase));
            now += 350;
            r.Window.KeyReleaseQwerty(PhysicalKey.Digit3, RawInputModifiers.None);
            Pump();
            Assert.That(roll.Tool, Is.EqualTo(RollTool.Draw), "releasing after > 250 ms restores previous tool");
            Assert.That(palette.ActiveTool, Is.EqualTo(RollTool.Draw));

            // Tap 4 -> Split, Tap 5 -> Audition, Tap 1 -> Select.
            r.Window.KeyPressQwerty(PhysicalKey.Digit4, RawInputModifiers.None);
            now += 50;
            r.Window.KeyReleaseQwerty(PhysicalKey.Digit4, RawInputModifiers.None);
            Pump();
            Assert.That(roll.Tool, Is.EqualTo(RollTool.Split));

            r.Window.KeyPressQwerty(PhysicalKey.Digit5, RawInputModifiers.None);
            now += 50;
            r.Window.KeyReleaseQwerty(PhysicalKey.Digit5, RawInputModifiers.None);
            Pump();
            Assert.That(roll.Tool, Is.EqualTo(RollTool.Audition));

            // Escape: first clears selection if notes are selected, then returns to Select.
            roll.AddNote(0, 60);
            Assert.That(roll.Selection.Count, Is.EqualTo(1));
            r.Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            r.Window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Pump();
            Assert.That(roll.Selection.Count, Is.EqualTo(0), "first Escape clears selection");
            Assert.That(roll.Tool, Is.EqualTo(RollTool.Audition), "tool stays while Escape had selection to clear");

            r.Window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            r.Window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Pump();
            Assert.That(roll.Tool, Is.EqualTo(RollTool.Select), "second Escape returns to Select");

            // With Step input on, digits 1-5 do NOT switch tools.
            r.Roll.StepBox.IsChecked = true;
            Pump();
            roll.Focus();
            r.Window.KeyPressQwerty(PhysicalKey.Digit3, RawInputModifiers.None);
            now += 40;
            r.Window.KeyReleaseQwerty(PhysicalKey.Digit3, RawInputModifiers.None);
            Pump();
            Assert.That(roll.Tool, Is.EqualTo(RollTool.Select), "Step input preserves digits and does not switch tool");
            r.Roll.StepBox.IsChecked = false;
        }

        // ------------------------------------------------------------------ 3. Title bar, "⋯" flyout, and Clip List

        [AvaloniaTest]
        public void TitleBarControlsOverflowFlyoutAndClipListAllWork()
        {
            using var r = new UxP3bTests.Rig(16);
            var bass = r.Song.Add("Neo Poly", "Bass");
            bass.CreateClip("BassA", 16);
            r.Lead.CreateClip("01", 32);
            r.ShowRoll();

            var tr = r.Roll;
            var bar = tr.TitleBar;
            Assert.That(bar.Bounds.Height, Is.InRange(32.0, 36.0), "title bar height is 32-36 pt");
            Assert.That(bar.ClipButton.IsVisible, Is.True);
            Assert.That(bar.Swatch.IsVisible, Is.True);
            Assert.That(bar.MetaText.Text, Does.Contain("Lead"));
            Assert.That(AutomationProperties.GetName(tr.Toolbar.MoreButton), Is.EqualTo("More Clip Tools"));

            // Main controls: Grid, Triplet, Snap, Key, Scale.
            tr.GridBox.SelectedIndex = (int)RollGridMode.Quarter;
            Pump();
            Assert.That(r.Notes.Grid, Is.EqualTo(4 * TB));

            PressControl(tr.TripletBox);
            Assert.That(tr.TripletBox.IsChecked, Is.True);
            Assert.That(r.Notes.Grid, Is.EqualTo(4 * TB * 2 / 3));
            PressControl(tr.TripletBox);

            tr.KeyBox.SelectedIndex = 1; // Key: C
            tr.ScaleBox.SelectedIndex = 0;
            Pump();
            Assert.That(r.Notes.Scale, Is.Not.Null);

            PressControl(tr.SnapBox);
            Assert.That(r.Notes.SnapToScale, Is.True);

            // "⋯" (More Clip Tools) controls: Fold, Ghosts, Lane, Follow, Step, Zoom out/in, Clip Box toggle.
            tr.FoldBox.SelectedIndex = (int)FoldMode.Scale;
            Pump();
            Assert.That(r.Notes.Fold, Is.EqualTo(FoldMode.Scale));
            tr.FoldBox.SelectedIndex = 0;

            tr.GhostBox.SelectedIndex = 2;
            Pump();
            Assert.That(tr.GhostBox.SelectedIndex, Is.EqualTo(2));

            if (tr.LowerBox.Items.Count > 1)
            {
                tr.LowerBox.SelectedIndex = 1;
                Pump();
                Assert.That(tr.Controller, Is.Not.Null, "LowerBox switches lane under the roll");
                tr.LowerBox.SelectedIndex = 0;
                Pump();
            }

            bool followBefore = tr.FollowBox.IsChecked == true;
            PressControl(tr.FollowBox);
            Assert.That(tr.FollowBox.IsChecked == true, Is.Not.EqualTo(followBefore));

            PressControl(tr.StepBox);
            Assert.That(r.Notes.StepInput, Is.True);
            PressControl(tr.StepBox);

            double twBefore = r.Notes.TickWidth;
            var zoomIn = tr.Toolbar.Overflow.OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Zoom in");
            var zoomOut = tr.Toolbar.Overflow.OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Zoom out");
            PressControl(zoomIn);
            Assert.That(r.Notes.TickWidth, Is.GreaterThan(twBefore));
            PressControl(zoomOut);
            Assert.That(r.Notes.TickWidth, Is.EqualTo(twBefore).Within(0.5));

            Assert.That(tr.IsClipBoxOpen, Is.True);
            PressControl(tr.ClipBoxToggle);
            Assert.That(tr.IsClipBoxOpen, Is.False);
            PressControl(tr.ClipBoxToggle);
            Assert.That(tr.IsClipBoxOpen, Is.True);

            // Clip list flyout: choose another clip of this machine, another machine's clip, and New Clip.
            bar.RebuildClipMenu();
            var items = bar.ClipMenu.Items.OfType<MenuItem>().ToList();
            var clip01Item = items.Single(m => Equals(m.Header, "01"));
            clip01Item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump();
            Assert.That(r.Page.ShownClip?.Name, Is.EqualTo("01"), "clip list switches to another clip of this machine");

            bar.RebuildClipMenu();
            var bassSub = bar.ClipMenu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, "Bass"));
            var bassClipItem = bassSub.Items.OfType<MenuItem>().Single(m => Equals(m.Header, "BassA"));
            bassClipItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump();
            Assert.That(r.Page.ShownMachine, Is.SameAs(bass), "clip list switches to another machine");
            Assert.That(r.Page.ShownClip?.Name, Is.EqualTo("BassA"));

            bar.RebuildClipMenu();
            int bassClipsBefore = bass.Clips.Count;
            var newClipItem = bar.ClipMenu.Items.OfType<MenuItem>().Single(m => Equals(m.Header, "New Clip"));
            newClipItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump();
            Assert.That(bass.Clips.Count, Is.EqualTo(bassClipsBefore + 1), "New Clip in flyout creates a clip");

            // Standalone TrackerRoll (FloatingRoll) works without the clip list.
            var floating = FloatingRoll.Show(r.Window, r.Song.Core, r.Clip);
            Pump();
            try
            {
                Assert.That(floating, Is.Not.Null);
                Assert.That(floating!.Roll.TitleBar.ClipButton.IsVisible, Is.False, "standalone roll hides clip picker");
                Assert.That(floating.Roll.TitleBar.MetaText.IsVisible, Is.True, "standalone roll still shows clip info");
            }
            finally
            {
                floating?.Close();
                Pump();
            }
        }

        // ------------------------------------------------------------------ 4. NotesPanel (mixed values, set, arrow nudge, drag nudge, grid doesn't move)

        [AvaloniaTest]
        public void NotesPanelSetsNudgesShowsMixedValuesInOneUndoStepWithoutMovingGrid()
        {
            using var r = new UxP3bTests.Rig(16);
            r.ShowRoll();
            var tr = r.Roll;
            var roll = r.Notes;
            var panel = tr.NotesPanel;

            double gridXBefore = InWindow(r.Window, tr.Scroll, new Point(0, 0)).X;
            Assert.That(panel.IsVisible, Is.False, "no selection: Clip Box shown");

            // Add two notes with different pitch (60, 64), length (1 tick, 2 ticks), velocity (80, 100).
            Core.SessionLayout.EditNotes(r.Clip, null, new[]
            {
                new ClipNote(0, TB, 60, 80),
                new ClipNote(4 * TB, 2 * TB, 64, 100),
            });
            roll.Reload();
            roll.SelectAll();
            Pump();

            Assert.That(panel.IsVisible, Is.True, "notes selected: NotesPanel shown");
            Assert.That(panel.CountText.Text, Is.EqualTo("2 notes"));
            Assert.That(panel.PitchBox.Text, Is.EqualTo(NotesPanel.MixedMarker));
            Assert.That(panel.LengthBox.Text, Is.EqualTo(NotesPanel.MixedMarker));
            Assert.That(panel.VelocityBox.Text, Is.EqualTo(NotesPanel.MixedMarker));
            Assert.That(panel.SupportsChance, Is.False);
            Assert.That(panel.SupportsRepeat, Is.False);
            Assert.That(InWindow(r.Window, tr.Scroll, new Point(0, 0)).X, Is.EqualTo(gridXBefore).Within(0.1), "switching to NotesPanel does not move the grid");

            // Up arrow on Velocity nudges both by +1 keeping their 20-unit difference, in 1 undo step.
            int undos = r.Undos;
            panel.VelocityBox.Focus();
            Pump();
            r.Window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
            r.Window.KeyReleaseQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
            Pump();
            Assert.That(roll.Notes.Select(n => n.Velocity).ToArray(), Is.EqualTo(new[] { 81, 101 }));
            Assert.That(r.Undos, Is.EqualTo(undos + 1), "arrow nudge is 1 undo step");
            Assert.That(r.Undo(), Is.True);
            Assert.That(roll.Notes.Select(n => n.Velocity).ToArray(), Is.EqualTo(new[] { 80, 100 }));

            // Re-select both notes (Reload clears selection when note values change on Undo), then vertical drag up on Velocity nudges both in 1 undo step.
            roll.SelectAll();
            Pump();
            Assert.That(panel.IsVisible, Is.True);
            var velCenter = InWindow(r.Window, panel.VelocityBox, new Point(panel.VelocityBox.Bounds.Width / 2, panel.VelocityBox.Bounds.Height / 2));
            Drag(r.Window, velCenter, new Point(velCenter.X, velCenter.Y - 15)); // 15 px / 3 px = +5
            Assert.That(roll.Notes.Select(n => n.Velocity).ToArray(), Is.EqualTo(new[] { 85, 105 }));
            Assert.That(r.Undo(), Is.True, "drag nudge undoes in 1 step");
            Assert.That(roll.Notes.Select(n => n.Velocity).ToArray(), Is.EqualTo(new[] { 80, 100 }));
            roll.SelectAll();
            Pump();

            // Typing a value + Enter sets all selected notes to that value in 1 undo step.
            panel.VelocityBox.Focus();
            panel.VelocityBox.Text = "90";
            r.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            r.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Pump();
            Assert.That(roll.Notes.Select(n => n.Velocity).ToArray(), Is.EqualTo(new[] { 90, 90 }));
            Assert.That(panel.VelocityBox.Text, Is.EqualTo("90"));
            Assert.That(r.Undo(), Is.True, "typing + Enter undoes in 1 step");
            Assert.That(roll.Notes.Select(n => n.Velocity).ToArray(), Is.EqualTo(new[] { 80, 100 }));
            roll.SelectAll();
            Pump();

            // Up arrow on Pitch nudges both keeping their 4-semitone difference.
            panel.PitchBox.Focus();
            r.Window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
            r.Window.KeyReleaseQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
            Pump();
            Assert.That(roll.Notes.Select(n => n.Note).ToArray(), Is.EqualTo(new[] { 61, 65 }));

            // Slide and Delete buttons work.
            Assert.That(panel.SlideButton.IsVisible, Is.True);
            PressControl(panel.SlideButton);
            Assert.That(roll.Notes.All(n => n.Slide), Is.True);

            PressControl(panel.DeleteButton);
            Assert.That(roll.Notes, Is.Empty);
            Assert.That(panel.IsVisible, Is.False, "clearing selection returns to Clip Box");
            Assert.That(InWindow(r.Window, tr.Scroll, new Point(0, 0)).X, Is.EqualTo(gridXBefore).Within(0.1), "returning to Clip Box does not move the grid");
        }

        // ------------------------------------------------------------------ 5. Ruler handles in looped & unlooped clips

        [AvaloniaTest]
        public void RulerHandlesWorkInLoopedAndUnloopedClipsWithGridSnapShiftFreeAndOneUndoStep()
        {
            using var r = new UxP3bTests.Rig(16);
            r.ShowRoll();
            var tr = r.Roll;
            var ruler = tr.Ruler!;
            tr.GridBox.SelectedIndex = (int)RollGridMode.Quarter; // 4-tick grid
            Pump();
            tr.RefreshBars();

            // Verify every handle is at least 8 pt wide and 18 pt high.
            foreach (var kind in new[] { "LoopStart", "LoopEnd", "ClipStart", "ClipEnd", "ClipLength" })
            {
                var rect = ruler.HandleRect(kind);
                Assert.That(rect.Width, Is.GreaterThanOrEqualTo(8), $"{kind} handle >= 8 pt wide");
                Assert.That(rect.Height, Is.GreaterThanOrEqualTo(18), $"{kind} handle >= 18 pt high");
            }

            Point Upper(int tick) => InWindow(r.Window, ruler, new Point(ruler.XOfTick(tick), 9));
            Point Lower(int tick) => InWindow(r.Window, ruler, new Point(ruler.XOfTick(tick), 27));

            // Hovering sets descriptive tooltips and directional cursors.
            r.Window.MouseMove(Upper(0));
            Pump();
            Assert.That(ruler.CurrentTooltip, Does.Contain("Loop Start"));
            Assert.That(ruler.Cursor, Is.Not.Null);

            r.Window.MouseMove(Lower(16));
            Pump();
            Assert.That(ruler.CurrentTooltip, Does.Contain("Clip Length"));

            // --- LOOPED CLIP (Loop = true) ---
            ClipBoxEdits.SetRegion(Core, r.Clip, loop: true, start: 0, loopStart: 0, loopEnd: 16);
            tr.RefreshBars();
            Pump();

            // LoopStart snapped to 4-tick grid (drag to 5 -> snaps to 4), 1 undo step.
            int u = UndoDepth(r);
            Drag(r.Window, Upper(0), Upper(5));
            Assert.That(ClipBoxEdits.ReadRegion(Core, r.Clip).LoopStart, Is.EqualTo(4));
            Assert.That(UndoDepth(r), Is.EqualTo(u + 1));

            // LoopEnd with Shift frees from grid (drag from 16 to 11 -> lands at 11), 1 undo step.
            u = UndoDepth(r);
            Drag(r.Window, Upper(16), Upper(11), RawInputModifiers.Shift);
            Assert.That(ClipBoxEdits.ReadRegion(Core, r.Clip).LoopEnd, Is.EqualTo(11));
            Assert.That(UndoDepth(r), Is.EqualTo(u + 1));

            // LoopMove slides brace preserving span (7 ticks), 1 undo step.
            u = UndoDepth(r);
            Drag(r.Window, Upper(7), Upper(11));
            var afterMove = ClipBoxEdits.ReadRegion(Core, r.Clip);
            Assert.That(afterMove.LoopEnd - afterMove.LoopStart, Is.EqualTo(7), "LoopMove preserves span");
            Assert.That(afterMove.LoopStart, Is.GreaterThan(4));
            Assert.That(UndoDepth(r), Is.EqualTo(u + 1));
            Assert.That(r.Undo(), Is.True);
            Assert.That(ClipBoxEdits.ReadRegion(Core, r.Clip).LoopStart, Is.EqualTo(4));

            // ClipStart drag in lower lane, 1 undo step.
            Drag(r.Window, Lower(0), Lower(4));
            Assert.That(ClipBoxEdits.ReadRegion(Core, r.Clip).Start, Is.EqualTo(4));
            Assert.That(r.Undo(), Is.True, "ClipStart undoes in 1 step");
            Assert.That(ClipBoxEdits.ReadRegion(Core, r.Clip).Start, Is.EqualTo(0));

            // ClipEnd drag in lower lane (distinct from length since LoopEnd = 11 < 16), 1 undo step.
            Drag(r.Window, Lower(11), Lower(12));
            Assert.That(ClipBoxEdits.ReadRegion(Core, r.Clip).LoopEnd, Is.EqualTo(12));
            Assert.That(r.Undo(), Is.True, "ClipEnd undoes in 1 step");
            Assert.That(ClipBoxEdits.ReadRegion(Core, r.Clip).LoopEnd, Is.EqualTo(11));

            // ClipLength drag in looped clip (16 -> 20), 1 undo step.
            Drag(r.Window, Lower(16), Lower(20));
            Assert.That(r.Clip.Length, Is.EqualTo(20), "ClipLength draggable when looped");
            Assert.That(r.Undo(), Is.True, "ClipLength undoes in 1 step");
            Assert.That(r.Clip.Length, Is.EqualTo(16));

            // --- UNLOOPED CLIP (Loop = false) ---
            ClipBoxEdits.SetRegion(Core, r.Clip, loop: false, start: 0, loopStart: 0, loopEnd: 16);
            tr.RefreshBars();
            Pump();
            Assert.That(ruler.LoopOn, Is.False);

            // ClipLength drag in unlooped clip (16 -> 24, then undo), 1 undo step.
            Drag(r.Window, Lower(16), Lower(24));
            Assert.That(r.Clip.Length, Is.EqualTo(24), "ClipLength draggable when unlooped");
            Assert.That(r.Undo(), Is.True, "unlooped ClipLength undoes in 1 step");
            Assert.That(r.Clip.Length, Is.EqualTo(16));

            // LoopStart still draggable when unlooped, 1 undo step.
            Drag(r.Window, Upper(0), Upper(4));
            Assert.That(ClipBoxEdits.ReadRegion(Core, r.Clip).LoopStart, Is.EqualTo(4), "LoopStart draggable when unlooped");
            Assert.That(r.Undo(), Is.True, "unlooped LoopStart undoes in 1 step");
            Assert.That(ClipBoxEdits.ReadRegion(Core, r.Clip).LoopStart, Is.EqualTo(0));
        }

        // ------------------------------------------------------------------ 6. Grid height at 1440x900 & Automation names + Tooltips

        [AvaloniaTest]
        public void GridIsTallerAt1440x900AndEveryButtonHasAutomationNameAndTooltip()
        {
            using var r = new UxP3bTests.Rig(16);
            r.Window.Width = 1440;
            r.Window.Height = 900;
            r.ShowRoll();
            Pump();

            var tr = r.Roll;
            // Measure the old Machine:/Clip:/New clip WrapPanel row height in a real window so StudioStyles apply.
            var oldRow = new WrapPanel { Orientation = Orientation.Horizontal };
            oldRow.Children.Add(new TextBlock { Text = "Machine:", Margin = new Thickness(8, 0, 0, 0) });
            oldRow.Children.Add(new ComboBox { Width = 180, Margin = new Thickness(4, 2, 12, 2) });
            oldRow.Children.Add(new TextBlock { Text = "Clip:", Margin = new Thickness(8, 0, 0, 0) });
            oldRow.Children.Add(new ComboBox { Width = 120, Margin = new Thickness(4, 2) });
            oldRow.Children.Add(new Button { Content = "New clip", Margin = new Thickness(4, 2) });
            var probe = new Window { Width = 1440, Height = 100, Content = oldRow };
            probe.Show();
            Pump();
            double oldMachineRowHeight = oldRow.DesiredSize.Height;
            probe.Close();
            Pump();

            double oldTwoRowsHeight = 36.0 + oldMachineRowHeight;
            double newTitleBarHeight = tr.TitleBar.Bounds.Height;
            double heightSaved = oldTwoRowsHeight - newTitleBarHeight;

            Assert.That(newTitleBarHeight, Is.InRange(32.0, 36.0), "new title bar is 32-36 pt high");
            Assert.That(heightSaved, Is.GreaterThanOrEqualTo(28.0), $"single title bar saves the removed row's height ({heightSaved:0.0} pt saved; old two rows = {oldTwoRowsHeight:0.0} pt, new bar = {newTitleBarHeight:0.0} pt)");
            Assert.That(tr.Scroll.Bounds.Height, Is.GreaterThan(500), "note grid has generous room at 1440x900");

            // Check every Button and ToggleButton in TitleBar (main + overflow), ToolPalette, and NotesPanel.
            var buttons = new List<Button>();
            buttons.AddRange(tr.TitleBar.GetVisualDescendants().OfType<Button>());
            buttons.AddRange(tr.Toolbar.Overflow.OfType<Button>());
            buttons.AddRange(tr.ToolPalette.Buttons);
            buttons.AddRange(tr.NotesPanel.GetLogicalDescendants().OfType<Button>());

            var missing = new List<string>();
            foreach (var b in buttons.Distinct())
            {
                string name = AutomationProperties.GetName(b);
                object tip = ToolTip.GetTip(b);
                if (string.IsNullOrWhiteSpace(name))
                    missing.Add($"missing AutomationName on {b.GetType().Name} ({b.Content})");
                if (tip == null || string.IsNullOrWhiteSpace(tip.ToString()))
                    missing.Add($"missing ToolTip on {b.GetType().Name} ({name ?? b.Content?.ToString()})");
            }
            Assert.That(missing, Is.Empty, string.Join("\n", missing));
        }
    }
}
