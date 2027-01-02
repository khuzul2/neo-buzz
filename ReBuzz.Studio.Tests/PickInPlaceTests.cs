// #373: tests for Pick in Place on the device chain "+" button: slot candidates, live audition after 250 ms,
// Cancel restoring machines/wires/wire levels/undo & redo lists/Modified/selection, Add as one undo step,
// preset audition, plug-ins not tried on move, failed insert staying open with error, and keyboard navigation.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using BuzzGUI.Interfaces;
using NUnit.Framework;
using ReBuzz.Core;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Views;
using ReBuzz.Studio.Views.Browser;
using ReBuzz.Studio.Views.Device;
using static ReBuzz.Studio.Tests.MachineViewTests;

namespace ReBuzz.Studio.Tests
{
    public class PickInPlaceTests
    {
        static ReBuzzCore Core => Studio.Host.Core;
        static IMachine Master => Core.SongCore.Machines.First(m => m.DLL.Info.Type == MachineType.Master);
        static List<Instrument> InstrumentList =>
            (List<Instrument>)typeof(ReBuzzCore).GetProperty("InstrumentList", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(Core)!;

        static void ResetSong()
        {
            Dialogs.Responder = (m, c, b) => UserAnswer.No;
            Core.ExecuteCommand(BuzzCommand.Stop);
            Core.Modified = false;
            Core.ExecuteCommand(BuzzCommand.NewFile);
            Core.Modified = false;
            StudioSelection.For(Core).Clear(null);
            Core.SongCore.ActionStack.Clear();
            Settle();
        }

        static IMachine AddGear(string dll, string name, float x, float y)
        {
            Core.SongCore.CreateMachine(dll, null, name, null, null, null, -1, x, y);
            return Core.SongCore.Machines.First(m => m.Name == name);
        }

        static void Connect(IMachine src, IMachine dst, int amp = 0x4000, int pan = 0x4000) =>
            Core.SongCore.ConnectMachines(src, dst, new[] { 0 }, new[] { 0 }, amp, pan);

        static void Disconnect(IMachine src, IMachine dst)
        {
            var c = src.Outputs.FirstOrDefault(o => ReferenceEquals(o.Destination, dst));
            if (c != null) Core.SongCore.DisconnectMachines(c);
        }

        static Window ShowDock(DeviceDock dock)
        {
            var window = new Window { Width = 1100, Height = 500, Content = dock };
            window.Show();
            Settle();
            return window;
        }

        static void ClickControl(Window window, Avalonia.Controls.Control control)
        {
            var pt = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window);
            Assert.That(pt, Is.Not.Null, "control must be laid out in window");
            window.MouseMove(pt!.Value);
            window.MouseDown(pt.Value, MouseButton.Left);
            window.MouseUp(pt.Value, MouseButton.Left);
            Settle();
        }

        static string WireSnapshot() =>
            string.Join("; ", Core.SongCore.Machines
                .OrderBy(m => m.Name, StringComparer.Ordinal)
                .SelectMany(m => m.Outputs.OrderBy(o => o.Destination.Name, StringComparer.Ordinal)
                    .Select(o => $"{m.Name}->{o.Destination.Name}@{o.Amp}:{o.Pan}")));

        [AvaloniaTest]
        public void CandidatesMatchEachSlotAndOpeningInsertsNothing()
        {
            using var restore = Studio.AfterTest(ResetSong);
            ResetSong();

            var lead = ArrangementViewTests.Rig.Machine("Lead");
            Disconnect(lead, Master);
            var delay = AddGear("Neo Delay", "Delay", 0.2f, 0.2f);
            Connect(lead, delay);
            Connect(delay, Master);
            Core.SongCore.ActionStack.Clear();
            Core.Modified = false;

            var dock = new DeviceDock(Core) { OnePage = false };      // the choice is saved: another test may have left it on one device
            var window = ShowDock(dock);
            try
            {
                StudioSelection.For(Core).SelectMachine(lead, this);
                Settle();

                var chain = dock.Chain!;
                // Slot 0: note effect before Lead.
                ClickControl(window, chain.AddButtons[0]);
                var notePopup = chain.ActivePickInPlace!;
                Assert.That(notePopup.IsOpen, Is.True);
                Assert.That(notePopup.PlaceHintText, Does.Contain("Lead"));
                Assert.That(notePopup.TriedMachine, Is.Null, "opening inserts nothing");
                Assert.That(Core.SongCore.Machines.Count, Is.EqualTo(3));
                var noteRows = notePopup.ItemsList.Items.OfType<ListBoxItem>().Select(i => (PickInPlaceItem)i.DataContext!).ToList();
                Assert.That(noteRows, Is.Not.Empty);
                Assert.That(noteRows.All(r => r.Instrument.Type != InstrumentType.Effect), Is.True, "note slot lists note effects");
                notePopup.Cancel();
                Settle();

                // Slot 2: audio effect after Delay on Lead.
                ClickControl(window, chain.AddButtons[^1]);
                var fxPopup = chain.ActivePickInPlace!;
                Assert.That(fxPopup.PlaceHintText, Is.EqualTo("Add after Delay on Lead"));
                Assert.That(fxPopup.TriedMachine, Is.Null, "opening inserts nothing");
                var fxRows = fxPopup.ItemsList.Items.OfType<ListBoxItem>().Select(i => (PickInPlaceItem)i.DataContext!).ToList();
                Assert.That(fxRows, Is.Not.Empty);
                Assert.That(fxRows.All(r => r.Instrument.Type == InstrumentType.Effect), Is.True, "audio slot lists audio effects");
                fxPopup.Cancel();
                Settle();
            }
            finally { window.Close(); Settle(); }
        }

