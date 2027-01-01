// #369: tests for the horizontal track device chain (ChainModel, ChainView, ChainBox, ChainAdd, DeviceDock, DevicePage).

using System;
using System.Diagnostics;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BuzzGUI.Interfaces;
using NUnit.Framework;
using ReBuzz.Core;
using ReBuzz.Studio.Platform;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Views;
using ReBuzz.Studio.Views.Device;

namespace ReBuzz.Studio.Tests
{
    [TestFixture]
    public class DeviceChainTests
    {
        static ReBuzzCore Core => Studio.Host.Core;
        static RawInputModifiers CommandMod => OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

        static void Settle()
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }

        static void ResetSongAndPrefs()
        {
            Dialogs.Responder = (m, c, b) => UserAnswer.No;
            Core.ExecuteCommand(BuzzCommand.Stop);
            Core.Modified = false;
            Core.ExecuteCommand(BuzzCommand.NewFile);
            Core.Modified = false;
            DevicePage.Write(DeviceDock.OnePageKey, false);
            StudioSelection.For(Core).Clear(null);
            Settle();
        }

        static MachineCore Master => Core.SongCore.MachinesList.First(m => m.DLL.Info.Type == MachineType.Master);

        static MachineCore AddGear(string gear, string name, float x = -0.2f, float y = 0.2f)
        {
            var song = Core.SongCore;
            song.CreateMachine(gear, null, name, null, null, null, -1, x, y);
            return song.MachinesList.Last(m => m.Name == name);
        }

        static void Connect(IMachine from, IMachine to, int dstChannel = 0)
        {
            Core.SongCore.ConnectMachines(from, to, new[] { 0 }, new[] { dstChannel }, 0x4000, 0x4000);
        }

        static void Disconnect(IMachine from, IMachine to)
        {
            var c = from.Outputs.FirstOrDefault(o => ReferenceEquals(o.Destination, to));
            if (c != null) Core.SongCore.DisconnectMachines(c);
        }

        static void ClickButton(Button b)
        {
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle();
        }

        static Window ShowDock(DeviceDock dock, double width = 1280, double height = 340)
        {
            var w = new Window { Width = width, Height = height, Content = dock };
            ToolTip.SetServiceEnabled(w, false);
            w.Show();
            Settle();
            return w;
        }

        // ------------------------------------------------------------------ 1. Order: 2 note inserts + instrument + 2 effects

        [AvaloniaTest]
        public void ChainOrderShowsTwoNoteInsertsThenInstrumentThenTwoEffects()
        {
            using var restore = Studio.AfterTest(ResetSongAndPrefs);
            ResetSongAndPrefs();

            var bass = ArrangementViewTests.Rig.Machine("Bass");
            Disconnect(bass, Master);
            var drive = AddGear("Neo Drive", "Drive", 0.0f, 0.2f);
            var comp = AddGear("Neo Comp", "Comp", 0.2f, 0.2f);
            Connect(bass, drive);
            Connect(drive, comp);
            Connect(comp, Master);

            var arp = AddGear("Neo Arp", "Arp", -0.6f, 0.2f);
            var chord = AddGear("Neo Chord", "Chord", -0.4f, 0.2f);
            Assert.That(Core.NoteWires.AddInsert(bass.Name, arp.Name), Is.Null);
            Assert.That(Core.NoteWires.AddInsert(bass.Name, chord.Name), Is.Null);

            var info = ChainModel.Of(Core, bass);
            Assert.That(info.Machines.Select(m => m.Name).ToArray(), Is.EqualTo(new[] { "Arp", "Chord", "Bass", "Drive", "Comp" }));
            Assert.That(info.NoteInsertCount, Is.EqualTo(2));
            Assert.That(info.Instrument, Is.SameAs(bass));

            // Selecting a note insert or an effect still shows the same track chain.
            Assert.That(ChainModel.Of(Core, arp).Machines.Select(m => m.Name).ToArray(), Is.EqualTo(new[] { "Arp", "Chord", "Bass", "Drive", "Comp" }));
            Assert.That(ChainModel.Of(Core, comp).Machines.Select(m => m.Name).ToArray(), Is.EqualTo(new[] { "Arp", "Chord", "Bass", "Drive", "Comp" }));
        }

        // ------------------------------------------------------------------ 2. Track in a group + Sends to return

