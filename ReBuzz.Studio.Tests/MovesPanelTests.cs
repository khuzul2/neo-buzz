// Fork (#374): tests for MovesPanel ("Ask the knob"): right-click, Menu key and Shift+F10 on a device control;
// each Add button from nothing to a working link with single-step undo; editing and removing every kind of row;
// More Commands keeping every old ForParam item; transport/mixer behavior; names & tooltips; light dismiss stops listening.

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
using Avalonia.Threading;
using Avalonia.VisualTree;
using BuzzGUI.Interfaces;
using NUnit.Framework;
using ReBuzz.Agent;
using ReBuzz.Core;
using ReBuzz.Midi;
using ReBuzz.Midi.Mapping;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Views;
using ReBuzz.Studio.Views.Device;
using ReBuzz.Studio.Views.Midi;
using static ReBuzz.Studio.Tests.MachineViewTests;

namespace ReBuzz.Studio.Tests
{
    public class MovesPanelTests
    {
        static readonly MidiDevice Pads = new MidiDevice(1, "Pads");

        static ReBuzzCore Core => Studio.Host.Core;
        static MidiMapping Mapping => Core.MidiMapping;
        static int Steps => Core.SongCore.ActionStack.Steps.Count(s => s.Id <= Core.SongCore.ActionStack.CurrentStepId);
        static int CC(int channel, int number, int value) => 0xB0 | channel | (number << 8) | (value << 16);

        sealed class Stage : IDisposable
        {
            public MainWindow Window;
            public MachineCore Filter;
            public List<ParameterCore> Params;

            public Stage()
            {
                (Window, _) = OpenEmpty();
                var song = Core.SongCore;
                song.CreateMachine("Neo Filter", null, "Filter", null, null, null, -1, -0.3f, -0.2f);
                Filter = song.MachinesList.Last(m => m.Name == "Filter");
                song.ConnectMachines(Filter, song.MachinesList.First(m => m.DLL.Info.Type == MachineType.Master), new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                Params = Filter.ParameterGroupsList[1].ParametersList.Cast<ParameterCore>()
                    .Where(p => p.Type != ParameterType.Note && p.MaxValue - p.MinValue >= 100 && p.MaxValue < 0xFFFE).ToList();
                Reset();
                StudioSelection.For(Core).SelectMachine(Filter, Window);
                ((DeviceDock)Window.Detail.DevicePage).OnePage = true;
                Window.ShowDevice();
                Settle();
                Window.UpdateLayout();
                Settle();
            }

            public MapLayer Layer => Window.MapLayer;

            public DeviceCell FirstCell =>
                MidiMappingUiTests.DeviceViewOf(Window)!.Cards.GetVisualDescendants().OfType<DeviceCell>()
                    .First(c => c.Param.Parameter != null && c.Param.Parameter.Name == "Cutoff");

            public void Dispose()
            {
                Layer?.Close();
                Layer?.Mode.Exit();
                Reset();
                DevicePage.Write(DeviceDock.OnePageKey, false);
                Close(Window);
            }
        }

        static void Reset()
        {
            Mapping.CancelListening();
            Mapping.Edit((c, s) => { c.Global.Clear(); c.Groups.Clear(); c.NoKeys.Clear(); s.Tracks.Clear(); s.Global = null; });
        }

        static void Send(MidiDevice d, int data)
        {
            Core.SendMIDIInput(d, data);
            Dispatcher.UIThread.RunJobs();
        }

        static Point Center(Visual v, Visual to) => v.TranslatePoint(new Point(v.Bounds.Width / 2, v.Bounds.Height / 2), to)!.Value;

        [AvaloniaTest]
        public void RightClickMenuKeyAndShiftF10OpenMovesPanelOnDeviceControl()
        {
            using var st = new Stage();
            var cell = st.FirstCell;

            // 1. Real pointer right-click opens MovesPanel.
            var pt = Center(cell.Face, st.Window);
            st.Window.MouseDown(pt, MouseButton.Right);
            st.Window.MouseUp(pt, MouseButton.Right);
            Settle();
            Assert.That(st.Layer.Panel, Is.Not.Null, "right-click opens MovesPanel");
            Assert.That(st.Layer.Panel!.IsOpen, Is.True);
            Assert.That(st.Layer.Panel.TitleText, Does.Contain("Filter").And.Contain("Cutoff"));
            st.Layer.Close();
            Settle();
            Assert.That(st.Layer.Panel, Is.Null);

            // 2. Menu key (Key.Apps) on focused device control opens MovesPanel.
            cell.Focus();
            Settle();
            cell.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Apps });
            Settle();
            Assert.That(st.Layer.Panel, Is.Not.Null, "Menu key opens MovesPanel");
            st.Layer.Close();
            Settle();