        [AvaloniaTest]
        public void TryingTwoMachinesThenCancelLeavesSongWiresUndoRedoModifiedAndSelectionUnchanged()
        {
            using var restore = Studio.AfterTest(ResetSong);
            ResetSong();

            var lead = ArrangementViewTests.Rig.Machine("Lead");
            Disconnect(lead, Master);
            var delay = AddGear("Neo Delay", "Delay", 0.2f, 0.2f);
            Connect(lead, delay, amp: 0x3210, pan: 0x4800);
            Connect(delay, Master, amp: 0x3800, pan: 0x4000);

            // Build a known undo + redo stack before opening Pick in Place: 2 steps, 1 undone so CanUndo && CanRedo!
            Core.SongCore.ActionStack.Clear();
            var dummy1 = AddGear("Neo Utility", "Step1", -0.4f, 0.4f);
            var dummy2 = AddGear("Neo Utility", "Step2", -0.2f, 0.4f);
            Core.SongCore.ActionStack.Undo(); // now Step1 is in undo, Step2 is in redo!
            Assert.That(Core.SongCore.ActionStack.CanUndo, Is.True);
            Assert.That(Core.SongCore.ActionStack.CanRedo, Is.True);
            Core.Modified = false;

            var machinesBefore = Core.SongCore.Machines.Select(m => m.Name).OrderBy(n => n).ToList();
            string wiresBefore = WireSnapshot();
            var stepsBefore = Core.SongCore.ActionStack.Steps.Select(s => (s.Id, s.Done)).ToList();
            int currentStepBefore = Core.SongCore.ActionStack.CurrentStepId;

            var dock = new DeviceDock(Core) { OnePage = false };      // the choice is saved: another test may have left it on one device
            var window = ShowDock(dock);
            try
            {
                StudioSelection.For(Core).SelectMachine(lead, this);
                Settle();

                var chain = dock.Chain!;
                // Open "+" between Lead and Delay (slot 1).
                ClickControl(window, chain.AddButtons[1]);
                var popup = chain.ActivePickInPlace!;

                // Try machine #1 (Down -> first item, flush 250 ms timer).
                popup.SearchBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down });
                Settle();
                popup.FlushTryForTests();
                Settle();

                Assert.That(popup.TriedMachine, Is.Not.Null, "first machine is tried in place");
                string firstTriedName = popup.TriedMachine!.Name;
                Assert.That(Core.SongCore.Machines.Any(m => m.Name == firstTriedName), Is.True);
                var row1 = (ListBoxItem)popup.ItemsList.SelectedItem!;
                Assert.That(string.Join(" ", row1.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text)), Does.Contain("playing now"));

