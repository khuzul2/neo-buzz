// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Neo Random. A part of GalleryTests: the harness and the test methods that call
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
        static void NeoRandomShots(List<MachineCore> made)
        {
            Try("864-neo-random-editor", () =>
            {
                var poly = Add(made, "Neo Poly", "Rnd Poly");
                var rnd = Add(made, "Neo Random", "Random");
                void Set(string name, int raw) => rnd.ParameterGroups.First(g => g.Type == ParameterGroupType.Global).Parameters.First(p => p.Name == name).SetValue(0, raw);
                // Load Lorenz swirl settings and attach Neo Poly's F1 cutoff target before opening the editor.
                Set("Mode", 3);          // Chaos
                Set("Rate", 528);        // ~1.10 Hz
                Set("Chaos", 920);       // 92 %
                Set("Smooth", 1000);     // 100 %
                Set("Seed", 110);
                Set("Write glide", 435); // ~20 ms
                var mod = ModulationBoard.Of(rnd)!;
                var cutoff = poly.ParameterGroups.First(g => g.Type == ParameterGroupType.Global).Parameters.First(p => p.Name == "F1 cutoff");
                Assert.That(ReBuzz.Agent.ModulationEdits.Add(Core, mod, poly, cutoff, 0, 65, bipolar: true), Is.Null);
                // Render a few ticks offline so the live scope draws an active Lorenz trajectory.
                RunTicks(24);
                Core.UiHost.OpenGui(rnd, null);
                var editor = StudioMachineUiHost.GuiWindowOf(rnd);
                Assert.That(editor, Is.Not.Null, "its GUI opened");
                Dispatcher.UIThread.RunJobs();
                Wait(200);
                Shot(editor!, "864-neo-random-editor", "Neo Random: Source (Mode Chaos, Sync, Feel, Rate, Probability, Chaos), Shape (Range, Smooth, Depth, Bias, Quantise) and Behaviour (Retrigger, Seed, Write glide) beside the live Output scope and Retrigger picker, above the Targets table with Neo Poly's F1 cutoff assigned.", "Add Neo Random, load Lorenz swirl, assign a target, open its editor");
                Core.UiHost.CloseWindows(rnd);
            });
        }
    }
}
