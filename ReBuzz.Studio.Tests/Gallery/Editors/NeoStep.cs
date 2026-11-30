// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Neo Step. A part of GalleryTests: the harness and the test methods that call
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
        static void NeoStepShots(List<MachineCore> made)
        {
            SyncPageShot(made, "875-neo-step-sync", "Neo Step", "Step", new[] { ("Steps", 8), ("Rate", 3), ("Feel", 2), ("Glide", 300), ("Step 1", 1000), ("Step 3", 600), ("Step 5", 800), ("Step 7", 400) }, null,
                "Neo Step in Sync: Rate 1/16 with the Feel Triplet (the shared tempo-time control: the knob steps through the divisions and reads the note, a Free | Sync switch under it, the Feel picker beside it).");
            SyncPageShot(made, "876-neo-step-free", "Neo Step", "Step 2", new[] { ("Steps", 8), ("Rate", 14), ("Free time", 422), ("Step 1", 1000), ("Step 3", 600), ("Step 5", 800), ("Step 7", 400) }, null,
                "Neo Step in Free: Rate Free, the knob reads the step time in ms and the Feel is greyed.");
        }
    }
}
