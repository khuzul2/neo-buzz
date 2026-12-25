// Fork (docs/specs/ui-gallery.md): the UI gallery, the Arrangement context menus. A part of GalleryTests: the harness and the test methods that call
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
        /// <summary>
        /// UX42: a context menu has at most 16 rows (its commands and submenus; a separator is not a row) and is never taller than the window it opens in.
        /// Every menu the shots open goes through this.
        /// </summary>
        internal static void MenuFits(ContextMenu menu, TopLevel window, string what)
        {
            int rows = menu.Items.OfType<MenuItem>().Count();
            Assert.That(rows, Is.LessThanOrEqualTo(16), what + ": a context menu has at most 16 rows");
            Assert.That(menu.Bounds.Height, Is.LessThanOrEqualTo(window.Bounds.Height), what + ": a context menu is never taller than the window");
        }

        static void ArrangementMenuShots(MainWindow window)
        {
            // The Sequence View's menus.
            window.ShowView("Sequence");
            Settle();
            var seq = Tab<SequenceView>(window, "Arrangement");
            seq.SetArrangementMode(false);
            Settle();
            Try("210-sequence-menu", () =>
            {
                var geo = seq.Canvas.Geometry;
                var p = seq.Canvas.TranslatePoint(new Point(geo.XOf(4 * 16) + 6, geo.YOf(1) + geo.TrackHeight * 0.6), window)!.Value;
                Click(window, p);
                Click(window, p, MouseButton.Right);
                Assert.That(seq.OpenMenu?.IsOpen, Is.True);
                menus.Add(seq.OpenMenu!);
                MenuFits(seq.OpenMenu!, window, "210");
                Shot(window, "210-sequence-menu", "Sequence: the context menu on a clip, 10 rows: Add Track ▸, Track ▸ (Delete, Move, Rename Machine…), Set Time Signature…, Time ▸ (Insert and Delete Time on All Tracks), Loop ▸ (Set Loop Start and End), Clip ▸ (Color, Quick Create Clips, the audio commands), Cut, Copy, Paste, Duplicate.", "Right-click in the Sequence View (or Ctrl+Enter).");
            });
            Try("211-sequence-menu-colour", () =>
            {
                var geo = seq.Canvas.Geometry;
                var p = seq.Canvas.TranslatePoint(new Point(geo.XOf(4 * 16) + 6, geo.YOf(1) + geo.TrackHeight * 0.6), window)!.Value;
                Click(window, p, MouseButton.Right);
                menus.Add(seq.OpenMenu!);
                MenuFits(seq.OpenMenu!, window, "211");
                var clipMenu = ItemOf(seq.OpenMenu!, "Clip");
                Hover(clipMenu);
                Hover(ItemOf(clipMenu, "Color"));
                Shot(window, "211-sequence-menu-colour", "Sequence: Clip ▸ Color ▸, the clip colors.", "Right-click a clip ▸ Clip ▸ Color.");
            });
            Try("212-sequence-add-track", () =>
            {
                Click(window, Centre(seq.AddTrackButton, window));
                Assert.That(seq.OpenMenu?.IsOpen, Is.True);
                menus.Add(seq.OpenMenu!);
                MenuFits(seq.OpenMenu!, window, "212");
                Assert.That(seq.OpenMenu!.Items.OfType<MenuItem>().First().Header, Is.EqualTo("Add a Track for"), "the menu says what it lists");
                Shot(window, "212-sequence-add-track", "Sequence: the + button's menu, headed Add a Track for: the machines that have no track yet (never the Master).", "The + button above the track list.");
            });
        }
    }
}
