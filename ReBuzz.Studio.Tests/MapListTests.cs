// Fork (#374): tests for MapList ("Everything Mapped") in Map mode: shows global, track-page, legacy bindings and
// modulations; filters by MIDI/Modulation and search; edits and removes every kind of link with undo; map by clicking
// a modulator; view.midibindings and view.modulation commands + MatrixHook; narrow window overlay; names and tooltips.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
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
using ReBuzz.Studio.Views.Midi;
using static ReBuzz.Studio.Tests.MachineViewTests;

namespace ReBuzz.Studio.Tests
{
    public class MapListTests
    {
        static ReBuzzCore Core => Studio.Host.Core;
        static MidiMapping Mapping => Core.MidiMapping;
        static int Steps => Core.SongCore.ActionStack.Steps.Count(s => s.Id <= Core.SongCore.ActionStack.CurrentStepId);

        sealed class Stage : IDisposable
        {
            public MainWindow Window;
            public MachineCore Lead, Filter, Lfo;
            public IModulator Mod;
            public IParameter Cutoff, Resonance;

            public Stage()
            {
                (Window, _) = OpenEmpty();
                var song = Core.SongCore;
                song.CreateMachine("Neo Poly", null, "Lead", null, null, null, -1, -0.5f, -0.2f);
                song.CreateMachine("Neo Filter", null, "Filter", null, null, null, -1, -0.1f, -0.2f);
                song.CreateMachine("Neo LFO", null, "LFO 1", null, null, null, -1, -0.5f, 0.2f);
                Lead = song.MachinesList.Last(m => m.Name == "Lead");
                Filter = song.MachinesList.Last(m => m.Name == "Filter");
                Lfo = song.MachinesList.Last(m => m.Name == "LFO 1");
                var master = song.MachinesList.First(m => m.DLL.Info.Type == MachineType.Master);
                song.ConnectMachines(Lead, Filter, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                song.ConnectMachines(Filter, master, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                Mod = ModulationBoard.Of(Lfo)!;
                Cutoff = Filter.ParameterGroupsList[1].Parameters.First(p => p.Name == "Cutoff");
                Resonance = Filter.ParameterGroupsList[1].Parameters.First(p => p.Name == "Resonance");
                Reset();
                StudioSelection.For(Core).SelectMachine(Lead, Window);
                Settle();
            }

            public MapList List => Window.MapList!;

            public void Dispose()
            {
                Window.MapLayer?.Mode.Exit();
                Reset();
                Close(Window);
            }
        }

        static void Reset()
        {
            Mapping.CancelListening();
            Mapping.Edit((c, s) => { c.Global.Clear(); c.Groups.Clear(); c.NoKeys.Clear(); s.Tracks.Clear(); s.Global = null; });
        }

        [AvaloniaTest]
        public void ShowsFiltersSearchesEditsAndRemovesEveryKindOfLink()
        {
            using var st = new Stage();
            var leadParam = st.Lead.ParameterGroupsList[1].Parameters.First(p => p.Type != ParameterType.Note && p.MaxValue - p.MinValue >= 100);

            // Global MIDI map
            Mapping.MapControl(new MapSource("Pads", MapKind.ControlChange, 0, 21), KnobEncoding.Absolute, MidiMapping.TargetOf(st.Cutoff, 0), MapScope.Global);
            // Track page slot
            Mapping.SetSlot("track:Lead", 0, 2, MidiMapping.TargetOf(leadParam, 0), new MapDrive());
            // Legacy per-parameter binding
            new MidiBackend(Core).Bind("Filter", st.Resonance.Name, 0, 4, 71);
            // Modulator link
            ModulationEdits.Add(Core, st.Mod, st.Filter, st.Cutoff, 0, 45);

            st.Window.ToggleMapMode();
            Settle();
            var list = st.List;
            Assert.That(list.IsVisible, Is.True);
            Assert.That(list.MidiChip.IsChecked, Is.True);
            Assert.That(list.ModulationChip.IsChecked, Is.True);
            Assert.That(list.Rows.Count, Is.GreaterThanOrEqualTo(4), "global, track slot, legacy, and modulation all listed");
            Assert.That(list.Rows.Any(r => r.Link.Source.Contains("Chan 4, Ctrl 71")), Is.True, "legacy binding shows channel and controller");
            Assert.That(list.Rows.Any(r => r.Link.Badge == "K3"), Is.True, "track page slot listed");
            Assert.That(list.Rows.Any(r => r.Link.Kind == MoveLinkKind.Modulator && r.Link.Source == "LFO 1"), Is.True, "modulation link listed");

            // Filter chips
            list.MidiChip.IsChecked = false;
            Settle();
            Assert.That(list.Rows.All(r => r.Link.Kind == MoveLinkKind.Modulator), Is.True, "Modulation only");
            list.MidiChip.IsChecked = true;
            list.ModulationChip.IsChecked = false;
            Settle();
            Assert.That(list.Rows.All(r => r.Link.Kind == MoveLinkKind.Controller), Is.True, "MIDI only");
            list.ModulationChip.IsChecked = true;
            Settle();

            // Search box
            list.SearchBox.Text = "Chan 4";
            Settle();
            Assert.That(list.Rows, Has.Count.EqualTo(1));
            list.SearchBox.Text = "LFO 1";
            Settle();
            Assert.That(list.Rows, Has.Count.EqualTo(1));
            list.SearchBox.Text = "";
            Settle();

            // Edit controller range in place
            var ctrlRow = list.Rows.First(r => r.Link.Source.Contains("CC 21"));
            ctrlRow.LowOrDepth!.Value = 20m;
            ctrlRow.High!.Value = 80m;
            Settle();
            Assert.That(Mapping.InfoOf(MidiMapping.TargetOf(st.Cutoff, 0))!.Range, Does.StartWith("20"));

            // Edit modulator depth in place
            var modRow = list.Rows.First(r => r.Link.Kind == MoveLinkKind.Modulator);
            modRow.LowOrDepth!.Value = -25m;
            Settle();
            Assert.That(st.Mod.Targets[0].Depth, Is.EqualTo(-25));

            // Remove each kind of row in one undo step
            int before = Steps;
            modRow.RemoveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle();
            Assert.That(st.Mod.Targets, Is.Empty);
            Assert.That(Steps - before, Is.EqualTo(1));
            Core.SongCore.ActionStack.Undo();
            list.Refresh();
            Assert.That(st.Mod.Targets, Has.Count.EqualTo(1), "undo restores modulation");

            var legacyRow = list.Rows.First(r => r.Link.LegacyBinding != null);
            before = Steps;
            legacyRow.RemoveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle();
            Assert.That(st.Resonance.GetMIDIBinding(0).Item1, Is.EqualTo(-1));
            Assert.That(Steps - before, Is.EqualTo(1));
            Core.SongCore.ActionStack.Undo();
            list.Refresh();
            Assert.That(st.Resonance.GetMIDIBinding(0).Item1, Is.EqualTo(3), "undo restores legacy binding");
        }

        [AvaloniaTest]
        public void ClickingModulatorWithArmedControlLinksItAndWithoutArmedSelectsIt()
        {
            using var st = new Stage();
            st.Window.ToggleMapMode();
            Settle();
            var list = st.List;
            Assert.That(st.Window.MapLayer.BannerMessage, Does.Contain("Click an outlined control, then move a knob on your controller or click a modulator"));

            // With no control armed, clicking a modulator selects it.
            var lfoBtn = list.ModulatorButtons.Single(b => (string)b.Content! == "LFO 1");
            lfoBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle();
            Assert.That(StudioSelection.For(Core).Machine, Is.SameAs(st.Lfo), "with none armed, click selects modulator");

            // With a control armed, clicking a modulator links it in 1 undo step.
            var target = MidiMapping.TargetOf(st.Cutoff, 0);
            st.Window.MapLayer.Mode.Arm(target, out _);
            Settle();
            int before = Steps;
            lfoBtn = list.ModulatorButtons.Single(b => (string)b.Content! == "LFO 1");
            lfoBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle();
            Assert.That(Steps - before, Is.EqualTo(1), "modulator click links in one undo step");
            Assert.That(st.Mod.Targets, Has.Count.EqualTo(1));
            Assert.That(st.Mod.Targets[0].Param, Is.EqualTo("Cutoff"));
            Assert.That(st.Window.MapLayer.Mode.Armed, Is.Null, "disarms after linking");
        }

        [AvaloniaTest]
        public void BothCommandsAndMatrixHookOpenListFilteredAndClearAllIsOneUndoStep()
        {
            using var st = new Stage();
            Mapping.MapControl(new MapSource("Pads", MapKind.ControlChange, 0, 22), KnobEncoding.Absolute, MidiMapping.TargetOf(st.Cutoff, 0), MapScope.Global);
            ModulationEdits.Add(Core, st.Mod, st.Filter, st.Resonance, 0, 50);

            // view.midibindings
            st.Window.OpenMapList(midi: true, modulation: false);
            Settle();
            Assert.That(st.Window.MapLayer.Mode.Active, Is.True);
            Assert.That(st.List.MidiChip.IsChecked, Is.True);
            Assert.That(st.List.ModulationChip.IsChecked, Is.False);

            // view.modulation
            st.Window.OpenMapList(midi: false, modulation: true);
            Settle();
            Assert.That(st.List.MidiChip.IsChecked, Is.False);
            Assert.That(st.List.ModulationChip.IsChecked, Is.True);

            // ModulationBoard.MatrixHook
            st.Window.MapLayer.Mode.Exit();
            Settle();
            Views.Modulation.ModulationDrop.Install();
            ModulationBoard.MatrixHook!(st.Mod);
            Settle();
            Assert.That(st.Window.MapLayer.Mode.Active, Is.True);
            Assert.That(st.List.ModulationChip.IsChecked, Is.True);
            Assert.That(st.List.MidiChip.IsChecked, Is.False);
            Assert.That(st.List.AddByNameToggle.IsChecked, Is.True, "MatrixHook expands Add by Name");
            Assert.That(st.List.SourceBox.SelectedItem?.ToString(), Does.Contain("LFO 1"));

            // Clear All Controller Links and Clear All Modulation are each one undo step.
            var moreMenu = st.List.BuildMoreMenu();
            int before = Steps;
            moreMenu.Items.OfType<MenuItem>().Single(i => (string)i.Header! == "Clear All Controller Links").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Settle();
            Assert.That(Mapping.GlobalEntries, Is.Empty);
            Assert.That(Steps - before, Is.EqualTo(1), "Clear All Controller Links is one undo step");
            Core.SongCore.ActionStack.Undo();
            Assert.That(Mapping.GlobalEntries, Has.Count.EqualTo(1));

            before = Steps;
            moreMenu.Items.OfType<MenuItem>().Single(i => (string)i.Header! == "Clear All Modulation").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Settle();
            Assert.That(st.Mod.Targets, Is.Empty);
            Assert.That(Steps - before, Is.EqualTo(1), "Clear All Modulation is one undo step");
            Core.SongCore.ActionStack.Undo();
            Assert.That(st.Mod.Targets, Has.Count.EqualTo(1));
        }

        [AvaloniaTest]
        public void NarrowWindowOverlaysListAndEveryControlHasNameAndTooltip()
        {
            using var st = new Stage();
            st.Window.Width = 1280;
            st.Window.ToggleMapMode();
            Settle();
            st.Window.UpdateLayout();
            Assert.That(st.List.Width, Is.EqualTo(MapList.ListWidth));
            Assert.That(st.List.IsOverlay, Is.False, "docked at 1280 wide");

            st.Window.Width = 960;
            st.Window.UpdateLayout();
            Settle();
            Assert.That(st.List.IsOverlay, Is.True, "overlay under 1100 wide");

            // Check AutomationProperties.Name and ToolTip on every interactive control in MapList.
            st.List.OpenAddByName(st.Mod);
            Settle();
            var problems = new List<string>();
            foreach (var c in st.List.GetVisualDescendants().OfType<Avalonia.Controls.Control>()
                .Where(c => c.IsEffectivelyVisible && !c.GetVisualAncestors().Any(a => a is StudioNumberField || a is ComboBox) && c is not RepeatButton
                    && (c is Button || c is ToggleButton || c is CheckBox || c is RadioButton || c is ComboBox || c is StudioNumberField || c is TextBox)))
            {
                if (string.IsNullOrWhiteSpace(AutomationProperties.GetName(c))) problems.Add($"{c.GetType().Name} missing AutomationProperties.Name");
                if (ToolTip.GetTip(c) == null) problems.Add($"{c.GetType().Name} ({AutomationProperties.GetName(c)}) missing ToolTip");
            }
            Assert.That(problems, Is.Empty, string.Join("; ", problems));
        }
    }
}
