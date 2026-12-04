// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Neo Pulse. A part of GalleryTests: the harness and the test methods that call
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
        static void NeoPulseShots(List<MachineCore> made)
        {
            Try("863-neo-pulse-editor", () =>
            {
                var m = Add(made, "Neo Pulse", "Pulse");
                void Set(string name, int raw) => m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global).Parameters.First(p => p.Name == name).SetValue(0, raw);
                // Four on the floor — Euclidean hats (5 active lanes with accents and swing) plus a few ticks playing so live step indicators light up.
                Set("Rate", 4);
                Set("Swing", 12);
                Set("Seed", 101);
                Set("L1 steps", 16); Set("L1 pulses", 4); Set("L1 note", 36);
                Set("L2 steps", 16); Set("L2 pulses", 2); Set("L2 rotation", 4); Set("L2 note", 38);
                Set("L3 steps", 16); Set("L3 pulses", 11); Set("L3 accent pulses", 4); Set("L3 note", 42);
                Set("L4 steps", 16); Set("L4 pulses", 3); Set("L4 rotation", 2); Set("L4 chance", 75); Set("L4 note", 46);
                Set("L5 steps", 16); Set("L5 pulses", 5); Set("L5 rotation", 1); Set("L5 chance", 60); Set("L5 note", 37);
                Core.Playing = true;
                RunTicks(6);
                Core.UiHost.OpenGui(m, null);
                var editor = StudioMachineUiHost.GuiWindowOf(m);
                Assert.That(editor, Is.Not.Null, "its GUI opened");
                Dispatcher.UIThread.RunJobs();
                Wait(200);
                Shot(editor!, "863-neo-pulse-editor", "Neo Pulse: Clock & Probability (Rate, Feel, Swing, Fill chance, Humanize time and velocity, Seed) above the eight-lane Euclidean step strips (hits, accents, live playing step, inline Steps, Pulses, Rotation, Chance, Note and Divider) and the synced Lane 1..8 detail panel.", "Add Neo Pulse, load Four on the floor — Euclidean hats, play and open its editor");
                Core.Playing = false;
                Core.UiHost.CloseWindows(m);
            });
        }
    }
}
