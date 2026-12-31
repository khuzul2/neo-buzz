// Fork (UX47, the Device panel): the header's one face, the chip of the section in view, the dimming by Applies, Amount and Mix first, the menus.

using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using ReBuzz.Core;
using ReBuzz.Studio.Views.Device;
using Mode = ReBuzz.Studio.Views.Device.DeviceView.DeviceMode;

namespace ReBuzz.Studio.Tests
{
    public class DeviceUx47Tests
    {
        static ReBuzzCore Core => Studio.Host.Core;

        static MachineCore Add(string gear, string name)
        {
            Core.SongCore.CreateMachine(gear, null, name, null, null, null, -1, 0.3f, 0.3f);
            var machine = Core.SongCore.MachinesList.FirstOrDefault(m => m.Name == name);
            Assert.That(machine, Is.Not.Null, $"{gear} loads");
            return machine!;
        }

        static void Remove(MachineCore machine)
        {
            Core.UiHost.ReleaseMachine(machine);
            Core.SongCore.DeleteMachines(new[] { machine });
            Dispatcher.UIThread.RunJobs();
        }

        static (Window Window, DevicePage Page) Stage(MachineCore m, bool floating, double width, double height)
        {
            var page = new DevicePage(m, floating);
            page.SetEditor(false, remember: false);
            page.Parameters.SetMode(Mode.Knobs, remember: false);
            var window = new Window { Width = width, Height = height, Content = page };
            window.Show();
            Settle(window);
            return (window, page);
        }

        static void Settle(Window w)
        {
            for (int i = 0; i < 3; i++)
            {
                Dispatcher.UIThread.RunJobs();
                w.UpdateLayout();
            }
        }

        [AvaloniaTest]
        public void TheDevicePanelDimsSlopeWithTypeLadder24()
        {
            var m = Add("Neo Filter", "UX47 Dim");
            var (window, page) = Stage(m, floating: true, width: 900, height: 620);
            try
            {
                var view = page.Parameters;
                var type = DeviceTestKit.Param(view, "Type");
                var slope = DeviceTestKit.Param(view, "Slope");
                var cell = DeviceTestKit.Cell(window, view, slope);

                type.Parameter.SetValue(0, 0);                      // Ladder 24
                view.Cards.Poll();
                Settle(window);
                Assert.That(cell.Applies, Is.False, "Slope does nothing on the ladder");
                Assert.That(cell.Opacity, Is.LessThan(1).And.GreaterThan(0.3), "it is drawn dimmed, not hidden");
                Assert.That(cell.IsHitTestVisible, Is.True, "and stays editable");

                type.Parameter.SetValue(0, 2);                      // SVF LP
                view.Cards.Poll();
                Assert.That(cell.Applies, Is.True);
                Assert.That(cell.Opacity, Is.EqualTo(1));
            }
            finally { window.Close(); Remove(m); }
        }

        [AvaloniaTest]
        public void TheHeaderButtonsShareOneNeutralFace()
        {
            var m = Add("Neo Filter", "UX47 Face");
            var (window, page) = Stage(m, floating: false, width: 1100, height: 330);
            try
            {
                var buttons = new[] { page.EditorButton, page.CommandsButton, page.PresetsButton, page.FloatButton, page.Parameters.KnobsButton, page.Parameters.ListButton, page.Parameters.ChangedButton };
                foreach (var b in buttons)
                    Assert.That(b.BorderBrush, Is.Not.EqualTo(ReBuzz.Studio.Shell.Design.StudioTokens.AccentBrush), "no button wears the app's blue");
                Assert.That(page.PresetsButton.BorderBrush, Is.EqualTo(page.Parameters.ChangedButton.BorderBrush), "Presets has the outline of the others");
                Assert.That(page.Parameters.LitChip, Is.Not.Null, "the chip of the section in view is lit");
            }
            finally { window.Close(); Remove(m); }
        }

        [AvaloniaTest]
        public void TheKnobMenuHasNoVoiceTrackItemsAndAlwaysTypesAValue()
        {
            var m = Add("Neo Poly", "UX47 Menu");
            var (window, page) = Stage(m, floating: true, width: 900, height: 620);
            try
            {
                var p = page.Parameters.Layout.All.First(x => !x.IsChoice);
                var menu = DeviceMenus.ForParam(m, p, () => { }, null);
                var heads = menu.Items.OfType<MenuItem>().Select(i => (string)i.Header!).ToList();
                Assert.That(heads, Does.Contain("_Type a Value…"));
                Assert.That(heads, Does.Not.Contain("A_dd Track").And.Not.Contain("D_elete Last Track"));
                var choice = page.Parameters.Layout.All.FirstOrDefault(x => x.IsChoice);
                if (choice != null)
                    Assert.That(DeviceMenus.ForParam(m, choice, null, null).Items.OfType<MenuItem>().Select(i => (string)i.Header!), Does.Contain("_Type a Value…"), "the same menu on a choice");
                Assert.That(page.TracksButton.IsVisible, Is.EqualTo(DeviceMenus.HasTrackRange(m)));
                Assert.That(DeviceMenus.Tracks(m, null).Items.OfType<MenuItem>().Select(i => (string)i.Header!), Is.EquivalentTo(new[] { "A_dd Track", "D_elete Last Track" }));
            }
            finally { window.Close(); Remove(m); }
        }

        [AvaloniaTest]
        public void TheMorphFlyoutNamesTheDefaultInWords()
        {
            Assert.That(DeviceFunctions.ReadablePreset(DeviceMenus.DefaultPreset), Is.EqualTo("Default Settings"));
            Assert.That(DeviceFunctions.ReadablePreset("Warm"), Is.EqualTo("Warm"));
        }

        [AvaloniaTest]
        public void TheMastersInputsHavePlainNamesAndSpacedUnits()
        {
            var master = Core.SongCore.MachinesList.First(x => x.DLL.Info.Type == BuzzGUI.Interfaces.MachineType.Master);
            var layout = DeviceLayout.Build(master);
            foreach (var p in layout.All.Where(x => x.IsInput))
            {
                Assert.That(p.Name, Does.Not.StartWith("a-"));
                Assert.That(p.Name, Does.Not.StartWith("p-"));
                Assert.That(p.Describe(p.Value), Does.Not.Match(@"\d(dB|Hz|ms)$"), "a unit has its space");
            }
            Assert.That(ReBuzz.Studio.Views.MachineIdentity.PanelCategoryOf(master), Is.EqualTo(NeoBuzz.Editor.MachineCategory.Utility));
        }
    }
}
