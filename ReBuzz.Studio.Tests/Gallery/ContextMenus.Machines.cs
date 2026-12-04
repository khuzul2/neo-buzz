// Fork (docs/specs/ui-gallery.md): the UI gallery, the Machine View context menus. A part of GalleryTests: the harness and the test methods that call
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
        // UX43: the tests' own machines stay installed (a test reaches one by its DLL name) but stay out of the browser and the menus in the pictures.
        static readonly string[] TestMachineNames =
        {
            "Test Note Echo", "Input Test", "Noise Test", "Keys Test", "Multi Test", "Guard Test", "Dye Stress", "Versioned Test", "Growing Test", "Clip Probe",
        };

        [OneTimeSetUp]
        public void HideTestMachinesFromTheBrowser() => MachineEdits.HideFromBrowser = i => TestMachineNames.Contains(i.MachineDLL?.Name);

        [OneTimeTearDown]
        public void ShowTestMachinesAgain() => MachineEdits.HideFromBrowser = null;

        static void MachineMenuShots(MainWindow window, GallerySong.Song demo)
        {
            var view = Tab<MachineView>(window, "Machines");
            void MachineMenu(string id, Point at, string what, string how, params string[] path)
            {
                Try(id, () =>
                {
                    Click(window, at, MouseButton.Right);
                    var menu = view.Canvas.OpenMenu;
                    Assert.That(menu?.IsOpen, Is.True, "a right click opens a menu");
                    menus.Add(menu!);
                    ItemsControl level = menu!;
                    foreach (var p in path)
                    {
                        var item = ItemOf(level, p);
                        Hover(item);
                        level = item;
                    }
                    Shot(window, id, what, how);
                });
            }
            MachineMenu("200-machines-menu-canvas", view.PointOf(0.1, 0.85, window), "Machines: the menu on empty space (Add Machine…, the three starters, New ▸, Paste, Unmute All, Snap, Select All, Deselect All).", "Right-click empty space in the Machine View.");
            // UX43 (D6): Add Machine… opens the browser at the click; Replace… puts the browser in replace mode for a machine.
            Try("201-machines-add-machine", () =>
            {
                Click(window, view.PointOf(0.1, 0.85, window), MouseButton.Right);
                var menu = view.Canvas.OpenMenu;
                Assert.That(menu?.IsOpen, Is.True, "a right click opens a menu");
                menus.Add(menu!);
                ItemOf(menu!, "Add Machine…").Command!.Execute(null);
                CloseMenus();
                Settle();
                Assert.That(view.Popup.IsOpen, Is.True, "Add Machine… opens the browser");
                Shot(window, "201-machines-add-machine", "Machines: Add Machine… from the empty-space menu: the machine browser opens at the click, to search every machine.", "Right-click empty space ▸ Add Machine….");
                view.Popup.Hide();
                Settle();
            });
            Try("202-machines-replace-browser", () =>
            {
                Click(window, view.PointOf(demo.Delay, window), MouseButton.Right);
                var menu = view.Canvas.OpenMenu;
                Assert.That(menu?.IsOpen, Is.True, "a right click opens a menu");
                menus.Add(menu!);
                try
                {
                    ItemOf(menu!, "Replace…").Command!.Execute(null);
                    CloseMenus();
                    Settle();
                    Shot(window, "202-machines-replace-browser", "Machines: Replace… on Delay: the browser opens in replace mode (the banner says which machine); a double click on a result replaces it.", "Right-click an effect ▸ Replace….");
                }
                finally
                {
                    view.Model.EndSwap();
                    Settle();
                }
            });
            MachineMenu("203-machines-menu-generator", view.PointOf(demo.Bass, window), "Machines: a generator's menu (Bass, Neo Poly): Mute, Solo, Oversample, Parameters, Editor, MIDI input, Replace…, Duplicate, Duplicate with Clips, Group, Rename, Delete, Cut, Copy, Paste.", "Right-click a generator.");
            MachineMenu("204-machines-menu-effect", view.PointOf(demo.Delay, window), "Machines: an effect's menu (Delay, Neo Delay): Mute, Bypass, Parameters…, Editor…, Rename…, Delete.", "Right-click an effect.");
            MachineMenu("205-machines-menu-master", view.PointOf(demo.Master, window), "Machines: the Master's menu: the same items as any machine's, with what cannot apply to the Master greyed (Mute, Bypass, Latency, Duplicate, Rename, Delete, Cut, Copy) and a tip that says why; Parameters, Signal Analysis, clear the clip indicator and Paste work.", "Right-click the Master.");
            // P6c: a machine's menu with Attributes, Cut / Copy / Paste, Search Online; groups folded, moved and renamed.
            MachineMenu("206-machines-menu-group", view.PointOf(demo.Bass, window), "Machines: a generator's menu in P6c: Attributes, Cut / Copy / Paste, Search Online and the machine's own commands after Delete; the Group submenu with New Group From Selection.", "Right-click a generator ▸ Group.", "Group");
            Try("207-machines-group-folded", () =>
            {
                var group = ReBuzz.Studio.Views.Machines.MachineEdits.NewGroup(Core, new[] { demo.Bass, demo.Delay });
                Assert.That(group, Is.Not.Null);
                try
                {
                    view.Canvas.Redraw();
                    Settle();
                    Shot(window, "207-machines-group-open", "Machines: a group of two machines drawn as a dashed frame with its name on a tab; the tab drags the group, a double click on it folds it.", "Right-click a machine ▸ Group ▸ New Group From Selection.");
                    view.Canvas.ToggleFold(group);                    // folds it, onto a free place (UX43: it landed touching Verb)
                    Settle();
                    Shot(window, "208-machines-group-folded", "Machines: the same group folded to one box with its name and how many machines it holds; the wires to the machines in it end on the box. A double click opens it; right click: Rename, Unfold, Ungroup. It sits on a free place, a gap from every machine.", "Double-click the group's tab.");
                    Click(window, view.FromCanvas(view.Canvas.FoldedBoxOf(group).Center, window), MouseButton.Right);
                    menus.Add(view.Canvas.OpenMenu!);
                    Shot(window, "209-machines-group-menu", "Machines: a folded group's menu.", "Right-click the folded group.");
                }
                finally
                {
                    CloseMenus();
                    ReBuzz.Studio.Views.Machines.MachineEdits.DeleteGroup(Core, group);
                    view.Canvas.Redraw();
                    Settle();
                }
            });
        }
    }
}
