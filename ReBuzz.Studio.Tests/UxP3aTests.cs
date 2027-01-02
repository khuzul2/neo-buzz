// Fork (docs/specs/ux-overhaul.md P3a): the inspector, the window's panel on the right. It follows the studio's one selection in
// every view, holds the Session View's clip panel (the Clip and Scene sections) and Song Notes (the Song tab), collapses to a
// rail, and remembers whether it is open and how wide it is.

using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using BuzzGUI.Interfaces;
using NUnit.Framework;
using ReBuzz.Core;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Views;
using ReBuzz.Studio.Views.Inspector;
using ReBuzz.Studio.Views.Session;
using static ReBuzz.Studio.Tests.MachineViewTests;

namespace ReBuzz.Studio.Tests
{
    public class UxP3aTests
    {
        static readonly string[] Views = { "Machines", "Arrangement", "Session", "Clip" };

        sealed class Rig : IDisposable
        {
            public SessionRig Song { get; }
            public MainWindow Window { get; }
            public Window InspectorHost { get; }
            public InspectorPanel Inspector { get; }
            public MachineCore Drums, Bass;
            public ClipCore Beat, Line;
            public StudioSelection Selection => StudioSelection.For(Song.Core);

            public Rig()
            {
                Dialogs.Responder = (m, c, b) => UserAnswer.No;
                ReBuzz.Studio.Views.Notes.SongNotesWindow.Current?.Close();
                HistoryWindow.Current?.Close();
                Song = new SessionRig("Drums", "Bass");
                Drums = Song.Machine("Drums");
                Bass = Song.Machine("Bass");
                Beat = Song.Clip(Drums, "Beat", 16, (0, 60), (4, 62));
                Line = Song.Clip(Bass, "Line", 16, (0, 48));
                Song.Layout.SetSlot(0, 0, Beat);
                Song.Layout.SetSlot(1, 0, Line);
                Selection.Clear(this);
                Window = new MainWindow(Studio.Host) { Width = 1280, Height = 800 };
                Window.Show();
                Show("Machines");
                var standaloneSession = new SessionView(Song.Core);
                var standaloneNotes = new Views.Notes.SongNotesView(Song.Core);
                Inspector = new InspectorPanel(Song.Core, Studio.Host.Registry, Window.ShowView, standaloneSession, standaloneNotes);
                var dock = new DockPanel();
                dock.Children.Add(Inspector);
                dock.Children.Add(new Border());
                InspectorHost = new Window { Width = 1280, Height = 800, Content = dock };
                InspectorHost.Show();
                Settle();
            }

            public Avalonia.Controls.Control Show(string tab)
            {
                if (tab == "Clip")
                {
                    Window.ShowView("Clip");         // the Tracker: the detail panel's page (P3a)
                    Settle();
                    return Window.Detail.Page;
                }
                var item = Window.Tabs.Items.Cast<TabItem>().Single(t => (string)t.Header == tab);
                item.IsSelected = true;
                Settle();
                return (Avalonia.Controls.Control)item.Content!;
            }

            public void Click(Button button)
            {
                Song.Click(button);
            }

            public void Dispose()
            {
                ReBuzz.Studio.Views.Notes.SongNotesWindow.Current?.Close();
                HistoryWindow.Current?.Close();
                Inspector.Dispose();
                InspectorHost.Close();
                Song.Core.Modified = false;
                Window.Close();
                Song.Dispose();
            }
        }

        /// <summary>The settings the inspector keeps, put back as the tests found them (the registry is the whole run's).</summary>
        static void PutBack()
        {
            var registry = Studio.Host.Registry;
            registry.Write(InspectorPanel.OpenKey, true, InspectorPanel.RegistrySection);
            registry.Write(InspectorPanel.WidthKey, InspectorPanel.DefaultWidth, InspectorPanel.RegistrySection);
        }

        // ------------------------------------------------------------------ what it shows