        [AvaloniaTest]
        public void TrackInAGroupShowsOwnChainAndRoutingButtonsSelectGroupAndReturn()
        {
            using var restore = Studio.AfterTest(ResetSongAndPrefs);
            ResetSongAndPrefs();

            var kick = ArrangementViewTests.Rig.Machine("Kick");
            var snare = ArrangementViewTests.Rig.Machine("Snare");
            var bass = ArrangementViewTests.Rig.Machine("Bass"); // reaches Master directly so Drum Bus is a Group, not MasterChain
            Disconnect(kick, Master);
            Disconnect(snare, Master);

            var bus = AddGear("Neo Comp", "Drum Bus", 0.1f, 0.1f);
            var verb = AddGear("Neo Drive", "Verb", 0.1f, -0.3f);
            Connect(kick, bus);
            Connect(snare, bus);
            Connect(bus, Master);
            Connect(bus, verb);
            Connect(bass, verb);
            Connect(verb, Master);

            var kickInfo = ChainModel.Of(Core, kick);
            Assert.That(kickInfo.Machines.Select(m => m.Name).ToArray(), Is.EqualTo(new[] { "Kick" }));
            Assert.That(kickInfo.GoesToLabel, Is.EqualTo("Drum Bus"));
            Assert.That(kickInfo.GoesToMachine, Is.SameAs(bus));

            var busInfo = ChainModel.Of(Core, bus);
            Assert.That(busInfo.Machines.Select(m => m.Name).ToArray(), Is.EqualTo(new[] { "Drum Bus" }));
            Assert.That(busInfo.SendsTo.Select(s => s.Name).ToArray(), Is.EqualTo(new[] { "Verb" }));

            var dock = new DeviceDock(Core);
            var window = ShowDock(dock);
            try
            {
                StudioSelection.For(Core).SelectMachine(kick, this);
                Settle();
                var chain = dock.Chain;
                Assert.That(chain, Is.Not.Null);
                var groupBtn = chain!.RoutingButtons.Single(b => (string)b.Content == "Drum Bus");
                ClickButton(groupBtn);
                Assert.That(StudioSelection.For(Core).Machine, Is.SameAs(bus));
                Assert.That(dock.Chain!.Boxes.Select(b => b.Machine).ToArray(), Is.EqualTo(new IMachine[] { bus }));

                // From Drum Bus, click return button -> selects Verb.
                var sendBtn = dock.Chain!.RoutingButtons.Single(b => (string)b.Content == "Verb");
                ClickButton(sendBtn);
                Assert.That(StudioSelection.For(Core).Machine, Is.SameAs(verb));
                Assert.That(dock.Chain!.Boxes.Select(b => b.Machine).ToArray(), Is.EqualTo(new IMachine[] { verb }));
            }
            finally { window.Close(); Settle(); }
        }

        // ------------------------------------------------------------------ 3. Side chain adds no box

        [AvaloniaTest]
        public void SidechainWireAddsNoBoxAndDoesNotSplitTrack()
        {
            using var restore = Studio.AfterTest(ResetSongAndPrefs);
            ResetSongAndPrefs();

            var kick = ArrangementViewTests.Rig.Machine("Kick");
            var bass = ArrangementViewTests.Rig.Machine("Bass");
            Disconnect(bass, Master);
            var comp = AddGear("Neo Comp", "Comp", 0.2f, 0.2f);
            Connect(bass, comp, dstChannel: 0);
            Connect(comp, Master, dstChannel: 0);
            // Sidechain from Kick into Comp's second input (channel 1).
            Connect(kick, comp, dstChannel: 1);

            var bassInfo = ChainModel.Of(Core, bass);
            Assert.That(bassInfo.Machines.Select(m => m.Name).ToArray(), Is.EqualTo(new[] { "Bass", "Comp" }),
                "sidechain wire must not split Comp into a group or add Kick");
            var kickInfo = ChainModel.Of(Core, kick);
            Assert.That(kickInfo.Machines.Select(m => m.Name).ToArray(), Is.EqualTo(new[] { "Kick" }),
                "sidechain wire must not add Comp to Kick's chain");
            Assert.That(kickInfo.SendsTo, Is.Empty, "sidechain wire is not a send");
        }

        // ------------------------------------------------------------------ 4. On/off, fold, preset, editor, All Controls and Chain

