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
        static void ArrangementMenuShots(MainWindow window)
        {
            // The Sequence View's menus.
            window.ShowView("Sequence");
            Settle();
            var seq = Tab<SequenceView>(window, "Arrangement");
            Try("210-sequence-menu", () =>
            {
                var geo = seq.Canvas.Geometry;
                var p = seq.Canvas.TranslatePoint(new Point(geo.XOf(4 * 16) + 6, geo.YOf(1) + geo.TrackHeight * 0.6), window)!.Value;
                Click(window, p);
                Click(window, p, MouseButton.Right);
                Assert.That(seq.OpenMenu?.IsOpen, Is.True);
                menus.Add(seq.OpenMenu!);
                Shot(window, "210-sequence-menu", "Sequence: the context menu on a clip (Add Track ▸, Delete/Move Track, Set Start/End, Time Signature…, Insert/Delete, Color ▸, Rename Machine…, Quick Create Clips ▸, Cut/Copy/Paste).", "Right-click in the Sequence View (or Ctrl+Enter).");
            });
            Try("211-sequence-menu-colour", () =>
            {
                var geo = seq.Canvas.Geometry;
                var p = seq.Canvas.TranslatePoint(new Point(geo.XOf(4 * 16) + 6, geo.YOf(1) + geo.TrackHeight * 0.6), window)!.Value;
                Click(window, p, MouseButton.Right);
                menus.Add(seq.OpenMenu!);
                Hover(ItemOf(seq.OpenMenu!, "Color"));
                Shot(window, "211-sequence-menu-colour", "Sequence: Color ▸, the clip colours.", "Right-click a clip ▸ Color.");
            });
            Try("212-sequence-add-track", () =>
            {
                Click(window, Centre(seq.AddTrackButton, window));
                Assert.That(seq.OpenMenu?.IsOpen, Is.True);
                menus.Add(seq.OpenMenu!);
                Shot(window, "212-sequence-add-track", "Sequence: the + button's menu, a track for one of the song's machines.", "The + button above the track list.");
            });
        }
    }
}
