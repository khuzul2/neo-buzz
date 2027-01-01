// Fork (docs/specs/studio-mvp.md S5): the Session View on Avalonia, driven headless through its
// controls with simulated mouse and keys, following the scenarios of the WPF view's tests
// (ReBuzz.SessionTests: SessionViewTests, SessionPlayableTests, SessionClipTests, SessionMixerTests,
// SessionRecordingTests, SessionPerformanceTests, PianoRollTests). Each saves screenshots.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Core.Session;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Views.Detail;
using ReBuzz.Studio.Views.Mixer;
using ReBuzz.Studio.Views.Session;
using static ReBuzz.Studio.Tests.SessionRig;

namespace ReBuzz.Studio.Tests
{
    using Control = Avalonia.Controls.Control;

    public class SessionViewTests
    {
        static ClipState StateOf(SessionRig rig, int track, IClip clip) => rig.Session.GetState(rig.Layout.SequenceOf(track), clip);

        // ------------------------------------------------------------------ the tab

        [AvaloniaTest]
        public void TheSessionTabIsTheSessionView()
        {
            using var rig = new SessionRig("Drums", "Bass");
            rig.Clip(rig.Machine("Drums"), "Beat", Bar);
            rig.Clip(rig.Machine("Bass"), "Line", 2 * Bar);
            var window = new MainWindow(Studio.Host) { Width = 1280, Height = 800 };
            Quiet(window);
            window.Show();
            try
            {
                var tab = window.Tabs.Items.Cast<TabItem>().Single(t => (string)t.Header == "Session");
                window.Tabs.SelectedItem = tab;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.That(tab.Content, Is.InstanceOf<SessionView>());
                var view = (SessionView)tab.Content;
                Assert.That(view.Slots.Where(s => s.Clip != null).Select(s => s.Clip.Name), Is.EquivalentTo(new[] { "Beat", "Line" }),
                    "a song without a layout fills the grid from its clips");
                Assert.That(view.Headers.Select(h => h.Machine?.Name), Is.EqualTo(new[] { "Drums", "Bass" }));
                Studio.Screenshot(window, "session-tab");
            }
            finally
            {
                window.Close();
            }
        }

        // ------------------------------------------------------------------ launching (SessionViewTests)

        [AvaloniaTest]
        public void LaunchingASceneShowsItQueuedThenPlaying()
        {
            using var rig = new SessionRig("Drums", "Bass", "Lead");
            var beat = rig.Clip(rig.Machine("Drums"), "Beat", Bar, (0, 36), (4, 38), (8, 36), (12, 38));
            var fill = rig.Clip(rig.Machine("Drums"), "Fill", Bar, (0, 36), (2, 36), (4, 38));
            rig.Clip(rig.Machine("Drums"), "Break", 2 * Bar);
            var line = rig.Clip(rig.Machine("Bass"), "Line A", 2 * Bar, (0, 40), (8, 43));
            var lineB = rig.Clip(rig.Machine("Bass"), "Line B", 2 * Bar, (0, 45));
            var hook = rig.Clip(rig.Machine("Lead"), "Hook", Bar, (0, 72));
            rig.Clip(rig.Machine("Lead"), "Answer", Bar);
            var layout = rig.Layout;
            layout.Ensure();
            layout.RenameScene(0, "Intro");
            layout.RenameScene(1, "Verse");
            layout.RenameScene(2, "Drop");
            layout.SetClipColor(fill, 10);          // orange
            layout.SetClipColor(lineB, 14);         // sky blue
            layout.SetTrackColor(0, 9);
            layout.SetSceneColor(0, 13);
            layout.SetSceneTempo(2, 140);

            var view = rig.Show();
            Assert.That(rig.Core.SessionCore.Clock, Is.LessThan(0), "stopped");
            rig.Screenshot("session-grid");

            rig.Click(view.Scenes[0]);                                 // the scene's button
            Assert.That(StateOf(rig, 0, beat), Is.EqualTo(ClipState.Queued));
            Assert.That(StateOf(rig, 1, line), Is.EqualTo(ClipState.Queued));
            Assert.That(StateOf(rig, 2, hook), Is.EqualTo(ClipState.Queued));
            Assert.That(view.Selected, Is.EqualTo((0, 0)), "select on launch: the scene's row");

            rig.RunTicks(6);
            view.RefreshState();
            Assert.That(StateOf(rig, 0, beat), Is.EqualTo(ClipState.Playing));
            Assert.That(StateOf(rig, 1, line), Is.EqualTo(ClipState.Playing));
            Assert.That(ReBuzz.Studio.Shell.TransportBar.PositionOf(rig.Core), Does.StartWith("1.2."), "the session clock, in the top bar: bar.beat.tick");
            // Fork (ux-overhaul.md §3.1): a clip keeps its fill while it plays; the play green is its ▶ on a dark chip and its outline.
            // MX1: an uncoloured clip's colour is its track's (the user's, else the one the track was given): option A, a colour per track.
            var trackColour = TrackColour.BrushOf(rig.Layout.SequenceOf(0).Machine);
            Assert.That(view.SlotAt(0, 0).Background, Is.SameAs(trackColour).Or.SameAs(SessionPalette.Lighten(trackColour, 0.1)),
                "an uncoloured clip keeps its colour, its track's colour, while it plays (it turned green, a colour a user can pick)");
            Assert.That(LitAsPlaying(view.SlotAt(0, 0)), Is.True, "its ▶ in the play colour");
            Assert.That(LitAsPlaying(view.SlotAt(1, 0)) && ReferenceEquals(view.SlotAt(1, 0).Outline, SessionPalette.Playing), Is.True, "an unselected one's outline too");
            Assert.That(view.SlotAt(0, 0).ChipColour, Is.SameAs(SessionPalette.StateChip));

            // Line B waits for the next bar on the bass track: its ▶ launches it.
            rig.Click(view.SlotAt(1, 1).LaunchArea);
            Assert.That(StateOf(rig, 1, lineB), Is.EqualTo(ClipState.Queued));
            Assert.That(StateOf(rig, 1, line), Is.EqualTo(ClipState.Playing), "until the bar line");
            rig.Screenshot("session-grid-playing");

            rig.RunTicks(Bar);
            Assert.That(StateOf(rig, 1, lineB), Is.EqualTo(ClipState.Playing));

            // The track's stop button, then Stop all.
            rig.Click(view.SlotAt(1, 3), fx: 0.5);                    // an empty slot's ■
            rig.RunTicks(Bar);
            Assert.That(rig.Session.GetPlaying(rig.Layout.SequenceOf(1)), Is.Null, "the empty slot's ■ stopped the track");
            rig.Click(view.StopAllCell);
            rig.RunTicks(Bar);
            Assert.That(rig.Session.GetPlaying(rig.Layout.SequenceOf(0)), Is.Null);
        }

        // Its ▶ in the play colour on the dark chip (the outline too, unless the slot is selected: then it has the selection's).
        /// <summary>An uncoloured clip of a Neo Poly track (P3h): the Synth identity colour.</summary>
        static readonly Avalonia.Media.IBrush Identity = ReBuzz.Studio.Shell.Design.StudioTokens.IdentityBrush(NeoBuzz.Editor.MachineCategory.Synth);

        static bool LitAsPlaying(SessionView.SlotCell cell) =>
            cell.ShownState == "playing" && ReferenceEquals(cell.GlyphColour, SessionPalette.Playing) && ReferenceEquals(cell.ChipColour, SessionPalette.StateChip);

