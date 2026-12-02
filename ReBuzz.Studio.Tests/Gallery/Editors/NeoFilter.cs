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
            // EXT1 (#190) and UX13: Neo Filter's editor in each family of types. Params.def's `when` lines decide which controls are lit
            // (Slope: the state-variable low-pass, band-pass, high-pass and notch; Vowel, Voice and Vowel mod: the Vowel type) and the rest dim.
            Try("828-editor-neo-filter-vowel", () =>
            {
                var m = Add(made, "Neo Filter", "Vowel Filter");
                m.GetPreset("Vowel — Choir Ah").Apply(m, true);
                var editor = OpenFilter(m);
                CheckLit(editor, slope: false, vowel: true);
                Shot(editor, "828-editor-neo-filter-vowel", "Neo Filter's editor in the Vowel type (EXT1) with the Choir Ah preset: Voice, the vowel and its formant curve, Vowel and Mod are live, and Slope, which the Vowel type does not use, is dimmed (its `when` line in Params.def).", "Neo Filter: Type = Vowel (or the preset Vowel — Choir Ah), then its editor.");
                Core.UiHost.CloseWindows(m);
            });
            Try("829-editor-neo-filter-vowel-dimmed", () =>
            {
                var m = Add(made, "Neo Filter", "Ladder Filter");
                m.GetPreset("Sweep — Ladder Low-Pass (1 Bar)").Apply(m, true);
                var editor = OpenFilter(m);
                CheckLit(editor, slope: false, vowel: false);
                Shot(editor, "829-editor-neo-filter-vowel-dimmed", "Neo Filter's editor in a ladder type (EXT1, UX13): Slope, which the ladder does not have, and the Vowel controls are dimmed and do not take the pointer; the response, the filter's knobs on one row, the envelope, the LFO and Output are live.", "Neo Filter: Type = Ladder 24 or Ladder 12, then its editor.");
                Core.UiHost.CloseWindows(m);
            });
            Try("830-editor-neo-filter-state-variable", () =>
            {
                var m = Add(made, "Neo Filter", "State Variable Filter");
                SetFilterType(m, 3);   // SVF BP
                var editor = OpenFilter(m);
                CheckLit(editor, slope: true, vowel: false);
                Shot(editor, "830-editor-neo-filter-state-variable", "Neo Filter's editor in a state-variable type (UX13), here the band-pass: Slope is live (12 or 24 dB/oct) and the Vowel controls are dimmed.", "Neo Filter: Type = SVF LP, SVF BP, SVF HP or SVF Notch, then its editor.");
                Core.UiHost.CloseWindows(m);
            });
            Try("831-editor-neo-filter-peak", () =>
            {
                var m = Add(made, "Neo Filter", "Peak Filter");
                SetFilterType(m, 6);   // SVF Peak
                var editor = OpenFilter(m);
                CheckLit(editor, slope: false, vowel: false);
                Shot(editor, "831-editor-neo-filter-peak", "Neo Filter's editor in the SVF Peak type (UX13): the peak has no slope, so Slope is dimmed along with the Vowel controls, though it is a state-variable type.", "Neo Filter: Type = SVF Peak, then its editor.");
                Core.UiHost.CloseWindows(m);
            });
        }

        static void SetFilterType(MachineCore m, int type) =>
            m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global).Parameters.First(p => p.Name == "Type").SetValue(0, type);

        static Window OpenFilter(MachineCore m)
        {
            Dispatcher.UIThread.RunJobs();
            Core.UiHost.OpenGui(m, null);
            var editor = StudioMachineUiHost.GuiWindowOf(m);
            Assert.That(editor, Is.Not.Null, "its GUI opened");
            Wait(300);
            return editor!;
        }

        /// <summary>The dimmed face is drawn (UX13): Slope and the Vowel controls are lit or dimmed (Tokens.DimmedOpacity) as the type's `when` lines say.</summary>
        static void CheckLit(Window editor, bool slope, bool vowel)
        {
            Control Find(string kind, string name) => editor.GetVisualDescendants().OfType<Control>()
                .First(c => c.GetType().Name == kind && Avalonia.Automation.AutomationProperties.GetName(c) == name);
            void Expect(Control c, bool lit, string what)
            {
                Assert.That(c.Opacity, Is.EqualTo(lit ? 1.0 : 0.7).Within(1e-6), what + (lit ? " is lit" : " is dimmed"));
                Assert.That(c.IsHitTestVisible, Is.EqualTo(lit), what + (lit ? " takes the pointer" : " is left alone"));
            }
            Expect(Find("ParamChoice", "Slope"), slope, "Slope");
            Expect(Find("ParamChoice", "Voice"), vowel, "Voice");
            Expect(Find("ParamKnob", "Vowel"), vowel, "Vowel");
            Expect(Find("ParamKnob", "Mod"), vowel, "Mod");
            Expect(Find("ParamKnob", "Cutoff"), true, "Cutoff");
        }
    }
}
