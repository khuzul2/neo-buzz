// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Dye Essence. A part of GalleryTests: the harness and the test methods that call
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
        static void DyeEssenceSyncShots(List<MachineCore> made)
        {
            SyncPageShot(made, "800-dye-lfo-sync", "Dye Essence", "Dye 1", new[] { ("LFO1 sync", 5), ("LFO1 feel", 1) }, "Modulation",
                "Dye Essence, the Modulation page, LFO 1 in Sync: a dotted eighth.");
            SyncPageShot(made, "801-dye-lfo-free", "Dye Essence", "Dye 2", new[] { ("LFO1 sync", 0) }, "Modulation",
                "Dye Essence, the Modulation page, LFO 1 in Free: the rate in Hz.");
            SyncPageShot(made, "802-dye-arp-sync", "Dye Essence", "Dye 3", new[] { ("Arp mode", 1), ("Arp rate", 1), ("Arp feel", 2), ("Seq mode", 2), ("Seq rate", 2), ("Seq feel", 3) }, "Arpeggiator and Sequencer",
                "Dye Essence, the Arpeggiator and Sequencer page in Sync: a triplet sixteenth arpeggio and a quintuplet eighth sequence.");
            SyncPageShot(made, "803-dye-arp-free", "Dye Essence", "Dye 4", new[] { ("Arp mode", 1), ("Arp rate", 10), ("Arp free time", 422), ("Seq mode", 2), ("Seq rate", 10) }, "Arpeggiator and Sequencer",
                "Dye Essence, the Arpeggiator and Sequencer page in Free: the steps last a set time in ms whatever the tempo.");
        }
    }
}
