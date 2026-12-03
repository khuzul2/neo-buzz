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
            MachineMenu("201-machines-menu-new-generators", view.PointOf(0.1, 0.85, window), "Machines: New ▸ Generators, the installed generators (the machine browser): the Neo machines.", "Right-click empty space ▸ New ▸ Generators.", "New", "Generators");
            MachineMenu("202-machines-menu-new-effects", view.PointOf(0.1, 0.85, window), "Machines: New ▸ Effects, the installed effects.", "Right-click empty space ▸ New ▸ Effects.", "New", "Effects");
            MachineMenu("203-machines-menu-generator", view.PointOf(demo.Bass, window), "Machines: a generator's menu (Bass, Neo Poly): Mute, Solo, Oversample, Parameters, Editor, MIDI input, Replace…, Duplicate, Clone with clips, Group, Rename, Delete, Cut, Copy, Paste.", "Right-click a generator.");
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
                    Shot(window, "208-machines-group-folded", "Machines: the same group folded to one box with its name and how many machines it holds; the wires to the machines in it end on the box. A double click opens it; right click: Rename, Unfold, Delete Group. It sits on a free place, a gap from every machine.", "Double-click the group's tab.");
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
