// Fork (docs/specs/history-snapshots.md HS1b): the inspector's History tab. The steps newest first with name, time and source,
// the current one marked, the undone ones dimmed (still readable), a click or Enter goes there, and the Selection tab is as it was.

using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.VisualTree;
using BuzzGUI.Common;
using NUnit.Framework;
using ReBuzz.Core;
using ReBuzz.Core.Actions;
using ReBuzz.Core.SongHistory;
using ReBuzz.Studio.Views;
using NeoBuzz.TestSupport;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Views.Inspector;
using static ReBuzz.Studio.Tests.MachineViewTests;

namespace ReBuzz.Studio.Tests
{
    public class HistoryPanelTests
    {
        static void PutBack()
        {
            var registry = Studio.Host.Registry;
            registry.Write(InspectorPanel.OpenKey, true, InspectorPanel.RegistrySection);
            registry.Write(InspectorPanel.WidthKey, InspectorPanel.DefaultWidth, InspectorPanel.RegistrySection);
        }

        static string Text(Avalonia.Controls.Control row) =>
            string.Join(" | ", row.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text));

        [AvaloniaTest]
        public void TheHistoryTabListsTheStepsNewestFirstAndAClickJumpsThere()
        {
            using var restore = Studio.AfterTest(PutBack);
            Dialogs.Responder = (m, c, b) => UserAnswer.No;
            using var song = new SessionRig("Lead");
            var window = new MainWindow(Studio.Host) { Width = 1280, Height = 800 };
            window.Show();
            try
            {
                var core = song.Core;
                var stack = core.SongCore.ActionStack;
                long now = 0;
                stack.Clock = () => now;
                stack.Clear();
                int bpm = core.BPM;
                TransportEdits.SetTempo(core, bpm + 10);
                now += 1000;
                using (stack.BeginSource(HistorySource.Agent, "Agent: song_set"))
                    TransportEdits.SetLooping(core, false);
                now += 1000;
                TransportEdits.SetTempo(core, bpm + 20);
                Settle();

                HistoryWindow.Current?.Close();
                window.ShowHistory();
                Settle();
                var hw = HistoryWindow.Current;
                Assert.That(hw, Is.Not.Null, "HistoryWindow opens from MainWindow");
                Assert.That(hw!.History.IsEffectivelyVisible, Is.True);
                hw.History.Rebuild();

                var rows = hw.History.Rows;
                Assert.That(rows.Count, Is.EqualTo(3));
                Assert.That(Text(rows[0]), Does.Contain("Set tempo").And.Contain("Manual"), "newest at the top");
                Assert.That(Text(rows[1]), Does.Contain("Agent: song_set").And.Contain("| Agent |"), "the agent's step is told apart");
                Assert.That(Text(rows[0]), Does.Contain("▶"), "the current position is marked");
                Assert.That(Text(rows[1]), Does.Not.Contain("▶"));

                // A click on the oldest step undoes the two after it, which stay listed, dimmed.
                var oldest = rows[2];
                oldest.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
                Assert.That(core.BPM, Is.EqualTo(bpm + 10));
                Assert.That(core.Looping, Is.True);
                hw.History.Rebuild();
                rows = hw.History.Rows;
                Assert.That(rows.Count, Is.EqualTo(3), "the redo side is still listed");
                Assert.That(Text(rows[2]), Does.Contain("▶"), "the current position moved");
                Assert.That(rows[0].GetLogicalDescendants().OfType<TextBlock>().ElementAt(1).FontStyle, Is.EqualTo(FontStyle.Italic), "undone steps are dimmed");

                // And back to the newest.
                Assert.That(hw.History.Jump((int)rows[0].Tag!), Is.True);
                Assert.That(core.BPM, Is.EqualTo(bpm + 20));
                Assert.That(core.Looping, Is.False);
                Assert.That(hw.History.Jump(987654), Is.False, "a step that isn't there");

                // A step from anywhere (an agent on another thread) redraws the list.
                stack.Clear();
                Settle();
                Assert.That(hw.History.Rows, Is.Empty);

                hw.Close();
                Settle();
                Assert.That(HistoryWindow.Current, Is.Null);
            }
            finally
            {
                window.Close();
            }
        }