                // Try machine #2 (Down -> second item, flush 250 ms timer): replaces machine #1.
                popup.SearchBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down });
                Settle();
                popup.FlushTryForTests();
                Settle();

                Assert.That(popup.TriedMachine, Is.Not.Null);
                string secondTriedName = popup.TriedMachine!.Name;
                Assert.That(secondTriedName, Is.Not.EqualTo(firstTriedName));
                Assert.That(Core.SongCore.Machines.Any(m => m.Name == firstTriedName), Is.False, "first try removed");
                Assert.That(Core.SongCore.Machines.Any(m => m.Name == secondTriedName), Is.True, "second try inserted");

                // Cancel via Escape.
                popup.SearchBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                Settle();

                Assert.That(popup.IsOpen, Is.False);
                Assert.That(Core.SongCore.Machines.Select(m => m.Name).OrderBy(n => n).ToList(), Is.EqualTo(machinesBefore), "machines unchanged");
                Assert.That(WireSnapshot(), Is.EqualTo(wiresBefore), "wires and wire levels unchanged");
                Assert.That(Core.SongCore.ActionStack.CanUndo, Is.True, "undo preserved");
                Assert.That(Core.SongCore.ActionStack.CanRedo, Is.True, "redo preserved (not cleared by try)");
                Assert.That(Core.SongCore.ActionStack.Steps.Select(s => (s.Id, s.Done)).ToList(), Is.EqualTo(stepsBefore), "undo/redo list identical");
                Assert.That(Core.SongCore.ActionStack.CurrentStepId, Is.EqualTo(currentStepBefore));
                Assert.That(Core.Modified, Is.False, "modified flag unchanged");
                Assert.That(StudioSelection.For(Core).Machine, Is.SameAs(lead), "selection unchanged");
            }
            finally { window.Close(); Settle(); }
        }

        [AvaloniaTest]
        public void TryThenAddCommitsInOneUndoStepAndUndoRestoresChain()
        {
            using var restore = Studio.AfterTest(ResetSong);
            ResetSong();

            var lead = ArrangementViewTests.Rig.Machine("Lead");
            Disconnect(lead, Master);
            var delay = AddGear("Neo Delay", "Delay", 0.2f, 0.2f);
            Connect(lead, delay);
            Connect(delay, Master);
            Core.SongCore.ActionStack.Clear();

            var dock = new DeviceDock(Core) { OnePage = false };      // the choice is saved: another test may have left it on one device
            var window = ShowDock(dock);
            try
            {
                StudioSelection.For(Core).SelectMachine(lead, this);
                Settle();

                ClickControl(window, dock.Chain!.AddButtons[1]);
                var popup = dock.Chain.ActivePickInPlace!;
                popup.SearchBox.Text = "neo comp";
                Settle();
                popup.FlushTryForTests();
                Settle();
                Assert.That(popup.TriedMachine, Is.Not.Null);

                // Click Add button to keep it as one undo step.
                ClickControl(window, popup.AddButton);
                Assert.That(popup.IsOpen, Is.False);

                var chainAfter = ChainModel.Of(Core, lead).Machines.Select(m => m.Name).ToArray();
                Assert.That(chainAfter.Length, Is.EqualTo(3));
                Assert.That(chainAfter[0], Is.EqualTo("Lead"));
                Assert.That(chainAfter[1], Does.Contain("Comp"));
                Assert.That(chainAfter[2], Is.EqualTo("Delay"));
                Assert.That(StudioSelection.For(Core).Machine!.Name, Is.EqualTo(chainAfter[1]), "new machine is selected");
                Assert.That(Core.SongCore.ActionStack.Steps.Count, Is.EqualTo(1), "one undo step");

                // Single undo restores the original chain.
                Core.SongCore.ActionStack.Undo();
                Settle();
                Assert.That(ChainModel.Of(Core, lead).Machines.Select(m => m.Name).ToArray(), Is.EqualTo(new[] { "Lead", "Delay" }));
            }
            finally { window.Close(); Settle(); }
        }

        [AvaloniaTest]
        public void PresetTryInsertsWithPresetAndCancelRestores()
        {
            using var restore = Studio.AfterTest(ResetSong);
            ResetSong();

            var lead = ArrangementViewTests.Rig.Machine("Lead");
            Core.SongCore.ActionStack.Clear();
            Core.Modified = false;

            var dock = new DeviceDock(Core) { OnePage = false };      // the choice is saved: another test may have left it on one device
            var window = ShowDock(dock);
            try
            {
                StudioSelection.For(Core).SelectMachine(lead, this);
                Settle();

                ClickControl(window, dock.Chain!.AddButtons[^1]);
                var popup = dock.Chain.ActivePickInPlace!;
                var presetsTab = popup.TabButtons.FirstOrDefault(b => b.Content as string == "Presets");
                Assert.That(presetsTab, Is.Not.Null, "Presets tab exists for effect presets");

                ClickControl(window, presetsTab!);
                Assert.That(popup.ActiveTab, Is.EqualTo("Presets"));
                Assert.That(popup.ItemsList.ItemCount, Is.GreaterThan(0));

                popup.SearchBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down });
                Settle();
                popup.FlushTryForTests();
                Settle();

                Assert.That(popup.TriedItem?.IsPreset, Is.True);
                Assert.That(popup.TriedMachine, Is.Not.Null, "preset machine is tried in place");

                ClickControl(window, popup.CancelButton);
                Assert.That(popup.IsOpen, Is.False);
                Assert.That(Core.SongCore.Machines.Count, Is.EqualTo(2), "preset try removed on Cancel");
                Assert.That(Core.Modified, Is.False);
            }
            finally { window.Close(); Settle(); }
        }

        [AvaloniaTest]
        public void PluginRowIsNotTriedOnMoveAndSaysAddToHearIt()
        {
            using var restore = Studio.AfterTest(ResetSong);
            ResetSong();

            var fxDll = Core.Instruments.First(i => i.Type == InstrumentType.Effect && i.MachineDLL?.Info != null).MachineDLL;
            var fakePlugFxDll = new MutableFakeDll(fxDll, "Neo Plug FX");
            var fakeFx = new Instrument { Name = "FxCo/Space Verb", Path = "", MachineDLL = fakePlugFxDll, Type = InstrumentType.Effect };
            InstrumentList.Add(fakeFx);
            try
            {
                var lead = ArrangementViewTests.Rig.Machine("Lead");
                var dock = new DeviceDock(Core) { OnePage = false };      // the choice is saved: another test may have left it on one device
                var window = ShowDock(dock);
                try
                {
                    StudioSelection.For(Core).SelectMachine(lead, this);
                    Settle();

                    ClickControl(window, dock.Chain!.AddButtons[^1]);
                    var popup = dock.Chain.ActivePickInPlace!;
                    popup.SearchBox.Text = "space verb";
                    Settle();

                    Assert.That(popup.ItemsList.ItemCount, Is.GreaterThanOrEqualTo(1));
                    var row = (ListBoxItem)popup.ItemsList.SelectedItem!;
                    var texts = string.Join(" ", row.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text));
                    Assert.That(texts, Does.Contain("Neo Plug - Space Verb").And.Contain("Add to hear it"));

                    // Flushing the timer must NOT insert the plug-in.
                    popup.FlushTryForTests();
                    Settle();
                    Assert.That(popup.TriedMachine, Is.Null, "plug-in is not tried on move");
                    Assert.That(Core.SongCore.Machines.Count, Is.EqualTo(2));

                    popup.Cancel();
                    Settle();
                }
                finally { window.Close(); Settle(); }
            }
            finally { InstrumentList.Remove(fakeFx); }
        }

        [AvaloniaTest]
        public void FailedInsertShowsReasonAndKeepsPopupOpen()
        {
            using var restore = Studio.AfterTest(ResetSong);
            ResetSong();

            var fxDll = Core.Instruments.First(i => i.Type == InstrumentType.Effect && i.MachineDLL?.Info != null).MachineDLL;
            var brokenDll = new MutableFakeDll(fxDll, "Broken Test FX");
            var brokenInst = new Instrument { Name = "", Path = "", MachineDLL = brokenDll, Type = InstrumentType.Effect };
            InstrumentList.Add(brokenInst);
            try
            {
                var lead = ArrangementViewTests.Rig.Machine("Lead");
                var dock = new DeviceDock(Core) { OnePage = false };      // the choice is saved: another test may have left it on one device
                var window = ShowDock(dock);
                try
                {
                    StudioSelection.For(Core).SelectMachine(lead, this);
                    Settle();

                    ClickControl(window, dock.Chain!.AddButtons[^1]);
                    var popup = dock.Chain.ActivePickInPlace!;
                    popup.SearchBox.Text = "broken test fx";
                    Settle();
                    Assert.That(popup.ItemsList.ItemCount, Is.EqualTo(1));

                    // Mark as crashed right before Add so ChainAdd.Insert returns an error.
                    brokenDll.Crashed = true;
                    popup.SearchBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
                    Settle();

                    Assert.That(popup.IsOpen, Is.True, "pop-up stays open on failed insert");
                    Assert.That(popup.ErrorText.IsVisible, Is.True);
                    Assert.That(popup.ErrorText.Text, Does.Contain("crashed"));

                    popup.Cancel();
                    Settle();
                }
                finally { window.Close(); Settle(); }
            }
            finally { InstrumentList.Remove(brokenInst); }
        }

        sealed class MutableFakeDll : IMachineDLL
        {
            readonly IMachineDLL inner;
            public MutableFakeDll(IMachineDLL inner, string name) { this.inner = inner; Name = name; }
            public bool Crashed { get; set; }
            public IBuzz Buzz => inner.Buzz;
            public string Name { get; }
            public string Path => inner.Path;
            public string SHA1Hash => inner.SHA1Hash;
            public IntPtr ModuleHandle => inner.ModuleHandle;
            public IMachineInfo Info => inner.Info;
            public System.Collections.ObjectModel.ReadOnlyCollection<string> Presets => inner.Presets;
            public bool IsLoaded => inner.IsLoaded;
            public bool IsCrashed => Crashed;
            public bool IsMissing => false;
            public bool IsOutOfProcess => inner.IsOutOfProcess;
            public bool IsManaged => inner.IsManaged;
            public IMachineGUIFactory GUIFactory => inner.GUIFactory;
            public MachineGUIFactoryDecl GUIFactoryDecl => inner.GUIFactoryDecl;
            public void Load() => inner.Load();
            public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged { add { } remove { } }
        }
    }
}
