// Fork (UX pass 2): end-to-end verification of all 8 approved UI/UX pass 2 improvements:
// 1. Complete Tracker and Arrangement Grid Mode removal (UI, hidden MPE, MCP schemas).
// 2. Minimal underline View Switcher tabs (Machines | Arrangement | Session, Cmd/Ctrl+1..3).
// 3. Device section filter pills (All default, isolate, reset, multi-select, overflow, auto-hide).
// 4. Dual-zone Arrangement top ruler (18 px loop brace + 18 px playhead seek, no Loop submenu).
// 5. One unified bottom Detail dock ("Clip" + "Device", auto-switching Piano Roll / Audio, no ArrangementRollPanel).
// 6. Collapsible Clip Box (Loop, Length, ÷2, ×2 duplicating notes + envelopes, Start/End/Loop markers),
//    dual-lane RollRuler, musical grid (Adaptive, 1/1..1/64, Off) + Triplet toggle + grid/length context menu.
// 7. Session owns its inline mixer without auto-folding; top-bar Mixer button opens Full MixerWindow.
// 8. Session Scenes pinned permanently to right edge with horizontal track scroll; double-clicking
//    an empty slot or spare row creates a clip, selects it, and opens Detail > Clip.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BuzzGUI.Common;
using BuzzGUI.Interfaces;
using NUnit.Framework;
using ReBuzz.Agent.Mcp;
using ReBuzz.Core;
using ReBuzz.Core.Notes;
using ReBuzz.Core.Session;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Commands;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Views;
using ReBuzz.Studio.Views.Detail;
using ReBuzz.Studio.Views.Device;
using ReBuzz.Studio.Views.Mixer;
using ReBuzz.Studio.Views.Sequence;
using ReBuzz.Studio.Views.Session;

namespace ReBuzz.Studio.Tests
{
    [TestFixture]
    public class UiUxPass2Tests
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