        [AvaloniaTest]
        public void OnlyTheSlotAClipPlaysFromShowsItPlaying()
        {
            // The demo song's case (gallery mac-042): one clip in several slots of a track. A
            // track plays one clip at a time, so only the slot it was launched from may light up.
            using var rig = new SessionRig("Drums", "Pad");
            var beat = rig.Clip(rig.Machine("Drums"), "Beat", Bar, (0, 36), (8, 38));
            var chords = rig.Clip(rig.Machine("Pad"), "Chords", Bar, (0, 60));
            var layout = rig.Layout;
            layout.Ensure();
            for (int s = 0; s < 3; s++) layout.SetSlot(1, s, chords);
            layout.ClearSlot(0, 0);
            layout.SetSlot(0, 1, beat);
            layout.SetSlot(0, 2, beat);
            var view = rig.Show();

            rig.Click(view.Scenes[2]);
            Assert.That(layout.SlotState(1, 2), Is.EqualTo(ClipState.Queued));
            Assert.That(layout.SlotState(1, 0), Is.EqualTo(ClipState.Stopped), "the same clip in another scene doesn't wait");
            rig.RunTicks(6);
            view.RefreshState();
            Assert.That(layout.SlotState(1, 2), Is.EqualTo(ClipState.Playing));
            Assert.That(layout.SlotState(0, 2), Is.EqualTo(ClipState.Playing));
            Assert.That(new[] { layout.SlotState(1, 0), layout.SlotState(1, 1), layout.SlotState(0, 1) }, Is.All.EqualTo(ClipState.Stopped));
            Assert.That(LitAsPlaying(view.SlotAt(1, 2)) && LitAsPlaying(view.SlotAt(0, 2)), Is.True, "the scene launched plays");
            Assert.That(new[] { view.SlotAt(1, 0), view.SlotAt(1, 1), view.SlotAt(0, 1) }.Where(LitAsPlaying).Select(c => $"{c.Track},{c.Scene}"), Is.Empty,
                "slots sharing the playing clip stay unlit");
            rig.Screenshot("session-one-slot-plays");

            // Launching the same clip from another slot: that slot waits, the playing one plays on.
            rig.Click(view.SlotAt(1, 0).LaunchArea);
            Assert.That(layout.SlotState(1, 0), Is.EqualTo(ClipState.Queued));
            Assert.That(layout.SlotState(1, 2), Is.EqualTo(ClipState.Playing), "until the bar line");
            Assert.That(layout.SlotState(1, 1), Is.EqualTo(ClipState.Stopped));
            rig.RunTicks(Bar);
            Assert.That(layout.SlotState(1, 0), Is.EqualTo(ClipState.Playing));
            Assert.That(layout.SlotState(1, 2), Is.EqualTo(ClipState.Stopped));

            // A launch that doesn't say its slot (the agent's): the first slot holding the clip.
            rig.Session.Launch(layout.SequenceOf(0), beat);
            rig.RunTicks(Bar);
            Assert.That(layout.SlotState(0, 1), Is.EqualTo(ClipState.Playing));
            Assert.That(layout.SlotState(0, 2), Is.EqualTo(ClipState.Stopped));

            // The clip panel of a slot sharing the playing clip says it's stopped.
            rig.Click(view.SlotAt(1, 2), fx: 0.8);
            view.RefreshState();
            Assert.That(view.Selected, Is.EqualTo((1, 2)));
            Assert.That(view.ClipPanelView.StatusText, Is.EqualTo("stopped"));
        }

        // ------------------------------------------------------------------ tracks (gallery mac-224, mac-227)

        [AvaloniaTest]
        public void TheTrackMenuRenamesArmsStopsAndRemovesAndPlusTrackLeavesOutReturns()
        {
            using var rig = new SessionRig("Drums", "Lead");
            var verb = rig.Add("Neo Verb", "Verb", track: false);
            rig.Add("Neo Delay", "Delay", track: false);
            var beat = rig.Clip(rig.Machine("Drums"), "Beat", Bar, (0, 36), (8, 38));
            rig.Clip(rig.Machine("Lead"), "Hook", Bar, (0, 72));
            var layout = rig.Layout;
            layout.Ensure();
            layout.AddReturn(verb);
            var view = rig.Show();

            // + Track offers the machines without a track, not the Verb return (mac-227).
            Assert.That(layout.MachinesWithoutTrack().Select(m => m.Name), Is.EqualTo(new[] { "Delay" }));
            rig.Click(view.AddTrackButton);
            Assert.That(view.ClickMenuItem("Verb"), Is.False, "a return isn't offered");
            Assert.That(view.ClickMenuItem("Delay"), Is.True);
            rig.Settle();
            Assert.That(layout.Document.Tracks.Select(t => t.Machine), Is.EqualTo(new[] { "Drums", "Lead", "Delay" }));

            // The header's menu (mac-224): arm, stop, rename, remove.
            rig.Click(view.Headers[0], MouseButton.Right);
            rig.Menu("Arm");
            Assert.That(layout.IsArmed(0), Is.True);
            rig.Click(view.Headers[0], MouseButton.Right);
            rig.Screenshot("session-track-menu");
            rig.Menu("Arm");
            Assert.That(layout.IsArmed(0), Is.False);

            rig.Click(view.SlotAt(0, 0).LaunchArea);
            rig.RunTicks(Bar);
            Assert.That(rig.Session.GetPlaying(layout.SequenceOf(0)), Is.SameAs(beat));
            rig.Click(view.Headers[0], MouseButton.Right);
            rig.Menu("Stop clips");
            rig.RunTicks(Bar);
            Assert.That(rig.Session.GetPlaying(layout.SequenceOf(0)), Is.Null, "Stop clips stopped the track");

            Dialogs.TextResponder = (title, current) => current == "Drums" ? "Kit" : null;
            rig.Click(view.Headers[0], MouseButton.Right);
            rig.Menu("Rename…");
            Assert.That(layout.SequenceOf(0).Machine.Name, Is.EqualTo("Kit"), "renaming the track renames its machine");

            rig.Click(view.Headers[1], MouseButton.Right);
            rig.Menu("Remove track");
            Assert.That(layout.Document.Tracks.Select(t => t.Machine), Is.EqualTo(new[] { "Kit", "Delay" }));
            Assert.That(rig.Core.Song.Machines.Any(m => m.Name == "Lead"), Is.True, "the machine stays");
            rig.Core.SongCore.ActionStack.Undo();
            rig.Settle();
            Assert.That(layout.Document.Tracks.Select(t => t.Machine), Is.EquivalentTo(new[] { "Kit", "Lead", "Delay" }), "undo brings the track back");
        }

        // ------------------------------------------------------------------ the view's layout (gallery mac-043/044/046, win-703)

        static Rect InWindow(Control control) =>
            new Rect(control.TranslatePoint(new Point(0, 0), TopLevel.GetTopLevel(control)!)!.Value, control.Bounds.Size);

        [AvaloniaTest]
        public void HidingTheMixerGivesTheGridMoreRowsAndTheClipPanelIsFullHeight()
        {
            using var rig = new SessionRig("Drums", "Bass");
            rig.Clip(rig.Machine("Drums"), "Beat", Bar, (0, 36));
            rig.Clip(rig.Machine("Bass"), "Line", Bar, (0, 40));
            var layout = rig.Layout;
            layout.Ensure();
            var view = rig.Show(1100, 760);
            var panel = view.ClipPanelView;

            // The clip panel runs down beside the mixer to the bottom, not to the mixer's top edge.
            Assert.That(InWindow(panel).Bottom, Is.EqualTo(rig.Window.Bounds.Height).Within(1), "the clip panel is full height");
            var strip = view.MixerStrips[0];
            Assert.That(InWindow(panel).Left, Is.GreaterThanOrEqualTo(InWindow(strip).Right - 1), "the mixer is beside it");

            int withMixer = view.SpareRows;
            double stopsWithMixer = InWindow(view.StopAllCell).Top;
            rig.ToggleMixer();
            rig.Settle();
            Assert.That(layout.Document.ShowMixer, Is.False);
            Assert.That(view.SpareRows, Is.GreaterThan(withMixer + 4), "the room the mixer had is more (empty) rows");
            Assert.That(InWindow(view.StopAllCell).Top, Is.GreaterThan(stopsWithMixer + 100), "the stop buttons stay at the grid's bottom");
            Assert.That(InWindow(view.StopAllCell).Bottom, Is.LessThanOrEqualTo(rig.Window.Bounds.Height));
            rig.Screenshot("session-mixer-hidden-rows");

            // A spare row double-clicked makes a clip there, adding the scenes down to it (one undo step).
            int scenes = layout.SceneCount;
            var spare = view.SpareSlotsOf(1);
            rig.DoubleClick(spare, fy: (RowHeightForTests * 2.5) / spare.Bounds.Height);
            Assert.That(layout.SceneCount, Is.EqualTo(scenes + 3));
            Assert.That(layout.ClipAt(1, scenes + 2), Is.Not.Null, "a clip in the row double-clicked");
            Assert.That(view.Selected, Is.EqualTo((1, scenes + 2)));
            rig.ToggleMixer();
        }

        const double RowHeightForTests = 28;          // a grid row: 26 and the 2 px gap