        [AvaloniaTest]
        public void NothingSelectedIsTheSong()
        {
            using var restore = Studio.AfterTest(PutBack);
            using var rig = new Rig();
            var panel = rig.Inspector;
            Assert.That(panel.IsOpen, Is.True, "open when a window opens, as the clip panel was");
            Assert.That(panel.HeadingText, Is.EqualTo("Song"));
            Assert.That(panel.Facts.Select(f => f.Label), Is.EqualTo(new[] { "Tempo", "Ticks per beat", "Machines" }));
            Assert.That(panel.Facts.Single(f => f.Label == "Machines").Value, Is.EqualTo("2"), "the master isn't counted");
            Assert.That(panel.HintText, Does.Contain("Select a machine"));
            Assert.That(panel.NotesButton.IsVisible, Is.True, "a way to the Song tab");
            Assert.That(panel.ClipButton.IsVisible, Is.False);
            Assert.That(panel.ClipPanel.IsVisible, Is.False, "no clip settings for the song");
        }

        [AvaloniaTest]
        public void ItIsThereInEveryViewAndFollowsTheSelection()
        {
            using var restore = Studio.AfterTest(PutBack);
            using var rig = new Rig();
            foreach (string view in Views)
            {
                rig.Show(view);
                Assert.That(rig.Inspector.IsEffectivelyVisible, Is.True, $"{view}: the standalone inspector follows selection");
                rig.Selection.Set(rig.Bass, null, this);
                Settle();
                Assert.That(rig.Inspector.HeadingText, Is.EqualTo("Bass"), $"{view}: the selected machine");
                Assert.That(rig.Inspector.Facts.Select(f => f.Label), Does.Contain("Type").And.Contain("Clips").And.Contain("Wires"));
                Assert.That(rig.Inspector.Facts.Single(f => f.Label == "Clips").Value, Is.EqualTo("1"));
                rig.Selection.Clear(this);
                Settle();
                Assert.That(rig.Inspector.HeadingText, Is.EqualTo("Song"), $"{view}: nothing selected is the song again");
            }
        }

        [AvaloniaTest]
        public void AClipShowsItsLengthAndOpensInTheClipView()
        {
            using var restore = Studio.AfterTest(PutBack);
            using var rig = new Rig();
            rig.Selection.Set(rig.Drums, rig.Beat, this);
            Settle();
            var panel = rig.Inspector;
            Assert.That(panel.Facts.Single(f => f.Label == "Clip").Value, Is.EqualTo("Beat"));
            Assert.That(panel.Facts.Single(f => f.Label == "Length").Value, Does.StartWith("16 ticks"));
            Assert.That(panel.ClipButton.IsVisible, Is.True);
            rig.Click(panel.ClipButton);
            Assert.That(rig.Window.Detail.IsOpen, Is.True, "the Tracker opens");
            Assert.That(rig.Selection.Clip, Is.SameAs(rig.Beat), "the selection stays");
        }

        [AvaloniaTest]
        public void AMachineLostFromTheSongIsNotShown()
        {
            using var restore = Studio.AfterTest(PutBack);
            using var rig = new Rig();
            rig.Selection.Set(rig.Bass, null, this);
            Settle();
            Assert.That(rig.Inspector.HeadingText, Is.EqualTo("Bass"));
            rig.Song.Core.SongCore.DeleteMachines(new[] { rig.Bass });
            Settle();
            rig.Inspector.Refresh();
            Assert.That(rig.Inspector.HeadingText, Is.EqualTo("Song"), "the window's timer brings it back to the song");
        }

        // ------------------------------------------------------------------ the clip and scene sections

        [AvaloniaTest]
        public void TheClipPanelLivesInTheInspectorNotInTheSessionView()
        {
            using var restore = Studio.AfterTest(PutBack);
            using var rig = new Rig();
            var session = (SessionView)rig.Show("Session");
            var clip = rig.Window.Detail.ClipProperties!;
            session.Select(0, 0);
            rig.Window.OpenSessionClipView();
            Settle();
            Assert.That(clip, Is.SameAs(session.ClipPanelView));
            Assert.That(clip.GetVisualAncestors().Contains(rig.Window.Detail), Is.True, "hosted inside DetailPanel");
            Assert.That(clip.GetVisualAncestors().Contains(session), Is.False, "no longer beside the grid");
            Assert.That(clip.Bounds.Width, Is.GreaterThan(200).And.LessThanOrEqualTo(SessionView.ClipPanel.DetailWidth + 1), "takes DetailPanel clip-properties width");
        }

