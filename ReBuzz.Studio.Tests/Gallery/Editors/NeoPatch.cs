// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Neo Patch. A part of GalleryTests: the harness and the test methods that call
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
        static void NeoPatchShots(List<MachineCore> made)
        {
            // Neo Patch's editor (docs/specs/neo-patch.md §4.5): the empty patch, the 20-node patch, a selected node with the side panel, the node menu, a refused loop.
            if (Core.MachineDLLs.ContainsKey("Neo Patch"))
            {
                void PatchShot(string id, string kind, string what, string how)
                {
                    Try(id, () =>
                    {
                        var m = Add(made, "Neo Patch", "Patch " + kind);
                        var editor = NeoPatchStudioTests.GalleryShot(kind, m);
                        Wait(200);
                        Shot(editor, id, what, how);
                        Core.UiHost.CloseWindows(m);
                    });
                }
                PatchShot("848-neo-patch-empty", "empty", "Neo Patch's editor on an empty patch: what to do next in three steps, and a button that makes a basic voice.", "Double-click a Neo Patch machine; Select all and Delete (or open a new patch).");
                PatchShot("849-neo-patch-twenty-nodes", "big20", "Neo Patch's editor on the 20-node patch: typed ports, coloured wires, per-voice nodes with a stacked edge, the macro strip below.", "Double-click a Neo Patch machine and load a patch; Fit shows all of it.");
                PatchShot("850-neo-patch-selected-node", "selected", "A selected node: its controls in real units in the side panel, with Explain How and Sound under them.", "Click a node.");
                PatchShot("851-neo-patch-node-menu", "menu", "The node menu: right-click the canvas, type to search.", "Right-click an empty part of the canvas.");
                PatchShot("852-neo-patch-refused-loop", "cycle", "A wire that would make a loop is refused: the banner names the loop and says to use a Feedback node; the loop is outlined in red.", "Drag a wire from an output back to an input upstream of it.");
            }
        }

        static void NeoPatchSyncShots(List<MachineCore> made)
        {
            if (Core.MachineDLLs.ContainsKey("Neo Patch"))
            {
                foreach (var (id, kind, what) in new[] { ("853-neo-patch-sync-delay", "sync-delay", "Neo Patch: a Delay node in Sync (a dotted eighth): the Time slider rests, the division shows with its readout, the Feel chips are live."), ("854-neo-patch-sync-lfo", "sync-lfo", "Neo Patch: an LFO node in Sync (a quarter note): the Rate slider rests and the readout says the Hz at the song's tempo.") })
                    Try(id, () =>
                    {
                        var m = Add(made, "Neo Patch", "Patch " + kind);
                        var editor = NeoPatchStudioTests.GalleryShot(kind, m);
                        Wait(200);
                        Shot(editor, id, what, "Click the node; set Timing to Sync.");
                        Core.UiHost.CloseWindows(m);
                    });
            }
        }
    }
}
