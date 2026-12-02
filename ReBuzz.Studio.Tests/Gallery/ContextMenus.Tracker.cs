// Fork (docs/specs/ui-gallery.md): the UI gallery, the Tracker (clip) menus. A part of GalleryTests: the harness and the test methods that call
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
        static void TrackerMenuShots(MainWindow window)
        {
            Control Grid() => (Control)((dynamic)ClipView.Page.EditorControl).TrackerGrid.Body;
            ContextMenu GridMenu()
            {
                // In the grid's view (the body is as wide as all its columns, most of them scrolled away).
                var body = Grid();
                var view = (Control)((dynamic)ClipView.Page.EditorControl).TrackerGrid;
                Click(window, Centre(view, window, 0.45, 0.4), MouseButton.Right);
                var menu = body.ContextMenu;
                Assert.That(menu, Is.Not.Null, "the grid has a menu");
                if (!menu!.IsOpen) menu.Open(body);
                Settle();
                Assert.That(menu.IsOpen, Is.True, "the grid's menu opened");
                menus.Add(menu!);
                return menu!;
            }
            Try("054-clip-menu", () =>
            {
                GridMenu();
                Shot(window, "054-clip-menu", "Clip: the grid's context menu (Edit ▸, Select All, Unselect, Clip Properties…).", "Right-click in the clip grid.");
            });
            Try("055-clip-menu-edit", () =>
            {
                Hover(ItemOf(GridMenu(), "Edit"));
                Shot(window, "055-clip-menu-edit", "Clip: the grid menu's Edit ▸ (increase, interpolate, randomize, rotate, write state, undo, clipboard).", "Right-click in the clip grid ▸ Edit.");
            });
            Try("056-clip-properties", () =>
            {
                var item = GridMenu().Items.OfType<MenuItem>().First(i => (i.Header as string)?.StartsWith("Clip Properties") == true);
                DialogOnOpen(window, () => Click(window, Centre(item, window)), "056-clip-properties", "Clip Properties: name, length, rows per beat, the columns shown (the machine's own parameters).",
                    "Right-click in the clip grid ▸ Clip Properties… (Ctrl+Backspace).");
            });
            Try("057-clip-help", () =>
            {
                var help = window.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().First(b => b.Content as string == "Help");
                Click(window, Centre(help, window));
                Wait(150);
                Shot(window, "057-clip-help", "Clip: the editor's help panel (its keys).", "The clip toolbar's Help button (F1).");
                Click(window, Centre(help, window));
            });
        }
    }
}
