// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Neo Lo Fi. A part of GalleryTests: the harness and the test methods that call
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
        static void NeoLoFiShots(List<MachineCore> made)
        {
            // LF2: the editor with a retuned preset loaded (the values are set before the editor opens), at its own Amount and at 150 %.
            void LoFiShot(string id, string machineName, int[] raws, string text)
            {
                Try(id, () =>
                {
                    var m = Add(made, "Neo Lo-Fi", machineName);
                    string[] names = { "Bits", "Dither", "Rate", "Anti-alias", "Jitter", "Hiss", "Hiss follow", "Crackle", "Crackle level", "Wow", "Wow rate", "Flutter", "Drift", "Tone", "Mix", "Output", "Amount" };
                    var group = m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global);
                    for (int k = 0; k < names.Length; k++) group.Parameters.First(p => p.Name == names[k]).SetValue(0, raws[k]);
                    Core.UiHost.OpenGui(m, null);
                    var editor = StudioMachineUiHost.GuiWindowOf(m);
                    Assert.That(editor, Is.Not.Null, "its GUI opened");
                    Dispatcher.UIThread.RunJobs();
                    Wait(200);
                    Shot(editor!, id, text, "Add Neo Lo-Fi; load a preset; open its editor.");
                    Core.UiHost.CloseWindows(m);
                });
            }
            //                            Bits Dith Rate AA  Jit Hiss Fol Crk  CrkL Wow WowR Flu Dri Tone Mix  Out  Amount
            LoFiShot("839-neo-lofi-editor", "LoFi", new[] { 1300, 1, 1000, 0, 0, 360, 0, 240, 380, 70, 202, 0, 0, 375, 1000, 500, 500 },
                "Neo Lo-Fi with the retuned preset \"Vinyl — Dusty vinyl\" loaded: the four sections (Crush with the picture of a sine through the hold and the bit reduction, Noise, Motion, Output with Amount and Mix side by side, Amount first, over Tone and Output).");
            LoFiShot("840-neo-lofi-amount", "LoFi 2", new[] { 400, 0, 562, 0, 100, 0, 0, 0, 300, 0, 402, 0, 0, 500, 1000, 458, 750 },
                "Neo Lo-Fi with the retuned preset \"Crush — Crushed drums\" at an Amount of 150 %: the picture shows the crush the Amount makes (fewer bits, a lower hold) rather than the stored settings.");
        }
    }
}
