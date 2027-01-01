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
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Views;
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

        [AvaloniaTest]
        public void TheChainHasTheModulatorsAtEachDeviceAndThePagesInItsBar()
        {
            var (lead, lfo) = Song();
            var p = First(lead);
            ModulationEdits.Add(Core, lfo, lead, p.Parameter, p.Track);
            var chain = new ChainView(Core);
            var window = new Window { Width = 1200, Height = 340, Content = chain };
            window.Show();
            StudioSelection.For(Core).SelectMachine(lead, null);
            chain.Show(lead);
            Settle();
            try
            {
                // The modulator at the device's edge opens beside the chain, and the same button closes it.
                var box = chain.Boxes.Single(b => b.Machine == lead);
                Assert.That(box.Strip.Buttons, Has.Count.EqualTo(1));
                Click(box.Strip.Buttons[0]);
                Settle();
                Assert.That(chain.Card?.Source, Is.SameAs(lfo));
                Assert.That(chain.Card.Bounds.Width, Is.GreaterThan(200));
                Click(chain.Card.CloseButton);
                Assert.That(chain.Card, Is.Null);
                Click(box.Strip.Buttons[0]);

                // Deleting the modulator closes its card and takes its button away.
                Core.SongCore.DeleteMachines(new[] { lfo.Machine });
                chain.TickForTests(5);
                Assert.That(chain.Card, Is.Null);
                Assert.That(box.Strip.Buttons, Is.Empty);

                // Pages: "+" makes one and shows it; Main brings the devices back.
                Assert.That(chain.PageButtons.Select(b => (string)b.Content), Is.EqualTo(new[] { "Main", "+" }));
                Click(chain.PageButtons.Last());
                Settle();
                Assert.That(chain.PagePanel, Is.Not.Null);
                Assert.That(chain.PageButtons.Select(b => (string)b.Content), Is.EqualTo(new[] { "Main", "Page 1", "+" }));
                Assert.That(chain.PagePanel.HintShown, Is.True);
                ChainPageEdits.Add(Core, Core.MidiMapping.EntryOf(lead).Id, MidiMapping.TargetOf(p.Parameter, p.Track));
                chain.TickForTests(1);
                Assert.That(chain.PagePanel.Cells, Has.Count.EqualTo(1));
                Click(chain.PageButtons[0]);
                Assert.That(chain.PagePanel, Is.Null);
                Assert.That(box.IsEffectivelyVisible, Is.True);

                // A rename reaches the title and the names a screen reader says.
                lead.Name = "Solo";
                chain.TickForTests(1);
                Assert.That(chain.Boxes[0].TitleText, Does.StartWith("Solo"));
                Assert.That(AutomationProperties.GetName(chain.Boxes[0].FoldButton), Is.EqualTo("Fold Solo"));
                foreach (var b in chain.PageButtons) Assert.That(ToolTip.GetTip(b), Is.Not.Null);
            }
            finally { window.Close(); }
        }
    }
}
