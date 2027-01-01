// Fork (docs/specs/ux-overhaul.md SU3, #369): the modulators docked on a device chain and the pages of controls.

using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
using BuzzGUI.Interfaces;
using NUnit.Framework;
using ReBuzz.Agent;
using ReBuzz.Core;
using ReBuzz.Studio.Views.Device;

namespace ReBuzz.Studio.Tests
{
    public class ChainExtrasTests
    {
        static ReBuzzCore Core => Studio.Host.Core;
        static void Settle()
        {
            for (int i = 0; i < 3; i++) { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick(); }
        }

        static (MachineCore Lead, IModulator Lfo) Song()
        {
            Core.Modified = false;
            Core.ExecuteCommand(BuzzCommand.NewFile);
            Settle();
            var lead = ArrangementViewTests.Rig.Machine("Lead");
            var lfo = ChainModulation.Add(Core, ChainModulation.Installed(Core).First(i => i.MachineDLL.Name == "Neo LFO"), lead);
            Settle();
            return (lead, lfo);
        }

        static DeviceParam First(IMachine m) => DeviceLayout.Build(m).Macros.First(p => p.Kind == DeviceKind.Slider);

        static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        [AvaloniaTest]
        public void AStripShowsTheModulatorsThatMoveItsMachineAndOpensThem()
        {
            var (lead, lfo) = Song();
            IModulator opened = null;
            var strip = new ModulatorStrip(lead, m => opened = m);
            Assert.That(strip.Buttons, Is.Empty, "it drives nothing yet");
            var p = First(lead);
            Assert.That(ModulationEdits.Add(Core, lfo, lead, p.Parameter, p.Track), Is.Null);
            strip.Refresh();
            Assert.That(strip.Buttons, Has.Count.EqualTo(1));
            Assert.That(ToolTip.GetTip(strip.Buttons[0]) as string, Does.Contain(p.Parameter.Name));
            Click(strip.Buttons[0]);
            Assert.That(opened, Is.SameAs(lfo));
            Core.SongCore.ActionStack.Undo();
            strip.Refresh();
            Assert.That(strip.Buttons, Is.Empty, "one undo takes the modulation back");
        }

        [AvaloniaTest]
        public void TheStripsMenuAddsEveryInstalledModulatorInOneUndoStep()
        {
            var (lead, _) = Song();
            IModulator opened = null;
            var strip = new ModulatorStrip(lead, m => opened = m);
            var menu = strip.Menu();
            var add = menu.ItemsSource.Cast<Avalonia.Controls.Control>().OfType<MenuItem>().Where(i => ((string)i.Header).StartsWith("Add ")).ToList();
            Assert.That(add, Has.Count.EqualTo(6));
            int before = Core.SongCore.MachinesList.Count;
            add.Single(i => (string)i.Header == "Add Neo Step").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.That(opened?.Machine.DLL.Name, Is.EqualTo("Neo Step"));
            Assert.That(Core.SongCore.MachinesList, Has.Count.EqualTo(before + 1));
            Core.SongCore.ActionStack.Undo();
            Assert.That(Core.SongCore.MachinesList, Has.Count.EqualTo(before));
        }

        [AvaloniaTest]
        public void TheCardShowsWhatItDrivesAndChangesAndRemovesIt()
        {
            var (lead, lfo) = Song();
            var p = First(lead);
            ModulationEdits.Add(Core, lfo, lead, p.Parameter, p.Track);
            var card = new ModulatorCard(lfo);
            var window = new Window { Width = 400, Height = 500, Content = card };
            window.Show();
            Settle();
            try
            {
                Assert.That(card.Cells, Is.Not.Empty);
                Assert.That(card.Rows, Has.Count.EqualTo(1));
                card.Rows[0].Depth.Value = -25;
                Assert.That(lfo.Targets.Single().Depth, Is.EqualTo(-25));
                Core.SongCore.ActionStack.Undo();
                card.Poll();
                Assert.That((int)card.Rows[0].Depth.Value, Is.EqualTo(ModulationEdits.DefaultDepth));
                Click(card.Rows[0].Remove);
                Assert.That(lfo.Targets, Is.Empty);
                Assert.That(card.Rows, Is.Empty);
                foreach (var b in new[] { card.CloseButton, card.AllButton })
                {
                    Assert.That(AutomationProperties.GetName(b), Is.Not.Empty);
                    Assert.That(ToolTip.GetTip(b), Is.Not.Null);
                }
            }
            finally { window.Close(); }
        }

        [AvaloniaTest]
        public void APageHoldsControlsThatTheMenuAddsAndRemoves()
        {
            var (lead, _) = Song();
            var track = Core.MidiMapping.EntryOf(lead).Id;
            var panel = new ChainPagePanel(Core, track);
            Assert.That(panel.HintShown, Is.True);
            var layout = DeviceLayout.Build(lead);
            var two = layout.Macros.Take(2).ToList();
            foreach (var p in two)
            {
                var item = DeviceMenus.ForParam(lead, p, null, null).ItemsSource.Cast<Avalonia.Controls.Control>().OfType<MenuItem>().Single(i => (string)i.Header == "Add to Pa_ge");
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }
            panel.Poll();
            Assert.That(panel.Cells.Select(c => c.Param.Parameter), Is.EqualTo(two.Select(p => p.Parameter)));
            Assert.That(panel.HintShown, Is.False);
            Assert.That(ChainPageEdits.Names(Core, track), Has.Count.EqualTo(1));
            var remove = DeviceMenus.ForParam(lead, two[0], null, null).ItemsSource.Cast<Avalonia.Controls.Control>().OfType<MenuItem>().Single(i => (string)i.Header == "Remove from Pa_ge");
            remove.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            panel.Poll();
            Assert.That(panel.Cells.Select(c => c.Param.Parameter), Is.EqualTo(new[] { two[1].Parameter }));
            Assert.That(ChainPageEdits.Add(Core, null, null), Is.Not.Null, "a machine on no track has no pages");
        }
    }
}
