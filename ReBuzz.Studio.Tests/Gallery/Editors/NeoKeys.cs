// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Neo Keys. A part of GalleryTests: the harness and the test methods that call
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
        static void NeoKeysShots(List<MachineCore> made)
        {
            // KEY1: Neo Keys with the Bark Drive preset's values set before the editor opens: the pickup's curve and its harmonics, the hammer, the damper, the preamp.
            Try("838-neo-keys-editor", () =>
            {
                var m = Add(made, "Neo Keys", "Keys");
                string[] names = { "Model", "Hardness", "Touch", "Velocity curve", "Pickup", "Bar and body", "Pickup select", "Decay", "Release", "Mute", "Key noise", "Drive", "Tone", "Tremolo rate", "Tremolo depth", "Auto-pan", "Volume" };
                int[] raws = { 0, 582, 800, 575, 880, 340, 2, 654, 501, 0, 380, 433, 460, 600, 0, 0, 683 };
                var group = m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global);
                for (int k = 0; k < names.Length; k++) group.Parameters.First(p => p.Name == names[k]).SetValue(0, raws[k]);
                Core.UiHost.OpenGui(m, null);
                var editor = StudioMachineUiHost.GuiWindowOf(m);
                Assert.That(editor, Is.Not.Null, "its GUI opened");
                Dispatcher.UIThread.RunJobs();
                Wait(200);
                Shot(editor!, "838-neo-keys-editor", "Neo Keys with the Bark Drive preset: the Model and pickup section with the pickup's flux curve and the harmonics it makes of a hard note, then Hammer, Decay and damper, Preamp, Tremolo and Output.", "Add Neo Keys, load Bark Drive, open its editor");
                Core.UiHost.CloseWindows(m);
            });
        }
    }
}