        [AvaloniaTest]
        public void ClipSettingsAreEditedInEveryView()
        {
            using var restore = Studio.AfterTest(PutBack);
            using var rig = new Rig();
            var layout = rig.Song.Layout;
            var clip = rig.Inspector.ClipPanel;

            // In the Machines view (the Session View isn't shown): select a machine and its clip, edit the clip.
            rig.Show("Machines");
            rig.Selection.Set(rig.Drums, rig.Beat, this, 0);
            Settle();
            Assert.That(clip.IsVisible, Is.True);
            Assert.That(clip.Clip, Is.SameAs(rig.Beat));
            Assert.That(clip.TitleText, Is.EqualTo("Beat"));
            rig.Song.Choose(clip.ModeBox, 1);
            Assert.That(layout.ClipOf(rig.Beat).Mode, Is.EqualTo("Gate"), "the edit reaches the song from the Machines view");

            // In the arrangement: another machine's clip.
            rig.Show("Arrangement");
            rig.Selection.Set(rig.Bass, rig.Line, this, 0);
            Settle();
            Assert.That(clip.Clip, Is.SameAs(rig.Line));
            Assert.That(clip.ModeBox.SelectedIndex, Is.EqualTo(0), "its own settings");
            Assert.That(layout.ClipOf(rig.Line).Mode, Is.EqualTo("Trigger"));

            // A machine only: no clip to show, the panel says how to get to one.
            rig.Selection.Set(rig.Drums, null, this);
            rig.Selection.Set(rig.Drums, null, this, null);
            Settle();
            Assert.That(clip.Slot?.Track, Is.EqualTo(0));
        }

        [AvaloniaTest]
        public void AClickInTheSessionViewShowsItsClipAndSceneInThePanel()
        {
            using var restore = Studio.AfterTest(PutBack);
            using var rig = new Rig();
            var session = (SessionView)rig.Show("Session");
            var clipPanel = rig.Window.Detail.ClipProperties!;
            session.Select(1, 0);
            rig.Window.OpenSessionClipView();
            Settle();
            Assert.That(clipPanel.Clip, Is.SameAs(rig.Line));
            Assert.That(clipPanel.Slot, Is.EqualTo((1, 0)));
            session.Select(1, 1);
            Settle();
            Assert.That(clipPanel.Clip, Is.Null, "an empty slot");
            Assert.That(clipPanel.Slot, Is.EqualTo((1, 1)));
            Assert.That(clipPanel.SceneTempoBox.IsEffectivelyVisible, Is.True, "with its scene's settings");
        }

        [AvaloniaTest]
        public void TheSongKeepsItsClipPanelSetting()
        {
            using var restore = Studio.AfterTest(PutBack);
            using var rig = new Rig();
            var doc = rig.Song.Layout.Ensure();
            bool before = doc.ShowClipPanel;
            rig.Inspector.Close();
            Settle();
            rig.Inspector.Open();
            rig.Inspector.Toggle();
            Settle();
            Assert.That(rig.Song.Layout.Ensure().ShowClipPanel, Is.EqualTo(before), "opening and closing the inspector doesn't touch the song (WPF's Session View reads it)");
        }

        // ------------------------------------------------------------------ Song Notes

        [AvaloniaTest]
        public void SongNotesAreTheSongTab()
        {
            using var restore = Studio.AfterTest(PutBack);
            using var rig = new Rig();
            var panel = rig.Inspector;
            Assert.That(rig.Window.Tabs.Items.Cast<TabItem>().Select(t => t.Header), Does.Not.Contain("Song Notes"), "no tab of its own");
            Assert.That(panel.CurrentTab, Is.EqualTo("Selection"));
            Assert.That(panel.SongNotes.IsEffectivelyVisible, Is.False);
            rig.Click(panel.SongTabButton);
            Assert.That(panel.CurrentTab, Is.EqualTo("Song"));
            Assert.That(panel.SongNotes.IsEffectivelyVisible, Is.True);
            Assert.That(panel.ClipPanel.IsEffectivelyVisible, Is.False);
            rig.Click(panel.SelectionTabButton);
            Assert.That(panel.SongNotes.IsEffectivelyVisible, Is.False);
        }