        [AvaloniaTest]
        public void TheMixerGivesWayBeforeTheGridAndTheStopRowStaysWhole()
        {
            var names = new[] { "Drums", "Bass", "Lead" };
            using var rig = new SessionRig(names);
            foreach (var name in names)
                for (int i = 1; i <= 8; i++) rig.Clip(rig.Machine(name), $"{name} {i}", Bar, (0, 60));
            rig.Layout.Ensure();
            var view = rig.Show(1100, 900);
            rig.Settle();
            Assert.That(view.MixerLevel, Is.EqualTo(SessionView.MixerFit.Full), "a tall view has all of the mixer");

            // A short view (a detail page open at 900 pt): the Stop row whole and the mixer kept (it was asked for), compact; the scenes take the
            // rest, two rows at least, and scroll. Five rows come back with the mixer off, or with the height.
            rig.Window.Height = 420;      // #371: the bar over the grid is gone
            rig.Settle();
            rig.Settle();
            Assert.That(view.MixerLevel, Is.EqualTo(SessionView.MixerFit.Tight), "the mixer went compact, not away");
            var scroll = InWindow(view.GridScroll);
            Assert.That(InWindow(view.SlotAt(0, 1)).Bottom, Is.LessThanOrEqualTo(scroll.Bottom + 1), "two scene rows are visible");
            Assert.That(InWindow(view.StopAllCell).Bottom, Is.LessThanOrEqualTo(rig.Window.Bounds.Height + 0.5), "the Stop row is whole");
            foreach (var stop in view.TrackStops)
            {
                Assert.That(InWindow(stop).Bottom, Is.LessThanOrEqualTo(rig.Window.Bounds.Height + 0.5), "a track's stop is whole");
                Assert.That(InWindow(stop).Top, Is.GreaterThanOrEqualTo(scroll.Bottom - 1), "under the grid, not in it");
            }
            rig.Screenshot("session-short-view");

            // Scrolled to the last scene, the Stop row is still there.
            view.GridScroll.Offset = new Vector(0, 10000);
            rig.Settle();
            Assert.That(InWindow(view.StopAllCell).Bottom, Is.LessThanOrEqualTo(rig.Window.Bounds.Height + 0.5), "pinned while the scenes scroll");

            rig.Layout.SetShowMixer(false);
            view.RefreshState();
            rig.Settle();
            rig.Settle();
            Assert.That(InWindow(view.SlotAt(0, 4)).Bottom, Is.LessThanOrEqualTo(InWindow(view.GridScroll).Bottom + 1), "five scene rows without the mixer");
            Assert.That(InWindow(view.StopAllCell).Bottom, Is.LessThanOrEqualTo(rig.Window.Bounds.Height + 0.5), "the Stop row is whole");
            rig.Layout.SetShowMixer(true);
            view.RefreshState();

            rig.Window.Height = 900;
            rig.Settle();
            rig.Settle();
            Assert.That(view.MixerLevel, Is.EqualTo(SessionView.MixerFit.Full), "and it comes back with the height");
        }

        [AvaloniaTest]
        public void TracksScrollUnderThePinnedMasterAndScenesWithAScrollbarAndAnEdgeFade()
        {
            var names = new[] { "Drums", "Bass", "Lead", "Pad", "Keys", "Arp", "Pluck", "Strings" };
            using var rig = new SessionRig(names);
            foreach (var name in names) rig.Clip(rig.Machine(name), name + " 1", Bar, (0, 60));
            rig.Layout.Ensure();
            var view = rig.Show(960, 640);
            Assert.That(view.ScenesFrozen, Is.True, "eight tracks don't fit beside the clip panel");
            var scroll = view.GridScroll;
            Assert.That(scroll.Bounds.Height - scroll.Viewport.Height, Is.GreaterThan(4), "a sideways scrollbar takes its own room: it is there, not hidden until the pointer comes");
            Assert.That(view.Fades, Is.EqualTo((false, true)), "at the start: tracks are hidden to the right");

            scroll.Offset = new Vector(150, 0);
            rig.Settle();
            Assert.That(view.Fades, Is.EqualTo((true, true)), "in the middle: both edges");

            scroll.Offset = new Vector(100000, 0);
            rig.Settle();
            Assert.That(view.Fades, Is.EqualTo((true, false)), "at the end: only the left");
            var master = InWindow(view.MixerStrips.Single(s => s.Kind == StripKind.Master));
            var lastStrip = InWindow(view.MixerStrips.Last(s => s.Kind != StripKind.Master));
            Assert.That(lastStrip.Right, Is.LessThanOrEqualTo(master.Left + 1), "the Master strip doesn't cover the last strip");
            Assert.That(InWindow(view.Headers.Last()).Right, Is.LessThanOrEqualTo(InWindow(view.Scenes[0]).Left + 1), "nor the Scenes the last header");
            Assert.That(InWindow(view.Headers.Last()).Right, Is.EqualTo(lastStrip.Right).Within(3), "the strips end with their columns");
            rig.Screenshot("session-scrolled-to-the-end");
        }

        [AvaloniaTest]
        public void TheEmptyStateIsCentredOverTheGridWithTheScenesAtTheRightEdge()
        {
            using var rig = new SessionRig();
            rig.Layout.Ensure();
            var view = rig.Show(1100, 640);
            Assert.That(view.EmptyState.IsVisible, Is.True);
            var hint = InWindow(view.EmptyState);
            var scenes = InWindow(view.SceneColumn);
            Assert.That(scenes.Left, Is.GreaterThan(400), "the scenes are at the right edge, not mid-window");
            Assert.That(hint.Center.X, Is.EqualTo(scenes.Left / 2).Within(10), "centred in the room left of them");
            Assert.That(hint.Top, Is.GreaterThan(InWindow(view.GridScroll).Top), "under the header row");
            Assert.That(hint.Bottom, Is.LessThan(InWindow(view.StopAllCell).Top), "over the grid, above the Stop row");
            Assert.That(hint.Center.Y, Is.EqualTo((InWindow(view.GridScroll).Top + InWindow(view.StopAllCell).Top) / 2).Within(60), "and about the middle of it");
            rig.Screenshot("session-empty");
        }

        [AvaloniaTest]
        public void EachSessionControlHasOnePlace()
        {
            using var rig = new SessionRig("Drums");
            rig.Clip(rig.Machine("Drums"), "Beat", Bar);
            rig.Layout.Ensure();
            var view = rig.Show(1440, 800);

            // #371: no bar over the grid: it starts at the top, with what starts clips over the scenes.
            Assert.That(InWindow(view.GridScroll).Top, Is.LessThan(12), "the grid starts at the view's top");
            Assert.That(InWindow(view.SceneHead).Top, Is.EqualTo(InWindow(view.GridScroll).Top).Within(8));
            Assert.That(view.SceneHead.GetVisualDescendants().OfType<ComboBox>().Count(), Is.EqualTo(1), "launch quantization");
            var names = view.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible)
                .Select(b => Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(b).GetName()).ToList();
            foreach (string gone in new[] { "Overdub", "Capture", "Undo", "Redo", "Clip" })
                Assert.That(names, Does.Not.Contain(gone), "the top bar, the Edit menu or the bottom line has it");
            Assert.That(names.Count(n => n.Contains("Stop all", System.StringComparison.OrdinalIgnoreCase)), Is.EqualTo(1));

            // With the mixer a header is the track's name; without it mute, solo and arm are in the header.
            Assert.That(view.IsInlineMixerShown, Is.True);
            Assert.That(view.Headers[0].ChipsShown, Is.False);
            rig.ToggleMixer();
            rig.Settle();
            Assert.That(view.Headers[0].ChipsShown, Is.True);
            rig.ToggleMixer();
            rig.Settle();
            Assert.That(view.Headers[0].ChipsShown, Is.False);

            // "+ Scene" is under the last scene and adds one there, one undo step.
            int scenes = rig.Layout.SceneCount;
            rig.Click(view.AddSceneButton);
            rig.Settle();
            Assert.That(rig.Layout.SceneCount, Is.EqualTo(scenes + 1));
            view.Undo();
            rig.Settle();
            Assert.That(rig.Layout.SceneCount, Is.EqualTo(scenes));
            Assert.That(InWindow(view.AddTrackButton).Left, Is.GreaterThanOrEqualTo(InWindow(view.Headers[0]).Right), "\"+ Track\" is after the last track");
        }

        static readonly string[] EightTracks = { "Drum Kit", "Bass Guitar", "Lead Synth", "Pad Wash", "Keys Soft", "Arp Fast", "Pluck One", "String Bed" };

        [AvaloniaTest]
        public void NoTrackNameIsTrimmedAtEightTracksAndTheChipsSitUnderIt()
        {
            using var rig = new SessionRig(EightTracks);
            foreach (var name in EightTracks) rig.Clip(rig.Machine(name), name + " 1", Bar, (0, 60));
            rig.Layout.Ensure();
            var view = rig.Show(1440, 900);
            Assert.That(view.Headers, Has.Count.EqualTo(8));
            foreach (var header in view.Headers)
            {
                var title = header.TitleText;
                var probe = new TextBlock { Text = title.Text, FontWeight = title.FontWeight, FontSize = title.FontSize, FontFamily = title.FontFamily };
                probe.Measure(Size.Infinity);
                Assert.That(title.Bounds.Width, Is.GreaterThanOrEqualTo(probe.DesiredSize.Width - 0.5), $"{title.Text}: the whole name is drawn");
            }
            rig.Screenshot("session-eight-tracks-with-mixer");

            // #371: without the mixer the header has the chips, under the name.
            rig.ToggleMixer();
            rig.Settle();
            foreach (var header in view.Headers)
            {
                Assert.That(InWindow(header.Arm).Top, Is.GreaterThanOrEqualTo(InWindow(header.TitleText).Bottom - 1), "the chips are on the row under the name");
                Assert.That(InWindow(header.Solo).Right, Is.LessThanOrEqualTo(InWindow(header).Right + 0.5), "and inside the header");
            }
            rig.Screenshot("session-eight-tracks");
        }

