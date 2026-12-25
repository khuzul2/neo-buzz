// Fork (docs/specs/ui-gallery.md): the UI gallery, the start screens of an empty song. A part of GalleryTests: the harness and the test methods that call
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
        static void StartShots(MainWindow window)
        {
            Try("010-start-empty", () => Shot(window, "010-start-empty", "The main window on a new, empty song: transport bar, view tabs (Machines selected), the Master alone, status line.",
                $"Start {Product.Name} (or File ▸ New, ⌘N).", song: "none (new song)", notes: Headless));
            Try("011-start-sequence-empty", () => { window.ShowView("Sequence"); Shot(window, "011-start-sequence-empty", "The Sequence tab on a new song: no tracks yet.", "F4, or the Sequence tab.", song: "none (new song)"); });
            Try("012-start-session-empty", () => { window.ShowView("Session"); Shot(window, "012-start-session-empty", "The Session tab on a new song: an empty launch grid with its toolbar and mixer.", "Ctrl+Tab, or the Session tab.", song: "none (new song)"); });
            Try("013-start-clip-empty", () => { window.ShowView("Clip"); Shot(window, "013-start-clip-empty", "The Tracker docked in the detail panel on a new song: no machine with clips yet (P3a).", "Cmd+4, Alt+Cmd+D, or the Tracker button under the view.", song: "none (new song)"); });
            Try("015-start-tracker-maximised", () => { window.Detail.Show(true); Shot(window, "015-start-tracker-maximised", "The Tracker maximised over the window (P3a).", "F2, Shift+Cmd+F, or the button in the detail bar.", song: "none (new song)"); });
            Try("017-start-machine-starters", () => { window.ShowView("Machines"); Shot(window, "017-start-machine-starters", "The Machine View on a new song (P3d): the starters Neo Poly, Neo Drums and Neo Wave one click each, and the hint to double-click or press the Add Machine key to search.", "Open a new song.", song: "none (new song)"); });
            Try("016-start-browser", () => { window.Detail.Close(); window.ShowView("Machines"); window.Browser.Open(); Shot(window, "016-start-browser", "The browser on the left (P3a): a search box over the installed machines, the clips of the selection first.", "Alt+Cmd+B, or the rail's button.", song: "none (new song)"); window.Browser.Close(); });
            Try("014-start-notes-empty", () => { window.ShowView("Song Notes"); Settle(); var nw = ReBuzz.Studio.Views.Notes.SongNotesWindow.Current!; Shot(nw, "014-start-notes-empty", "The Song Notes window on a new song: the empty notes editor and its toolbar.", "F10, or Notes in the top view strip.", song: "none (new song)"); nw.Close(); Settle(); });

            // P3i: every view of an empty song shows a next step; then the views of a song with a track and nothing in it.
            Try("018-start-piano-roll-empty", () => { window.Detail.ShowPage(true, false); Shot(window, "018-start-piano-roll-empty", "The piano roll on a new song (P3i): no machine to edit, so the starters and Add machine… are the next step, as in the Tracker.", "Alt+Cmd+R.", song: "none (new song)"); });
            Try("019-start-device-empty", () => { ReBuzz.Studio.Views.StudioSelection.For(Core).Clear(window); window.Detail.ShowDevice(); Shot(window, "019-start-device-empty", "The device view on a new song (P3i): no machine selected; the starters and Add machine….", "Alt+Cmd+5.", song: "none (new song)"); });
            Try("029-start-history-empty", () => { window.Detail.Close(); window.ShowHistory(); Settle(); var hw = ReBuzz.Studio.Views.Inspector.HistoryWindow.Current!; Shot(hw, "029-start-history-empty", "History & Snapshots on a new song: nothing done yet, and the first step to make.", "Alt+Cmd+H, or History in the top view strip.", song: "none (new song)"); hw.Close(); Settle(); });
            Try("034-start-sequence-nothing-arranged", () =>
            {
                // A starter comes with its first clip, placed on its track; this shot (and 044 and 046) show the states their names say, so
                // the clip goes (undoable: it is the "nothing arranged", "no clips" and "no clips" a person reaches by deleting it).
                var poly = ReBuzz.Studio.Shell.EmptyStates.AddStarter(Core, "Neo Poly");
                Settle();
                poly.DeleteClip(poly.Clips[0]);
                Settle();
                window.ShowView("Sequence");
                window.Tabs.Items.OfType<TabItem>().Select(t => t.Content).OfType<ReBuzz.Studio.Views.Sequence.SequenceView>().First().RefreshEmpty();
                Settle();
                Shot(window, "034-start-sequence-nothing-arranged", "The Sequence tab after the Neo Poly starter and its clip deleted (P3i): it has its track and nothing placed on it; the step is a new clip on the track.", "Click the Neo Poly starter, then the Sequence tab.", song: "new song with Neo Poly");
            });
            Try("044-start-session-no-clips", () => { window.ShowView("Session"); Shot(window, "044-start-session-no-clips", "The Session tab after the Neo Poly starter (P3i): a track and no clip; the step is Create a clip, or a double click on a slot.", "Click the Neo Poly starter, then the Session tab.", song: "new song with Neo Poly"); });
            Try("046-start-tracker-no-clips", () => { window.Detail.ShowPage(false, false); Shot(window, "046-start-tracker-no-clips", "The Tracker on a machine with no clips (P3i): New clip is the next step.", "Select a machine that has no clip, then the Tracker.", song: "new song with Neo Poly"); });
        }
    }
}
