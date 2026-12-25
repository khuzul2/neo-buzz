// Fork (docs/specs/ui-gallery.md), UX50: the UI gallery's coverage shots, the screens of the app that had none: the inspector: a wire, a track, snapshots with a diff. A part of GalleryTests:
// the harness and the other test methods are in GalleryTests.cs; the test method that calls these shots is in Coverage.cs.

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
using BuzzGUI.Interfaces;
using ReBuzz.Audio;
using ReBuzz.Core;
using ReBuzz.Core.Session;
using ReBuzz.Gallery;
using ReBuzz.Studio.Parameters;
using ReBuzz.Studio.Shell;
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
        /// <summary>UX50: the inspector with a wire, a track and snapshots with a diff.</summary>
        static void CoverInspector(MainWindow window, GallerySong.Song demo)
        {
            var selection = ReBuzz.Studio.Views.StudioSelection.For(Core);
            Try("650-inspector-wire-selected", () =>
            {
                window.Detail.Close();
                window.ShowView("Machines");
                var machines = Tab<MachineView>(window, "Machines");
                selection.SelectMachine(demo.Verb, window);
                Settle();
                var wire = demo.Delay.Outputs.First(o => o.Destination == demo.Verb);
                Click(window, machines.ArrowOf(wire, window), MouseButton.Right);
                Settle();
                CoverShot(window, "650-inspector-wire-selected", "The Machine View with the Delay to Verb wire opened (its amp and pan popup).", "Right-click a wire's arrow in Machines view.");
            });
            Try("651-inspector-track-selected", () =>
            {
                window.ShowView("Session");
                Settle();
                selection.Set(demo.Bass, null, window);
                window.Detail.ShowDevice();
                Settle();
                window.RefreshNow();
                Settle();
                CoverShot(window, "651-inspector-track-selected", "Session with the Bass track selected and Detail ▸ Device showing its parameters.", "Click a track's header in Session, with Detail ▸ Device open.");
                window.Detail.Close();
                selection.Clear(window);
            });
            Try("652-inspector-snapshots-diff", () =>
            {
                WithSnapshots(window, 3, ids =>
                {
                    var hw = ReBuzz.Studio.Views.Inspector.HistoryWindow.Current!;
                    var section = hw.History.Snapshots;
                    section.MarkA(ids[0]);
                    section.MarkB(ids[2]);
                    section.Select(ids[2]);
                    string diff = section.ShowDiff();
                    Settle();
                    CoverShot(hw, "652-inspector-snapshots-diff", "History & Snapshots with three snapshots, A and B set, and the diff between them written under the list (" + (diff.Length > 60 ? diff.Substring(0, 60).Replace('\n', ' ') + "…" : diff) + ").", "History & Snapshots, a snapshot's \u22EF menu \u25B8 Set as A, Set as B, then Compare.");
                });
            });
            Settle();
        }
    }
}
