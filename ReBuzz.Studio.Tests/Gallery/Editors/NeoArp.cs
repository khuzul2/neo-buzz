// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Neo Arp. A part of GalleryTests: the harness and the test methods that call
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
        static void NeoArpShots(List<MachineCore> made)
        {
            Try("807-neo-arp-editor", () =>
            {
                var m = Add(made, "Neo Arp", "Arp");
                void Set(string name, int raw) => m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global).Parameters.First(p => p.Name == name).SetValue(0, raw);
                // The Steps pattern with a row of ties and accents and some transposes, a 1/16 rate with a little swing, Accent velocity, Latch on.
                Set("Pattern", 11);
                Set("Step count", 16);
                string kinds = "AOTNAOTNANTNAOTN";                         // O off, N on, T tie, A accent
                int[] trans = { 0, 0, 0, 12, 0, 0, 0, 7, 0, 12, 12, 0, -5, 0, 0, 3 };
                for (int i = 0; i < 16; i++)
                {
                    Set("Step " + (i + 1), "ONTA".IndexOf(kinds[i]));
                    Set("Step " + (i + 1) + " transpose", 12 + trans[i]);
                }
                Set("Swing", 30);
                Set("Velocity", 2);
                Set("Latch", 1);
                Core.UiHost.OpenGui(m, null);
                var editor = StudioMachineUiHost.GuiWindowOf(m);
                Assert.That(editor, Is.Not.Null, "its GUI opened");
                Dispatcher.UIThread.RunJobs();
                Wait(200);
                Shot(editor!, "807-neo-arp-editor", "Neo Arp: Pattern (Steps, with the Step count) and Clock (Rate) on top, the 16-step row as wide as the editor with ties (slim bars), accents (bright with a mark), offs (empty) and a transpose bar under each step, then Gate, Swing, Velocity (Accent) and Hold (Latch on).", "Add Neo Arp, set the Steps pattern and a step row, open its editor");
                Core.UiHost.CloseWindows(m);
            });
        }
    }
}
