// Fork (docs/specs/ui-gallery.md): the UI gallery, the menu bar menus. A part of GalleryTests: the harness and the test methods that call
// these shots, in their order, are in GalleryTests.cs.

using System.IO;
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BuzzGUI.Common;
using BuzzGUI.Common.InterfaceExtensions;
using BuzzGUI.Common.Presets;
using BuzzGUI.Interfaces;
using ReBuzz.Core.AudioLibrary.AudioToMidi;
using ReBuzz.Audio;
using ReBuzz.Core;
using ReBuzz.Core.AudioLibrary;
using ReBuzz.Core.Keyboards;
using ReBuzz.Core.Session;
using ReBuzz.Gallery;
using ReBuzz.Studio.Platform;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Preferences;
using ReBuzz.Studio.Views;
using ReBuzz.Studio.Views.Machines;
using ReBuzz.Studio.Views.Sequence;
using ReBuzz.Studio.Views.Session;
using NeoBuzz.TestSupport;

namespace ReBuzz.Studio.Tests
{
    using Control = Avalonia.Controls.Control;

    public partial class GalleryTests
    {
        /// <summary>The Mac's menus as an in-window menu: the app menu (ReBuzz) and the menu bar's File … Help, from the same model.</summary>
        static Menu MacMenuBar(MainWindow window)
        {
            var model = new[] { new MenuEntry { Header = Avalonia.Application.Current?.Name ?? Product.Name, Items = () => window.AppMenuModel() } }.Concat(window.MenuModel(mac: true));
            var bar = AppMenu.ToMenu(model);
            var dock = (DockPanel)window.Transport.Parent!;
            DockPanel.SetDock(bar, Dock.Top);
            dock.Children.Insert(0, bar);
            Settle();
            return bar;
        }

        [AvaloniaTest, Order(2)]
        public void Menus()
        {
            BeforeAll();
            LoadDemo();
            var window = Open("Machines");
            try
            {
                var bar = MacMenuBar(window);
                const string Bar = "macOS shows these menus in its menu bar, which headless can't draw: here the same menu model (AppMenu, mac: true) is drawn as an in-window Avalonia menu at the top of the window. Shortcuts show as Avalonia writes them off a Mac.";
                var items = bar.Items.OfType<MenuItem>().ToList();
                string[] ids = { "100-menu-app", "101-menu-file", "102-menu-edit", "103-menu-transport", "104-menu-view", "105-menu-window", "106-menu-help" };
                string[] whats =
                {
                    $"The app menu ({Product.Name}) as the model has it, whole: About {Product.Name}, Preferences… (⌘,), Services (the system fills it), Hide {Product.Name} (⌘H), Hide Others (⌥⌘H), Show All, Quit {Product.Name} (⌘Q). The real Mac's is mac-real-100.",
                    "File: New, Open…, Open Recent ▸, Save, Save As… (no Exit: Quit is in the app menu).",
                    "Edit: Undo, Redo, Cut, Copy, Paste (Preferences is in the app menu).",
                    "Transport: Play or Stop (Space), Play, Stop, Record, Restart audio.",
                    "View: the five views, the shown one checked, with their keys.",
                    "Window: Minimize, Zoom, Agent connection….",
                    "Help: Keyboard shortcuts… (About is in the app menu).",
                };
                for (int i = 0; i < items.Count && i < ids.Length; i++)
                {
                    int k = i;
                    Try(ids[k], () =>
                    {
                        items[k].IsSubMenuOpen = true;
                        Settle();
                        Shot(window, ids[k], whats[k], $"The menu bar's {items[k].Tag} menu.", notes: Bar);
                        items[k].IsSubMenuOpen = false;
                        Settle();
                    });
                }
                Try("107-menu-file-recent", () =>
                {
                    var file = items[1];
                    file.IsSubMenuOpen = true;
                    Settle();
                    Hover(ItemOf(file, "Open Recent"));
                    Shot(window, "107-menu-file-recent", "File ▸ Open Recent: the recent songs (Night Drive.nbl), Clear Menu.", "File ▸ Open Recent.", notes: Bar);
                    file.IsSubMenuOpen = false;
                });
                ((DockPanel)bar.Parent!).Children.Remove(bar);
            }
            finally
            {
                Close(window);
            }
            AfterAll();
        }
    }
}
