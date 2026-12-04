// UX43 (#270): the machine menus, the wire popup and the groups. Double-click Opens Editor moved from each machine's menu to Preferences ▸ General (D8).

using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using BuzzGUI.Common;
using BuzzGUI.Interfaces;
using ReBuzz.Agent;
using ReBuzz.Core;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Preferences;
using ReBuzz.Studio.Views.Machines;
using NeoBuzz.TestSupport;

namespace ReBuzz.Studio.Tests
{
    public class UxUx43Tests
    {
        static StudioHost Host => Studio.Host;
        static ReBuzzCore Core => Host.Core;

        [AvaloniaTest]
        public void DoubleClickOpensEditorIsAPreferencesChoiceWithTheSameStoredSettingAndDefault()
        {
            var dll = Core.MachineDLLs.Values.Where(ManifestEditorSettings.Available).OrderBy(d => d.Name).First();
            bool before = ManifestEditorSettings.OpensEditor(dll);
            var gear = GeneralPage.EditorGear;
            using var restore = Studio.AfterTest(() =>
            {
                ManifestEditorSettings.Set(dll, before);
                GeneralPage.EditorGear = gear;
            });
            GeneralPage.EditorGear = () => new[] { dll };

            var page = new GeneralPage(new PrefsModel(Host.Agent.Host.AppControl));
            Assert.That(page.EditorMachine.SelectedItem, Is.EqualTo(dll.Name), "the machine is picked in the page");
            Assert.That(page.EditorOnDoubleClick.IsChecked, Is.EqualTo(before), "it shows the setting as it is (the default until chosen)");

            page.EditorOnDoubleClick.IsChecked = !before;
            Assert.That(ManifestEditorSettings.OpensEditor(dll), Is.EqualTo(!before), "choosing in Preferences sets it");
            Assert.That(RegistryEx.Read(dll.Name, -1, ManifestEditorSettings.Key), Is.EqualTo(before ? 0 : 1), "in the same stored value the menu item wrote");

            page.EditorOnDoubleClick.IsChecked = before;
            Assert.That(ManifestEditorSettings.OpensEditor(dll), Is.EqualTo(before));
        }

        [AvaloniaTest]
        public void TheMachineMenuNoLongerHasTheDoubleClickChoiceNorTheFlatNewAndReplaceLists()
        {
            var instrument = Core.Instruments.First(i => i.Type == InstrumentType.Generator && i.Name.Length == 0
                && i.MachineDLL?.Info != null && ManifestEditorSettings.Available(i.MachineDLL));
            var machine = MachineEdits.Create(Core, instrument, 0.2f, 0.2f);
            try
            {
                var menus = new MachineMenus(Core, new MachineCanvas(Core));
                string[] Headers(ContextMenu m) => m.Items.OfType<MenuItem>().Select(i => i.Header?.ToString()).ToArray();
                var machineMenu = Headers(menus.ForMachine(machine, new[] { machine }));
                Assert.That(machineMenu, Does.Contain("Editor…"));
                Assert.That(machineMenu, Does.Contain("Replace…"));
                Assert.That(machineMenu, Does.Not.Contain("Double-click Opens Editor"));
                Assert.That(machineMenu, Does.Not.Contain("Replace").And.Not.Contain("Hot-swap"));
                var canvasMenu = Headers(menus.ForCanvas(new Avalonia.Point(10, 10)));
                Assert.That(canvasMenu, Does.Contain("Add Machine…"));
                Assert.That(canvasMenu, Does.Not.Contain("New"));
            }
            finally
            {
                MachineEdits.Delete(Core, new[] { machine });
            }
        }
    }
}
