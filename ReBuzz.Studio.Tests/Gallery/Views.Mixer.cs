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
            Try("036-mixer-full", () =>
            {
                window.ShowView("Machines");
                var mixerWin = ReBuzz.Studio.Views.Mixer.MixerWindow.Open(Studio.Host, window);
                mixerWin.Mixer.Rebuild();
                Settle();
                try
                {
                    Shot(mixerWin, "036-mixer-full", "The Full mixer window (Option 7A): each strip with its colour bar, name and kind, inserts in signal order with + Effect, sends, pan, the fader in dB with a meter and peak hold, On, Solo, Arm and Cue; the Master's strip with its chain, its volume in dB and the peak.",
                        "Mixer button in the top bar, View ▸ Mixer Window, or clicking Master in Machines view.");
                    mixerWin.RevealMaster();
                    var masterMachine = Core.SongCore.MachinesList.First(m => m.DLL.Info.Type == MachineType.Master);
                    ReBuzz.Studio.Views.StudioSelection.For(Core).SelectMachine(masterMachine, window);
                    Settle();
                    Shot(mixerWin, "036-mixer-full-master", "The Full mixer window with the Master selected and in view.",
                        "Click or double click the Master in the Machines view.");
                }
                finally { mixerWin.Close(); Settle(); }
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