        static MainWindow OpenWindow(double width = 1280, double height = 960)
        {
            Studio.ResetPanels();
            Dialogs.Responder = (m, c, b) => UserAnswer.No;
            var w = new MainWindow(Studio.Host) { Width = width, Height = height };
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

        static IMachine AddMachine(string gear, string name, bool track = true)
        {
            var song = Core.SongCore;
            song.CreateMachine(gear, null, name, null, null, null, -1, -0.2f + 0.15f * song.MachinesList.Count, 0.2f);
            var m = song.MachinesList.Last(k => k.Name == name);
            var master = song.MachinesList.First(k => k.DLL.Info.Type == MachineType.Master);
            if (song.CanConnectMachines(m, master))
                song.ConnectMachines(m, master, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
            if (track) song.AddSequence(m, song.SequencesList.Count);
            return m;
        }

        static Rect InWindow(Avalonia.Controls.Control c, Window w)
        {
            var pt = c.TranslatePoint(new Point(0, 0), w);
            Assert.That(pt, Is.Not.Null, $"control {c.GetType().Name} must be in window visual tree");
            return new Rect(pt!.Value, c.Bounds.Size);
        }

        static void Drag(Window w, Point from, Point to, RawInputModifiers mods = RawInputModifiers.None)
        {
            w.MouseMove(from, mods);
            w.MouseDown(from, MouseButton.Left, mods);
            for (int i = 1; i <= 6; i++)
                w.MouseMove(new Point(from.X + (to.X - from.X) * i / 6.0, from.Y + (to.Y - from.Y) * i / 6.0), mods | RawInputModifiers.LeftMouseButton);
            w.MouseUp(to, MouseButton.Left, mods);
            Settle();
        }

        static List<string> MenuHeaders(ContextMenu menu)
        {
            var list = new List<string>();
            void Walk(System.Collections.IEnumerable items)
            {
                foreach (var item in items.OfType<MenuItem>())
                {
                    string h = item.Header as string ?? (item.Header as DockPanel)?.Children.OfType<TextBlock>().LastOrDefault()?.Text;
                    if (h != null) list.Add(h);
                    Walk(item.Items);
                }
            }
            if (menu != null) Walk(menu.Items);
            return list;
        }

        static void CloseFloatingRolls()
        {
            foreach (var fr in FloatingRoll.OpenWindows.ToList()) fr.Close();
        }

        [SetUp]
        public void SetUp()
        {
            MixerWindow.Current?.Close();
            CloseFloatingRolls();
            Core.ExecuteCommand(BuzzCommand.Stop);
            Core.Looping = false;
            Core.Modified = false;
            Core.ExecuteCommand(BuzzCommand.NewFile);
            Core.Modified = false;
            Settle();
        }

        [TearDown]
        public void TearDown()
        {
            MixerWindow.Current?.Close();
            CloseFloatingRolls();
            Core.ExecuteCommand(BuzzCommand.Stop);
            Core.Looping = false;
            Core.Modified = false;
            Core.ExecuteCommand(BuzzCommand.NewFile);
            Core.Modified = false;
            Dialogs.Responder = null;
            Settle();
        }

        // ------------------------------------------------------------------ Item 1: Tracker & Grid Mode removal

        [AvaloniaTest]
        public void Item1_TrackerAndGridModeAreRemovedFromUiEngineAndMcp()
        {
            var lead = AddMachine("Neo Poly", "Lead");
            lead.CreateClip("Clip 1", 16);

            // Engine never spawns a hidden Modern Pattern Editor.
            Assert.That(Core.DefaultClipEditor, Is.Null);
            Assert.That(((MachineCore)lead).EditorMachine, Is.Null);

            // Keymap has no Tracker command or shortcut.
            Assert.That(StudioKeymap.Commands.Any(k => k.Id.Contains("tracker", StringComparison.OrdinalIgnoreCase)), Is.False);
            Assert.That(StudioKeymap.Commands.Any(k => k.Text.Contains("Tracker", StringComparison.OrdinalIgnoreCase)), Is.False);

            var w = OpenWindow();
            try
            {
                // No Tracker tab in main view switcher or Detail panel.
                Assert.That(w.Switcher.Segments.Keys, Does.Not.Contain("Tracker"));
                var detailButtons = w.Detail.GetVisualDescendants().OfType<Button>().Select(b => b.Content?.ToString() ?? "").ToList();
                Assert.That(detailButtons.Any(t => t.Contains("Tracker", StringComparison.OrdinalIgnoreCase)), Is.False);

                // Arrangement view has no Grid mode / Arrange|Grid / Vertical toggle.
                w.ShowView("Arrangement");
                Settle();
                var seq = w.SequenceView!;
                var seqButtons = seq.GetVisualDescendants().OfType<Button>().Concat<ContentControl>(seq.GetVisualDescendants().OfType<ToggleButton>())
                    .Select(b => b.Content?.ToString() ?? "").ToList();
                Assert.That(seqButtons, Does.Not.Contain("Grid"));
                Assert.That(seqButtons, Does.Not.Contain("Arrange"));
                Assert.That(seqButtons, Does.Not.Contain("Vertical"));

                // MCP tools/list schemas contain no Tracker / note_columns / editor-switch remnants.
                var req = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/list", ["params"] = new JsonObject() };
                var task = Studio.Host.Agent.Host.Server.HandleAsync(req, new McpSession(), _ => Task.CompletedTask, CancellationToken.None);
                var deadline = DateTime.UtcNow.AddSeconds(15);
                while (!task.IsCompleted && DateTime.UtcNow < deadline) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(2); }
                Assert.That(task.IsCompleted, Is.True, "tools/list must respond");
                var tools = task.GetAwaiter().GetResult()!["result"]!["tools"]!.AsArray();
                foreach (var name in new[] { "view_show", "panel_set", "clip_get", "notes_write", "clip_envelope", "arrangement_automation" })
                {
                    var def = tools.FirstOrDefault(t => t?["name"]?.GetValue<string>() == name);
                    Assert.That(def, Is.Not.Null, $"tool {name} should exist");
                    // Exclude the protected Neo Sampler Params.def enum value ("Neo Sampler in Tracker mode").
                    string json = def!.ToJsonString().Replace("Neo Sampler in Tracker mode", "", StringComparison.OrdinalIgnoreCase);
                    Assert.That(json, Does.Not.Contain("tracker").IgnoreCase, $"{name} schema must not mention tracker");
                    Assert.That(json, Does.Not.Contain("note_columns").IgnoreCase, $"{name} schema must not mention note_columns");
                    Assert.That(json, Does.Not.Contain("\"editor\""), $"{name} schema must not have legacy editor parameter");
                }
            }
            finally
            {
                CloseWindow(w);
            }
        }

        // ------------------------------------------------------------------ Item 2: Option 2B underline view switcher tabs

        [AvaloniaTest]
        public void Item2_ViewSwitcherOrderIsMachinesArrangementSessionWithUnderlineTabsAndShortcuts()
        {
            var w = OpenWindow();
            try
            {
                var order = w.Switcher.Segments.Keys.ToList();
                Assert.That(order, Is.EqualTo(new[] { "Machines", "Arrangement", "Session" }));

                foreach (var title in order)
                {
                    w.ShowView(title);
                    Settle();
                    foreach (var pair in w.Switcher.Segments)
                    {
                        var btn = pair.Value;
                        Assert.That(btn.CornerRadius, Is.EqualTo(new CornerRadius(0)), "underline tab has sharp bottom rule");
                        Assert.That(btn.BorderThickness.Bottom, Is.EqualTo(2), "2 px underline thickness");
                        if (pair.Key == title)
                        {
                            Assert.That(btn.BorderBrush, Is.EqualTo(StudioTokens.AccentBrush), $"{title} active underline uses AccentBrush");
                            Assert.That(btn.FontWeight, Is.EqualTo(FontWeight.SemiBold));
                        }
                        else
                        {
                            Assert.That(btn.BorderBrush, Is.EqualTo(Brushes.Transparent), $"{pair.Key} inactive underline is transparent");
                        }
                    }
                }

                // Shortcuts: Cmd/Ctrl+1 = Machines, Cmd/Ctrl+2 = Arrangement, Cmd/Ctrl+3 = Session.
                Assert.That(StudioKeymap.Get("view.machines").Gesture(false), Is.EqualTo(new KeyGesture(Key.D1, KeyModifiers.Control)));
                Assert.That(StudioKeymap.Get("view.sequence").Gesture(false), Is.EqualTo(new KeyGesture(Key.D2, KeyModifiers.Control)));
                Assert.That(StudioKeymap.Get("view.session").Gesture(false), Is.EqualTo(new KeyGesture(Key.D3, KeyModifiers.Control)));

                w.KeyPressQwerty(PhysicalKey.Digit3, Cmd); w.KeyReleaseQwerty(PhysicalKey.Digit3, Cmd); Settle();
                Assert.That(((TabItem)w.Tabs.SelectedItem!).Header, Is.EqualTo("Session"));
                w.KeyPressQwerty(PhysicalKey.Digit2, Cmd); w.KeyReleaseQwerty(PhysicalKey.Digit2, Cmd); Settle();
                Assert.That(((TabItem)w.Tabs.SelectedItem!).Header, Is.EqualTo("Arrangement"));
                w.KeyPressQwerty(PhysicalKey.Digit1, Cmd); w.KeyReleaseQwerty(PhysicalKey.Digit1, Cmd); Settle();
                Assert.That(((TabItem)w.Tabs.SelectedItem!).Header, Is.EqualTo("Machines"));
            }
            finally
            {
                CloseWindow(w);
            }
        }

        // ------------------------------------------------------------------ Item 3: Option 3A Device filter pills

        [AvaloniaTest]
        public void Item3_DeviceFilterPillsIsolateMultiSelectResetOverflowAndAutoHide()
        {
            var eq = AddMachine("Neo EQ", "EQ", track: false);
            var macro = AddMachine("Neo Macro", "Macro", track: false);

            var view = new DeviceView(eq, docked: true);
            var win = new Window { Width = 1100, Height = 520, Content = view };
            ToolTip.SetServiceEnabled(win, false);
            win.Show();
            Settle();
            try
            {
                // Multi-section machine: filter bar visible, All selected by default.
                Assert.That(view.ChipsRow.IsVisible, Is.True);
                Assert.That(view.IsAllSectionsSelected, Is.True);
                Assert.That(view.AllFilterPill.Content?.ToString(), Does.StartWith("✓ "));
                Assert.That(view.Chips.Count, Is.GreaterThanOrEqualTo(3));
                int allCards = view.Cards.Shown.Count;
                Assert.That(allCards, Is.GreaterThan(1));

                // Single-click first section pill isolates ONLY that section in Knobs and List.
                string sec0 = view.Layout.Sections[0].Name;
                string sec1 = view.Layout.Sections[1].Name;
                view.ToggleSectionFilter(sec0, multiSelect: false);
                Settle();
                Assert.That(view.IsAllSectionsSelected, Is.False);
                Assert.That(view.ActiveSections, Is.EquivalentTo(new[] { sec0 }));
                Assert.That(view.Cards.Shown.All(c => c.Card.Title.StartsWith(sec0, StringComparison.Ordinal)), Is.True, "Knobs view shows only isolated section");
                Assert.That(view.Cards.Shown.Count, Is.LessThan(allCards));

                view.SetMode(DeviceView.DeviceMode.List, remember: false);
                Settle();
                int sec0Rows = view.List.RenderedItems;
                Assert.That(sec0Rows, Is.GreaterThan(0));
                view.ClearSectionFilter();
                Settle();
                int allRows = view.List.RenderedItems;
                Assert.That(allRows, Is.GreaterThan(sec0Rows), "List view also filters by active pills");

                // Back to Knobs: isolate sec0, multi-select sec1, then click sole pill again to return to All.
                view.SetMode(DeviceView.DeviceMode.Knobs, remember: false);
                Settle();
                view.ToggleSectionFilter(sec0, multiSelect: false);
                Settle();
                int sec0Cards = view.Cards.Shown.Count;
                view.ToggleSectionFilter(sec1, multiSelect: true);
                Settle();
                Assert.That(view.ActiveSections, Is.EquivalentTo(new[] { sec0, sec1 }));
                Assert.That(view.Cards.Shown.Count, Is.GreaterThan(sec0Cards));

                // Clicking the sole active pill resets to All.
                view.ToggleSectionFilter(sec0, multiSelect: false);
                Settle();
                view.ToggleSectionFilter(sec0, multiSelect: false);
                Settle();
                Assert.That(view.IsAllSectionsSelected, Is.True);
                Assert.That(view.Cards.Shown.Count, Is.EqualTo(allCards));

                // Narrow window triggers +N overflow button, and selecting an overflowed section badges it.
                win.Width = 420;
                Settle();
                if (view.ChipsRow.Overflow > 0)
                {
                    Assert.That(view.ChipsRow.MoreButton.IsVisible, Is.True);
                    string hiddenSec = view.ChipsRow.OverflowNames.Last();
                    view.ToggleSectionFilter(hiddenSec, multiSelect: false);
                    Settle();
                    Assert.That(view.ChipsRow.MoreButton.Content?.ToString(), Does.Contain("1"), "overflow button shows active hidden filter count");
                }

                // Single-section machine (Neo Macro) auto-hides the filter bar.
                var macroView = new DeviceView(macro, docked: true);
                win.Content = macroView;
                Settle();
                Assert.That(macroView.Layout.Sections.Count, Is.LessThanOrEqualTo(1));
                Assert.That(macroView.ChipsRow.IsVisible, Is.False, "single-section device hides filter pills");
            }
            finally
            {
                win.Close();
                Settle();
            }
        }

        // ------------------------------------------------------------------ Item 4: Option 4A Dual-zone Arrangement top ruler

        [AvaloniaTest]
        public void Item4_ArrangementDualZoneRulerDragsLoopSeeksPlayheadAndHasNoLoopSubmenu()
        {
            var lead = AddMachine("Neo Poly", "Lead");
            var w = OpenWindow();
            try
            {
                w.ShowView("Arrangement");
                Settle();
                var seqView = w.SequenceView!;
                var arr = seqView.Arrangement;
                var geo = arr.Geometry;

                Assert.That(SequenceGeometry.RulerHeight, Is.EqualTo(36));
                Assert.That(SequenceGeometry.LoopLaneHeight, Is.EqualTo(18));

                Core.Song.SongEnd = 128;
                Core.Song.LoopStart = 16;
                Core.Song.LoopEnd = 48;
                Core.Looping = true;
                Settle();

                Point ArrPt(double x, double y) => arr.TranslatePoint(new Point(x, y), w)!.Value;

                // 1) Drag loop end handle right by 16 ticks, then single Undo restores previous LoopEnd.
                Drag(w, ArrPt(geo.XOf(48), 9), ArrPt(geo.XOf(64), 9));
                Assert.That(Core.Song.LoopStart, Is.EqualTo(16));
                Assert.That(Core.Song.LoopEnd, Is.EqualTo(64));

                Core.SongCore.ActionStack.Undo();
                Settle();
                Assert.That(Core.Song.LoopEnd, Is.EqualTo(48));

                // 2) Drag loop body right by 16 ticks (preserves 32-tick span) and single Undo reverts both endpoints.
                Drag(w, ArrPt(geo.XOf(32), 9), ArrPt(geo.XOf(48), 9));
                Assert.That(Core.Song.LoopStart, Is.EqualTo(32));
                Assert.That(Core.Song.LoopEnd, Is.EqualTo(64));
                Core.SongCore.ActionStack.Undo();
                Settle();
                Assert.That((Core.Song.LoopStart, Core.Song.LoopEnd), Is.EqualTo((16, 48)), "single Undo reverts both loop start and end");

                // 3) Draw a brand-new loop range in empty space of upper loop lane.
                Drag(w, ArrPt(geo.XOf(0), 9), ArrPt(geo.XOf(16), 9));
                Assert.That(Core.Song.LoopStart, Is.EqualTo(0));
                Assert.That(Core.Song.LoopEnd, Is.EqualTo(16));

                // 4) Double-click loop brace toggles Core.Looping.
                Assert.That(Core.Looping, Is.True);
                MachineViewTests.DoubleClick(w, ArrPt(geo.XOf(8), 9));
                Settle();
                Assert.That(Core.Looping, Is.False);
                MachineViewTests.DoubleClick(w, ArrPt(geo.XOf(8), 9));
                Settle();
                Assert.That(Core.Looping, Is.True);

                // 5) Clicking lower 18 px seek lane moves playhead without changing loop markers.
                var seekPt = ArrPt(geo.XOf(32), 27);
                w.MouseDown(seekPt, MouseButton.Left);
                w.MouseUp(seekPt, MouseButton.Left);
                Settle();
                Assert.That(Core.Song.PlayPosition, Is.EqualTo(32));
                Assert.That(Core.Song.LoopStart, Is.EqualTo(0));
                Assert.That(Core.Song.LoopEnd, Is.EqualTo(16));

                // 6) Right-clicking the Arrangement canvas has NO Loop submenu.
                var lane = Core.Song.Sequences.First(s => s.Machine == lead);
                var row = arr.RowOf(lane)!;
                var lanePt = ArrPt(geo.XOf(8), arr.YOf(row) + row.Height * 0.5);
                w.MouseDown(lanePt, MouseButton.Right);
                w.MouseUp(lanePt, MouseButton.Right);
                Settle();
                var headers = MenuHeaders(seqView.OpenMenu);
                Assert.That(headers, Does.Not.Contain("Loop"));
                Assert.That(headers, Does.Not.Contain("Set Loop Start"));
                Assert.That(headers, Does.Not.Contain("Set Loop End"));
                seqView.OpenMenu?.Close();
            }
            finally
            {
                Core.Looping = false;
                CloseWindow(w);
            }
        }

        // ------------------------------------------------------------------ Item 5: Option 5A Unified Detail Dock

        [AvaloniaTest]
        public void Item5_UnifiedDetailPanelHasStrictlyClipAndDeviceTabsAndAutoSwitchesAudioVsPianoRoll()
        {
            var lead = AddMachine("Neo Poly", "Lead");
            var audio = AddMachine("Neo Audio", "Audio 1");
            lead.CreateClip("Melody", 16);
            audio.CreateClip("Vox", 16);

            var w = OpenWindow();
            try
            {
                // Strictly two tab labels: "Clip" (exact) and "Device".
                Assert.That(DetailPanel.ClipTab, Is.EqualTo("Clip"));
                Assert.That(DetailPanel.DeviceTab, Is.EqualTo("Device"));
                Assert.That(w.Detail.ClipButton.Content, Is.EqualTo("Clip"));
                Assert.That(w.Detail.DeviceButton.Content, Is.EqualTo("Device"));

                // SequenceView has no second stacked piano roll inside it.
                w.ShowView("Arrangement");
                Settle();
                var rollsInArrangement = w.SequenceView!.GetVisualDescendants().OfType<TrackerRoll>().ToList();
                Assert.That(rollsInArrangement, Is.Empty, "no duplicate stacked piano roll inside SequenceView");

                // Double-clicking a note clip in Arrangement opens Detail > Clip (Piano Roll).
                var lane = Core.Song.Sequences.First(s => s.Machine == lead);
                var row = w.SequenceView!.Arrangement.RowOf(lane)!;
                var geo = w.SequenceView.Arrangement.Geometry;
                var p = w.SequenceView.Arrangement.TranslatePoint(new Point(geo.XOf(0) + 4, w.SequenceView.Arrangement.YOf(row) + row.Height * 0.55), w)!.Value;
                MachineViewTests.DoubleClick(w, p); // create clip
                Settle();
                MachineViewTests.DoubleClick(w, p); // open clip
                Settle();
                Assert.That(w.Detail.IsOpen, Is.True);
                Assert.That(w.Detail.IsClip, Is.True);
                Assert.That(w.Detail.IsPianoRoll, Is.True);
                Assert.That(w.Detail.IsAudio, Is.False);

                // Opening an audio clip switches the SAME Clip tab to Audio mode.
                var audioClip = audio.Clips.First();
                StudioSelection.For(Core).Set(audio, audioClip, w.SequenceView);
                w.ShowAudioPage();
                Settle();
                Assert.That(w.Detail.IsClip, Is.True);
                Assert.That(w.Detail.IsAudio, Is.True);
                Assert.That(w.Detail.IsPianoRoll, Is.False);

                // Returning to a note clip switches the same Clip tab back to Piano Roll.
                w.ShowPianoRoll();
                Settle();
                Assert.That(w.Detail.IsClip, Is.True);
                Assert.That(w.Detail.IsPianoRoll, Is.True);
                Assert.That(w.Detail.IsAudio, Is.False);
            }
            finally
            {
                CloseWindow(w);
            }
        }

        // ------------------------------------------------------------------ Item 6: Option 6A Clip Box, RollRuler & Musical Grid

        [AvaloniaTest]
        public void Item6_ClipBoxDoublesNotesAndEnvelopesAtomically_RollRulerAndMusicalGridWork()
        {
            var lead = AddMachine("Neo Poly", "Lead");
            lead.CreateClip("Pattern 1", 16);
            var clip = lead.Clips.First();
            Core.SessionLayout.EditNotes(clip, null, new[] { new ClipNote(0, TB, 60, 100), new ClipNote(4 * TB, TB, 64, 96) });
            var cutoffParam = AutomationParams.List(lead).First(p => p.Name == AutomationLaneTests.Cutoff);
            var cutoffKey = cutoffParam.Key;
            var envEditor = new ClipEnvelopeEditor(Core);
            int val0 = cutoffParam.ValueAt(0.25);
            int val8 = cutoffParam.ValueAt(0.75);
            Assert.That(envEditor.AddPoint(ClipEnvelopes.Read(clip, cutoffKey), 0, val0), Is.Null);
            Assert.That(envEditor.AddPoint(ClipEnvelopes.Read(clip, cutoffKey), 8 * TB, val8), Is.Null);

            var w = OpenWindow();
            try
            {
                ClipView.Edit(clip);
                w.ShowPianoRoll();
                Settle();

                var tr = ((ClipPage)w.Detail.Page).Roll;
                Assert.That(tr.IsClipBoxOpen, Is.True);
                Assert.That(RollRuler.BarHeight, Is.EqualTo(36));
                Assert.That(RollRuler.LoopLaneHeight, Is.EqualTo(18));

                // Toggle Clip Box closed and open again.
                tr.IsClipBoxOpen = false;
                Assert.That(tr.ClipBoxToggle.IsChecked, Is.False);
                tr.IsClipBoxOpen = true;
                Assert.That(tr.ClipBoxToggle.IsChecked, Is.True);

                // ×2 doubles clip length (16 -> 32 ticks) AND duplicates notes AND envelopes in 1 atomic undo group.
                ClipBoxEdits.DoubleLength(Core, clip);
                Settle();
                tr.Poll();
                Assert.That(clip.Length, Is.EqualTo(32));
                var notesAfter = new MidiColumnNotes(Core, clip).Notes();
                Assert.That(notesAfter.Select(n => (n.Time, n.Note)), Is.EqualTo(new[]
                {
                    (0, 60), (4 * TB, 64), (16 * TB, 60), (20 * TB, 64)
                }));
                var envAfter = ClipEnvelopes.Read(clip, cutoffKey).Points;
                Assert.That(envAfter.Select(p => (p.Time, p.Value)), Is.EqualTo(new[]
                {
                    (0, val0), (8 * TB, val8), (16 * TB, val0), (24 * TB, val8)
                }));

                // One single Undo reverts clip length, duplicated notes, AND duplicated envelopes together.
                Core.SongCore.ActionStack.Undo();
                Settle();
                Assert.That(clip.Length, Is.EqualTo(16), "1 Undo restores clip length");
                Assert.That(new MidiColumnNotes(Core, clip).Notes().Count, Is.EqualTo(2), "1 Undo removes duplicated notes");
                Assert.That(ClipEnvelopes.Read(clip, cutoffKey).Points.Count, Is.EqualTo(2), "1 Undo removes duplicated envelope points");

                // ÷2 halves clip length (16 -> 8 ticks) and 1 Undo restores it.
                ClipBoxEdits.HalveLength(Core, clip);
                Settle();
                Assert.That(clip.Length, Is.EqualTo(8));
                Core.SongCore.ActionStack.Undo();
                Settle();
                Assert.That(clip.Length, Is.EqualTo(16));

                // Musical Grid divisions + Triplet toggle + Adaptive zoom response.
                var gridItems = tr.GridBox.Items.Cast<object>().Select(x => x?.ToString()).ToList();
                Assert.That(gridItems, Is.EqualTo(new[]
                {
                    "Grid: Adaptive", "Grid: 1/1", "Grid: 1/2", "Grid: 1/4", "Grid: 1/8", "Grid: 1/16", "Grid: 1/32", "Grid: 1/64", "Grid: Off"
                }));

                int beat = 4 * TB;
                int bar = 16 * TB;
                Assert.That(TrackerRoll.ComputeGridStep(RollGridMode.Whole, false, beat, bar, 16), Is.EqualTo(bar));
                Assert.That(TrackerRoll.ComputeGridStep(RollGridMode.Quarter, false, beat, bar, 16), Is.EqualTo(beat));
                Assert.That(TrackerRoll.ComputeGridStep(RollGridMode.Eighth, false, beat, bar, 16), Is.EqualTo(beat / 2));
                Assert.That(TrackerRoll.ComputeGridStep(RollGridMode.Eighth, true, beat, bar, 16), Is.EqualTo((beat / 2) * 2 / 3));
                Assert.That(TrackerRoll.ComputeGridStep(RollGridMode.Sixteenth, true, beat, bar, 16), Is.EqualTo((beat / 4) * 2 / 3));
                Assert.That(TrackerRoll.ComputeGridStep(RollGridMode.Off, false, beat, bar, 16), Is.EqualTo(1));

                int coarseAdaptive = TrackerRoll.ComputeGridStep(RollGridMode.Adaptive, false, beat, bar, 4);
                int fineAdaptive = TrackerRoll.ComputeGridStep(RollGridMode.Adaptive, false, beat, bar, 80);
                Assert.That(fineAdaptive, Is.LessThan(coarseAdaptive), "Adaptive grid refines when zooming in");

                // RollRuler right-edge Clip Length drag grows clip length.
                var ruler = tr.Ruler!;
                var rOrigin = ruler.TranslatePoint(new Point(0, 0), w)!.Value;
                double endX = tr.Roll!.X(clip.Length * TB) - ruler.OffsetX;
                Drag(w, new Point(rOrigin.X + endX, rOrigin.Y + 27), new Point(rOrigin.X + endX + 4 * tr.Roll.TickWidth, rOrigin.Y + 27));
                Assert.That(clip.Length, Is.GreaterThan(16), "dragging clip end boundary on RollRuler extends clip length");

                // Right-clicking piano roll grid opens menu with Grid, Triplet, and Clip Length actions.
                var rollOrigin = tr.Scroll.TranslatePoint(new Point(120, 40), w)!.Value;
                w.MouseDown(rollOrigin, MouseButton.Right);
                w.MouseUp(rollOrigin, MouseButton.Right);
                Settle();
                var rollMenuHeaders = MenuHeaders(tr.OpenRollMenu);
                Assert.That(rollMenuHeaders, Does.Contain("Grid"));
                Assert.That(rollMenuHeaders, Does.Contain("Triplet Grid"));
                Assert.That(rollMenuHeaders, Does.Contain("Double Clip Length (×2)"));
                Assert.That(rollMenuHeaders, Does.Contain("Halve Clip Length (÷2)"));
                tr.OpenRollMenu?.Close();
            }
            finally
            {
                CloseWindow(w);
            }
        }

        // ------------------------------------------------------------------ Item 7: Option 7A Mixer streamlining

        [AvaloniaTest]
        public void Item7_DetailHasNoMixerTab_SessionKeepsInlineMixer_TopBarOpensFullMixerWindow()
        {
            AddMachine("Neo Poly", "Lead");
            Core.SessionLayout.Ensure();
            Core.SessionLayout.SetShowMixer(true);
            Core.Modified = false;

            var w = OpenWindow(width: 1280, height: 960);
            try
            {
                // Detail panel has no Mixer tab.
                var detailTabTexts = w.Detail.GetVisualDescendants().OfType<Button>().Select(b => b.Content?.ToString() ?? "").ToList();
                Assert.That(detailTabTexts, Does.Not.Contain("Mixer"));

                w.ShowView("Session");
                Settle();
                var session = w.SessionView!;
                session.Rebuild();
                Settle();

                Assert.That(session.IsInlineMixerShown, Is.True, session.MixerFitText);

                // Switching Detail > Clip and Detail > Device never auto-folds Session's inline mixer.
                w.Detail.ShowClip();
                Settle();
                Settle();
                Assert.That(session.IsInlineMixerShown, Is.True, "Detail > Clip preserves Session inline mixer: " + session.MixerFitText);

                w.Detail.ShowDevice();
                Settle();
                Settle();
                Assert.That(session.IsInlineMixerShown, Is.True, "Detail > Device preserves Session inline mixer: " + session.MixerFitText);

                // #371: in the Session the bottom line's Mixer switch is the mixer under the grid.
                Assert.That(w.MixerWindowButton.IsChecked, Is.True);
                w.ToggleMixer();
                Settle();
                Assert.That(session.IsInlineMixerShown, Is.False);
                Assert.That(w.MixerWindowButton.IsChecked, Is.False);
                w.ToggleMixer();
                Settle();
                Settle();
                Assert.That(session.IsInlineMixerShown, Is.True);

                // In another view the switch is the mixer window.
                w.ShowView("Machines");
                Settle();
                Assert.That(w.MixerWindowButton.IsChecked, Is.False);
                w.ToggleMixer();
                Settle();
                Assert.That(MixerWindow.IsOpenNow, Is.True);
                Assert.That(MixerWindow.Current!.Mixer.Density, Is.EqualTo(MixerDensity.Full));
                Assert.That(w.MixerWindowButton.IsChecked, Is.True);
                w.ShowView("Session");
                Settle();
                Settle();
                Assert.That(session.IsInlineMixerShown, Is.True, "Session inline mixer remains visible while MixerWindow is open");

                w.ShowView("Machines");
                Settle();
                w.ToggleMixer();
                Settle();
                Assert.That(MixerWindow.IsOpenNow, Is.False);
                Assert.That(w.MixerWindowButton.IsChecked, Is.False);
            }
            finally
            {
                MixerWindow.Current?.Close();
                CloseWindow(w);
            }
        }

        // ------------------------------------------------------------------ Item 8: Pinned Scenes & Auto-Open Clip

        [AvaloniaTest]
        public void Item8_SessionScenesStayPinnedRightAndDoubleClickEmptySlotOrSpareRowOpensClip()
        {
            var names = new[] { "Drums", "Bass", "Lead", "Pad", "Keys", "Arp", "Pluck", "Bell", "Brass", "Strings" };
            AddMachine("Neo Poly", names[0]);
            Core.SessionLayout.Ensure();
            Core.SessionLayout.SetShowMixer(true);

            var w = OpenWindow(width: 1120, height: 960);
            try
            {
                w.ShowView("Session");
                Settle();
                var session = w.SessionView!;
                session.Rebuild();
                Settle();

                // Even with 1 track, Scenes column is glued to the right edge of SessionView.
                var viewRect = InWindow(session, w);
                var sceneRect1 = InWindow(session.Scenes[0], w);
                Assert.That(sceneRect1.Right, Is.EqualTo(viewRect.Right).Within(10), "1 track: Scenes glued to right edge");
                Assert.That(InWindow(session.Headers[0], w).Width, Is.LessThanOrEqualTo(170), "track column width stays bounded");

                // Add 9 more tracks (10 total): tracks scroll horizontally left while Scenes stays glued right.
                foreach (var n in names.Skip(1)) AddMachine("Neo Poly", n);
                Core.SessionLayout.Ensure();
                session.Rebuild();
                Settle();
                Assert.That(session.ScenesFrozen, Is.True, "10 tracks overflow horizontally");
                var sceneRect10 = InWindow(session.Scenes[0], w);
                Assert.That(sceneRect10.Right, Is.EqualTo(viewRect.Right).Within(10), "10 tracks: Scenes stay glued to right edge");
                double pinnedLeft = sceneRect10.Left;
                session.GridScroll.Offset = new Vector(350, 0);
                Settle();
                Assert.That(InWindow(session.Scenes[0], w).Left, Is.EqualTo(pinnedLeft).Within(1), "horizontal scroll moves tracks without moving Scenes");
                session.GridScroll.Offset = new Vector(0, 0);
                Settle();

                // Double-clicking an empty slot creates a clip, selects it, AND opens Detail > Clip showing it.
                w.Detail.Close();
                Settle();
                Assert.That(w.Detail.IsOpen, Is.False);

                var slot = session.SlotAt(0, 0);
                var slotPt = InWindow(slot, w);
                MachineViewTests.DoubleClick(w, new Point(slotPt.X + slotPt.Width * 0.8, slotPt.Y + slotPt.Height * 0.5));
                Settle();

                var created = Core.SessionLayout.ClipAt(0, 0);
                Assert.That(created, Is.Not.Null, "double-click created a clip in empty slot");
                Assert.That(session.Selected, Is.EqualTo((0, 0)));
                Assert.That(w.Detail.IsOpen, Is.True, "creating clip opens Detail panel");
                Assert.That(w.Detail.IsClip, Is.True, "opens Clip tab");
                Assert.That(w.Detail.IsPianoRoll, Is.True, "shows Piano Roll for note clip");
                Assert.That(((ClipPage)w.Detail.Page).Roll.Clip, Is.SameAs(created), "Piano Roll shows the newly created clip");

                // Double-clicking an empty spare row creates a new scene + clip and opens Detail > Clip.
                w.Detail.Close();
                Settle();
                int scenesBefore = Core.SessionLayout.SceneCount;
                var spare = session.SpareSlotsOf(0);
                Assert.That(spare, Is.Not.Null);
                var sparePt = InWindow(spare!, w);
                MachineViewTests.DoubleClick(w, new Point(sparePt.X + sparePt.Width * 0.8, sparePt.Y + 12));
                Settle();

                Assert.That(Core.SessionLayout.SceneCount, Is.EqualTo(scenesBefore + 1));
                var spareClip = Core.SessionLayout.ClipAt(0, scenesBefore);
                Assert.That(spareClip, Is.Not.Null, "double-clicking spare row creates a clip in the new scene");
                Assert.That(w.Detail.IsOpen && w.Detail.IsClip && w.Detail.IsPianoRoll, Is.True, "spare row clip auto-opens Detail > Clip");
                Assert.That(((ClipPage)w.Detail.Page).Roll.Clip, Is.SameAs(spareClip));
            }
            finally
            {
                CloseWindow(w);
            }
        }
    }
}