        [AvaloniaTest]
        public void TheColumnsShareTheWidthOfAWideView()
        {
            using var rig = new SessionRig("Drums", "Bass");
            rig.Clip(rig.Machine("Drums"), "Beat", Bar);
            rig.Clip(rig.Machine("Bass"), "Line", Bar);
            rig.Layout.Ensure();
            var view = rig.Show(1100, 640);
            double first = InWindow(view.Headers[0]).Width;
            Assert.That(first, Is.GreaterThanOrEqualTo(126).And.LessThanOrEqualTo(170), "track columns stay bounded (126–168 pt) while Scenes stay pinned to the right edge");
            var scene = InWindow(view.Scenes[0]);
            var panel = InWindow(view.ClipPanelView);
            Assert.That(scene.Right, Is.EqualTo(panel.Left).Within(8), "Scenes stay glued to the right edge beside the clip panel");
            Assert.That(view.ScenesFrozen, Is.False, "two tracks fit without horizontal scroll while Scenes stay right-pinned");
            rig.Window.Width = 1700;
            rig.Settle();
            Assert.That(InWindow(view.Headers[0]).Width, Is.LessThanOrEqualTo(170), "bounded even in a wide window");
            Assert.That(InWindow(view.Scenes[0]).Right, Is.EqualTo(InWindow(view.ClipPanelView).Left).Within(8), "Scenes remain pinned to the right edge");
        }

        [AvaloniaTest]
        public void TheWholeEmptySlotStopsTheTrackAndItsSquareIsEightPoints()
        {
            using var rig = new SessionRig("Drums", "Bass");
            rig.Clip(rig.Machine("Drums"), "Beat", Bar, (0, 36));
            rig.Clip(rig.Machine("Bass"), "Line", Bar, (0, 40));
            rig.Layout.Ensure();
            var view = rig.Show();
            rig.Click(view.Scenes[0]);
            rig.RunTicks(6);
            Assert.That(rig.Session.GetPlaying(rig.Layout.SequenceOf(1)), Is.Not.Null);

            var empty = view.SlotAt(1, 3);
            Assert.That(empty.StopTarget.Bounds.Width, Is.GreaterThanOrEqualTo(empty.Bounds.Width - 0.5), "the target is the whole slot, not a 13 pt box");
            Assert.That(empty.StopTarget.Bounds.Height, Is.GreaterThanOrEqualTo(24 - 0.5), "and at least 24 pt tall");
            Assert.That(empty.StopMark.Bounds.Size, Is.EqualTo(new Size(8, 8)), "the square is drawn 8 pt");
            rig.Click(empty, fx: 0.06, fy: 0.2);                      // the corner, far from the square
            rig.RunTicks(Bar);
            Assert.That(rig.Session.GetPlaying(rig.Layout.SequenceOf(1)), Is.Null, "a press anywhere in the empty slot stopped the track");
        }

        [AvaloniaTest]
        public void InANarrowWindowTheSceneColumnStaysAtTheRightEdge()
        {
            using var rig = new SessionRig("Drums", "Bass", "Lead", "Pad", "Keys", "Arp", "Pluck");
            foreach (var name in new[] { "Drums", "Bass", "Lead", "Pad", "Keys", "Arp", "Pluck" })
                rig.Clip(rig.Machine(name), name + " 1", Bar, (0, 60));
            var layout = rig.Layout;
            layout.Ensure();
            layout.RenameScene(0, "Intro");
            var view = rig.Show(960, 640);      // UX16: tall enough for the mixer beside five scene rows (a shorter view hides it)
            Assert.That(view.ScenesFrozen, Is.True, "seven tracks overflow horizontally beside the right-pinned Scenes column");
            var scene = InWindow(view.Scenes[0]);
            var panel = InWindow(view.ClipPanelView);
            Assert.That(scene.Right, Is.LessThanOrEqualTo(panel.Left + 1), "the scene column is in view, left of the clip panel");
            Assert.That(scene.Left, Is.GreaterThan(0));
            Assert.That(view.MixerStrips.Any(s => s.Kind == StripKind.Master), Is.True, view.MixerFitText);
            var master = InWindow(view.MixerStrips.Single(s => s.Kind == StripKind.Master));
            Assert.That(master.Left, Is.EqualTo(scene.Left).Within(1), "the master strip stays under the scenes");

            // Scrolled sideways, the tracks pass under it; it still launches.
            view.GridScroll.Offset = new Vector(400, 0);
            rig.Settle();
            Assert.That(InWindow(view.Scenes[0]).Left, Is.EqualTo(scene.Left).Within(1));
            var top = TopLevel.GetTopLevel(view)!;
            var p = new Point(scene.Center.X, scene.Center.Y);
            top.MouseDown(p, MouseButton.Left);
            top.MouseUp(p, MouseButton.Left);
            rig.Settle();
            Assert.That(rig.Session.GetQueued(layout.SequenceOf(0)) ?? rig.Session.GetPlaying(layout.SequenceOf(0)), Is.Not.Null, "the click launched the scene");
            rig.Screenshot("session-narrow-frozen-scenes");

            // Wide enough, tracks no longer overflow horizontally, and Scenes stay glued to the right edge.
            rig.Window.Width = 1600;
            rig.Settle();
            Assert.That(view.ScenesFrozen, Is.False);
            var lastHeader = InWindow(view.Headers.Last());
            Assert.That(InWindow(view.Scenes[0]).Left, Is.GreaterThanOrEqualTo(lastHeader.Right), "right of the last track");
            Assert.That(InWindow(view.Scenes[0]).Right, Is.EqualTo(InWindow(view.ClipPanelView).Left).Within(8), "glued to the right edge");
        }

        [AvaloniaTest]
        public void TheClipPanelStatusWrapsInsteadOfBeingCut()
        {
            using var rig = new SessionRig("Pad");
            rig.Clip(rig.Machine("Pad"), "00", 64 * Bar);
            rig.Layout.Ensure();
            var view = rig.Show();
            rig.Click(view.SlotAt(0, 0), fx: 0.6);
            var status = view.ClipPanelView.StatusBlock;
            status.Text = "▶ playing  21/1024  follow in 12  ● recording";      // the longest it gets (gallery mac-046)
            rig.Window.UpdateLayout();
            Assert.That(status.Bounds.Right, Is.LessThanOrEqualTo(SessionView.ClipPanel.PanelWidth));
            Assert.That(status.TextLayout.TextLines.Count, Is.GreaterThan(1), "wrapped onto a second line");
        }

        // ------------------------------------------------------------------ clips and notes (SessionPlayableTests, PianoRollTests)

        [AvaloniaTest]
        public void MakeAClipAndWriteNotesInThePianoRoll()
        {
            using var rig = new SessionRig("Keys");
            rig.Layout.Ensure();
            var view = rig.Show();

            rig.DoubleClick(view.SlotAt(0, 0), fx: 0.85);              // an empty slot (not its ■): a new clip
            var clip = rig.Layout.ClipAt(0, 0);
            Assert.That(clip, Is.Not.Null, "double-click creates a clip");
            Assert.That(clip.Length, Is.EqualTo(Bar), "one bar (⚙ New clip length)");
            Assert.That(view.Selected, Is.EqualTo((0, 0)));
            Assert.That(view.ClipPanelView.TitleText, Is.EqualTo(clip.Name), "the clip panel shows it");

            // Ctrl+double-click (Command on macOS): its notes in the one piano roll. This window has no detail panel, so the roll floats (UX45).
            rig.DoubleClick(view.SlotAt(0, 0), RawInputModifiers.Control);
            var piano = FloatingRoll.OpenWindows.Single();
            Quiet(piano);
            var roll = piano.Roll.Roll;
            Assert.That(roll.Clip, Is.SameAs(clip));
            Assert.That(piano.Roll.SummaryText, Does.Contain("No notes yet"));

            void At(int time, int note, Action<Avalonia.Point> act)
            {
                rig.Settle();
                piano.UpdateLayout();
                var p = roll.TranslatePoint(roll.PointOf(time, note), piano);
                Assert.That(p, Is.Not.Null);
                act(p!.Value);
            }
            void DoubleClickNote(int time, int note) => At(time, note, p => MachineViewTests.DoubleClick(piano, p));

            DoubleClickNote(0, 60);                                     // double-click draws a note, a grid step long
            DoubleClickNote(4 * TB, 64);
            Assert.That(rig.Layout.NotesOf(clip), Is.EqualTo(new[] { new ClipNote(0, TB, 60, 100), new ClipNote(4 * TB, TB, 64, 100) }));
            Assert.That(clip.Columns.Single().Type, Is.EqualTo(ClipColumnType.MIDI), "drawing gave the clip an engine MIDI column");

            // Drag the second note two ticks right and three semitones up.
            At(4 * TB, 64, p =>
            {
                piano.MouseDown(p, MouseButton.Left);
                var to = new Avalonia.Point(p.X + 2 * roll.TickWidth, p.Y - 3 * roll.RowHeight);
                piano.MouseMove(new Avalonia.Point((p.X + to.X) / 2, (p.Y + to.Y) / 2), RawInputModifiers.LeftMouseButton);
                piano.MouseMove(to, RawInputModifiers.LeftMouseButton);
                piano.MouseUp(to, MouseButton.Left);
            });
            Assert.That(rig.Layout.NotesOf(clip).Last(), Is.EqualTo(new ClipNote(6 * TB, TB, 67, 100)));

            // Keys: Up moves the selection a semitone; Ctrl+Z (Command on macOS) undoes it here.
            rig.Key(PhysicalKey.ArrowUp, top: piano);
            Assert.That(rig.Layout.NotesOf(clip).Last().Note, Is.EqualTo(68));
            rig.Key(PhysicalKey.Z, RawInputModifiers.Control, piano);
            Assert.That(rig.Layout.NotesOf(clip).Last().Note, Is.EqualTo(67), "each edit is one undo step of the session");
            Assert.That(piano.Roll.SummaryText, Is.EqualTo("2 notes"), "the undone move's note isn't selected any more");
            rig.Screenshot("session-piano-roll", piano);

            // The clip panel counts them, and the engine plays the clip.
            view.RefreshState();
            Assert.That(view.ClipPanelView.InfoText, Does.Contain("2 recorded notes"));
            rig.Click(view.SlotAt(0, 0).LaunchArea);
            rig.RunTicks(3);
            Assert.That(StateOf(rig, 0, clip), Is.EqualTo(ClipState.Playing));
            piano.Roll.Poll();
            rig.Screenshot("session-piano-roll-playing", piano);
        }

