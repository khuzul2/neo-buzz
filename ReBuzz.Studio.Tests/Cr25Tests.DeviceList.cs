// Fork (CR25, #329, UI-22): a list row of the Device panel dims by its parameter's rule, as its card does.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Threading;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Core.Notes;
using ReBuzz.Core.Session;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Views.Detail;
using ReBuzz.Studio.Views.Device;
using ReBuzz.Studio.Views.Session;
using static ReBuzz.Studio.Tests.SessionRig;
using Mode = ReBuzz.Studio.Views.Device.DeviceView.DeviceMode;

namespace ReBuzz.Studio.Tests
{
    using Control = Avalonia.Controls.Control;

    public partial class Cr25Tests
    {
        // ------------------------------------------------------------------ UI-22: a list row dims by its rule

        static MachineCore Add(string gear, string name)
        {
            Core.SongCore.CreateMachine(gear, null, name, null, null, null, -1, 0.3f, 0.3f);
            var machine = Core.SongCore.MachinesList.FirstOrDefault(m => m.Name == name);
            Assert.That(machine, Is.Not.Null, $"{gear} loads");
            return machine!;
        }

        static void Pump(Window w)
        {
            for (int i = 0; i < 3; i++)
            {
                Dispatcher.UIThread.RunJobs();
                w.UpdateLayout();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
        }

        [AvaloniaTest]
        public void AListRowDimsByItsRuleAsItsCardDoes()
        {
            var m = Add("Neo Filter", "CR25 List");
            var page = new DevicePage(m, floating: true);
            page.SetEditor(false, remember: false);
            page.Parameters.SetMode(Mode.List, remember: false);
            var window = new Window { Width = 900, Height = 620, Content = page };
            window.Show();
            Pump(window);
            try
            {
                var view = page.Parameters;
                var list = view.List;
                var type = DeviceTestKit.Param(view, "Type");
                var slope = DeviceTestKit.Param(view, "Slope");
                double dimmed = NeoBuzz.Editor.Tokens.DimmedOpacity;

                type.Parameter.SetValue(0, 0);                      // Ladder 24: Slope does nothing
                view.List.Poll();
                Pump(window);
                Assert.That(list.RowOpacity(slope), Is.EqualTo(dimmed).Within(1e-6), "Slope's row follows its rule: dimmed on the ladder");
                Assert.That(list.DrawnOpacity(slope), Is.EqualTo(dimmed).Within(1e-6), "and is drawn so");
                Assert.That(list.RowOpacity(type), Is.EqualTo(1), "a parameter without a rule stays lit");
                Assert.That(list.DrawnOpacity(type), Is.EqualTo(1));

                type.Parameter.SetValue(0, 2);                      // SVF LP
                view.List.Poll();
                Pump(window);
                Assert.That(list.RowOpacity(slope), Is.EqualTo(1), "lit again with the other type");
                Assert.That(list.DrawnOpacity(slope), Is.EqualTo(1), "the poll redrew it");

                // The card and the row agree for every parameter and every type.
                var cards = page.Parameters.Cards;
                foreach (int raw in new[] { 0, 1, 2, 3 })
                {
                    type.Parameter.SetValue(0, raw);
                    view.SetMode(Mode.Knobs, remember: false);
                    Pump(window);
                    var cell = view.Cards.Cell(slope);
                    double card = cell?.Opacity ?? double.NaN;
                    view.SetMode(Mode.List, remember: false);
                    Pump(window);
                    Assert.That(list.RowOpacity(slope), Is.EqualTo(card).Within(1e-6), $"type {raw}: the row is as lit as the card");
                }
            }
            finally
            {
                window.Close();
                Core.UiHost.ReleaseMachine(m);
                Core.SongCore.DeleteMachines(new[] { m });
                Dispatcher.UIThread.RunJobs();
            }
        }
    }
}