        [AvaloniaTest]
        public void ClickingBoxButtonsTogglesPowerFoldPresetsEditorAllControlsAndChain()
        {
            using var restore = Studio.AfterTest(ResetSongAndPrefs);
            ResetSongAndPrefs();

            var bass = ArrangementViewTests.Rig.Machine("Bass");
            Disconnect(bass, Master);
            var comp = AddGear("Neo Comp", "Comp", 0.2f, 0.2f);
            Connect(bass, comp);
            Connect(comp, Master);

            var dock = new DeviceDock(Core);
            var window = ShowDock(dock);
            try
            {
                StudioSelection.For(Core).SelectMachine(bass, this);
                Settle();

                var chain = dock.Chain!;
                Assert.That(chain.Boxes.Count, Is.EqualTo(2));
                var bassBox = chain.Boxes[0];
                var compBox = chain.Boxes[1];

                // On/off: mute for instrument, bypass for effect, each one undo step.
                Assert.That(bass.IsMuted, Is.False);
                ClickButton(bassBox.PowerButton);
                Assert.That(bass.IsMuted, Is.True);
                Core.SongCore.ActionStack.Undo();
                Settle();
                Assert.That(bass.IsMuted, Is.False, "instrument mute undoes in one step");

                Assert.That(comp.IsBypassed, Is.False);
                ClickButton(compBox.PowerButton);
                Assert.That(comp.IsBypassed, Is.True);
                Core.SongCore.ActionStack.Undo();
                Settle();
                Assert.That(comp.IsBypassed, Is.False, "effect bypass undoes in one step");

                // Fold and unfold (width 40 folded, 288 expanded).
                Assert.That(compBox.Width, Is.InRange(300, 340));
                ClickButton(compBox.FoldButton);
                Assert.That(compBox.IsFolded, Is.True);
                Assert.That(compBox.Width, Is.EqualTo(ChainBox.FoldedWidth));
                ClickButton(compBox.UnfoldButton);
                Assert.That(compBox.IsFolded, Is.False);
                Assert.That(compBox.Width, Is.InRange(300, 340));

                // Presets button opens the same ContextMenu as DevicePage.PresetsButton.
                ClickButton(bassBox.PresetsButton);
                Assert.That(bassBox.LastPresetsMenu, Is.Not.Null);
                bassBox.LastPresetsMenu!.Close();
                Settle();

                // Editor button (visible when HasEditor) opens the standalone editor window.
                Assert.That(DevicePage.HasEditor(bass), Is.True);
                Assert.That(bassBox.EditorButton.IsVisible, Is.True);
                ClickButton(bassBox.EditorButton);
                Assert.That(StudioMachineUiHost.GuiWindowOf(bass), Is.Not.Null);
                Core.UiHost.CloseWindows(bass);
                Settle();

                // All Controls opens DevicePage; Chain button goes back.
                ClickButton(compBox.AllControlsButton);
                Assert.That(dock.Page, Is.Not.Null);
                Assert.That(dock.Page!.Machine, Is.SameAs(comp));
                Assert.That(dock.Chain, Is.Null);
                Assert.That(dock.Page.ChainButton.IsVisible, Is.True);
                Assert.That(ToolTip.GetTip(dock.Page.ChainButton), Is.EqualTo("Show every device of this track"));

                ClickButton(dock.Page.ChainButton);
                Assert.That(dock.Page, Is.Null);
                Assert.That(dock.Chain, Is.Not.Null);
                Assert.That(dock.Chain!.Boxes.Count, Is.EqualTo(2));

                // Ctrl/Cmd+F with chain in front opens full page with search focused.
                window.KeyPress(Key.F, CommandMod, PhysicalKey.F, null);
                Settle();
                Assert.That(dock.Page, Is.Not.Null);
                Assert.That(dock.Page!.Parameters.Search.IsFocused, Is.True);

                // Back to chain; Enter on focused title opens full page.
                ClickButton(dock.Page.ChainButton);
                var titleHost = dock.Chain!.Boxes[0].TitleHost;
                titleHost.Focus();
                Settle();
                titleHost.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
                Settle();
                Assert.That(dock.Page, Is.Not.Null);
                Assert.That(dock.Page!.Machine, Is.SameAs(bass));

                // Back to chain; Fold All / Unfold All toggles every box.
                ClickButton(dock.Page.ChainButton);
                ClickButton(dock.Chain!.FoldAllButton);
                Assert.That(dock.Chain.Boxes.All(b => b.IsFolded), Is.True);
                Assert.That(dock.Chain.FoldAllButton.Content, Is.EqualTo("Unfold All"));
                ClickButton(dock.Chain.FoldAllButton);
                Assert.That(dock.Chain.Boxes.All(b => !b.IsFolded), Is.True);
                Assert.That(dock.Chain.FoldAllButton.Content, Is.EqualTo("Fold All"));
            }
            finally
            {
                Core.UiHost.CloseWindows(bass);
                window.Close();
                Settle();
            }
        }

