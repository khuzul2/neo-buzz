// Fork (docs/specs/ui-gallery.md): the UI gallery, the editor shots of Neo Poly. A part of GalleryTests: the harness and the test methods that call
// these shots, in their order, are in GalleryTests.cs.

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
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
        static void NeoPolyShots(GallerySong.Song demo, List<MachineCore> made)
        {
            P5aShot(demo, made, "855-editor-neo-poly-modulation", "Neo Poly", (w, m) =>
            {
                // UX26: one strip (Full | Acid) and, inside Full, the segmented switch Synth | Modulation: its second segment.
                var switcher = w.GetVisualDescendants().OfType<Control>().Single(c => c.GetType().Name == "PageSwitch");
                ClickIn(w, switcher, 150, 10);
            }, "Neo Poly's editor on its Modulation page (UX26): the mod envelope and the two LFOs over the modulation matrix, a table with one header row (Source, Destination, Amount) at the page's width; Synth is the other page of the segmented switch.", "Double-click Neo Poly, then Modulation in the switch under the tabs (or Right on it).");
            // FU2: the Acid view shows an acid preset (a patch that uses the acid controls), and the Synth page of the same patch is a shot of its own.
            Try("856-editor-neo-poly-acid-view", () =>
            {
                var m = Add(made, "Neo Poly", "Acid Poly");
                m.GetPreset("Acid — Squelch").Apply(m, true);
                Dispatcher.UIThread.RunJobs();
                Core.UiHost.OpenGui(m, null);
                var editor = StudioMachineUiHost.GuiWindowOf(m);
                Assert.That(editor, Is.Not.Null, "its GUI opened");
                var views = editor!.GetVisualDescendants().OfType<Control>().First(c => c.GetType().Name == "Pages");
                views.GetType().GetProperty("Selected")!.SetValue(views, 1);
                Dispatcher.UIThread.RunJobs();
                Wait(200);
                Shot(editor, "856-editor-neo-poly-acid-view", "Neo Poly's Acid view (AC3, UX26: as wide as the Full page, the window as tall as the page) with the preset Acid — Squelch loaded: the six big knobs (Tuning, Cutoff, Resonance, Env mod, Decay, Accent) set for the preset, the waveform switch (saw or square), Slide and Slide time, and below them the four limits (Filter range, Sweep limit, Soft start, Filter quality). A patch that uses the acid controls opens in it; Full is the other view." + KeyboardUnder(m),
                    "Double-click Neo Poly, then Acid in the tabs at the top.");
                views.GetType().GetProperty("Selected")!.SetValue(views, 0);
                Dispatcher.UIThread.RunJobs();
                Wait(200);
                Shot(editor, "857-editor-neo-poly-acid-synth-page", "Neo Poly's Synth page (Full view) with the same acid preset, Acid — Squelch, in three rows with nothing under the keyboard: the oscillators and the mixer, the filters, the voice and the Output section (Volume and the meter), then the envelopes beside Accent and Slide, as the acid patch sets them; the Acid tab is the other view of the same sound." + KeyboardUnder(m),
                    "Double-click Neo Poly, then Full in the tabs at the top.");
                Core.UiHost.CloseWindows(m);
            });
        }

        static void NeoPolyKeyboardShots(GallerySong.Song demo)
        {
            // The machine keyboard (docs/specs/studio-mvp.md §3.12): playing, and hidden.
            Try("470-keyboard-playing", () =>
            {
                Core.UiHost.OpenGui(demo.Bass, null);
                var w = StudioMachineUiHost.GuiWindowOf(demo.Bass)!;
                Wait(200);
                var kb = StudioMachineUiHost.KeyboardOf(w);
                Assert.That(kb, Is.Not.Null, "Bass's editor has the keyboard");
                var key = kb!.Keys.ElementOf(69);
                Assert.That(key, Is.Not.Null, "A4 is on the keyboard");
                var at = key!.TranslatePoint(new Point(key.Bounds.Width / 2, key.Bounds.Height * 0.85), w)!.Value;
                w.MouseMove(at);
                w.MouseDown(at, MouseButton.Left);
                foreach (var note in new[] { 48, 55, 64 }) Core.MachineManager.SendMidiInput(demo.Bass, 0x90 | (note << 8) | (72 << 16), false);
                try
                {
                    for (int i = 0; i < 4; i++) kb.Poll();
                    Wait(100);
                    Shot(w, "470-keyboard-playing", "Bass's editor (Neo Poly) with its keyboard playing: A4 held with the pointer low on the key (loud: the readout names the note and its velocity, the fill shows it), and C3, G3 and E4 lit from a MIDI keyboard. Keys light whatever plays them (a pointer, MIDI, the machine's own clips).",
                        "Click and hold a key under a machine's window; drag across the keys to glide. Lower on a key plays louder.");
                }
                finally
                {
                    w.MouseUp(at, MouseButton.Left);
                    foreach (var note in new[] { 48, 55, 64 }) Core.MachineManager.SendMidiInput(demo.Bass, 0x80 | (note << 8), false);
                    Settle();
                    Core.UiHost.CloseWindows(demo.Bass);
                }
            });
            Try("471-keyboard-hidden", () =>
            {
                Core.UiHost.OpenParameterWindow(demo.Bass, null);
                var w = StudioMachineUiHost.ParameterWindowOf(demo.Bass)!;
                Settle();
                var kb = StudioMachineUiHost.KeyboardOf(w)!;
                kb.SetShown(false);                    // not remembered: the gallery leaves the machine type's choice alone
                try
                {
                    Settle();
                    Shot(w, "471-keyboard-hidden", "Bass's parameter window with its keyboard hidden: the strip stays, its ▸ Keyboard button shows the keys again (the window shrinks and grows by them; the choice is kept per machine type).",
                        $"The ▾ Keyboard button over the keys, or {(System.OperatingSystem.IsMacOS() ? "⌘K" : "Ctrl+K")} in the window. Preferences ▸ General ▸ Machine Keyboard sets the default.");
                }
                finally
                {
                    kb.SetShown(true);
                    Core.UiHost.CloseWindows(demo.Bass);
                }
            });
        }
    }

    /// <summary>
    /// UX26 (#273): Neo Poly's editor, headless. At the Mac gallery's work area (1440 x 875 pt) nothing is under the machine keyboard on any
    /// page, the matrix is a table at the page's width, the Acid page is as wide as the Full page, Volume sits with the meter in an Output
    /// section, one strip holds the views with a segmented switch inside Full, and Filter 2 dims while it is Off.
    /// </summary>
    public class NeoPolyEditorTests
    {
        static ReBuzzCore Core => Studio.Host.Core;

        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        /// <summary>The work area the gallery draws on: 1440 x 900 less the 25 pt menu bar.</summary>
        static readonly Size GalleryWorkArea = new Size(1440, 875);

        static object Get(object o, string name) =>
            o.GetType().GetProperty(name, Any) is { } p ? p.GetValue(o)! : o.GetType().GetField(name, Any)!.GetValue(o)!;

        static void Pump()
        {
            for (int i = 0; i < 3; i++)
            {
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
        }

        static IEnumerable<Control> Of(Visual root, string type) => root.GetVisualDescendants().OfType<Control>().Where(c => c.GetType().Name == type);

        static void Show(Window window, int view, int page)
        {
            var pages = Of(window, "Pages").First();
            pages.GetType().GetProperty("Selected")!.SetValue(pages, view);
            Pump();
            if (view == 0)
            {
                var switcher = Of(window, "PageSwitch").First();
                switcher.GetType().GetProperty("Selected")!.SetValue(switcher, page);
            }
            Pump();
            MachineWindowFit.Apply(window);
            Pump();
            window.UpdateLayout();
            window.CaptureRenderedFrame();
        }

        /// <summary>Runs <paramref name="body"/> on a Neo Poly editor at the gallery's work area.</summary>
        static void With(string preset, Action<Window, MachineCore> body)
        {
            var area = MachineWindowFit.WorkArea;
            MachineWindowFit.WorkArea = _ => GalleryWorkArea;
            Core.SongCore.CreateMachine("Neo Poly", null, "UX26 Poly", null, null, null, -1, 0.3f, 0.3f);
            var m = Core.SongCore.MachinesList.First(x => x.Name == "UX26 Poly");
            try
            {
                if (preset != null) m.GetPreset(preset).Apply(m, true);
                Pump();
                var window = NeoEditorTests.OpenEditor(m);
                NeoEditorTests.WaitReady(m, window);
                Pump();
                body(window, m);
            }
            finally
            {
                MachineWindowFit.WorkArea = area;
                NeoEditorTests.Remove(m);
            }
        }

        /// <summary>The name of the parameter a kit control is bound to (the full name: labels never touch it).</summary>
        static string ParamOf(Control c) => c.GetType().GetProperty("Binding", Any) is { } p ? (string)Get(Get(p.GetValue(c)!, "Def"), "Name") : null;

        static IEnumerable<Control> Controls(Window window) =>
            new[] { "ParamKnob", "ParamChoice", "ParamDropdown", "TimingKnob", "PageSwitch" }.SelectMany(t => Of(window, t)).Where(c => c.IsEffectivelyVisible);

        [AvaloniaTest]
        [TestCase(0, 0, "Synth")]
        [TestCase(0, 1, "Modulation")]
        [TestCase(1, 0, "Acid")]
        public void NoControlIsUnderTheKeyboardAt875Points(int view, int page, string name)
        {
            With(null, (window, m) =>
            {
                Show(window, view, page);
                Studio.Screenshot(window, "neo-poly-ux26-" + name.ToLowerInvariant());
                var top = (Control)NeoBuzz.Editor.MachineKeyboardFrame.TopOf(window.Content)!;
                double limit = top.TranslatePoint(new Point(0, top.Bounds.Height), window)!.Value.Y;
                Assert.That(NeoBuzz.Editor.MachineKeyboardFrame.ExtraHeightOf(window.Content), Is.GreaterThan(50), "the keyboard is under the editor");
                Assert.That(window.ClientSize.Height, Is.LessThanOrEqualTo(MachineWindowFit.WorkArea(window)!.Value.Height - MachineWindowFit.FrameHeight + 0.5), "the window is inside the work area");
                var content = StudioMachineUiHost.ContentOf(window)!;
                var scroller = content.GetVisualAncestors().OfType<ScrollViewer>().First();
                Assert.Multiple(() =>
                {
                    Assert.That(scroller.Extent.Height, Is.LessThanOrEqualTo(scroller.Viewport.Height + 0.5), $"{name}: the page needs {scroller.Extent.Height:0} pt, the window shows {scroller.Viewport.Height:0}: it scrolls");
                    int n = 0;
                    foreach (var c in Controls(window))
                    {
                        double bottom = c.TranslatePoint(new Point(0, c.Bounds.Height), window)!.Value.Y;
                        n++;
                        Assert.That(bottom, Is.LessThanOrEqualTo(limit + 0.5), $"{name}: {AutomationProperties.GetName(c)} ends at {bottom:0} under the keyboard's top at {limit:0}");
                    }
                    Assert.That(n, Is.GreaterThan(10), $"{name}: it has controls");
                });
            });
        }

        [AvaloniaTest]
        public void TheMatrixIsATableWithOneHeaderRowAtThePagesWidth()
        {
            With(null, (window, m) =>
            {
                Show(window, 0, 1);
                var sections = Of(window, "Section").Where(s => s.IsEffectivelyVisible).ToList();
                var matrix = sections.Single(s => AutomationProperties.GetName(s) == "Modulation Matrix");
                double Right(Control c) => c.TranslatePoint(new Point(c.Bounds.Width, 0), window)!.Value.X;
                Assert.That(Right(matrix), Is.EqualTo(sections.Max(Right)).Within(1), "the matrix ends where the page's widest panel does");
                var page = Of(window, "Pages").First();
                Assert.That(Right(matrix) - matrix.TranslatePoint(new Point(0, 0), window)!.Value.X, Is.EqualTo(((Size)Get(page, "PageSize")).Width - 8).Within(2), "at the page's width");
                var heads = matrix.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Text is "Source" or "Destination" or "Amount").ToList();
                Assert.That(heads.Select(h => h.Text).OrderBy(x => x), Is.EqualTo(new[] { "Amount", "Amount", "Destination", "Destination", "Source", "Source" }), "one header per column of each half");
                Assert.That(heads.Select(h => Math.Round(h.TranslatePoint(new Point(0, 0), window)!.Value.Y)).Distinct().Count(), Is.EqualTo(1), "on one header row");
                var drops = matrix.GetVisualDescendants().OfType<Control>().Where(c => c.GetType().Name == "ParamDropdown").ToList();
                Assert.That(drops, Has.Count.EqualTo(16), "eight sources and eight destinations");
                Assert.That(drops.Select(d => (string)Get(d, "Label")), Has.All.Empty, "no cell repeats Source, Destination or Amount");
            });
        }

        [AvaloniaTest]
        public void TheAcidPageIsAsWideAsTheFullPage()
        {
            With("Acid — Squelch", (window, m) =>
            {
                Show(window, 1, 0);
                double Right(Control c) => c.TranslatePoint(new Point(c.Bounds.Width, 0), window)!.Value.X;
                var acid = Of(window, "Section").Where(s => s.IsEffectivelyVisible).ToList();
                Assert.That(acid.Select(s => AutomationProperties.GetName(s)), Is.EquivalentTo(new[] { "Acid", "Waveform and Slide", "Limits" }));
                double acidRight = acid.Max(Right);
                var pages = Of(window, "Pages").First();
                Assert.That(acidRight - 4, Is.EqualTo(((Size)Get(pages, "PageSize")).Width).Within(6), "the Acid page fills the window's width");
                Assert.That(acid.Select(Right).Distinct().Count(), Is.LessThanOrEqualTo(1 + 1), "its rows end together");
                Show(window, 0, 0);
                double fullRight = Of(window, "Section").Where(s => s.IsEffectivelyVisible).Max(Right);
                Assert.That(acidRight, Is.EqualTo(fullRight).Within(2), "as wide as the Full page");
            });
        }

        [AvaloniaTest]
        public void VolumeIsInAnOutputSectionWithTheMeter()
        {
            With(null, (window, m) =>
            {
                Show(window, 0, 0);
                var sections = Of(window, "Section").Where(s => s.IsEffectivelyVisible).ToList();
                Assert.That(sections.Select(s => AutomationProperties.GetName(s)), Has.None.EqualTo("Out"), "the panel is not called OUT");
                var output = sections.Single(s => AutomationProperties.GetName(s) == "Output");
                var knobs = Of(output, "ParamKnob").Select(k => AutomationProperties.GetName(k)).ToList();
                Assert.That(knobs, Is.EqualTo(new[] { "Volume" }), "Volume, with no other knob");
                Assert.That(Of(output, "Meter").Count(), Is.EqualTo(1), "and the meter");
                var voice = sections.Single(s => AutomationProperties.GetName(s) == "Voice");
                Assert.That(Of(voice, "ParamKnob").Select(k => AutomationProperties.GetName(k)), Has.None.EqualTo("Volume"), "it left Voice");
            });
        }

        [AvaloniaTest]
        public void OneStripHoldsTheViewsAndASegmentedSwitchHoldsTheTwoPagesOfFull()
        {
            With(null, (window, m) =>
            {
                Show(window, 0, 0);
                var strips = Of(window, "PageTabs").ToList();
                Assert.That(strips, Has.Count.EqualTo(1), "one tab strip");
                Assert.That((IReadOnlyList<string>)Get(Of(window, "Pages").Single(), "Names"), Is.EqualTo(new[] { "Full", "Acid" }));
                var switcher = Of(window, "PageSwitch").Single();
                Assert.That((IReadOnlyList<string>)Get(switcher, "Names"), Is.EqualTo(new[] { "Synth", "Modulation" }));
                Assert.That(switcher.Bounds.Height, Is.LessThan(30), "a switch, not a second strip");
                Func<int> shown = () => (int)Get(switcher, "Selected");
                var second = switcher.TranslatePoint(new Point(130, 10), window)!.Value;
                window.MouseDown(second, MouseButton.Left);
                window.MouseUp(second, MouseButton.Left);
                Pump();
                Assert.That(shown(), Is.EqualTo(1), "a click on Modulation");
                Assert.That(Controls(window).Select(c => AutomationProperties.GetName(c)), Does.Contain("Slot 1 amount").And.Not.Contain("Cutoff"));
                switcher.Focus(NavigationMethod.Tab);
                window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
                Pump();
                Assert.That(shown(), Is.EqualTo(0), "Left: Synth");
                window.KeyPress(Key.End, RawInputModifiers.None, PhysicalKey.End, null);
                Assert.That(shown(), Is.EqualTo(1), "End: Modulation");
            });
        }

        [AvaloniaTest]
        public void FilterTwoDimsWhileItsTypeIsOffAndStaysEditable()
        {
            With(null, (window, m) =>
            {
                Show(window, 0, 0);
                var group = m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global);
                var type = group.Parameters.First(p => p.Name == "F2 type");
                var names = new[] { "F2 cutoff", "F2 reso", "F2 env", "Routing" };
                Control Of2(string name) => Controls(window).First(c => c.GetType().Name != "PageSwitch" && ParamOf(c) == name);
                type.SetValue(0 | (1 << 16), 0);
                Pump();
                foreach (var n in names) Assert.That(Of2(n).Opacity, Is.LessThan(1), $"{n} is dimmed while Filter 2 is Off");
                foreach (var n in names) Assert.That(Of2(n).IsHitTestVisible, Is.True, $"{n} keeps the pointer");
                type.SetValue(0 | (1 << 16), 1);
                // The editor looks at its parameters every 33 ms (EditorContext.PollOutside): give it a few ticks.
                for (int i = 0; i < 40 && Of2("F2 cutoff").Opacity < 1; i++) { System.Threading.Thread.Sleep(25); Pump(); }
                foreach (var n in names) Assert.That(Of2(n).Opacity, Is.EqualTo(1), $"{n} is lit with a low-pass");
                var f1 = Of2("F1 cutoff");
                Assert.That(f1.Opacity, Is.EqualTo(1), "Filter 1 is never dimmed");
            });
        }

        [AvaloniaTest]
        public void NoLabelRepeatsItsPanelsPrefix()
        {
            With(null, (window, m) =>
            {
                var prefix = new System.Text.RegularExpressions.Regex(@"^(O[123]|F[12]|Flt|Amp|LFO ?[12]|Mod) ");
                var names = new List<string>();
                foreach (var (view, page) in new[] { (0, 0), (0, 1) })
                {
                    Show(window, view, page);
                    names.AddRange(Controls(window).Select(c => AutomationProperties.GetName(c)));
                }
                Assert.That(names.Where(n => prefix.IsMatch(n ?? "")), Is.Empty, "no control reads O1 shape, F1 cutoff, Flt attack, Amp attack, LFO1 rate or Mod attack");
                Assert.That(names, Does.Contain("Shape").And.Contain("Attack").And.Contain("Rate"));
            });
        }
    }
}
