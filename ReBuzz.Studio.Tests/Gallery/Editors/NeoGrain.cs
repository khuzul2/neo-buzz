// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Neo Grain. A part of GalleryTests: the harness and the test methods that call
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
        static void NeoGrainShots(List<MachineCore> made)
        {
            // GRN1: Neo Grain with the Glitter Cloud preset's values set before the editor opens: the bells' waveform with the Position and Spray range on it, Grain, Pitch, Envelope and Output.
            Try("833-neo-grain-editor", () =>
            {
                var m = Add(made, "Neo Grain", "Grain");
                string[] names = { "Source", "Wave", "Grain size", "Density", "Position", "Spray", "Scan speed", "Window", "Align", "Pitch", "Pitch spray", "Reverse chance", "Pan spread", "Attack", "Decay", "Sustain", "Release", "Drone", "Seed", "Volume" };
                int[] raws = { 1, 0, 349, 904, 500, 800, 550, 2, 0, 750, 0, 0, 900, 189, 593, 700, 593, 0, 0, 924 };
                var group = m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global);
                for (int k = 0; k < names.Length; k++) group.Parameters.First(p => p.Name == names[k]).SetValue(0, raws[k]);
                Core.UiHost.OpenGui(m, null);
                var editor = StudioMachineUiHost.GuiWindowOf(m);
                Assert.That(editor, Is.Not.Null, "its GUI opened");
                Dispatcher.UIThread.RunJobs();
                Wait(200);
                Shot(editor!, "833-neo-grain-editor", "Neo Grain with the Glitter Cloud preset: the built-in bells' waveform with the Position line and the Spray range on it, then Grain (size, density, position, spray, scan, align, seed, window), Pitch, the ADSR and Output.", "Add Neo Grain, load Glitter Cloud, open its editor");
                Core.UiHost.CloseWindows(m);
            });
        }

        static void NeoGrainLiveShots(List<MachineCore> made)
        {
            // AI1b: Neo Grain with Grains from = Live and Freeze on: the live buffer drawing, the Live input section (Freeze, Amount, Mix) lit, the wave source and Scan and Align dimmed.
            Try("834-neo-grain-live-editor", () =>
            {
                var m = Add(made, "Neo Grain", "Grain");
                string[] names = { "Grains from", "Freeze", "Mix", "Amount", "Grain size", "Density", "Position", "Spray" };
                int[] raws = { 1, 1, 600, 500, 600, 600, 150, 400 };
                var group = m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global);
                for (int k = 0; k < names.Length; k++) group.Parameters.First(p => p.Name == names[k]).SetValue(0, raws[k]);
                Core.UiHost.OpenGui(m, null);
                var editor = StudioMachineUiHost.GuiWindowOf(m);
                Assert.That(editor, Is.Not.Null, "its GUI opened");
                Dispatcher.UIThread.RunJobs();
                Wait(200);
                Shot(editor!, "834-neo-grain-live-editor", "Neo Grain with Grains from set to Live and Freeze on: the display shows the rolling four-second buffer (empty here, nothing is wired in) with Position counted back from now, the Live input section (Freeze, Amount, Mix) is lit and the wave source, Scan and Align are dimmed because they do not apply.", "Add Neo Grain, set Grains from to Live, switch Freeze on, open its editor");
                Core.UiHost.CloseWindows(m);
            });
        }
    }
}