        // ------------------------------------------------------------------ 5. "+" in the middle and at the end, undo in one step

        [AvaloniaTest]
        public void PlusInsertsAudioEffectInMiddleAndAtEndWithSingleUndoStep()
        {
            using var restore = Studio.AfterTest(ResetSongAndPrefs);
            ResetSongAndPrefs();

            var bass = ArrangementViewTests.Rig.Machine("Bass");
            Disconnect(bass, Master);
            var comp = AddGear("Neo Comp", "Comp", 0.2f, 0.2f);
            Connect(bass, comp);
            Connect(comp, Master);

            var dock = new DeviceDock(Core);
            var window = ShowDock(dock);
            try
            {
                StudioSelection.For(Core).SelectMachine(bass, this);
                Settle();

                var chain = dock.Chain!;
                // Slots: 0 (note before Bass), 1 (audio between Bass and Comp), 2 (audio after Comp)
                Assert.That(chain.AddButtons.Count, Is.EqualTo(3));

                // Insert in the middle (slot 1): Neo Drive between Bass and Comp.
                ClickButton(chain.AddButtons[1]);
                var flyout = chain.ActiveAddFlyout!;
                Assert.That(flyout.SearchBox.IsFocused, Is.True, "search field is focused when flyout opens");
                flyout.SearchBox.Text = "neo drive";
                Settle();
                Assert.That(flyout.ItemsList.ItemCount, Is.GreaterThanOrEqualTo(1));
                flyout.SearchBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
                Settle();

                var midNames = ChainModel.Of(Core, bass).Machines.Select(m => m.Name).ToArray();
                Assert.That(midNames.Length, Is.EqualTo(3));
                Assert.That(midNames[0], Is.EqualTo("Bass"));
                Assert.That(midNames[1], Does.Contain("Drive"));
                Assert.That(midNames[2], Is.EqualTo("Comp"));
                Assert.That(StudioSelection.For(Core).Machine!.Name, Is.EqualTo(midNames[1]), "new machine is selected");

                // Single undo removes the middle effect and restores Bass -> Comp.
                Core.SongCore.ActionStack.Undo();
                Settle();
                Assert.That(ChainModel.Of(Core, bass).Machines.Select(m => m.Name).ToArray(), Is.EqualTo(new[] { "Bass", "Comp" }));

                // Insert at the end (slot 2): Neo Limiter after Comp.
                StudioSelection.For(Core).SelectMachine(bass, this);
                Settle();
                ClickButton(dock.Chain!.AddButtons[^1]);
                var endFlyout = dock.Chain!.ActiveAddFlyout!;
                endFlyout.SearchBox.Text = "neo limiter";
                Settle();
                endFlyout.SearchBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
                Settle();

                var endNames = ChainModel.Of(Core, bass).Machines.Select(m => m.Name).ToArray();
                Assert.That(endNames.Length, Is.EqualTo(3));
                Assert.That(endNames[0], Is.EqualTo("Bass"));
                Assert.That(endNames[1], Is.EqualTo("Comp"));
                Assert.That(endNames[2], Does.Contain("Limiter"));
                Assert.That(StudioSelection.For(Core).Machine!.Name, Is.EqualTo(endNames[2]));

                // Single undo removes the end effect.
                Core.SongCore.ActionStack.Undo();
                Settle();
                Assert.That(ChainModel.Of(Core, bass).Machines.Select(m => m.Name).ToArray(), Is.EqualTo(new[] { "Bass", "Comp" }));
            }
            finally { window.Close(); Settle(); }
        }

        // ------------------------------------------------------------------ 6. "+" before the instrument adds a note insert

