// Phase AUD3 (#352): Comprehensive headless Avalonia gate tests for:
// - Retired permanent right-side InspectorPanel & relocated History/Snapshots, Song Notes (F10), MIDI Controller Page
// - Session Clip View UX in DetailPanel (collapsible SessionClipPanel for Session clips/scenes, hidden for Arrangement clips)
// - Auto-folding SessionView inline mixer vs Detail > Mixer
// - SequenceView 32 px top toolbar, Arrange default + persistence, focus target, undoable M mute, P0-03 ClipChosen
// - Unified StudioSelection / MidiFocusBar (no duplicate TrackSelector row) & context-aware Transport Record
// - MapLayer attachment-based target registry + top-right badge placement + MapPopover TrackPage
// - MachineMenus (Editor real GUI, Show in Device Panel, Input submenu, From Output, Note Chain), AmpControl From Output, MachineCanvas perf/culling/no-32
// - DetailPanel active-page mounting, FloatingRoll auto-close, TrackInputView shared timer, Dialogs.Modal re-entrancy guard, StudioViewControl/ViewTools

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BuzzGUI.Interfaces;
using NUnit.Framework;
using ReBuzz.Core;
using ReBuzz.Core.Session;
using ReBuzz.Midi.Mapping;
using ReBuzz.Studio.Platform;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Views;
using ReBuzz.Studio.Views.Detail;
using ReBuzz.Studio.Views.Inspector;
using ReBuzz.Studio.Views.Machines;
using ReBuzz.Studio.Views.Midi;
using ReBuzz.Studio.Views.Notes;
using ReBuzz.Studio.Views.Sequence;
using ReBuzz.Studio.Views.Session;

namespace ReBuzz.Studio.Tests
{
    using Control = Avalonia.Controls.Control;

    [TestFixture]
    public class Aud3ShellUxTests
    {
        static ReBuzzCore Core => Studio.Host.Core;

        static void Settle()
        {
            Dispatcher.UIThread.RunJobs();
            Dispatcher.UIThread.RunJobs();
        }

        static MainWindow OpenWindow()
        {
            Studio.ResetPanels();
            var w = new MainWindow(Studio.Host) { Width = 1280, Height = 820 };
            ToolTip.SetServiceEnabled(w, false);
            w.Show();
            Settle();
            return w;
        }

        static void CloseWindow(MainWindow w)
        {
            if (w == null) return;
            Core.Modified = false;
            w.Close();
            Settle();
        }