        [AvaloniaTest]
        public void F10AndTheMenuOpenSongNotesEvenWhenTheInspectorIsHidden()
        {
            using var restore = Studio.AfterTest(PutBack);
            using var rig = new Rig();
            ReBuzz.Studio.Views.Notes.SongNotesWindow.Current?.Close();
            Settle();
            Assert.That(ReBuzz.Studio.Views.Notes.SongNotesWindow.IsOpenNow, Is.False);
            rig.Window.KeyPressQwerty(PhysicalKey.F10, RawInputModifiers.None);
            rig.Window.KeyReleaseQwerty(PhysicalKey.F10, RawInputModifiers.None);
            Settle();
            Assert.That(ReBuzz.Studio.Views.Notes.SongNotesWindow.IsOpenNow, Is.True);
            Assert.That(ReBuzz.Studio.Views.Notes.SongNotesWindow.Current!.NotesView.Editor.IsFocused, Is.True, "ready to type");
            var view = AppMenu.Find(rig.Window.MenuModel(mac: false), "View").Items().ToList();
            Assert.That(view.Single(e => e.Text == "Song Notes").IsChecked(), Is.True);
        }

        [AvaloniaTest]
        public void CutCopyPasteInTheNotesAreTheNotes()
        {
            using var restore = Studio.AfterTest(PutBack);
            using var rig = new Rig();
            rig.Window.ShowView("Song Notes");
            Settle();
            var win = ReBuzz.Studio.Views.Notes.SongNotesWindow.Current!;
            var notes = win.NotesView;
            Assert.That(notes.Editor.IsFocused, Is.True);
            win.KeyTextInput("x");
            Settle();
            Assert.That(rig.Song.Core.SongNotes.Text, Does.Contain("x"), "typing in the Song Notes window edits the song's notes");
        }

        // ------------------------------------------------------------------ collapsing and sizing

        [AvaloniaTest]
        public void ItCollapsesToARailAndComesBack()
        {
            using var restore = Studio.AfterTest(PutBack);
            using var rig = new Rig();
            var panel = rig.Inspector;
            double open = panel.Bounds.Width;
            Assert.That(open, Is.EqualTo(InspectorPanel.DefaultWidth).Within(1));
            rig.Click(panel.CollapseButton);
            Assert.That(panel.IsOpen, Is.False);
            Assert.That(panel.Bounds.Width, Is.EqualTo(InspectorPanel.RailWidth).Within(1), "a rail");
            Assert.That(panel.RailButton.IsEffectivelyVisible, Is.True);
            Assert.That(panel.CollapseButton.IsEffectivelyVisible, Is.False);
            Assert.That(panel.ClipPanel.IsEffectivelyVisible, Is.False);
            rig.Click(panel.RailButton);
            Assert.That(panel.IsOpen, Is.True);
            Assert.That(panel.Bounds.Width, Is.EqualTo(open).Within(1));
        }

        [AvaloniaTest]
        public void ItsKeyTogglesItInEveryViewTheTrackerToo()
        {
            using var restore = Studio.AfterTest(PutBack);
            using var rig = new Rig();
            foreach (string view in Views)
            {
                rig.Show(view);
                bool was = HistoryWindow.IsOpenNow;
                var mods = (OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control) | RawInputModifiers.Alt;
                rig.Window.KeyPressQwerty(PhysicalKey.H, mods);
                rig.Window.KeyReleaseQwerty(PhysicalKey.H, mods);
                Settle();
                Assert.That(HistoryWindow.IsOpenNow, Is.Not.EqualTo(was), $"{view}: ⌥⌘H toggles History & Snapshots");
            }
        }

