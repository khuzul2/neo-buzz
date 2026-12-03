// Fork (docs/specs/ui-gallery.md): the UI gallery, the Mixer. A part of GalleryTests: the harness and the test methods that call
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
        static void MixerShots(MainWindow window)
        {
            Try("036-mixer-compact", () =>
            {
                // MX1 (ux-overhaul.md §11): the one mixer. Compact below a view (Detail > Mixer), Full over the window.
                window.ShowView("Machines");
                window.Detail.ShowMixer();
                Settle();
                Shot(window, "036-mixer-compact", "Detail > Mixer, Compact (MX1): a strip for every track, group (members before it, ▾ folds them) and return, then the Master: name with its track colour, volume fader with meter, pan, On, Solo and Arm.",
                    "Alt+Cmd+6, the Mixer button under the view, or a click on the Master.");
            });
            Try("036-mixer-full", () =>
            {
                window.Detail.ShowMixer(maximise: true);
                window.Detail.MixerPage.Rebuild();
                Settle();
                Shot(window, "036-mixer-full", "The Full mixer (MX1): each strip with its colour bar, name and kind, inserts in signal order with + Effect, sends, pan, the fader in dB with a meter and peak hold, On, Solo, Arm and Cue; the Master's strip with its chain, its volume in dB and the peak.",
                    "Shift+Cmd+F on Detail > Mixer, ⤢ in the detail bar, or a double click on the Master.");
                // UX40 (A-029): the strips now share the panel's width, so there is nothing to scroll; the shot is of the Master selected (its outline) and in view.
                window.Detail.MixerPage.RevealMaster();
                var masterMachine = Core.SongCore.MachinesList.First(m => m.DLL.Info.Type == MachineType.Master);
                ReBuzz.Studio.Views.StudioSelection.For(Core).SelectMachine(masterMachine, window);
                Settle();
                Shot(window, "036-mixer-full-master", "The Full mixer with the Master selected and in view (MX1): its chain's inserts, the volume in dB, the peak and the cue output.",
                    "A double click on the Master in the Machines view.");
            });
            Try("036-master-device-db", () =>
            {
                window.Detail.Close();
                var master = Core.SongCore.MachinesList.First(m => m.DLL.Info.Type == MachineType.Master);
                ReBuzz.Studio.Views.StudioSelection.For(Core).SelectMachine(master, window);
                window.Detail.ShowDevice();
                Settle();
                Shot(window, "036-master-device-db", "The Master's device page (MX1): its Volume in dB, as the mixer shows it (0.0 dB at full, -inf dB at the bottom).",
                    "Select the Master, Alt+Cmd+5.");
                window.Detail.Close();
                Settle();
            });
        }
    }
}