        static IMachine AddMachine(string gear, string name, float x = -0.3f, float y = 0.2f, bool connect = true, bool track = true)
        {
            var song = Core.SongCore;
            song.CreateMachine(gear, null, name, null, null, null, -1, x, y);
            var m = song.MachinesList.Last(k => k.Name == name);
            var master = song.MachinesList.First(k => k.DLL.Info.Type == MachineType.Master);
            if (connect && song.CanConnectMachines(m, master))
                song.ConnectMachines(m, master, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
            if (track)
                song.AddSequence(m, song.SequencesList.Count);
            return m;
        }

        [SetUp]
        public void SetUp()
        {
            HistoryWindow.Current?.Close();
            SongNotesWindow.Current?.Close();
            MidiControllerPageWindow.Current?.Close();
            SequenceMode.Remember(true);
            Core.Modified = false;
            Core.ExecuteCommand(BuzzCommand.NewFile);
            Core.Modified = false;
            Settle();
        }

        [TearDown]
        public void TearDown()
        {
            HistoryWindow.Current?.Close();
            SongNotesWindow.Current?.Close();
            MidiControllerPageWindow.Current?.Close();
            SequenceMode.Remember(true);
            var reg = Studio.Host.Registry;
            reg.Write(DetailPanel.RollKey, false, DetailPanel.RegistrySection);
            reg.Write(DetailPanel.DeviceKey, false, DetailPanel.RegistrySection);
            reg.Write(DetailPanel.AudioKey, false, DetailPanel.RegistrySection);
            reg.Write(DetailPanel.MixerKey, false, DetailPanel.RegistrySection);
            Studio.ResetPanels();
            Core.Modified = false;
            Settle();
        }

        [AvaloniaTest]
        public void MainWindow_HasNoPermanentRightInspector_AndNoDuplicateTrackSelectorRow()
        {
            var w = OpenWindow();
            try
            {
                Assert.That(w.Inspector, Is.Null, "permanent right-side InspectorPanel is retired");
                Assert.That(w.GetVisualDescendants().OfType<InspectorPanel>(), Is.Empty, "zero InspectorPanel instances in MainWindow visual tree");
                Assert.That(w.GetVisualDescendants().OfType<TrackSelector>(), Is.Empty, "duplicate TrackSelector row widget is retired from MainWindow");
                Assert.That(w.HistoryButton, Is.Not.Null);
                Assert.That(w.HistoryButton.IsVisible, Is.True);
                Assert.That(w.NotesButton, Is.Not.Null);
                Assert.That(w.NotesButton.IsVisible, Is.True);
                Assert.That(w.MidiPageButton, Is.Not.Null);
                Assert.That(w.MidiPageButton.IsVisible, Is.True);
                Assert.That(w.MidiFocus, Is.Not.Null);
                Assert.That(w.MidiFocus.IsVisible, Is.True);
            }
            finally
            {
                CloseWindow(w);
            }
        }

        [AvaloniaTest]
        public void SessionClipView_ShowsLaunchPaneForSessionClips_AndHidesForArrangementClips()
        {
            var bass = AddMachine("Neo Poly", "Bass");
            Core.SessionLayout.Ensure();
            var audio = Core.SessionLayout.NewAudioTrack("Voice");
            Assert.That(audio, Is.Not.Null);
            int bassTrack = Core.SessionLayout.FirstTrackOf(bass);
            int voiceTrack = Core.SessionLayout.FirstTrackOf(audio);
            var bassClip = Core.SessionLayout.CreateClip(bassTrack, 0);
            var wav = NeoAudioArrangementTests.Tones("aud3-session-clip.wav");
            var voiceClip = Core.SessionLayout.ImportAudio(voiceTrack, 0, wav, out string err);
            Assert.That(voiceClip, Is.Not.Null, err);

            var seq = Core.Song.Sequences.First(s => s.Machine == bass);
            seq.SetEvent(0, new SequenceEvent(SequenceEventType.PlayClip, bassClip));

            var w = OpenWindow();
            try
            {
                w.ShowView("Session");
                Settle();
                var session = w.SessionView!;
                session.Rebuild();
                Settle();

                // Double-clicking a Session note slot opens Detail > Piano Roll with SessionClipPanel visible beside it.
                var bassSlot = session.SlotAt(bassTrack, 0);
                Assert.That(bassSlot, Is.Not.Null);
                session.SlotDoubleClicked(bassSlot, KeyModifiers.None);
                Settle();

                Assert.That(w.Detail.IsOpen, Is.True);
                Assert.That(w.Detail.IsPianoRoll, Is.True, "Session note clip double-click opens Piano Roll");
                Assert.That(w.Detail.IsClipPropertiesVisible, Is.True, "SessionClipPanel is visible beside Piano Roll");
                Assert.That(w.Detail.ClipProperties!.Clip, Is.SameAs(bassClip));
                Assert.That(w.Detail.ClipProperties.ModeBox.IsEffectivelyVisible, Is.True);
                Assert.That(w.Detail.ClipProperties.QuantizeBox.IsEffectivelyVisible, Is.True);
                Assert.That(w.Detail.ClipProperties.SceneNameBox.IsEffectivelyVisible, Is.True);

                // Collapsing and expanding the Session Clip Properties pane works cleanly.
                w.Detail.IsClipPropertiesCollapsed = true;
                Settle();
                Assert.That(w.Detail.IsClipPropertiesVisible, Is.False);
                w.Detail.IsClipPropertiesCollapsed = false;
                Settle();
                Assert.That(w.Detail.IsClipPropertiesVisible, Is.True);

                // Selecting a Session audio slot switches open Detail to Audio while keeping Session Launch/Follow Action visible.
                session.Select(voiceTrack, 0);
                Settle();
                Assert.That(w.Detail.IsAudio, Is.True, "selecting Session audio clip switches open Detail to Audio");
                Assert.That(w.Detail.IsClipPropertiesVisible, Is.True, "Session Launch/Follow Action stays visible beside AudioClipPage");
                Assert.That(w.Detail.ClipProperties.Clip, Is.SameAs(voiceClip));

                // Selecting an Arrangement clip hides Session Launch/Follow Action so Arrangement gets 100% width.
                w.ShowView("Arrangement");
                Settle();
                StudioSelection.For(Core).Set(bass, bassClip, w.SequenceView);
                Settle();
                Assert.That(StudioSelection.For(Core).FromSession, Is.False);
                Assert.That(w.Detail.IsClipPropertiesVisible, Is.False, "Session Launch/Follow Action hidden for Arrangement clips");
            }
            finally
            {
                CloseWindow(w);
            }
        }

        [AvaloniaTest]
        public void SessionInlineMixer_AndDetailMixer_AutoFoldWithoutStacking()
        {
            AddMachine("Neo Poly", "Lead");
            Core.SessionLayout.Ensure();
            Core.SessionLayout.SetShowMixer(true);
            Core.Modified = false;

            var w = OpenWindow();
            try
            {
                w.ShowView("Session");
                Settle();
                var session = w.SessionView!;
                session.Rebuild();
                Settle();

                Assert.That(session.IsInlineMixerShown, Is.True, "Session inline mixer starts visible");
                Assert.That(w.Detail.IsOpen && w.Detail.IsMixer, Is.False);

                // Opening Detail > Mixer folds SessionView's inline mixer without modifying the song.
                w.ShowMixer();
                Settle();
                Assert.That(w.Detail.IsOpen && w.Detail.IsMixer, Is.True);
                Assert.That(session.IsInlineMixerShown, Is.False, "Session inline mixer auto-folds when Detail > Mixer opens");
                Assert.That(Core.Modified, Is.False, "auto-folding inline mixer does not dirty the song");

                // Clicking SessionView's Mixer button closes Detail > Mixer and restores the inline mixer.
                session.MixerButton.RaiseEvent(new PointerPressedEventArgs(session.MixerButton, new Pointer(1, PointerType.Mouse, true), session.MixerButton, default, 0, new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None));
                Settle();
                // Trigger via ToggleMixer directly if FlatButton uses PointerReleased:
                if (w.Detail.IsOpen && w.Detail.IsMixer)
                {
                    session.MixerButton.RaiseEvent(new PointerReleasedEventArgs(session.MixerButton, new Pointer(1, PointerType.Mouse, true), session.MixerButton, default, 0, new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
                    Settle();
                }
                Assert.That(w.Detail.IsOpen && w.Detail.IsMixer, Is.False, "Detail > Mixer closes when inline Mixer is toggled on");
                Assert.That(session.IsInlineMixerShown, Is.True, "inline mixer returns");
            }
            finally
            {
                CloseWindow(w);
            }
        }

        [AvaloniaTest]
        public void SequenceView_DefaultsToArrange_TopBar_NoRightSidebar_UndoableM_AndP003ClipChosen()
        {
            var bass = AddMachine("Neo Poly", "Bass");
            Core.SessionLayout.Ensure();
            var clip = bass.Clips.FirstOrDefault() ?? Core.SessionLayout.CreateClip(Core.SessionLayout.FirstTrackOf(bass), 0);
            Assert.That(clip, Is.Not.Null);
            var seq = Core.Song.Sequences.First(s => s.Machine == bass);
            seq.SetEvent(0, new SequenceEvent(SequenceEventType.PlayClip, clip));

            var w = OpenWindow();
            try
            {
                w.ShowView("Arrangement");
                Settle();
                var sv = w.SequenceView!;
                Assert.That(sv.IsArrangementMode, Is.True, "SequenceView defaults to Arrange mode");
                Assert.That(sv.ArrangementModeButton.Content, Is.EqualTo("Arrange"));
                Assert.That(sv.TrackerModeButton.Content, Is.EqualTo("Grid"));
                Assert.That(sv.RightPanel.IsVisible, Is.False, "160 px right sidebar is retired in Arrange mode");
                Assert.That(sv.TopBar.IsVisible, Is.True, "32 px top toolbar is visible");
                Assert.That(sv.TopBar.Bounds.Height, Is.GreaterThanOrEqualTo(SequenceView.TopBarHeight - 1));

                // Mode preference persists in RegistryEx.
                sv.SetArrangementMode(false, remember: true);
                Assert.That(SequenceMode.Arrangement, Is.False);
                sv.SetArrangementMode(true, remember: true);
                Assert.That(SequenceMode.Arrangement, Is.True);

                // Plain M mutes undoably; Ctrl/Cmd+M does not swallow minimize.
                Assert.That(bass.IsMuted, Is.False);
                Assert.That(sv.HandleKey(Key.M, KeyModifiers.Control), Is.False, "Ctrl/Cmd+M is not intercepted");
                Assert.That(bass.IsMuted, Is.False);
                Assert.That(sv.HandleKey(Key.M, KeyModifiers.None), Is.True, "plain M toggles mute");
                Assert.That(bass.IsMuted, Is.True);
                Assert.That(Core.SongCore.ActionStack.CanUndo, Is.True, "M mute is recorded on undo history");
                Core.SongCore.ActionStack.Undo();
                Assert.That(bass.IsMuted, Is.False, "undo restores mute state");

                // P0-03: choosing a clip in SequenceView while DetailPanel is closed opens DetailPanel on that clip!
                w.Detail.Close();
                Settle();
                Assert.That(w.Detail.IsOpen, Is.False);
                sv.ChooseClip(clip, activate: true);
                Settle();
                Assert.That(w.Detail.IsOpen, Is.True, "P0-03: SequenceTab.ClipChosen opens DetailPanel");
                Assert.That(ClipView.Page?.ShownClip, Is.SameAs(clip));
                Assert.That(w.Detail.IsClipPropertiesVisible, Is.False, "Arrangement clip hides Session Launch pane");
            }
            finally
            {
                CloseWindow(w);
            }
        }

        [AvaloniaTest]
        public void UnifiedSelection_SyncsUnlockedMidiFocus_AndTransportRecordIsContextAware()
        {
            var bass = AddMachine("Neo Poly", "Bass", -0.4f, 0.2f);
            var lead = AddMachine("Neo Poly", "Lead", 0.3f, 0.2f);

            var w = OpenWindow();
            try
            {
                Core.MIDIFocusLocked = false;
                w.ShowView("Machines");
                Settle();
                var mv = w.Tabs.Items.Cast<TabItem>().Select(t => t.Content).OfType<MachineView>().Single();
                mv.Canvas.Select(new[] { lead });
                Settle();
                w.Transport.Refresh();

                Assert.That(StudioSelection.For(Core).Machine, Is.SameAs(lead));
                Assert.That(Core.MIDIFocusMachine, Is.SameAs(lead), "unlocked MIDI focus follows machine selection");

                // Locking MIDI focus keeps it on Lead while selecting Bass.
                Core.MIDIFocusLocked = true;
                mv.Canvas.Select(new[] { bass });
                Settle();
                Assert.That(StudioSelection.For(Core).Machine, Is.SameAs(bass));
                Assert.That(Core.MIDIFocusMachine, Is.SameAs(lead), "locked MIDI focus stays put");
                Core.MIDIFocusLocked = false;

                // Context-aware Transport Record in Arrangement mode with armed track starts/stops Arrangement takes.
                w.ShowView("Arrangement");
                Settle();
                Core.Arrangement.Takes.SetArmed(bass, true);
                Assert.That(w.Transport.Recording, Is.False);
                w.Transport.ToggleRecord();
                Settle();
                Assert.That(Core.Arrangement.Takes.IsRecording, Is.True, "Record in Arrangement with armed track starts take recording");
                Assert.That(w.Transport.Recording, Is.True);
                Assert.That(w.Transport.RecordButton.IsChecked, Is.True);
                var vc = new StudioViewControl(Studio.Host);
                Assert.That(vc.Recording, Is.True, "StudioViewControl.Recording includes Arrangement take recording");

                w.Transport.ToggleRecord();
                Settle();
                Assert.That(Core.Arrangement.Takes.IsRecording, Is.False, "Record again stops Arrangement take recording");
                Assert.That(w.Transport.Recording, Is.False);
            }
            finally
            {
                Core.MIDIFocusLocked = false;
                Core.Playing = false;
                Core.Recording = false;
                CloseWindow(w);
            }
        }

        [AvaloniaTest]
        public void HistoryAndSongNotesWindows_OpenEditUndoAndRestoreSnapshots()
        {
            var bass = AddMachine("Neo Poly", "Bass");
            var w = OpenWindow();
            try
            {
                // History & Snapshots window from top bar
                w.ShowHistory();
                Settle();
                var hw = HistoryWindow.Current;
                Assert.That(hw, Is.Not.Null);
                Assert.That(hw!.IsVisible, Is.True);
                Assert.That(w.HistoryButton.IsChecked, Is.True);
                Assert.That(hw.Snapshots, Is.Not.Null);
                var snap = Core.Snapshots.Capture("Before Mute");
                Assert.That(snap, Is.Not.Null);
                MachineEdits.Mute(Core, new[] { bass }, true);
                Assert.That(bass.IsMuted, Is.True);
                hw.History.Rebuild();
                Assert.That(hw.History.Rows.Count, Is.GreaterThanOrEqualTo(1));
                var restored = Core.Snapshots.Restore(snap);
                Assert.That(restored.Mode, Is.EqualTo("applied"));
                var bassAfter = Core.SongCore.MachinesList.First(m => m.Name == "Bass");
                Assert.That(bassAfter.IsMuted, Is.False, "snapshot restore reverted mute");
                hw.Close();
                Settle();
                Assert.That(HistoryWindow.Current, Is.Null);

                // Song Notes window (F10) edits and undoes on song history
                w.KeyPressQwerty(PhysicalKey.F10, RawInputModifiers.None);
                w.KeyReleaseQwerty(PhysicalKey.F10, RawInputModifiers.None);
                Settle();
                var nw = SongNotesWindow.Current;
                Assert.That(nw, Is.Not.Null, "F10 opens Song Notes window");
                Assert.That(nw!.IsVisible, Is.True);
                Assert.That(w.NotesButton.IsChecked, Is.True);
                nw.NotesView.Editor.Focus();
                Settle();
                nw.NotesView.Editor.Text = "Chorus idea in D minor";
                Settle();
                Assert.That(Core.SongNotes.Text, Does.Contain("Chorus idea"));
                Core.SongCore.ActionStack.Undo();
                Settle();
                Assert.That(Core.SongNotes.Text ?? "", Does.Not.Contain("Chorus idea"), "Song Notes undo uses song history");
                nw.Close();
                Settle();
                Assert.That(SongNotesWindow.Current, Is.Null);
            }
            finally
            {
                CloseWindow(w);
            }
        }

        [AvaloniaTest]
        public void MapLayer_AttachmentRegistry_TopRightBadgeClearsToggleText_AndPopoverHasTrackPage()
        {
            var bass = AddMachine("Neo Poly", "Bass");
            StudioSelection.For(Core).SelectMachine(bass, null);
            Core.MidiMapping.Select(bass);
            var param = bass.ParameterGroups[1].Parameters[0];
            var target = MidiMapping.TargetOf(param, 0);

            var toggle = new Avalonia.Controls.Primitives.ToggleButton { Content = "● Osc Key Sync", Width = 140, Height = 24 };
            MidiMap.SetTarget(toggle, () => target);
            var root = new Canvas { Width = 300, Height = 120 };
            Canvas.SetLeft(toggle, 20);
            Canvas.SetTop(toggle, 20);
            root.Children.Add(toggle);

            var layer = new MapLayer(Core, root) { Width = 300, Height = 120 };
            var host = new Grid { Width = 300, Height = 120, Children = { root, layer } };
            var win = new Window { Width = 320, Height = 160, Content = host };
            win.Show();
            Settle();
            try
            {
                // Attachment registry tracks toggle without full visual-tree walk.
                Assert.That(MidiMap.TargetsUnder(root).Contains(toggle), Is.True, "MidiMap registers target on attachment");

                var dev = new ReBuzz.Midi.MidiDevice(0, "TestCtrl");
                layer.Mode.Enter();
                layer.Mode.Arm(target, out _);
                Core.SendMIDIInput(dev, 0xB0 | (74 << 8) | (64 << 16));
                Settle();
                layer.Rescan();
                Assert.That(layer.Spots.Count, Is.EqualTo(1));
                var spot = layer.Spots[0];
                Assert.That(spot.Badge, Is.EqualTo("CC74"));

                // Badge sits at top-right corner and does NOT cover the horizontal center of the toggle button text!
                var badgeMethod = typeof(MapLayer).GetMethod("BadgeOf", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                var badgeRect = (Rect)badgeMethod.Invoke(layer, new object[] { spot })!;
                var center = new Point(spot.Bounds.X + spot.Bounds.Width / 2, spot.Bounds.Y + spot.Bounds.Height / 2);
                Assert.That(badgeRect.Contains(center), Is.False, "top-right badge does not overlap centered toggle text");
                Assert.That(badgeRect.Y, Is.LessThanOrEqualTo(spot.Bounds.Y + 3), "badge anchored to top edge");
                Assert.That(badgeRect.Right, Is.GreaterThanOrEqualTo(spot.Bounds.Right - 4), "badge anchored to right edge");

                // MapPopover embeds TrackPage (8 knob slots + Teach knobs).
                var pop = new MapPopover(layer.Mode, target, toggle);
                pop.TrackPage.Refresh();
                Assert.That(pop.TrackPage, Is.Not.Null);
                Assert.That(pop.TrackPage.Slots.Count, Is.EqualTo(8));
                Assert.That(pop.TrackPage.TeachButton, Is.Not.Null);
            }
            finally
            {
                layer.Mode.Exit();
                Core.MidiMapping.Edit((c, s) => { c.Global.Clear(); c.Groups.Clear(); s.Tracks.Clear(); s.Global = null; });
                win.Close();
            }
        }

        [AvaloniaTest]
        public void MachineMenus_EditorRealGui_Input_NoteChain_MultiOut_AndMachineCanvasPerf()
        {
            var bass = AddMachine("Neo Poly", "Bass", -0.4f, 0.1f);
            var arp = AddMachine("Neo Arp", "Arp", -0.4f, -0.3f, connect: false, track: false);
            var split = AddMachine("Neo Split", "Split", 0.3f, 0.1f, connect: false, track: false);
            Core.NoteWires.AddInsert("Bass", "Arp");

            var w = OpenWindow();
            try
            {
                w.ShowView("Machines");
                Settle();
                var mv = w.Tabs.Items.Cast<TabItem>().Select(t => t.Content).OfType<MachineView>().Single();
                var menus = new MachineMenus(Core, mv.Canvas);

                var bassMenu = menus.ForMachine(bass, new[] { bass });
                var headers = bassMenu.Items.OfType<MenuItem>().Select(i => i.Header?.ToString()).ToList();
                Assert.That(headers, Does.Contain("Show in Device Panel"));
                Assert.That(headers, Does.Contain("Editor…"));
                Assert.That(headers, Does.Contain("Input"));
                Assert.That(headers, Does.Contain("Note Chain"));

                // "Editor…" opens Neo Poly's real custom GUI window.
                var editorItem = bassMenu.Items.OfType<MenuItem>().Single(i => i.Header?.ToString() == "Editor…");
                editorItem.Command!.Execute(null);
                Settle();
                Assert.That(StudioMachineUiHost.GuiWindowOf(bass)?.IsVisible, Is.True, "Editor… opens custom GUI for Neo Poly");
                Core.UiHost.CloseWindows(bass);

                // Multi-output machine has "From Output" menu on outgoing wire.
                var master = Core.SongCore.MachinesList.First(k => k.DLL.Info.Type == MachineType.Master);
                if (split.OutputChannelCount > 1 && Core.SongCore.CanConnectMachines(split, master))
                {
                    Core.SongCore.ConnectMachines(split, master, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                    var splitMenu = menus.ForMachine(split, new[] { split });
                    var splitHeaders = splitMenu.Items.OfType<MenuItem>().Select(i => i.Header?.ToString()).ToList();
                    Assert.That(splitHeaders, Does.Contain("From Output"));
                }

                // MachineCanvas.ModeText never emits legacy "32 " badge.
                Assert.That(MachineCanvas.ModeText(bass) ?? "", Does.Not.Contain("32 "));

                // Idle meter timer sleeps after silent ticks while stopped.
                Core.Playing = false;
                for (int i = 0; i < 12; i++) mv.Canvas.TickMeters(1.0 / MachineCanvas.MeterRate);
                Assert.That(mv.Canvas.IsMeterTimerActive, Is.False, "30 Hz meter timer sleeps when silent and stopped");
            }
            finally
            {
                CloseWindow(w);
            }
        }

        [AvaloniaTest]
        public void DetailPanel_MountsOnlyActivePage_FloatingRollAutoCloses_TrackInputSharedTimer_ModalGuard_AndViewControl()
        {
            var bass = AddMachine("Neo Poly", "Bass");
            Core.SessionLayout.Ensure();
            var clip = bass.Clips.FirstOrDefault() ?? Core.SessionLayout.CreateClip(Core.SessionLayout.FirstTrackOf(bass), 0);

            var w = OpenWindow();
            try
            {
                // DetailPanel closed => 0 mounted secondary pages and TrackerRoll timers paused.
                w.Detail.Close();
                Settle();
                Assert.That(w.Detail.MountedSecondaryPages, Is.EqualTo(0));
                Assert.That(ClipView.Page!.Roll.TimersRunning, Is.False, "TrackerRoll timers pause when Detail is closed");

                // Opening Device mounts exactly 1 secondary page; StudioViewControl reports "device".
                w.ShowDevice();
                Settle();
                Assert.That(w.Detail.MountedSecondaryPages, Is.EqualTo(1));
                var vc = new StudioViewControl(Studio.Host);
                Assert.That(vc.State().DetailPage, Is.EqualTo("device"));

                // Opening Mixer switches to 1 mounted secondary page; StudioViewControl reports "mixer".
                w.ShowMixer();
                Settle();
                Assert.That(w.Detail.MountedSecondaryPages, Is.EqualTo(1));
                Assert.That(vc.State().DetailPage, Is.EqualTo("mixer"));

                // Opening Audio reports "audio".
                w.ShowAudioPage();
                Settle();
                Assert.That(w.Detail.MountedSecondaryPages, Is.EqualTo(1));
                Assert.That(vc.State().DetailPage, Is.EqualTo("audio"));

                // panel_set("notes") and panel_set("history") and compat panel_set("inspector")
                vc.Panel("notes", true, null, null, null);
                Settle();
                Assert.That(SongNotesWindow.IsOpenNow, Is.True);
                vc.Panel("notes", false, null, null, null);
                Settle();
                Assert.That(SongNotesWindow.IsOpenNow, Is.False);

                vc.Panel("history", true, null, null, null);
                Settle();
                Assert.That(HistoryWindow.IsOpenNow, Is.True);
                vc.Panel("inspector", false, null, null, null);
                Settle();
                Assert.That(HistoryWindow.IsOpenNow, Is.False);

                // FloatingRoll auto-closes when its machine is deleted.
                var floating = FloatingRoll.Show(w, Core, clip);
                Settle();
                Assert.That(floating.IsVisible, Is.True);
                Core.SongCore.DeleteMachines(new[] { bass });
                Settle();
                Assert.That(floating.IsVisible, Is.False, "FloatingRoll auto-closes when its machine is deleted");

                // TrackInputView uses shared timer that stops when all views detach.
                var lead = AddMachine("Neo Poly", "Lead");
                var tiv = new TrackInputView(Core, lead, InputLayoutKind.Full);
                var tmp = new Window { Width = 300, Height = 120, Content = tiv };
                tmp.Show();
                Settle();
                Assert.That(TrackInputView.AttachedCount, Is.GreaterThanOrEqualTo(1));
                Assert.That(TrackInputView.SharedTimerRunning, Is.True);
                tmp.Close();
                Settle();

                // Dialogs.Modal<T> guards against re-entrant nested PushFrame.
                var tcs = new TaskCompletionSource<UserAnswer>();
                UserAnswer nested = UserAnswer.Yes;
                Dispatcher.UIThread.Post(() =>
                {
                    nested = Dialogs.Modal(() => Task.FromResult(UserAnswer.Ok));
                    tcs.TrySetResult(UserAnswer.No);
                });
                var outer = Dialogs.Modal(() => tcs.Task);
                Assert.That(outer, Is.EqualTo(UserAnswer.No));
                Assert.That(nested, Is.EqualTo(UserAnswer.Cancel), "re-entrant Modal<UserAnswer> returns safe Cancel instead of stacking frames");
            }
            finally
            {
                CloseWindow(w);
            }
        }

        [AvaloniaTest]
        public void ArrangementRollAndDetailResizeCollapse_TrackHeaderPopOutUi_AndAudioOutputChannelsWork()
        {
            var bass = AddMachine("Neo Poly", "Bass");
            Core.SessionLayout.Ensure();
            var clip = bass.Clips.FirstOrDefault() ?? Core.SessionLayout.CreateClip(Core.SessionLayout.FirstTrackOf(bass), 0);
            Core.Song.Sequences.First(s => s.Machine == bass).SetEvent(0, new SequenceEvent(SequenceEventType.PlayClip, clip));
            var w = OpenWindow();
            try
            {
                w.ShowView("Arrangement");
                Settle();
                var seq = w.SequenceView!;

                // 1. DetailPanel collapse button toggles both closed (⌄ -> ⌃) and re-expanded (⌃ -> ⌄).
                w.Detail.ShowDevice();
                Settle();
                Assert.That(w.Detail.IsOpen, Is.True);
                Assert.That(w.Detail.CollapseButton.Content, Is.EqualTo("⌄"));
                w.Detail.CollapseButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Settle();
                Assert.That(w.Detail.IsOpen, Is.False);
                Assert.That(w.Detail.CollapseButton.Content, Is.EqualTo("⌃"), "collapsed bottom bar shows expand chevron");
                w.Detail.CollapseButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Settle();
                Assert.That(w.Detail.IsOpen, Is.True, "clicking ⌃ on collapsed bottom bar expands it again");
                w.Detail.Close();
                Settle();

                // 2. ArrangementRollPanel has a visible resize grip that enlarges Piano Roll & shrinks Arrangement, plus collapse/expand chevron.
                seq.RollPanel.Open(clip);
                Settle();
                double beforeRollH = seq.RollPanel.Bounds.Height;
                double beforeArrH = seq.Arrangement.Bounds.Height;
                var gripPt = seq.RollPanel.Grip.TranslatePoint(new Point(120, 3), w)!.Value;
                w.MouseDown(gripPt, MouseButton.Left);
                w.MouseMove(gripPt - new Vector(0, 80), RawInputModifiers.LeftMouseButton);
                w.MouseUp(gripPt - new Vector(0, 80), MouseButton.Left);
                Settle();
                Assert.That(seq.RollPanel.Bounds.Height, Is.EqualTo(beforeRollH + 80).Within(8), "dragging piano roll grip upward enlarges piano roll");
                Assert.That(seq.Arrangement.Bounds.Height, Is.LessThan(beforeArrH - 50), "enlarging piano roll shrinks arrangement view above it");

                double customRollH = seq.RollPanel.Height;
                seq.RollPanel.CollapseButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Settle();
                Assert.That(seq.RollPanel.IsCollapsed, Is.True);
                Assert.That(seq.RollPanel.Height, Is.EqualTo(ArrangementRollPanel.CollapsedHeight));
                Assert.That(seq.RollPanel.CollapseButton.Content, Is.EqualTo("⌃"));
                seq.RollPanel.CollapseButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Settle();
                Assert.That(seq.RollPanel.IsCollapsed, Is.False);
                Assert.That(seq.RollPanel.Height, Is.EqualTo(customRollH).Within(2), "expanding restores custom dragged height");

                // 3. 1-click [⧉] pop-up UI button on Arrangement track header and Session track header opens the machine's GUI window.
                var arrPop = seq.Headers.Find<Button>("Open Bass window");
                Assert.That(arrPop, Is.Not.Null, "Arrangement track header has [⧉] Open window button");
                arrPop!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Settle();
                Assert.That(StudioMachineUiHost.GuiWindowOf(bass), Is.Not.Null, "clicking [⧉] in Arrangement opens Bass GUI window");
                StudioMachineUiHost.GuiWindowOf(bass)?.Close();
                Settle();

                w.ShowView("Session");
                Settle();
                var session = w.SessionView!;
                session.Rebuild();
                Settle();
                var sessHeader = session.GetVisualDescendants().OfType<SessionView.TrackHeader>().First(h => h.Machine == bass);
                Assert.That(sessHeader.OpenGui, Is.Not.Null, "Session track header has [⧉] Open window chip");
                var chipPt = sessHeader.OpenGui.TranslatePoint(new Point(8, 8), w)!.Value;
                w.MouseDown(chipPt, MouseButton.Left);
                w.MouseUp(chipPt, MouseButton.Left);
                Settle();
                Assert.That(StudioMachineUiHost.GuiWindowOf(bass), Is.Not.Null, "clicking [⧉] in Session opens Bass GUI window");
                StudioMachineUiHost.GuiWindowOf(bass)?.Close();
                Settle();

                // 4. Global OpenSelectedDeviceWindow (device.window) opens selected track's GUI.
                StudioSelection.For(Core).SelectMachine(bass, w);
                w.OpenSelectedDeviceWindow();
                Settle();
                Assert.That(StudioMachineUiHost.GuiWindowOf(bass), Is.Not.Null);
                StudioMachineUiHost.GuiWindowOf(bass)?.Close();
                Settle();

                // 5. Preferences ▸ Audio OutputChannelsBox persists ASIO OutputPair (Outputs 1-2, 3-4, Mirror).
                var savedHook = ReBuzz.Studio.Shell.Preferences.AudioPage.ReopenHook;
                try
                {
                    string reopened = null;
                    ReBuzz.Studio.Shell.Preferences.AudioPage.ReopenHook = d => reopened = d;
                    var model = new ReBuzz.Studio.Shell.Preferences.PrefsModel(Studio.Host.Agent.Host.AppControl);
                    var page = new ReBuzz.Studio.Shell.Preferences.AudioPage(Core, Studio.Host.Registry, model);
                    page.Refresh();
                    var labels = page.OutputChannelsBox.ItemsSource!.Cast<string>().ToList();
                    Assert.That(labels, Does.Contain("Outputs 1\u20132"));
                    Assert.That(labels.Last(), Does.Contain("All stereo pairs"));
                    page.OutputChannelsBox.SelectedIndex = labels.Count - 1;
                    Assert.That(Studio.Host.Registry.Read("OutputPair", 0, "ASIO"), Is.EqualTo(-1));
                    Assert.That(reopened, Is.Not.Null);
                }
                finally
                {
                    ReBuzz.Studio.Shell.Preferences.AudioPage.ReopenHook = savedHook;
                    Studio.Host.Registry.Write("OutputPair", 0, "ASIO");
                }
            }
            finally
            {
                StudioMachineUiHost.GuiWindowOf(bass)?.Close();
                CloseWindow(w);
            }
        }
    }
}