        [AvaloniaTest]
        public void TheHistoryTabsTextIsReadableOnEveryRowBackground()
        {
            // The dimmed rows use the secondary text colour, not opacity: 4.5:1 or more on the panel, and on the current row's fill.
            var panel = StudioTokens.SurfacePanel;
            var current = StudioTokens.SelectionFill;
            Color Over(Color top, Color under)
            {
                double a = top.A / 255.0;
                byte Mix(byte t, byte u) => (byte)Math.Round(t * a + u * (1 - a));
                return Color.FromRgb(Mix(top.R, under.R), Mix(top.G, under.G), Mix(top.B, under.B));
            }
            var fill = Over(current, panel);
            foreach (var (text, on, what) in new[]
            {
                (StudioTokens.TextPrimary, panel, "a done step"),
                (StudioTokens.TextSecondary, panel, "an undone step, the source and the time"),
                                (StudioTokens.TextPrimary, fill, "the current step, its source and time"),
                (StudioTokens.TextPrimary, fill, "the current marker"),
            })
                Assert.That(StudioTokens.Contrast(text, on), Is.GreaterThanOrEqualTo(4.5), what);
        }

        [AvaloniaTest]
        public void TheSourcesHaveTheirLabels()
        {
            Assert.That(HistoryTab.SourceLabel(HistorySource.Manual), Is.EqualTo("Manual"));
            Assert.That(HistoryTab.SourceLabel(HistorySource.Agent), Is.EqualTo("Agent"));
            Assert.That(HistoryTab.SourceLabel(HistorySource.Midi), Is.EqualTo("MIDI"));
        }
    }
    /// <summary>
    /// Fork (UX18, #255): the inspector follows the click. The selected clip's or scene's section first, sections that fold and are remembered,
    /// a cue when the content runs on, the macros in four fixed columns, the MIDI page as one line, History as its empty state until a
    /// snapshot exists, then a list with its actions on each row.
    /// </summary>
    public class InspectorFollowsTheClickTests
    {
        static void Settle() => MachineViewTests.Settle();

        static void PutBack()
        {
            var registry = Studio.Host.Registry;
            registry.Write(InspectorPanel.OpenKey, true, InspectorPanel.RegistrySection);
            registry.Write(InspectorPanel.WidthKey, InspectorPanel.DefaultWidth, InspectorPanel.RegistrySection);
            foreach (var key in new[] { "Details", "Macros", "Pinned", "Input", "Midi" })
                registry.Write("InspectorSection" + key, -1, InspectorPanel.RegistrySection);
        }

        sealed class Rig : IDisposable
        {
            public SessionRig Song { get; }
            public Window Window { get; }
            public InspectorPanel Inspector { get; }
            public MachineCore Drums { get; }
            public MachineCore Bass { get; }
            public ClipCore Beat { get; }
            bool sessionShown = true;

            public Rig(double width, double height)
            {
                Dialogs.Responder = (m, c, b) => UserAnswer.No;
                Song = new SessionRig("Drums", "Bass");
                Drums = Song.Machine("Drums");
                Bass = Song.Machine("Bass");
                Beat = Song.Clip(Drums, "Beat", 16, (0, 60), (4, 62));
                Song.Layout.SetSlot(0, 0, Beat);
                StudioSelection.For(Song.Core).Clear(this);
                var session = new Views.Session.SessionView(Song.Core);
                var notes = new Views.Notes.SongNotesView(Song.Core);
                Inspector = new InspectorPanel(Song.Core, Studio.Host.Registry, v => sessionShown = v == "Session", session, notes);
                Inspector.SessionShown = () => sessionShown;
                Inspector.Open();
                var dock = new DockPanel();
                dock.Children.Add(Inspector);
                dock.Children.Add(session);
                Window = new Window { Width = width, Height = height, Content = dock };
                Window.Show();
                Settle();
            }

            public void ShowView(string view) { sessionShown = view == "Session"; Inspector.Refresh(); }

            public StudioSelection Selection => StudioSelection.For(Song.Core);

            public void Dispose()
            {
                Inspector.Dispose();
                Window.Close();
                Song.Dispose();
            }
        }

        static Rect Box(Visual v, Visual root) => new Rect(v.TranslatePoint(default, root)!.Value, v.Bounds.Size);

        static void AssertInside(Avalonia.Controls.Control c, Rect viewport, Visual root, string what)
        {
            Assert.That(c.IsEffectivelyVisible, Is.True, what + " is shown");
            var box = Box(c, root);
            Assert.That(box.Top, Is.GreaterThanOrEqualTo(viewport.Top - 1), what + " starts inside the viewport " + viewport + ": " + box);
            Assert.That(box.Bottom, Is.LessThanOrEqualTo(viewport.Bottom + 1), what + " ends inside the viewport " + viewport + ": " + box);
        }

        [AvaloniaTest]
        public void AClipSelectedAt900PtShowsLaunchModeQuantizeAndFollowActionInsideTheViewport()
        {
            using var restore = Studio.AfterTest(PutBack);
            using var rig = new Rig(1440, 900);
            var panel = rig.Inspector;
            rig.Selection.Set(rig.Drums, rig.Beat, this, scene: 0);
            Settle();
            panel.Refresh();
            Settle();

            Assert.That(panel.ClipSectionFirst, Is.True, "the clip's section comes first");
            var viewport = Box(panel.Scroller, rig.Window);
            Assert.That(viewport.Bottom, Is.GreaterThan(800), "the window is 900 pt tall, so the viewport reaches down");
            var clip = panel.ClipPanel;
            AssertInside(clip.ModeBox, viewport, rig.Window, "Launch mode");
            AssertInside(clip.QuantizeBox, viewport, rig.Window, "Quantize");
            AssertInside((Avalonia.Controls.Control)clip.ClipFollow.Children[0], viewport, rig.Window, "Follow action");
        }

        [AvaloniaTest]
        public void TheClipOrSceneSectionComesFirstAndTheMachineSectionsFirstOtherwise()
        {
            using var restore = Studio.AfterTest(PutBack);
            using var rig = new Rig(1440, 900);
            var panel = rig.Inspector;

            // In the Machines view a machine alone has no clip to show: its own sections first.
            rig.ShowView("Machines");
            rig.Selection.Set(rig.Drums, null, this);
            Settle();
            panel.Refresh();
            Assert.That(panel.ClipSectionFirst, Is.False, "a machine alone: its own sections first");
            rig.ShowView("Session");
            Settle();

            rig.Selection.Set(rig.Drums, rig.Beat, this, scene: 0);
            Settle();
            panel.Refresh();
            Assert.That(panel.ClipSectionFirst, Is.True, "a clip is selected");

            rig.Selection.Set(rig.Bass, null, this, scene: 0);
            Settle();
            panel.Refresh();
            Assert.That(panel.ClipSectionFirst, Is.True, "a scene (an empty slot) is selected");

            rig.Selection.Clear(this);
            Settle();
            panel.Refresh();
            Assert.That(panel.ClipSectionFirst, Is.False, "nothing selected: the song");
        }

        [AvaloniaTest]
        public void SectionsFoldAndTheStateIsRemembered()
        {
            using var restore = Studio.AfterTest(PutBack);
            using var rig = new Rig(1440, 900);
            var panel = rig.Inspector;
            rig.Selection.Set(rig.Drums, null, this);
            Settle();
            panel.Refresh();

            var details = panel.Details;
            Assert.That(details.Expanded, Is.True, "open until folded");
            Assert.That(details.Body.IsEffectivelyVisible, Is.True);
            rig.Song.Click(details.Header);
            Assert.That(details.Expanded, Is.False);
            Assert.That(details.Body.IsVisible, Is.False, "the facts are folded away");
            Assert.That(details.Header.IsEffectivelyVisible, Is.True, "the header stays");
            Assert.That(new SectionState(Studio.Host.Registry).Get("Details"), Is.False, "remembered in the settings, for the next panel");

            // Another panel reads it.
            var again = new InspectorSection("Details", "DETAILS", new Border(), new SectionState(Studio.Host.Registry));
            Assert.That(again.Expanded, Is.False);
            again.Expanded = true;
            Assert.That(new SectionState(Studio.Host.Registry).Get("Details"), Is.True);
        }

        [AvaloniaTest]
        public void TheMidiPageIsOneLineUntilAControllerIsOpen()
        {
            using var restore = Studio.AfterTest(PutBack);
            using var rig = new Rig(1440, 900);
            var panel = rig.Inspector;
            rig.Selection.Set(rig.Drums, null, this);
            Settle();
            panel.Refresh();
            var page = panel.MidiPage;
            page.Refresh();
            Assert.That(page.IsVisible, Is.True, "a track is selected");
            Assert.That(page.Section.Expanded, Is.False, "no controller is open: folded by default");
            Assert.That(page.Section.Body.IsVisible, Is.False, "the slots are not drawn");
            Assert.That(page.Section.Summary, Does.Contain("no controller open"), "its one line says why");
            Assert.That(page.Bounds.Height, Is.LessThan(40), "one line");

            rig.Song.Click(page.Section.Header);
            Assert.That(page.Section.Expanded, Is.True, "the person can open it");
            Assert.That(page.StatusText, Does.Not.Contain("generator's pin"), "the help is plain");
        }

        [AvaloniaTest]
        public void TheInspectorShowsAFadeWhileItsContentRunsOnAndNotWhenItFits()
        {
            using var restore = Studio.AfterTest(PutBack);
            using var rig = new Rig(1440, 500);
            var panel = rig.Inspector;
            rig.Selection.Set(rig.Drums, rig.Beat, this, scene: 0);
            Settle();
            panel.Refresh();
            Settle();
            Assert.That(panel.Scroller.Extent.Height, Is.GreaterThan(panel.Scroller.Viewport.Height), "the clip's settings are taller than 500 pt");
            Assert.That(panel.ShowsMoreBelow, Is.True, "a fade says there is more below");
            panel.Scroller.Offset = new Vector(0, panel.Scroller.Extent.Height);
            Settle();
            Assert.That(panel.ShowsMoreBelow, Is.False, "scrolled to the end: nothing more");

            rig.Selection.Clear(this);
            Settle();
            panel.Refresh();
            rig.Window.Height = 900;
            Settle();
            Assert.That(panel.Scroller.Extent.Height, Is.LessThanOrEqualTo(panel.Scroller.Viewport.Height + 1), "the song's facts fit at 900 pt");
            Assert.That(panel.ShowsMoreBelow, Is.False, "it fits: no fade");
        }

        [AvaloniaTest]
        public void TheMacrosAreFourFixedColumnsWithTheKnobsAtTheTopOfTheirCells()
        {
            var m = Studio.Host.Core;
            m.SongCore.CreateMachine("Neo Poly", null, "UX18 Macros", null, null, null, -1, 0.3f, 0.3f);
            var machine = m.SongCore.MachinesList.First(x => x.Name == "UX18 Macros");
            var host = new Window { Width = 320, Height = 700 };
            try
            {
                var device = new InspectorDevice(m);
                host.Content = new Border { Padding = new Thickness(12), Child = device };
                host.Show();
                device.Show(machine);
                Settle();
                var cells = device.MacroCells;
                Assert.That(cells.Count, Is.GreaterThanOrEqualTo(5), "more than one row of macros");
                var boxes = cells.Select(c => Box(c, host)).ToList();
                double firstRow = boxes[0].Top;
                for (int i = 0; i < 4; i++)
                    Assert.That(boxes[i].Top, Is.EqualTo(firstRow).Within(0.5), $"macro {i + 1} is in the first row");
                Assert.That(boxes[4].Left, Is.EqualTo(boxes[0].Left).Within(0.5), "the fifth starts the second row, under the first");
                Assert.That(boxes[4].Top, Is.GreaterThan(firstRow + 40));
                for (int i = 1; i < 4; i++)
                    Assert.That(boxes[i].Left, Is.GreaterThan(boxes[i - 1].Left + 40), "four equal columns");
                foreach (var c in cells)
                {
                    Assert.That(c.Height, Is.EqualTo(InspectorDevice.CellHeight), "two label lines are reserved in every cell");
                    Assert.That(c.Face.TranslatePoint(default, c)!.Value.Y, Is.EqualTo(0).Within(0.5), "the knob is at the top of its cell: " + c.Param.Parameter.Name);
                    Assert.That(Box(c, host).Right, Is.LessThanOrEqualTo(host.Bounds.Width - 12 + 0.5), "inside the panel");
                }
            }
            finally
            {
                host.Close();
                m.UiHost.ReleaseMachine(machine);
                m.SongCore.DeleteMachines(new[] { machine });
                Settle();
            }
        }

        [AvaloniaTest]
        public void TheMidiChannelChooserOfTheInputRowIsWideEnoughForItsText()
        {
            using var restore = Studio.AfterTest(PutBack);
            using var rig = new Rig(1440, 900);
            var panel = rig.Inspector;
            rig.Selection.Set(rig.Drums, null, this);
            Settle();
            panel.Refresh();
            Settle();
            var input = panel.InputSection.GetVisualDescendants().OfType<ReBuzz.Studio.Views.Session.TrackInputView>().FirstOrDefault();
            Assert.That(input, Is.Not.Null, "a generator has an Input section");
            var channel = input!.ChannelBox;
            Assert.That(channel.IsEffectivelyVisible, Is.True);
            Assert.That(channel.Bounds.Width, Is.GreaterThanOrEqualTo(64), "the chooser has its width");
            Assert.That(channel.MinWidth, Is.EqualTo(64));
        }

        [AvaloniaTest]
        public void AnEmptyClipSectionHasNoGapAndTheScenesFieldsSayWhatEmptyMeans()
        {
            using var restore = Studio.AfterTest(PutBack);
            using var rig = new Rig(1440, 900);
            var panel = rig.Inspector;
            rig.Selection.Set(rig.Bass, null, this, scene: 0);
            Settle();
            panel.Refresh();
            Settle();
            var clip = panel.ClipPanel;
            Assert.That(clip.TitleText, Is.EqualTo("Clip"));
            var title = clip.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "Clip");
            var hint = clip.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text.StartsWith("Empty slot"));
            double gap = Box(hint, rig.Window).Top - Box(title, rig.Window).Bottom;
            Assert.That(gap, Is.LessThan(12), "the hint follows the title closely (it was about 40 pt of nothing)");
            Assert.That(clip.SceneTempoBox.Watermark, Is.Not.Null.And.Not.Empty, "a placeholder in the scene's Tempo");
            Assert.That(clip.SceneBeatsBox.Watermark, Is.Not.Null.And.Not.Empty, "a placeholder in the scene's Beats/bar");
        }

        [AvaloniaTest]
        public void HistoryIsItsEmptyStateUntilASnapshotExistsThenAListWithItsActionsOnEveryRow()
        {
            string root = TestTemp.Path("ux18-history-" + Environment.ProcessId);
            string old = SongSnapshots.UntitledRoot;
            SongSnapshots.UntitledRoot = root;
            using var restore = Studio.AfterTest(() => { SongSnapshots.UntitledRoot = old; try { Directory.Delete(root, true); } catch (IOException) { } });
            using var rig = new SessionRig("Lead");
            var core = rig.Core;
            core.Snapshots.Bind(null);
            var tab = new HistoryTab(core);
            var window = new Window { Width = 320, Height = 700, Content = tab };
            window.Show();
            try
            {
                Settle();
                var section = tab.Snapshots;
                var buttons = section.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToList();
                Assert.That(buttons.Select(b => b.Content), Is.EqualTo(new object[] { "Save" }), "before any snapshot only Save, to make the first");
                Assert.That(section.GetVisualDescendants().OfType<ComboBox>().Any(c => c.IsEffectivelyVisible), Is.False, "no choosers");
                Assert.That(section.GetVisualDescendants().OfType<CheckBox>().Any(c => c.IsEffectivelyVisible), Is.False, "no options");

                core.Snapshots.Capture("one");
                core.Snapshots.Flush();
                section.Refresh();
                Settle();
                Assert.That(section.Rows.Count, Is.EqualTo(1));
                var row = section.Rows[0];
                Assert.That(row.GetVisualDescendants().OfType<Button>().Select(b => b.Content), Is.EqualTo(new object[] { "Restore", "⋯" }), "Restore and a menu on the row");
                Assert.That(section.ToggleButton.IsEffectivelyVisible, Is.False, "A/B needs two snapshots");
                Assert.That(section.GetVisualDescendants().OfType<ComboBox>().Any(c => c.IsEffectivelyVisible), Is.True, "when to apply a restore while playing");

                core.Snapshots.Capture("two");
                core.Snapshots.Flush();
                section.Refresh();
                Settle();
                Assert.That(section.Rows.Count, Is.EqualTo(2));
                Assert.That(section.Rows.All(r => r.GetVisualDescendants().OfType<Button>().Count() == 2), Is.True, "every row has its own actions");
                Assert.That(section.ToggleButton.IsEffectivelyVisible, Is.True, "with two snapshots, the A/B switch");
                Assert.That(section.ToggleButton.IsEnabled, Is.False, "until A and B are set");
            }
            finally { window.Close(); tab.Dispose(); Settle(); core.Modified = false; }
        }
    }
}