            // 3. Shift+F10 on focused device control opens MovesPanel.
            cell.Focus();
            Settle();
            cell.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F10, KeyModifiers = KeyModifiers.Shift });
            Settle();
            Assert.That(st.Layer.Panel, Is.Not.Null, "Shift+F10 opens MovesPanel");
            st.Layer.Close();
            Settle();
        }

        [AvaloniaTest]
        public void AddControllerModulatorsAndAutomationFromNothingWithSingleStepUndo()
        {
            using var st = new Stage();
            var cell = st.FirstCell;
            var pt = Center(cell.Face, st.Window);
            st.Window.MouseDown(pt, MouseButton.Right);
            st.Window.MouseUp(pt, MouseButton.Right);
            Settle();
            var panel = st.Layer.Panel!;
            Assert.That(panel.EmptyText, Is.Not.Null, "nothing moves it yet");

            // 1. Add Controller: listens at once, maps on MIDI CC, edits range/invert/takeover, removes.
            panel.GlobalScope.IsChecked = true;
            panel.ControllerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle();
            Assert.That(Mapping.IsListening, Is.True);
            Assert.That(panel.ListenText, Is.EqualTo("Move a knob or press a key on your controller"));
            Send(Pads, CC(0, 42, 80));
            Settle();
            Assert.That(panel.ControllerRows, Has.Count.EqualTo(1));
            var cRow = panel.ControllerRows[0];
            Assert.That(cRow.Badge.Text, Does.Contain("CC 42").And.Contain("Pads"));
            cRow.Low.Value = 15m;
            cRow.High.Value = 85m;
            cRow.OptionsButton.IsChecked = true;
            cRow.InvertBox.IsChecked = true;
            cRow.TakeoverBox.SelectedIndex = 1;
            Settle();
            var info = Mapping.InfoOf(MidiMapping.TargetOf(cell.Param.Parameter, cell.Param.Track));
            Assert.That(info!.Range, Does.StartWith("15"));
            Assert.That(info.Invert, Is.True);
            Assert.That(info.Takeover, Is.EqualTo(Takeover.Jump));

            // 2. Add New LFO: creates modulator near target and wires it in ONE undo step.
            int machinesBefore = Core.SongCore.MachinesList.Count;
            int stepsBefore = Steps;
            var lfoMenu = panel.BuildModulatorMenu("LFO", "Neo LFO");
            var newLfoItem = lfoMenu.Items.OfType<MenuItem>().Single(i => (string)i.Header! == "New LFO");
            newLfoItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Settle();
            Assert.That(Steps - stepsBefore, Is.EqualTo(1), "New LFO + link is ONE undo step");
            Assert.That(Core.SongCore.MachinesList.Count, Is.EqualTo(machinesBefore + 1));
            Assert.That(panel.ModulatorRows, Has.Count.EqualTo(1));
            Assert.That(panel.ValueText, Does.Contain("moving between"), "head shows modulation range");

            // Existing LFO is marked in the LFO menu now.
            var lfoMenu2 = panel.BuildModulatorMenu("LFO", "Neo LFO");
            var usedItem = lfoMenu2.Items.OfType<MenuItem>().First(i => (string)i.Header! != "New LFO");
            Assert.That(usedItem.IsChecked, Is.True, "already-used modulator is marked");

            // Edit modulator depth and polarity, then remove.
            var mRow = panel.ModulatorRows[0];
            mRow.Depth.Value = -40m;
            Settle();
            Assert.That(mRow.Link.Modulator!.Targets[0].Depth, Is.EqualTo(-40));
            bool wasBi = mRow.Link.Modulator.Targets[0].Bipolar;
            mRow.Polarity.IsChecked = !wasBi;
            Settle();
            Assert.That(mRow.Link.Modulator.Targets[0].Bipolar, Is.EqualTo(!wasBi));

            // Undo depth, polarity, and then New LFO creation+link in one step.
            Core.SongCore.ActionStack.Undo(); // polarity
            Core.SongCore.ActionStack.Undo(); // depth
            Core.SongCore.ActionStack.Undo(); // New LFO + link
            Settle();
            panel.Refresh();
            Assert.That(Core.SongCore.MachinesList.Count, Is.EqualTo(machinesBefore), "one undo removes the created LFO and link");
            Assert.That(panel.ModulatorRows, Is.Empty);

            // 3. Add New Envelope and New Macro in one undo step each.
            foreach (var (kind, dll) in new[] { ("Envelope", "Neo Envelope"), ("Macro", "Neo Macro") })
            {
                int sb = Steps;
                var menu = panel.BuildModulatorMenu(kind, dll);
                menu.Items.OfType<MenuItem>().Single(i => (string)i.Header! == "New " + kind).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Settle();
                Assert.That(Steps - sb, Is.EqualTo(1), $"New {kind} + link is one undo step");
                Assert.That(panel.ModulatorRows.Any(r => r.Link.Modulator!.Kind == kind), Is.True);
            }

            // 4. Add Automation: creates lane and shows Automation row.
            panel.AutomationButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle();
            Assert.That(DeviceMenus.HasLane(st.Filter, cell.Param), Is.True);
            Assert.That(panel.AutomationRowButton, Is.Not.Null);
            Assert.That(panel.AutomationRowButton!.Content, Is.EqualTo("Automation in the Arrangement"));

            // 5. Remove controller and modulator rows.
            cRow.RemoveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle();
            Assert.That(panel.ControllerRows, Is.Empty);
            while (panel.ModulatorRows.Count > 0)
            {
                panel.ModulatorRows[0].RemoveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Settle();
            }
            Assert.That(panel.ModulatorRows, Is.Empty);
        }

        [AvaloniaTest]
        public void MoreCommandsHasEveryOldForParamItemAndLightDismissStopsListening()
        {
            using var st = new Stage();
            var cell = st.FirstCell;
            var expected = DeviceMenus.ForParam(st.Filter, cell.Param, cell.BeginType, null)
                .Items.OfType<MenuItem>().Select(i => i.Header?.ToString()).ToList();

            var panel = st.Layer.OpenMoves(st.Filter, cell.Param, cell.BeginType, null, cell);
            Settle();
            panel.MoreButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle();
            var actual = panel.LastMoreMenu!.Items.OfType<MenuItem>().Select(i => i.Header?.ToString()).ToList();
            Assert.That(actual, Is.EqualTo(expected), "More Commands contains every old ForParam item");
            panel.LastMoreMenu.Close();

            // Start listening, then light-dismiss / hide: stops listening.
            panel.GlobalScope.IsChecked = true;
            panel.ControllerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle();
            Assert.That(Mapping.IsListening, Is.True);
            panel.Host.IsOpen = false;
            Settle();
            Assert.That(Mapping.IsListening, Is.False, "light dismiss stops listening");
            Assert.That(st.Layer.Panel, Is.Null);
        }

        [AvaloniaTest]
        public void TransportControlShowsControllerPartOnlyAndEveryPanelControlHasNameAndTooltip()
        {
            using var st = new Stage();
            var play = st.Window.Transport.PlayButton;
            st.Layer.Rescan();
            var pt = Center(play, st.Window);
            st.Window.MouseDown(pt, MouseButton.Right);
            st.Window.MouseUp(pt, MouseButton.Right);
            Settle();
            Assert.That(st.Layer.Panel, Is.Not.Null, "right-click on Play opens MovesPanel");
            var transportPanel = st.Layer.Panel!;
            Assert.That(transportPanel.LfoButton.Parent, Is.Null, "transport command has no LFO button");
            Assert.That(transportPanel.AutomationButton.Parent, Is.Null, "transport command has no Automation button");
            Assert.That(transportPanel.ControllerButton.IsEffectivelyVisible, Is.True, "transport command has Controller button");
            st.Layer.Close();
            Settle();

            // Record keeps its own right-click menu with "What Moves This…".
            var recMenu = st.Window.Transport.RecordButton.ContextMenu!;
            var recHeaders = recMenu.Items.OfType<MenuItem>().Select(i => i.Header?.ToString()).ToList();
            Assert.That(recHeaders, Does.Contain("What Moves This…"));

            // Check AutomationProperties.Name and ToolTip on every interactive control of MovesPanel.
            var cell = st.FirstCell;
            Mapping.MapControl(new MapSource("Pads", MapKind.ControlChange, 0, 12), KnobEncoding.Absolute, MidiMapping.TargetOf(cell.Param.Parameter, cell.Param.Track), MapScope.Global);
            var panel = st.Layer.OpenMoves(st.Filter, cell.Param, cell.BeginType, null, cell);
            Settle();
            var problems = new List<string>();
            foreach (var c in panel.Host.Child!.GetVisualDescendants().OfType<Avalonia.Controls.Control>()
                .Where(c => c.IsEffectivelyVisible && !c.GetVisualAncestors().Any(a => a is StudioNumberField || a is ComboBox) && c is not RepeatButton
                    && (c is Button || c is ToggleButton || c is CheckBox || c is RadioButton || c is ComboBox || c is StudioNumberField || c is TextBox)))
            {
                if (string.IsNullOrWhiteSpace(AutomationProperties.GetName(c))) problems.Add($"{c.GetType().Name} missing AutomationProperties.Name");
                if (ToolTip.GetTip(c) == null) problems.Add($"{c.GetType().Name} ({AutomationProperties.GetName(c)}) missing ToolTip");
            }
            Assert.That(problems, Is.Empty, string.Join("; ", problems));
            st.Layer.Close();
        }
    }
}