        [AvaloniaTest]
        public void PlusBeforeInstrumentAddsNoteInsertAndUndoesInOneStep()
        {
            using var restore = Studio.AfterTest(ResetSongAndPrefs);
            ResetSongAndPrefs();

            var bass = ArrangementViewTests.Rig.Machine("Bass");
            var dock = new DeviceDock(Core);
            var window = ShowDock(dock);
            try
            {
                StudioSelection.For(Core).SelectMachine(bass, this);
                Settle();

                var chain = dock.Chain!;
                // Slot 0 is before Bass (NoteEffect).
                ClickButton(chain.AddButtons[0]);
                var flyout = chain.ActiveAddFlyout!;
                flyout.SearchBox.Text = "neo arp";
                Settle();
                Assert.That(flyout.ItemsList.ItemCount, Is.GreaterThanOrEqualTo(1));
                flyout.SearchBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
                Settle();

                var info = ChainModel.Of(Core, bass);
                Assert.That(info.NoteInsertCount, Is.EqualTo(1));
                Assert.That(info.Machines[0].DLL.Name, Is.EqualTo("Neo Arp"));
                Assert.That(info.Machines[1], Is.SameAs(bass));
                Assert.That(StudioSelection.For(Core).Machine, Is.SameAs(info.Machines[0]));

                Core.SongCore.ActionStack.Undo();
                Settle();
                Assert.That(ChainModel.Of(Core, bass).NoteInsertCount, Is.EqualTo(0));
            }
            finally { window.Close(); Settle(); }
        }

        // ------------------------------------------------------------------ 7. Selection follows a click without rebuilding

        [AvaloniaTest]
        public void ClickingBoxSelectsItsMachineWithoutRebuildingTheChain()
        {
            using var restore = Studio.AfterTest(ResetSongAndPrefs);
            ResetSongAndPrefs();

            var bass = ArrangementViewTests.Rig.Machine("Bass");
            Disconnect(bass, Master);
            var comp = AddGear("Neo Comp", "Comp", 0.2f, 0.2f);
            Connect(bass, comp);
            Connect(comp, Master);

            var dock = new DeviceDock(Core);
            var window = ShowDock(dock);
            try
            {
                StudioSelection.For(Core).SelectMachine(bass, this);
                Settle();

                var chain = dock.Chain!;
                int rebuildsBefore = chain.RebuildCount;
                Assert.That(chain.Boxes[0].IsSelected, Is.True);
                Assert.That(chain.Boxes[0].BorderBrush, Is.SameAs(StudioTokens.AccentBrush));
                Assert.That(chain.Boxes[1].IsSelected, Is.False);

                // Click on Comp's box.
                var pt = chain.Boxes[1].TranslatePoint(new Point(20, 80), window)!.Value;
                window.MouseMove(pt);
                window.MouseDown(pt, MouseButton.Left);
                window.MouseUp(pt, MouseButton.Left);
                Settle();

                Assert.That(StudioSelection.For(Core).Machine, Is.SameAs(comp));
                Assert.That(chain.Boxes[1].IsSelected, Is.True);
                Assert.That(chain.Boxes[1].BorderBrush, Is.SameAs(StudioTokens.AccentBrush));
                Assert.That(chain.Boxes[0].IsSelected, Is.False);
                Assert.That(chain.RebuildCount, Is.EqualTo(rebuildsBefore), "moving selection within the same chain does not rebuild");
            }
            finally { window.Close(); Settle(); }
        }

        // ------------------------------------------------------------------ 8. Choice of view survives a new dock

        [AvaloniaTest]
        public void ChoiceOfOnePageOrChainSurvivesANewDock()
        {
            using var restore = Studio.AfterTest(ResetSongAndPrefs);
            ResetSongAndPrefs();

            var bass = ArrangementViewTests.Rig.Machine("Bass");
            var dock1 = new DeviceDock(Core);
            var w1 = ShowDock(dock1);
            try
            {
                StudioSelection.For(Core).SelectMachine(bass, this);
                Settle();
                Assert.That(dock1.Chain, Is.Not.Null);
                ClickButton(dock1.Chain!.Boxes[0].AllControlsButton);
                Assert.That(dock1.Page, Is.Not.Null);
                Assert.That(DevicePage.Read(DeviceDock.OnePageKey, false), Is.True);
            }
            finally { w1.Close(); Settle(); }

            // A brand-new DeviceDock remembers DeviceOnePage = true.
            var dock2 = new DeviceDock(Core);
            var w2 = ShowDock(dock2);
            try
            {
                Assert.That(dock2.Page, Is.Not.Null);
                Assert.That(dock2.Page!.Machine, Is.SameAs(bass));
                ClickButton(dock2.Page.ChainButton);
                Assert.That(dock2.Chain, Is.Not.Null);
                Assert.That(DevicePage.Read(DeviceDock.OnePageKey, true), Is.False);
            }
            finally { w2.Close(); Settle(); }
        }

