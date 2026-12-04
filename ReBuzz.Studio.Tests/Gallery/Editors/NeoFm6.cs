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
        }
    }
}
