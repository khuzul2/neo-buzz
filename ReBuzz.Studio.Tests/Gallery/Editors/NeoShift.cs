// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Neo Shift. A part of GalleryTests: the harness and the test methods that call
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
        static void NeoShiftShots(List<MachineCore> made)
        {
            // SHF1: Neo Shift's editor with a preset loaded (the values are set before the editor opens): the spectrum with the picture of the shift
            // (the input's line moved, or the carrier), the mode tabs with the mode's page, Follow notes and Root, and Output.
            void ShiftShot(string id, string machineName, int[] raws, string text)
            {
                Try(id, () =>
                {
                    var m = Add(made, "Neo Shift", machineName);
                    string[] names = { "Mode", "Pitch", "Fine", "Quality", "Window", "Stereo detune", "Shift", "Shift fine", "Feedback", "Spread", "Carrier", "Shape", "Depth", "Follow notes", "Root", "Low cut", "High cut", "Mix", "Amount", "Output" };
                    var group = m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global);
                    for (int k = 0; k < names.Length; k++) group.Parameters.First(p => p.Name == names[k]).SetValue(0, raws[k]);
                    Core.UiHost.OpenGui(m, null);
                    var editor = StudioMachineUiHost.GuiWindowOf(m);
                    Assert.That(editor, Is.Not.Null, "its GUI opened");
                    Dispatcher.UIThread.RunJobs();
                    Wait(200);
                    Shot(editor!, id, text, "Add Neo Shift; load a preset; open its editor.");
                    Core.UiHost.CloseWindows(m);
                });
            }
            ShiftShot("865-neo-shift-pitch", "Shift", new[] { 0, 12, 100, 0, 50, 0, 2000, 500, 500, 0, 4286, 0, 1000, 0, 60, 239, 1000, 1000, 500, 500 },
                "Neo Shift with the preset \"Pitch — Octave Down\" loaded: the spectrum (in and out) with the input's line moved an octave down over it in the overlay colour and the legend In · Shifted · Out, the Pitch tab selected (Pitch, Fine, Stereo detune, Quality, Window), Follow notes and Root (dimmed: Follow notes is off), and Output (Amount, Mix, Output, the cuts, the captioned meters at the right edge).");
            ShiftShot("866-neo-shift-frequency", "Shift 2", new[] { 1, 12, 100, 0, 30, 0, 2045, 500, 921, 0, 4286, 0, 1000, 0, 60, 0, 673, 700, 500, 500 },
                "Neo Shift with the preset \"Frequency — Rising Barber Pole\" loaded: the Frequency tab (Shift, Shift fine, Feedback, Spread) and the input's line moved 45 Hz up.");
            ShiftShot("867-neo-shift-ring", "Shift 3", new[] { 2, 12, 100, 0, 30, 0, 2000, 500, 500, 0, 4410, 0, 1000, 0, 60, 0, 804, 1000, 500, 500 },
                "Neo Shift with the preset \"Ring — Metal Bell\" loaded: the Ring tab (Carrier, Shape, Depth) and the carrier's marker line on the spectrum at 523 Hz; the legend reads In · Carrier · Out.");
        }
    }
}