        [AvaloniaTest]
        public void TheClipMenuHasNoSentenceCaseItemAndOpensTheOneRoll()
        {
            using var rig = new SessionRig("Keys");
            rig.Layout.Ensure();
            rig.Layout.CreateClip(0, 0);
            var view = rig.Show();
            view.RefreshState();
            view.ShowSlotMenu(view.SlotAt(0, 0));
            var minor = new HashSet<string> { "a", "an", "the", "of", "to", "in", "on", "off", "for", "from", "into", "and", "or", "with", "at", "by" };
            var headers = new List<string>();
            void Walk(System.Collections.IEnumerable items)
            {
                foreach (var item in items.OfType<MenuItem>())
                {
                    // An item with a shortcut has its words and its key side by side (the words come second).
                    string h = item.Header as string ?? (item.Header as DockPanel)?.Children.OfType<TextBlock>().LastOrDefault()?.Text;
                    if (h != null) headers.Add(h);
                    Walk(item.Items);
                }
            }
            Walk(view.LastMenu.Items);
            Assert.That(headers, Does.Contain("Remove from Slot"));
            Assert.That(headers, Does.Contain("Edit Clip"));
            Assert.That(headers, Does.Not.Contain("Edit Notes…"));
            foreach (var h in headers)
                foreach (var word in h.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    if (char.IsLetter(word[0]) && char.IsLower(word[0]) && !minor.Contains(word))
                        Assert.Fail($"'{h}': '{word}' is not Title Case");

            // "Edit Clip" opens the one roll; this window has no detail panel, so it floats.
            view.LastMenu.Close();
            rig.Settle();
            view.EditNotes(rig.Layout.SequenceOf(0), rig.Layout.ClipAt(0, 0));
            Assert.That(FloatingRoll.OpenWindows.Count(), Is.EqualTo(1));
        }

        // ------------------------------------------------------------------ recording (SessionRecordingTests)

        [AvaloniaTest]
        public void ArmATrackAndRecordATakeWithTheTransportRunning()
        {
            using var rig = new SessionRig("Keys");
            var layout = rig.Layout;
            layout.Ensure();
            var view = rig.Show();

            var settings = view.SettingsButton;
            rig.Click(settings);
            rig.Menu("Record length/1 bar");                            // ⚙ › Record length › 1 bar
            Assert.That(layout.Document.RecordBars, Is.EqualTo(1));

            rig.Key(PhysicalKey.Space);                                 // the transport runs
            Assert.That(rig.Core.PlayRequested, Is.True);
            rig.RunTicks(3);

            rig.Click(GalleryTests.ArmOf(view, 0));                     // the mixer strip's ● (#371: the header's only without the mixer)
            Assert.That(layout.IsArmed(0), Is.True);
            view.RefreshState();
            var empty = view.SlotAt(0, 0);
            Assert.That(empty.RecordButton.IsVisible, Is.True, "an armed track's empty slots record");
            rig.Click(empty.RecordButton);
            var take = layout.ClipAt(0, 0);
            var track = layout.SequenceOf(0);
            Assert.That(take, Is.Not.Null, "a take in the slot");
            Assert.That(take.Name, Is.EqualTo("Keys take 1"), "a recorded clip is named for its track, as an audio take is (UX16, A-109)");
            Assert.That(take.Length, Is.EqualTo(Bar));
            Assert.That(layout.IsRecordingInto(track, take), Is.True);
            Assert.That(StateOf(rig, 0, take), Is.EqualTo(ClipState.Queued), "it waits for the bar line");

            rig.PlayTo(Bar + 2);                                       // the take started at bar 2
            rig.Core.SendMIDIInput(NoteOn(60, 99));
            rig.PlayTo(Bar + 6);
            rig.Core.SendMIDIInput(NoteOff(60));
            rig.RunTicks(1);
            view.RefreshState();
            Assert.That(view.SlotAt(0, 0).Glyph, Is.EqualTo("●"), "a take recording shows ●");
            Assert.That(view.ClipPanelView.StatusText, Does.Contain("recording"));
            rig.Screenshot("session-recording");

            rig.PlayTo(2 * Bar + 2);
            view.RefreshState();                                        // polls the takes
            Assert.That(layout.IsRecording(track), Is.False, "its first pass is over");
            Assert.That(layout.NotesOf(take), Is.EqualTo(new[] { new ClipNote(2 * TB, 4 * TB, 60, 99) }),
                "the note where it was played in the take");
            Assert.That(StateOf(rig, 0, take), Is.EqualTo(ClipState.Playing), "and it loops on");
            Assert.That(view.SlotAt(0, 0).Glyph, Is.EqualTo("▶"));

            // The take is one undo step.
            string name = take.Name;
            view.Undo();
            Assert.That(rig.Machine("Keys").Clips.Any(p => p.Name == name), Is.False, "undo takes the whole take");
            view.Redo();
            Assert.That(layout.NotesOf(layout.ClipAt(0, 0)).Single().Note, Is.EqualTo(60), "redo brings it back with what it recorded");
        }

        [AvaloniaTest]
        public void ARecordedClipTakesTheFirstFreeTakeNumberOfItsTrack()
        {
            using var rig = new SessionRig("Lead");
            var lead = rig.Machine("Lead");
            Assert.That(SessionLayout.TakeClipName(lead), Is.EqualTo("Lead take 1"));
            rig.Clip(lead, "Lead take 1", Bar);
            rig.Clip(lead, "Lead take 3", Bar);
            Assert.That(SessionLayout.TakeClipName(lead), Is.EqualTo("Lead take 2"), "the first number not taken");
        }

        // ------------------------------------------------------------------ mixing (SessionMixerTests)

        [AvaloniaTest]
        public void MixWithTheFadersAndSendToAReturn()
        {
            using var rig = new SessionRig("Drums", "Lead");
            var drums = rig.Machine("Drums");
            var lead = rig.Machine("Lead");
            var verb = rig.Add("Neo Verb", "Verb", track: false);
            rig.Clip(drums, "Beat", Bar, (0, 48), (4, 50), (8, 48), (12, 50));
            rig.Clip(lead, "Hook", Bar, (0, 72), (2, 76), (4, 79), (8, 84));
            var layout = rig.Layout;
            layout.Ensure();
            layout.RenameScene(0, "Intro");
            var view = rig.Show(1100, 720);

            rig.Click(view.SettingsButton);
            rig.Menu("Return tracks/Verb");                             // ⚙ › Return tracks › Verb
            Assert.That(layout.Document.Returns, Is.EqualTo(new[] { "Verb" }));
            Assert.That(view.DescribeColumns(), Is.EqualTo("Drums Lead A:Verb"));

            // Edits rebuild the view: the strips are fetched again each time.
            MixerStripView Strip(IMachine m) => view.MixerStrips.Single(s => s.Kind == StripKind.Track && s.Machine == m);
            var toMaster = lead.Outputs.Single(o => o.Destination == rig.Master);
            Assert.That(Strip(lead).DbText, Is.EqualTo("0.0\u00A0dB"));

            // The fader is the connection's amp: drag it down.
            rig.Drag(Strip(lead).Fader, 0, 30);
            Assert.That(toMaster.Amp, Is.LessThan(0x4000));
            Assert.That(toMaster.Amp, Is.EqualTo(SessionMixer.AmpOf(Strip(lead).Fader.Value)).Within(1));
            Assert.That(Strip(lead).DbText, Does.StartWith("\u2212"));
            rig.DoubleClick(Strip(lead).Fader);
            Assert.That(toMaster.Amp, Is.EqualTo(0x4000), "double-click: 0 dB");

            // Pan, and a change in the Machine View shows on the strip.
            rig.Drag(Strip(lead).PanBar, 20, 0);
            Assert.That(toMaster.Pan, Is.GreaterThan(0x4000));
            view.RefreshState();            // the strip's text follows on the view's 50 ms timer
            Assert.That(Strip(lead).PanBar.ValueText, Does.EndWith("R"));
            toMaster.Amp = 0x2000;
            view.RefreshState();
            Assert.That(Strip(lead).DbText, Is.EqualTo("\u22126.0\u00A0dB"));

            // A send raised from off connects the track to the return.
            Assert.That(SessionMixer.GetSend(lead, verb), Is.EqualTo(0));
            rig.Drag(Strip(lead).Sends.Single(), 40, 0);
            int send = SessionMixer.GetSend(lead, verb);
            Assert.That(send, Is.GreaterThan(0), "a connection Lead → Verb");
            view.RefreshState();
            Assert.That(Strip(lead).Sends.Single().ValueText, Is.EqualTo(SessionMixer.FormatAmp(send)));
            rig.Drag(Strip(drums).Sends.Single(), 25, 0);
            Assert.That(SessionMixer.GetSend(drums, verb), Is.GreaterThan(0));

            // Mute, and crossfader side A.
            rig.Click(Strip(lead).Mute);
            Assert.That(lead.IsMuted, Is.True);
            rig.Click(Strip(lead).Mute);
            Assert.That(lead.IsMuted, Is.False);
            rig.Click(Strip(lead).SideA);
            Assert.That(layout.CrossfadeOf(lead), Is.EqualTo("A"));

            // The master fader is the master volume.
            double volume = rig.Core.MasterVolume;
            rig.Drag(view.MixerStrips.Single(s => s.Kind == StripKind.Master).Fader, 0, 20);
            Assert.That(rig.Core.MasterVolume, Is.LessThan(volume));

            // Meters: the strips' post-fader peaks while the scene plays.
            Assert.That(view.IsMetering, Is.True, "the mixer is on screen");
            rig.Click(view.Scenes[0]);
            rig.RunTicks(6);
            view.RefreshState();
            view.RefreshMeters();
            Assert.That(Strip(drums).Meter.Left, Is.GreaterThan(0), "Drums' meter shows its level");
            Assert.That(Strip(lead).Meter.Left, Is.GreaterThan(0));
            rig.Screenshot("session-mixer");

            // The sends' connections are Machine View undo steps (the song's history).
            // (Every mixer gesture is a step now (MX1): the master fader and the crossfader side, the sends after them are undone first.)
            for (int i = 0; i < 12 && SessionMixer.GetSend(lead, verb) > 0; i++)
                rig.Core.SongCore.ActionStack.Undo();
            rig.Settle();
            view.RefreshState();
            Assert.That(SessionMixer.GetSend(lead, verb), Is.EqualTo(0), "undo takes the send's connection away");
            Assert.That(Strip(lead).Sends.Single().ValueText, Is.EqualTo("off"));
            rig.ToggleMixer();
            Assert.That(layout.Document.ShowMixer, Is.False, "Show Mixer hides it");
            Assert.That(view.IsMetering, Is.False);
        }

        [AvaloniaTest]
        public void GroupsGetAColumnThatLaunchesTheirClipsAndFolds()
        {
            // As MixRig: Drums and Bass through a bus in the group Rhythm, Lead to the master.
            using var rig = new SessionRig();
            var bus = rig.Add("Neo Utility", "Bus", track: false);
            var drums = rig.Add("Neo Poly", "Drums", to: bus);
            var bass = rig.Add("Neo Poly", "Bass", to: bus);
            var lead = rig.Add("Neo Poly", "Lead");
            var phones = rig.Add("Neo EQ", "Phones", track: false, connect: false);
            var song = rig.Core.SongCore;
            song.CreateMachineGroup("Rhythm", 0, 0);
            var group = song.MachineGroups.Single();
            foreach (var m in new IMachine[] { drums, bass, bus })
                song.AddMachineToGroup(m, group);
            group.MainOutputMachine = bus;
            var beat = rig.Clip(drums, "Beat", Bar, (0, 36));
            var line = rig.Clip(bass, "Line", Bar, (0, 40));
            var hook = rig.Clip(lead, "Hook", Bar, (0, 72));
            var layout = rig.Layout;
            layout.Ensure();
            var view = rig.Show(1100, 680);

            Assert.That(view.DescribeColumns(), Is.EqualTo("[Rhythm] Drums Bass Lead"));
            Assert.That(view.MixerStrips.Single(s => s.Kind == StripKind.Group).Machine, Is.SameAs(bus), "the group's fader is its output machine's");

            rig.Click(view.GroupSlots.Single(c => c.Scene == 0));         // a group slot launches its members' clips
            rig.RunTicks(2);
            Assert.That(StateOf(rig, 1, line), Is.EqualTo(ClipState.Playing));
            Assert.That(StateOf(rig, 0, beat), Is.EqualTo(ClipState.Playing));
            Assert.That(rig.Session.GetPlaying(layout.SequenceOf(2)), Is.Null, "Lead is not in the group");

            // Cue: ⚙ › Cue output, then a strip's C connects its machine to it.
            rig.Click(view.SettingsButton);
            rig.Menu("Cue output/Phones");
            var leadStrip = view.MixerStrips.Single(s => s.Kind == StripKind.Track && s.Machine == lead);
            rig.Click(leadStrip.Cue);
            Assert.That(SessionMixer.IsCued(lead, phones), Is.True);
            rig.Screenshot("session-groups");

            // The group's header folds it; the keyboard skips folded tracks.
            rig.Click(view.FindGroupHeader("Rhythm"));
            Assert.That(layout.Document.CollapsedGroups, Does.Contain("Rhythm"));
            Assert.That(view.DescribeColumns(), Is.EqualTo("[Rhythm ▸] Lead"));
            rig.Key(PhysicalKey.ArrowDown);
            rig.Key(PhysicalKey.Enter);
            Assert.That(StateOf(rig, 2, hook), Is.EqualTo(ClipState.Queued), "the first shown track is Lead");
        }

        // ------------------------------------------------------------------ undo, and keys in the main window

        [AvaloniaTest]
        public void UndoInTheViewTakesBackGridAndClipEdits()
        {
            using var rig = new SessionRig("Drums", "Bass");
            var beat = rig.Clip(rig.Machine("Drums"), "Beat", Bar);
            var line = rig.Clip(rig.Machine("Bass"), "Line", Bar);
            var layout = rig.Layout;
            var window = new MainWindow(Studio.Host) { Width = 1280, Height = 800 };
            Quiet(window);
            window.Show();
            try
            {
                var tab = window.Tabs.Items.Cast<TabItem>().Single(t => (string)t.Header == "Session");
                window.Tabs.SelectedItem = tab;
                rig.Settle();
                var view = (SessionView)tab.Content;
                window.UpdateLayout();
                var history = rig.Core.SongCore.ActionStack;

                rig.Click(view.SlotAt(1, 0), fx: 0.6);                   // selects (not ▶)
                Assert.That(view.Selected, Is.EqualTo((1, 0)));
                rig.Key(PhysicalKey.D, RawInputModifiers.Control, window);
                Assert.That(layout.ClipAt(1, 1)?.Name, Is.EqualTo("Line 2"), "Ctrl+D duplicates into the slot below");
                int applied = history.Steps.Count(s => s.Done);
                rig.Key(PhysicalKey.Z, RawInputModifiers.Control, window);
                Assert.That(layout.ClipAt(1, 1), Is.Null, "Ctrl+Z in the view: the session's undo");
                Assert.That(history.Steps.Count(s => s.Done), Is.EqualTo(applied - 1), "one step of the song's one history");
                rig.Key(PhysicalKey.Y, RawInputModifiers.Control, window);
                Assert.That(layout.ClipAt(1, 1)?.Name, Is.EqualTo("Line 2"), "Ctrl+Y redoes");

                // A clip panel edit, undone and redone with the Edit menu.
                rig.Click(view.SlotAt(0, 0), fx: 0.6);
                Assert.That(view.ClipPanelView.Clip, Is.SameAs(beat));
                rig.Choose(view.ClipPanelView.ModeBox, 1);            // Gate
                Assert.That(layout.ClipOf(beat).Mode, Is.EqualTo("Gate"));
                view.Undo();
                rig.Settle();
                Assert.That(layout.ClipOf(beat).Mode, Is.EqualTo("Trigger"));
                view.Redo();
                rig.Settle();
                Assert.That(layout.ClipOf(beat).Mode, Is.EqualTo("Gate"));

                // Moving a clip by dragging it down its track (Ctrl copies), then undoing.
                rig.Drag(view.SlotAt(1, 0), 0, 2 * 28, fx: 0.6);
                Assert.That(layout.ClipAt(1, 2), Is.SameAs(line), "dragged two scenes down");
                Assert.That(layout.ClipAt(1, 0), Is.Null);
                rig.Key(PhysicalKey.Z, RawInputModifiers.Control, window);
                Assert.That(layout.ClipAt(1, 0), Is.SameAs(line));
                Assert.That(layout.ClipAt(1, 2), Is.Null);
                Studio.Screenshot(window, "session-undo");
            }
            finally
            {
                window.Close();
            }
        }

        // ------------------------------------------------------------------ keys (SessionPlayableTests.KeyboardDrivesTheGrid)

        [AvaloniaTest]
        public void TheKeyboardDrivesTheGrid()
        {
            using var rig = new SessionRig("Drums", "Bass");
            var beat = rig.Clip(rig.Machine("Drums"), "Beat", Bar);
            var line = rig.Clip(rig.Machine("Bass"), "Line", Bar);
            var layout = rig.Layout;
            layout.Ensure();
            var view = rig.Show();

            rig.Key(PhysicalKey.ArrowDown);                              // selects (0,0)
            Assert.That(view.Selected, Is.EqualTo((0, 0)));
            rig.Key(PhysicalKey.Enter);
            Assert.That(StateOf(rig, 0, beat), Is.EqualTo(ClipState.Queued));

            rig.Key(PhysicalKey.ArrowRight);                             // (1,0): Line
            rig.Key(PhysicalKey.D, RawInputModifiers.Control);           // duplicate below
            Assert.That(layout.ClipAt(1, 1)?.Name, Is.EqualTo("Line 2"));
            rig.Key(PhysicalKey.Z, RawInputModifiers.Control);
            Assert.That(layout.ClipAt(1, 1), Is.Null);

            // The selection followed the copy to (1,1), now empty again.
            rig.Key(PhysicalKey.M, RawInputModifiers.Control | RawInputModifiers.Shift);   // create clip
            Assert.That(layout.ClipAt(1, 1), Is.Not.Null);
            rig.Key(PhysicalKey.Delete);
            Assert.That(layout.ClipAt(1, 1), Is.Null);

            rig.Key(PhysicalKey.Digit1);                                  // scene 1
            Assert.That(StateOf(rig, 1, line), Is.EqualTo(ClipState.Queued));

            int scenes = layout.SceneCount;
            rig.Key(PhysicalKey.I, RawInputModifiers.Control);
            Assert.That(layout.SceneCount, Is.EqualTo(scenes + 1));

            bool playing = rig.Core.PlayRequested;
            rig.Key(PhysicalKey.Space);
            Assert.That(rig.Core.PlayRequested, Is.EqualTo(!playing));
            rig.Key(PhysicalKey.Space);
            Assert.That(rig.Core.PlayRequested, Is.EqualTo(playing));

            rig.Key(PhysicalKey.M, RawInputModifiers.Control | RawInputModifiers.Alt);
            Assert.That(layout.Document.ShowMixer, Is.False, "Ctrl+Alt+M hides the mixer");
            rig.Key(PhysicalKey.M, RawInputModifiers.Control | RawInputModifiers.Alt);
            Assert.That(layout.Document.ShowMixer, Is.True);

            // F2 renames the clip (the prompt answered here).
            rig.Key(PhysicalKey.ArrowUp);                                // (1,0): Line
            Dialogs.TextResponder = (title, current) => "Bassline";
            rig.Key(PhysicalKey.F2);
            Assert.That(line.Name, Is.EqualTo("Bassline"));
        }

        // ------------------------------------------------------------------ the clip panel (SessionClipTests, SessionPerformanceTests)

        [AvaloniaTest]
        public void TheLoopEndBoxShowsTheEndTheClipLoopsAt()
        {
            // Gallery mac-041…046: the Loop end box was empty while the text below said where it loops.
            using var rig = new SessionRig("Lead");
            var hook = rig.Clip(rig.Machine("Lead"), "Hook", 2 * Bar, (0, 72));
            var layout = rig.Layout;
            layout.Ensure();
            var view = rig.Show();
            var panel = view.ClipPanelView;
            rig.Click(view.SlotAt(0, 0), fx: 0.6);
            Assert.That(panel.TitleText, Is.EqualTo("Hook"));
            // Fork (ux-overhaul.md §2): places as bar.beat.tick from 1, as the transport counts; the clip's length in bars.
            Assert.That(panel.RegionText, Is.EqualTo("Plays from 1.1.1, loops 1.1.1–3.1.1 of 2 bars."));
            Assert.That(panel.LoopEndBox.Text, Is.EqualTo("3.1.1"), "the box says what the text says");

            // Another marker committed with the end as shown: the end stays the clip's own (0).
            panel.LoopStartBox.Focus();
            panel.LoopStartBox.Text = "1.3";                              // bar 1, beat 3: tick 8
            rig.Key(PhysicalKey.Enter);
            Assert.That((layout.ClipOf(hook).LoopStart, layout.ClipOf(hook).LoopEnd), Is.EqualTo((8, 0)));
            Assert.That(panel.LoopEndBox.Text, Is.EqualTo("3.1.1"));

            // Without loop the box is the end it stops at.
            rig.Click(panel.LoopBox);
            Assert.That(layout.ClipOf(hook).Loop, Is.False);
            Assert.That(panel.LoopEndBox.Text, Is.EqualTo("3.1.1"));
            Assert.That(panel.RegionText, Is.EqualTo("Plays 1.1.1–3.1.1 of 2 bars once."));
        }

        [AvaloniaTest]
        public void TheClipPanelEditsClipAndSceneProperties()
        {
            using var rig = new SessionRig("Drums", "Bass");
            var beat = rig.Clip(rig.Machine("Drums"), "Beat", Bar, (0, 36));
            rig.Clip(rig.Machine("Drums"), "Fill", Bar);
            rig.Clip(rig.Machine("Bass"), "Line", 2 * Bar);
            var layout = rig.Layout;
            layout.Ensure();
            var view = rig.Show(1180, 760);
            var panel = view.ClipPanelView;
            Assert.That(panel.IsVisible, Is.True, "shown by default");

            rig.Click(view.SlotAt(0, 0), fx: 0.6);
            Assert.That(panel.TitleText, Is.EqualTo("Beat"));
            Assert.That(panel.InfoText, Does.Contain(" · 1 bar").And.Not.Contain("ticks"), "its length in bars (ux-overhaul.md §2)");

            rig.Choose(panel.ModeBox, 1);                              // Gate
            rig.Choose(panel.QuantizeBox, 4);                          // 1 beat
            rig.Click(panel.LegatoBox);
            Assert.That(layout.ClipOf(beat).Mode, Is.EqualTo("Gate"));
            Assert.That(layout.ClipOf(beat).Quantization, Is.EqualTo(nameof(LaunchQuantization.Beat)));
            Assert.That(layout.ClipOf(beat).Legato, Is.True);

            void Type(TextBox box, string text)
            {
                box.Focus();
                box.Text = text;
                rig.Key(PhysicalKey.Enter);
            }
            Type(panel.StartBox, "4t");                                 // ticks, with a t
            Type(panel.LoopEndBox, "1.4");                              // bar 1, beat 4: tick 12
            Assert.That(layout.ClipOf(beat).Start, Is.EqualTo(4));
            Assert.That(layout.ClipOf(beat).LoopEnd, Is.EqualTo(12));
            Assert.That(panel.RegionText, Is.EqualTo("Plays from 1.2.1, loops 1.1.1–1.4.1 of 1 bar."));
            Type(panel.StartBox, "seven");                              // not a place: back to what it was
            Assert.That(layout.ClipOf(beat).Start, Is.EqualTo(4));
            Assert.That(panel.StartBox.Text, Is.EqualTo("1.2.1"));

            rig.Drag(panel.VelocityBar, 90, 0);                          // committed when the drag ends
            Assert.That(layout.ClipOf(beat).Velocity, Is.GreaterThan(0));

            // Follow action: on, Next, after the end.
            rig.Click(panel.ClipFollow.OnBox);
            Assert.That(layout.ClipOf(beat).Follow.On, Is.True);
            rig.Choose(panel.ClipFollow.BBox, 8);                      // Other
            Assert.That(layout.ClipOf(beat).Follow.B, Is.EqualTo("Other"));

            // The scene row's tempo and follow action.
            Type(panel.SceneTempoBox, "140");
            Assert.That(layout.Document.Scenes[0].Tempo, Is.EqualTo(140));
            rig.Click(panel.SceneFollow.OnBox);
            Assert.That(layout.Document.Scenes[0].Follow.On, Is.True);

            Assert.That(SessionView.SlotCell.Flags(layout.ClipOf(beat)), Is.EqualTo("G L ◆ v q →"), "the slot shows the clip's settings in short");
            rig.RunTicks(0);
            rig.Screenshot("session-clip-panel");

            // Launching a Gate clip: the press launches, the release stops it.
            rig.Click(view.SlotAt(0, 0).LaunchArea);
            rig.RunTicks(2);
            Assert.That(rig.Session.GetPlaying(layout.SequenceOf(0)), Is.Null.Or.SameAs(beat));
            rig.Click(view.SlotAt(1, 3), fx: 0.6);                        // an empty slot
            Assert.That(panel.TitleText, Is.EqualTo("Clip"));
        }

        // ------------------------------------------------------------------ follow actions and tempo (SessionPerformanceTests)

        [AvaloniaTest]
        public void FollowActionsAndTheTempoControls()
        {
            using var rig = new SessionRig("Drums");
            var a = rig.Clip(rig.Machine("Drums"), "A", 4, (0, 36));
            var b = rig.Clip(rig.Machine("Drums"), "B", 4, (0, 38));
            var layout = rig.Layout;
            layout.Ensure();
            var view = rig.Show();
            var panel = view.ClipPanelView;

            // Launch quantization from the top bar.
            rig.Choose(view.QuantizeBox, 3);                           // 1 beat
            Assert.That(rig.Session.LaunchQuantization, Is.EqualTo(LaunchQuantization.Beat));
            // (The time signature is the top bar's, P3g: it sets the same beats per bar.)
            layout.SetBeatsPerBar(3);
            Assert.That(rig.Session.BeatsPerBar, Is.EqualTo(3));
            layout.SetBeatsPerBar(4);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            view.RefreshState();

            // A follows on to B at its end (Next, linked).
            rig.Click(view.SlotAt(0, 0), fx: 0.6);
            rig.Click(panel.ClipFollow.OnBox);
            Assert.That(layout.ClipOf(a).Follow.On, Is.True);
            Assert.That(layout.Document.FollowActionsEnabled, Is.True, "follow actions are on for the song");
            rig.Click(view.SlotAt(0, 0).LaunchArea);
            rig.RunTicks(2);
            Assert.That(StateOf(rig, 0, a), Is.EqualTo(ClipState.Playing));
            rig.RunTicks(4);
            Assert.That(StateOf(rig, 0, b), Is.EqualTo(ClipState.Playing), "A's follow action launched B");
            view.RefreshState();
            Assert.That(view.Selected, Is.EqualTo((0, 0)));

            // Follow off for the song.
            rig.ChooseOption("Follow");
            Assert.That(layout.Document.FollowActionsEnabled, Is.False);

            // Undo the last launch: A comes back.
            rig.Click(view.SlotAt(0, 0).LaunchArea);
            rig.RunTicks(4);                                              // on the next beat
            Assert.That(StateOf(rig, 0, a), Is.EqualTo(ClipState.Playing));
            view.RefreshState();
            rig.ChooseOption("Undo launch");
            rig.RunTicks(4);
            Assert.That(StateOf(rig, 0, b), Is.EqualTo(ClipState.Playing), "Undo launch gave the track back B");

            // Nudge while held; the tempo shown.
            var tools = new Window { Width = 300, Height = 60, Content = view.TakeTempoTools() };       // the top bar's "⋯" panel has them (#371)
            tools.Show();
            rig.Settle();
            var nudge = view.NudgeUpButton;
            var top = TopLevel.GetTopLevel(nudge)!;
            var p = rig.PointIn(nudge);
            top.MouseDown(p, MouseButton.Left);
            Assert.That(rig.Core.TempoNudge, Is.GreaterThan(1f), "faster while held");
            top.MouseUp(p, MouseButton.Left);
            Assert.That(rig.Core.TempoNudge, Is.EqualTo(1f));
            view.RefreshState();
            rig.Screenshot("session-performance");
        }

        // ------------------------------------------------------------------ menus

        [AvaloniaTest]
        public void SlotAndSceneMenusEditTheGrid()
        {
            using var rig = new SessionRig("Drums");
            var beat = rig.Clip(rig.Machine("Drums"), "Beat", Bar);
            var fill = rig.Clip(rig.Machine("Drums"), "Fill", Bar);
            var layout = rig.Layout;
            layout.Ensure();
            var view = rig.Show();

            rig.Click(view.SlotAt(0, 0), MouseButton.Right, fx: 0.6);
            rig.Menu("Colour/Lilac");                                   // fork (ux-overhaul.md §3.1): Red is the record state's, no longer offered
            Assert.That(ClipColors.Get(beat), Is.EqualTo(8));
            rig.Click(view.SlotAt(0, 2), MouseButton.Right, fx: 0.6);
            rig.Menu("Assign clip/Fill");
            Assert.That(layout.ClipAt(0, 2), Is.SameAs(fill));

            Dialogs.TextResponder = (title, current) => title == "Scene tempo" ? "128" : "Chorus";
            rig.Click(view.Scenes[1], MouseButton.Right);
            rig.Menu("Rename…");
            rig.Click(view.Scenes[1], MouseButton.Right);
            rig.Menu("Tempo…");
            Assert.That(layout.Document.Scenes[1].Name, Is.EqualTo("Chorus"));
            Assert.That(layout.Document.Scenes[1].Tempo, Is.EqualTo(128));

            // Insert into arrangement: the scene's clips written into the sequences.
            ArrangementInsertDialog.Responder = (scene, bar, bars) => new ArrangementInsertDialog.Answer(1, 2, false);
            rig.Click(view.Scenes[0], MouseButton.Right);
            rig.Menu("Insert into arrangement…");
            Assert.That(layout.SequenceOf(0).Events.Values.Select(e => e.Clip), Does.Contain(beat), "the arrangement plays Beat");

            int scenes = layout.SceneCount;
            rig.Click(view.Scenes[0], MouseButton.Right);
            rig.Menu("Duplicate scene");
            Assert.That(layout.SceneCount, Is.EqualTo(scenes + 1));
            Assert.That(layout.ClipAt(0, 1), Is.SameAs(beat), "the copy is below");
            // MIDI learn from a slot's menu: the status line says what it waits for, Esc cancels.
            rig.Click(view.SlotAt(0, 1), MouseButton.Right, fx: 0.6);
            rig.Menu("MIDI learn…");
            view.RefreshState();
            Assert.That(view.StatusLine, Does.StartWith("MIDI Map: press a pad, key or knob for track 1, scene 2"));
            rig.Screenshot("session-menus");
            rig.Key(PhysicalKey.Escape);
            Assert.That(rig.Core.SessionMidi.IsLearning, Is.False);
            view.RefreshState();
            Assert.That(view.StatusLine, Is.Empty);
        }

        [AvaloniaTest]
        public void AskingForTheMixerAndTheIORowsAlwaysShowsThemAndTheScenesScroll()
        {
            using var rig = new SessionRig("Lead");
            using var cleanup = Studio.AfterTest(() => rig.Core.EngineInput.Close());
            rig.Core.EngineInput.Configure(2, null, 44100, 0);
            rig.Layout.Ensure();
            var voice = (MachineCore)rig.Layout.NewAudioTrack("Voice")!;
            rig.Layout.SetMachineArmed(voice, true);
            for (int i = 1; i <= 8; i++) rig.Clip(rig.Machine("Lead"), $"Lead {i}", Bar, (0, 60));
            rig.Layout.SetShowIO(true);
            var view = rig.Show(1280, 800);
            view.RefreshState();
            rig.Settle();
            rig.Settle();
            // 800 pt is the whole window; a window that size leaves the Session view about 560 pt under the bars: both must show.
            foreach (int height in new[] { 800, 560 })
            {
                rig.Window.Height = height;
                rig.Settle();
                rig.Settle();
                string why = $"at {height} pt: {view.MixerFitText}";
                Assert.That(view.MixerLevel, Is.Not.EqualTo(SessionView.MixerFit.Hidden), why);
                Assert.That(view.MixerStrips.Any(s => s.Kind == StripKind.Master), Is.True, why);
                var rows = view.GetVisualDescendants().OfType<TrackInputView>().Where(r => r.IsEffectivelyVisible).ToArray();
                Assert.That(rows.Length, Is.EqualTo(2), "an input row for each track that can be armed, " + why);
                foreach (var row in rows)
                    Assert.That(InWindow(row).Bottom, Is.LessThanOrEqualTo(rig.Window.Bounds.Height + 0.5), "the input row is whole, " + why);
                var scroll = InWindow(view.GridScroll);
                Assert.That(InWindow(view.SlotAt(0, 1)).Bottom, Is.LessThanOrEqualTo(scroll.Bottom + 1), "two scene rows are visible, " + why);
                Assert.That(InWindow(view.StopAllCell).Bottom, Is.LessThanOrEqualTo(rig.Window.Bounds.Height + 0.5), "the Stop row is whole, " + why);
            }
        }
    }
}
