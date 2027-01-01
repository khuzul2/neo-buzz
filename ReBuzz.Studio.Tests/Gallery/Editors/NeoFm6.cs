// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Neo Fm6. A part of GalleryTests: the harness and the test methods that call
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
        static void NeoFm6Shots(GallerySong.Song demo, List<MachineCore> made)
        {
            P5aShot(demo, made, "830-editor-neo-fm6-operator-4", "Neo FM6", (w, m) =>
            {
                var tiles = EditorPart(w, "InteractiveGraph", "Operator overview");
                ClickIn(w, tiles, 3.5 * tiles.Bounds.Width / 6, 32);   // UX27: the tiles share the row's width
            }, "Neo FM6's editor with operator 4 open (P5a): the six operators as tiles (role in the algorithm, frequency, level now), one open below.", "Double-click Neo FM6, then a tile (or the digits 1 to 6).");
            NeoFm6DrawnShots(made);
        }

        /// <summary>The drawn envelopes (#360): one operator's in its panel, and the Large View of an operator and of the pitch.</summary>
        static void NeoFm6DrawnShots(List<MachineCore> made)
        {
            MachineCore m = null;
            void Shot1(string id, string button, string what, string how) => Try(id, () =>
            {
                m ??= Add(made, "Neo FM6", "FM6 Drawn");
                string envelopes = "0,-96 0.004,0,-0.3 0.35,-18,0.2 0.6,-6,0.4 0.95,-30 1.4,-96 hold:4 loop:2|0,-96 0.02,0,-0.5 1.1,-96 hold:1|0,-96 0.3,-4 0.9,-10 1.2,-96 hold:2";
                int at = 0;
                foreach (var text in envelopes.Split('|'))
                {
                    string file = Path.GetTempFileName();
                    File.WriteAllText(file, text);
                    var set = m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global).Parameters;
                    m.ManagedMachine.GetType().GetMethod("ImportData")!.Invoke(m.ManagedMachine, new object[] { "fm6_envelope", file, ++at, (System.Action<int, int>)((p, v) => set[p].SetValue(0, v)) });
                    File.Delete(file);
                }
                Core.UiHost.OpenGui(m, null);
                var editor = StudioMachineUiHost.GuiWindowOf(m)!;
                Dispatcher.UIThread.RunJobs();
                if (button != null)
                {
                    var b = EditorPart(editor, "ActionButton", button);
                    ClickIn(editor, b, b.Bounds.Width / 2, b.Bounds.Height / 2);
                }
                Dispatcher.UIThread.RunJobs();
                Wait(200);
                Shot(editor, id, what + KeyboardUnder(m), how);
                Core.UiHost.CloseWindows(m);
            });
            Shot1("830b-editor-neo-fm6-drawn", null, "Neo FM6 with operator 1's envelope drawn (#360): points, a bent segment, the Loop and Hold flags, and beside it Shapes, Loop, Freehand, Time and Depth.", "In Neo FM6, click the line of an operator's envelope, or choose Envelope: Drawn.");
            Shot1("830c-editor-neo-fm6-large-view", "Operator 1 envelope, large view", "Neo FM6's Large View (#360): operator 1's envelope over the top row, the other operators' faintly behind it, with every drawing tool.", "In Neo FM6, Large View beside an operator's Envelope switch.");
        }
    }
}
