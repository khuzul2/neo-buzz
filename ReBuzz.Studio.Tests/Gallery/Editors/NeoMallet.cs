// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Neo Mallet. A part of GalleryTests: the harness and the test methods that call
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
        static void NeoMalletShots(List<MachineCore> made)
        {
            // MAL1: Neo Mallet with the Church Bell preset's values set before the editor opens: the Bell model's mode drawing, the exciter, decay and damping.
            Try("843-neo-mallet-editor", () =>
            {
                var m = Add(made, "Neo Mallet", "Mallet");
                string[] names = { "Model", "Hardness", "Position", "Velocity to hardness", "Mallet noise", "Decay", "Damping tilt", "Brightness", "Release damping", "Modes", "Stretch", "Inharmonicity", "Tremolo rate", "Tremolo depth", "Stereo spread", "Volume" };
                int[] raws = { 5, 770, 700, 600, 150, 940, 150, 500, 952, 10, 500, 0, 691, 0, 300, 786 };
                var group = m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global);
                for (int k = 0; k < names.Length; k++) group.Parameters.First(p => p.Name == names[k]).SetValue(0, raws[k]);
                Core.UiHost.OpenGui(m, null);
                var editor = StudioMachineUiHost.GuiWindowOf(m);
                Assert.That(editor, Is.Not.Null, "its GUI opened");
                Dispatcher.UIThread.RunJobs();
                Wait(200);
                Shot(editor!, "843-neo-mallet-editor", "Neo Mallet with the Church Bell preset: the Bell model picker and its mode drawing (a line per mode on a log axis, height = gain at the strike position), then Exciter, Decay and damping, Tremolo and Output.", "Add Neo Mallet, load Church Bell, open its editor");
                Core.UiHost.CloseWindows(m);
            });
        }

        static void NeoMalletResonatorShots(List<MachineCore> made)
        {
            // AI1b: Neo Mallet with Source = Resonator (the Tuned Drum Ring settings): the Resonator section is live (Source, Mix, Amount) and the exciter is dimmed.
            Try("844-neo-mallet-resonator-editor", () =>
            {
                var m = Add(made, "Neo Mallet", "Mallet");
                string[] names = { "Model", "Decay", "Damping tilt", "Brightness", "Release damping", "Source", "Mix", "Amount" };
                int[] raws = { 2, 560, 600, 575, 700, 1, 450, 500 };
                var group = m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global);
                for (int k = 0; k < names.Length; k++) group.Parameters.First(p => p.Name == names[k]).SetValue(0, raws[k]);
                Core.UiHost.OpenGui(m, null);
                var editor = StudioMachineUiHost.GuiWindowOf(m);
                Assert.That(editor, Is.Not.Null, "its GUI opened");
                Dispatcher.UIThread.RunJobs();
                Wait(200);
                Shot(editor!, "844-neo-mallet-resonator-editor", "Neo Mallet with Source set to Resonator and Mix at 45 %: the audio wired into the machine rings one body for each held note; the Resonator section (Source, Amount, Mix) is lit and the mallet's contact knobs (Hardness, Velocity to hardness, Mallet noise) are dimmed because they do not apply; Position still does.", "Add Neo Mallet, set Source to Resonator, open its editor");
                Core.UiHost.CloseWindows(m);
            });
        }
    }
}