        // ------------------------------------------------------------------ 9. Performance: 12 boxes built in under 150 ms (warm)

        [AvaloniaTest]
        public void TwelveBoxesBuildInUnder150MsWhenWarm()
        {
            using var restore = Studio.AfterTest(ResetSongAndPrefs);
            ResetSongAndPrefs();

            var bass = ArrangementViewTests.Rig.Machine("Bass");
            Disconnect(bass, Master);
            IMachine prev = bass;
            for (int i = 1; i <= 11; i++)
            {
                var fx = AddGear(i % 2 == 0 ? "Neo Comp" : "Neo Drive", $"FX{i}", -0.4f + i * 0.08f, 0.2f);
                Connect(prev, fx);
                prev = fx;
            }
            Connect(prev, Master);

            // Warm build once first.
            var warm = new ChainView(Core);
            warm.Show(bass);
            Assert.That(warm.Boxes.Count, Is.EqualTo(12));

            var sw = Stopwatch.StartNew();
            var timed = new ChainView(Core);
            timed.Show(bass);
            sw.Stop();

            Assert.That(timed.Boxes.Count, Is.EqualTo(12));
            Assert.That(sw.ElapsedMilliseconds, Is.LessThan(150), $"12 boxes took {sw.ElapsedMilliseconds} ms");
        }

        // ------------------------------------------------------------------ 10. No running timer while hidden

        [AvaloniaTest]
        public void PollTimerStopsWhileHiddenAndResumesWhenVisible()
        {
            using var restore = Studio.AfterTest(ResetSongAndPrefs);
            ResetSongAndPrefs();

            var bass = ArrangementViewTests.Rig.Machine("Bass");
            var dock = new DeviceDock(Core) { IsVisible = false };
            var host = new Border { Child = dock };
            var window = new Window { Width = 1000, Height = 340, Content = host };
            ToolTip.SetServiceEnabled(window, false);
            window.Show();
            Settle();
            try
            {
                StudioSelection.For(Core).SelectMachine(bass, this);
                Settle();
                Assert.That(dock.Chain, Is.Null, "deferred while hidden");

                dock.IsVisible = true;
                Settle();
                var chain = dock.Chain!;
                Assert.That(chain.IsPolling, Is.True, "polls while visible");

                host.IsVisible = false;
                Settle();
                Assert.That(chain.IsPolling, Is.False, "stops when ancestor is hidden");

                host.IsVisible = true;
                Settle();
                Assert.That(chain.IsPolling, Is.True, "resumes when visible again");
            }
            finally { window.Close(); Settle(); }
        }

        // ------------------------------------------------------------------ 11. Every button has an automation name and a tooltip

        [AvaloniaTest]
        public void EveryButtonInChainAndDevicePageHasAutomationNameAndTooltip()
        {
            using var restore = Studio.AfterTest(ResetSongAndPrefs);
            ResetSongAndPrefs();

            var bass = ArrangementViewTests.Rig.Machine("Bass");
            Disconnect(bass, Master);
            var comp = AddGear("Neo Comp", "Comp", 0.2f, 0.2f);
            Connect(bass, comp);
            Connect(comp, Master);

            var dock = new DeviceDock(Core);
            var window = ShowDock(dock);
            try
            {
                StudioSelection.For(Core).SelectMachine(bass, this);
                Settle();

                var chainButtons = dock.Chain!.GetVisualDescendants().OfType<Button>().Where(b => b is not RepeatButton).ToList();      // a scroll bar's own arrows have no tooltip anywhere
                Assert.That(chainButtons, Is.Not.Empty);
                foreach (var b in chainButtons)
                {
                    string name = AutomationProperties.GetName(b);
                    object tip = ToolTip.GetTip(b);
                    Assert.That(string.IsNullOrWhiteSpace(name), Is.False, $"Button '{b.Content}' missing AutomationProperties.Name");
                    Assert.That(tip, Is.Not.Null, $"Button '{b.Content}' ({name}) missing ToolTip");
                }

                // Also check the Chain button on DevicePage.
                ClickButton(dock.Chain.Boxes[0].AllControlsButton);
                var chainBtn = dock.Page!.ChainButton;
                Assert.That(AutomationProperties.GetName(chainBtn), Is.EqualTo("Chain"));
                Assert.That(ToolTip.GetTip(chainBtn), Is.EqualTo("Show every device of this track"));
            }
            finally { window.Close(); Settle(); }
        }
    }
}