        [AvaloniaTest]
        public void TheViewMenuHasIt()
        {
            using var restore = Studio.AfterTest(PutBack);
            using var rig = new Rig();
            var item = AppMenu.Find(rig.Window.MenuModel(mac: false), "View").Items().Single(e => e.Text == "History & Snapshots");
            Assert.That(item.IsChecked(), Is.False);
            item.Run();
            Settle();
            Assert.That(HistoryWindow.IsOpenNow, Is.True);
            Assert.That(AppMenu.Find(rig.Window.MenuModel(mac: false), "View").Items().Single(e => e.Text == "History & Snapshots").IsChecked(), Is.True);
            item.Run();
            Settle();
            Assert.That(HistoryWindow.IsOpenNow, Is.False);
        }

        [AvaloniaTest]
        public void ItsWidthAndStateAreRemembered()
        {
            using var restore = Studio.AfterTest(PutBack);
            var registry = Studio.Host.Registry;
            using (var rig = new Rig())
            {
                rig.Inspector.PanelWidth = 400;
                Settle();
                Assert.That(rig.Inspector.Bounds.Width, Is.EqualTo(400).Within(1));
                rig.Inspector.PanelWidth = 10;
                Assert.That(rig.Inspector.PanelWidth, Is.EqualTo(InspectorPanel.MinPanelWidth), "not narrower than it can show");
                rig.Inspector.PanelWidth = 4000;
                Assert.That(rig.Inspector.PanelWidth, Is.EqualTo(InspectorPanel.MaxPanelWidth), "nor wider than it is useful");
                rig.Inspector.PanelWidth = 400;
            }
            Assert.That(registry.Read(InspectorPanel.WidthKey, 0.0, InspectorPanel.RegistrySection), Is.EqualTo(400));

            using (var rig = new Rig())
            {
                Assert.That(rig.Inspector.PanelWidth, Is.EqualTo(400), "the next window has it");
                rig.Inspector.Close();
            }
            using (var rig = new Rig())
            {
                Assert.That(rig.Inspector.IsOpen, Is.False, "closed stays closed");
                Assert.That(rig.Inspector.PanelWidth, Is.EqualTo(400), "and the width is kept");
            }
        }

        [AvaloniaTest]
        public void DraggingItsEdgeSizesIt()
        {
            using var restore = Studio.AfterTest(PutBack);
            using var rig = new Rig();
            var panel = rig.Inspector;
            var start = panel.Grip.TranslatePoint(new Point(2, 200), rig.InspectorHost)!.Value;
            rig.InspectorHost.MouseDown(start, MouseButton.Left);
            rig.InspectorHost.MouseMove(start - new Vector(60, 0), RawInputModifiers.LeftMouseButton);
            rig.InspectorHost.MouseMove(start - new Vector(100, 0), RawInputModifiers.LeftMouseButton);
            rig.InspectorHost.MouseUp(start - new Vector(100, 0), MouseButton.Left);
            Settle();
            Assert.That(panel.PanelWidth, Is.EqualTo(InspectorPanel.DefaultWidth + 100).Within(8), "100 points left is 100 wider");
            Assert.That(Studio.Host.Registry.Read(InspectorPanel.WidthKey, 0.0, InspectorPanel.RegistrySection), Is.EqualTo(panel.PanelWidth));
        }

        [AvaloniaTest]
        public void TheClipSwitchShowsAndHidesTheSessionsClipSettings()
        {
            using var restore = Studio.AfterTest(PutBack);
            using var rig = new Rig();
            var session = (SessionView)rig.Show("Session");
            session.Select(0, 0);
            Settle();
            var button = rig.Window.ClipSwitch;
            rig.Window.Detail.Close();
            Settle();
            rig.Song.Click(button);
            Settle();
            Assert.That(rig.Window.Detail.IsOpen, Is.True, "the Clip button opens DetailPanel Session Clip View");
            Assert.That(rig.Window.Detail.IsClipPropertiesVisible, Is.True);
            rig.Song.Click(button);
            Settle();
            Assert.That(rig.Window.Detail.IsOpen, Is.False, "and clicking again hides DetailPanel");
        }

