// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Neo Space. A part of GalleryTests: the harness and the test methods that call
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
        static void NeoSpaceShots(List<MachineCore> made)
        {
            // SPC1: Neo Space's editor with a preset loaded: the room, the picture of the response with the pre-delay and the trim drawn on it,
            // the tone and the output. The response is made in the background: the shot waits for it (Busy), then plays a few blocks.
            void SpaceShot(string id, string machineName, int[] raws, string text)
            {
                Try(id, () =>
                {
                    var m = Add(made, "Neo Space", machineName);
                    string[] names = { "Room", "Wave", "Pre-delay", "Length", "Low cut", "High cut", "Width", "Reverse", "Mix", "Amount", "Output" };
                    var group = m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global);
                    for (int k = 0; k < names.Length; k++) group.Parameters.First(p => p.Name == names[k]).SetValue(0, raws[k]);
                    var inst = m.ManagedMachine!;
                    // (the host hands the values to the machine at the song's tick; the shot does not tick, so they are set on it directly)
                    string[] props = { "Room", "Wave", "PreDelay", "Length", "LowCut", "HighCut", "Width", "Reverse", "Mix", "Amount", "Output" };
                    for (int k = 0; k < props.Length; k++) inst.GetType().GetProperty(props[k])!.SetValue(inst, raws[k]);
                    var busy = inst.GetType().GetProperty("Busy")!;
                    var work = inst.GetType().GetMethod("Work")!;
                    var output = new Buzz.MachineInterface.Sample[256];
                    var input = new Buzz.MachineInterface.Sample[256];
                    for (int i = 0; i < 256; i++) input[i] = new Buzz.MachineInterface.Sample((float)(System.Math.Sin(i * 0.2) * 7000), (float)(System.Math.Sin(i * 0.2) * 7000));
                    for (int tries = 0; tries < 400 && (bool)busy.GetValue(inst)!; tries++) System.Threading.Thread.Sleep(10);
                    for (int b = 0; b < 4; b++) lock (ReBuzzCore.AudioLock) work.Invoke(inst, new object[] { output, input, 256, Buzz.MachineInterface.WorkModes.WM_READWRITE });
                    Core.UiHost.OpenGui(m, null);
                    var editor = StudioMachineUiHost.GuiWindowOf(m);
                    Assert.That(editor, Is.Not.Null, "its GUI opened");
                    Dispatcher.UIThread.RunJobs();
                    Wait(200);
                    Shot(editor!, id, text, "Add Neo Space; load a preset; open its editor.");
                    Core.UiHost.CloseWindows(m);
                });
            }
            SpaceShot("869-neo-space-editor", "Space", new[] { 6, 0, 140, 1000, 497, 800, 1400, 0, 360, 1000, 500 },
                "Neo Space with the preset \"Hall — Large Hall\" loaded: the Room section (the room, the Wave slot, Pre-delay and Length), the picture of the response (its level over time, the pre-delay as a shaded gap in front), the Tone section (low and high cut, Width, Reverse), and Output with Amount and Mix side by side, the level and the two meters.");
            SpaceShot("870-neo-space-reverse", "Space 2", new[] { 6, 0, 0, 347, 589, 1000, 1300, 1, 600, 1000, 583 },
                "Neo Space with the preset \"Effect — Reverse Swell\" loaded: Reverse on, so the picture rises to its end, and the Length line on it dims the part that is cut off.");
            SpaceShot("871-neo-space-missing-wave", "Space 3", new[] { 9, 4, 160, 1000, 0, 1000, 1000, 0, 300, 1000, 500 },
                "Neo Space with Room set to Wave and slot 5 empty: the picture shows the hall that plays instead, in its colour, and the line in the amber warning colour says that Wave 5 is not in the song.");
        }
    }
}
