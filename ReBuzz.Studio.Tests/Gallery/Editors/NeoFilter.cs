// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Neo Filter. A part of GalleryTests: the harness and the test methods that call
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
        static void NeoFilterShots(List<MachineCore> made)
        {
            // P5b (ux-overhaul.md): drag-to-modulate and the Samples view.
            Try("827-modulation-ring-and-drop-targets", () =>
            {
                var lfo = Add(made, "Neo LFO", "LFO");
                var filter = Add(made, "Neo Filter", "Filter");
                var mod = ModulationBoard.Of(lfo)!;
                Assert.That(ReBuzz.Agent.ModulationEdits.Add(Core, mod, filter, filter.ParameterGroups.First(g => g.Type == ParameterGroupType.Global).Parameters.First(p => p.Name == "Cutoff"), 0, 60), Is.Null);
                Core.UiHost.OpenGui(filter, null);
                var editor = StudioMachineUiHost.GuiWindowOf(filter)!;
                ModulationBoard.BeginDrag(mod);          // a drag in progress: every knob that takes a modulator is outlined
                Dispatcher.UIThread.RunJobs();
                Wait(200);
                Shot(editor, "827-modulation-ring-and-drop-targets", "Neo Filter's editor while a modulator is dragged (P5b): every knob is outlined as a drop target, and Cutoff carries the ring of the modulation already on it (the arc is where it reaches, the tick the value you set).", "Press a modulator's output handle (in its editor, its device view or on its box on the canvas) and drag it over a knob.");
                ModulationBoard.EndDrag(null);
                Core.UiHost.CloseWindows(filter);
            });
            // EXT1 (#190): Neo Filter's Vowel type in the editor, and the same editor in another type with the vowel controls dimmed.
            Try("828-editor-neo-filter-vowel", () =>
            {
                var m = Add(made, "Neo Filter", "Vowel Filter");
                m.GetPreset("Vowel — Choir Ah").Apply(m, true);
                Dispatcher.UIThread.RunJobs();
                Core.UiHost.OpenGui(m, null);
                var editor = StudioMachineUiHost.GuiWindowOf(m);
                Assert.That(editor, Is.Not.Null, "its GUI opened");
                Wait(300);
                Shot(editor!, "828-editor-neo-filter-vowel", "Neo Filter's editor in the Vowel type (EXT1) with the Choir Ah preset: the Vowel section (Voice, the vowel and its formant curve, Vowel, Vowel mod) is live and Slope, which the Vowel type does not use, is dimmed.", "Neo Filter: Type = Vowel (or the preset Vowel — Choir Ah), then its editor.");
                Core.UiHost.CloseWindows(m);
            });
            Try("829-editor-neo-filter-vowel-dimmed", () =>
            {
                var m = Add(made, "Neo Filter", "Ladder Filter");
                m.GetPreset("Sweep — Ladder Low-Pass (1 Bar)").Apply(m, true);
                Dispatcher.UIThread.RunJobs();
                Core.UiHost.OpenGui(m, null);
                var editor = StudioMachineUiHost.GuiWindowOf(m);
                Assert.That(editor, Is.Not.Null, "its GUI opened");
                Wait(300);
                Shot(editor!, "829-editor-neo-filter-vowel-dimmed", "Neo Filter's editor in a ladder type (EXT1): the Vowel section is dimmed and does not take the pointer until Type is Vowel.", "Neo Filter: any Type but Vowel, then its editor.");
                Core.UiHost.CloseWindows(m);
            });
        }
    }
}