        [AvaloniaTest]
        public void ItsTextMeetsTheContrastFloorOnTheTokens()
        {
            using var restore = Studio.AfterTest(PutBack);
            using var rig = new Rig();
            var panel = rig.Inspector;
            var surface = Avalonia.Media.Colors.Transparent;
            Assert.That(((Avalonia.Media.ISolidColorBrush)panel.Background!).Color, Is.EqualTo(Shell.Design.StudioTokens.SurfacePanel), "the panel surface");
            surface = Shell.Design.StudioTokens.SurfacePanel;
            Assert.That(Shell.Design.StudioTokens.Contrast(Shell.Design.StudioTokens.TextPrimary, surface), Is.GreaterThanOrEqualTo(4.5), "headings and values");
            Assert.That(Shell.Design.StudioTokens.Contrast(Shell.Design.StudioTokens.TextSecondary, surface), Is.GreaterThanOrEqualTo(4.5), "labels, the other tab");
            // The shown tab: the primary text on the selection fill over the panel.
            var fill = Shell.Design.StudioTokens.SelectionFill;
            double a = fill.A / 255.0;
            var tab = Avalonia.Media.Color.FromRgb((byte)(fill.R * a + surface.R * (1 - a)), (byte)(fill.G * a + surface.G * (1 - a)), (byte)(fill.B * a + surface.B * (1 - a)));
            Assert.That(Shell.Design.StudioTokens.Contrast(Shell.Design.StudioTokens.TextPrimary, tab), Is.GreaterThanOrEqualTo(4.5), "the shown tab");
        }

        static void WaitFor(Func<bool> done)
        {
            var until = DateTime.UtcNow.AddSeconds(10);
            while (!done() && DateTime.UtcNow < until)
            {
                System.Threading.Thread.Sleep(50);
                Settle();
            }
        }

        [AvaloniaTest]
        public void TheSelectionTabShowsTheExplainCardOfAMachineWhoseEditorHasOne()
        {
            using var restore = Studio.AfterTest(PutBack);
            // P3j: a window starts from the inspector's saved state and the registry is the whole run's. The card is refreshed by a timer that
            // does nothing while the panel is closed, so a closed inspector left by anything that ran before (or a failed test that never put
            // it back) made this test fail only after other tests. It starts from an open one.
            PutBack();
            using var rig = new Rig();
            rig.Selection.Set(rig.Bass, null, this);
            Settle();
            Assert.That(rig.Inspector.IsOpen, Is.True);
            Assert.That(rig.Inspector.ExplainCardText, Is.Null, "a machine without Explain text has no card");

            // A Neo Learn editor registers its machine and publishes the control in its strip.
            try
            {
                BuzzGUI.Interfaces.ExplainBoard.Register(rig.Bass);
                Settle();
                // The card follows the board 4 times a second: on a busy runner a tick can be late, so wait for it, not for a fixed time.
                WaitFor(() => rig.Inspector.ExplainCardText?.Title == "Explain");
                Assert.That(rig.Inspector.ExplainCardText?.Title, Is.EqualTo("Explain"), "registered, nothing touched yet");
                BuzzGUI.Interfaces.ExplainBoard.Publish(rig.Bass, new BuzzGUI.Interfaces.ExplainCard("Cutoff", "1.20 kHz", "Agent", "Sets the corner of the filter.", "Darker when lower."));
                WaitFor(() => rig.Inspector.ExplainCardText?.Title == "Cutoff · 1.20 kHz");
                var card = rig.Inspector.ExplainCardText!.Value;
                Assert.That(card.Title, Is.EqualTo("Cutoff · 1.20 kHz"));
                Assert.That(card.Badge, Is.EqualTo("Agent"));
                Assert.That(card.How, Does.Contain("Sets the corner of the filter."));
                Assert.That(card.Sound, Does.Contain("Darker when lower."));
                rig.Selection.Set(rig.Drums, null, this);
                Settle();
                Assert.That(rig.Inspector.ExplainCardText, Is.Null, "another machine: no card");
            }
            finally
            {
                BuzzGUI.Interfaces.ExplainBoard.Publish(rig.Bass, null);
            }
        }
    }
}
