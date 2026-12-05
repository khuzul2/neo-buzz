// UX29 (#276, AUD1 B-031 to B-036): the editors of the note machines, headless. Neo Arp's step row takes its panel's width and its clicks follow it, its
// tempo knob reads "Rate"; Neo Pulse says what its controls are and its empty step cells have a border you can see; Neo Mutate, Harmony, Chord and Notes
// lay out in rows that end together; Harmony's four voice titles share one accent and the keyboard is as wide as its panel; Chord's buttons are their
// text plus 12 pt, its keyboard is as wide as its panel and its lit keys are 3:1 against the keys; Neo Notes' On switches stand at the right of their titles.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BuzzGUI.Interfaces;
using NeoBuzz.Editor;
using NUnit.Framework;
using ReBuzz.Core;
using ReBuzz.Studio.Platform;

namespace ReBuzz.Studio.Tests.Ux
{
    using Control = Avalonia.Controls.Control;

    public class NoteMachineEditorTests
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        // ------------------------------------------------------------------ helpers

        static void Pump()
        {
            for (int i = 0; i < 3; i++)
            {
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
        }

        /// <summary>Opens a machine's editor, laid out and drawn; the machine is removed by <see cref="Close"/>.</summary>
        static (MachineCore Machine, Window Window, Control Editor) Open(string machine)
        {
            var m = NeoEditorTests.Add(machine, "UX29 " + machine);
            var window = NeoEditorTests.OpenEditor(m);
            NeoEditorTests.WaitReady(m, window);
            Pump();
            window.UpdateLayout();
            return (m, window, StudioMachineUiHost.ContentOf(window)!);
        }

        static void Close((MachineCore Machine, Window Window, Control Editor) e) => NeoEditorTests.Remove(e.Machine);

        static object Get(object o, string name) =>
            o.GetType().GetProperty(name, Any) is { } p ? p.GetValue(o)! : o.GetType().GetField(name, Any)!.GetValue(o)!;

        // The editors are built into their machine's assembly with its own copy of the kit: its controls are found by type name.
        static IEnumerable<Control> Controls(Visual root, string type) => root.GetVisualDescendants().OfType<Control>().Where(c => c.GetType().Name == type);

        static string TitleOf(Control section) => AutomationProperties.GetName(section) ?? "";

        static Control Section(Visual root, string title) => Controls(root, "Section").Single(s => TitleOf(s) == title);

        static Rect In(Control c, Visual root) => new Rect(c.TranslatePoint(new Point(0, 0), root) ?? default, c.Bounds.Size);

        static IParameter Global(MachineCore m, string name) =>
            m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global).Parameters.First(p => p.Name == name);

        static void Click(Window window, Point p)
        {
            window.MouseDown(p, MouseButton.Left);
            window.MouseUp(p, MouseButton.Left);
            Pump();
        }

        static object NeoColorOf(Assembly machine, uint rgb) => Activator.CreateInstance(machine.GetType("NeoBuzz.Editor.NeoColor", true)!, 0xFF000000u | rgb)!;

        static NeoColor Plain(object neoColor) => new NeoColor((uint)Get(neoColor, "Argb"));

        // ------------------------------------------------------------------ rows

        [AvaloniaTest]
        [TestCase("Neo Arp")]
        [TestCase("Neo Pulse")]
        [TestCase("Neo Mutate")]
        [TestCase("Neo Harmony")]
        [TestCase("Neo Chord")]
        [TestCase("Neo Notes")]
        public void ThePanelsOfARowEndWhereTheWidestRowEndsAndNoneIsClipped(string machine)
        {
            var e = Open(machine);
            try
            {
                var panels = Controls(e.Editor, "Section").Where(s => !s.GetVisualAncestors().Any(a => a.GetType().Name == "Section")).Where(s => s.Bounds.Width > 0).ToList();
                var box = In(e.Editor, e.Window);
                var rows = new List<List<Rect>>();
                double bottom = double.NegativeInfinity;
                foreach (var r in panels.Select(p => In(p, e.Window)).OrderBy(r => r.Top).ThenBy(r => r.Left))
                {
                    if (rows.Count == 0 || r.Top >= bottom - 1) { rows.Add(new List<Rect>()); bottom = double.NegativeInfinity; }
                    rows[^1].Add(r);
                    bottom = Math.Max(bottom, r.Bottom);
                }
                double widest = rows.Max(r => r.Max(x => x.Right));
                Assert.Multiple(() =>
                {
                    foreach (var r in rows) Assert.That(r.Max(x => x.Right), Is.EqualTo(widest).Within(1), $"{machine}: a row of {r.Count} panels ends at {r.Max(x => x.Right):0} of {widest:0}");
                    foreach (var p in panels)
                    {
                        var r = In(p, e.Window);
                        Assert.That(r.Right, Is.LessThanOrEqualTo(box.Right + 1), $"{machine}: {TitleOf(p)} inside the editor");
                        Assert.That(r.Bottom, Is.LessThanOrEqualTo(box.Bottom + 1), $"{machine}: {TitleOf(p)} inside the editor");
                    }
                    foreach (var p in Controls(e.Editor, "Section"))
                        if (((Border)p).Child is Panel body && body.Children.Count > 1)
                        {
                            var content = In(body.Children[1], e.Window);
                            var r = In(p, e.Window);
                            Assert.That(content.Right, Is.LessThanOrEqualTo(r.Right + 1), $"{machine}: the content of {TitleOf(p)} inside it");
                            Assert.That(content.Bottom, Is.LessThanOrEqualTo(r.Bottom + 1), $"{machine}: the content of {TitleOf(p)} inside it");
                        }
                });
            }
            finally { Close(e); }
        }

        // ------------------------------------------------------------------ Neo Arp

        [AvaloniaTest]
        public void NeoArpsStepRowIsAsWideAsItsPanelAndItsClicksFollowTheWidth()
        {
            var e = Open("Neo Arp");
            try
            {
                var steps = Section(e.Editor, "Steps");
                var graph = Controls(steps, "InteractiveGraph").Single();
                Assert.That(In(steps, e.Window).Right - In(graph, e.Window).Right, Is.InRange(0, 14), "the step row ends at its panel's padding");
                Assert.That(graph.Bounds.Width, Is.GreaterThan(In(steps, e.Window).Width - 30), "and starts there too");

                // The row's own width is the picture's, so a click lands on the step it is over.
                var input = Get(graph, "input");
                Assert.That((double)Get(input, "Width"), Is.EqualTo(graph.Bounds.Width).Within(0.5), "the pointer's idea of the row's width is the drawn width");
                double pad = 6, slot = (graph.Bounds.Width - 2 * pad) / 16;
                var step10 = Global(e.Machine, "Step 10");
                int before = step10.GetValue(0);
                Click(e.Window, graph.TranslatePoint(new Point(pad + slot * 9.5, 24), e.Window)!.Value);
                Assert.That(step10.GetValue(0), Is.EqualTo((before + 1) % 4), "a click on the tenth cell cycles the tenth step");
                Assert.That(Global(e.Machine, "Step 9").GetValue(0), Is.EqualTo(Global(e.Machine, "Step 9").DefValue), "and no other");
            }
            finally { Close(e); }
        }

        [AvaloniaTest]
        public void NeoArpsTempoKnobReadsRateInFreeAsInSync()
        {
            var e = Open("Neo Arp");
            try
            {
                string Label() => (string)Get(Controls(e.Editor, "TimingKnob").Single(), "Label");
                Assert.That(Label(), Is.EqualTo("Rate"), "in Sync");
                Global(e.Machine, "Timing").SetValue(0, 1);
                Pump();
                Assert.That(Label(), Is.EqualTo("Rate"), "in Free, where it was \"Free time\"");
                Assert.That(Global(e.Machine, "Free time"), Is.Not.Null, "the parameter keeps its name");
            }
            finally { Close(e); }
        }

        // ------------------------------------------------------------------ Neo Pulse

        [AvaloniaTest]
        public void NeoPulsesKnobsAreNamedInFull()
        {
            var e = Open("Neo Pulse");
            try
            {
                var labels = Controls(e.Editor, "ParamKnob").Select(k => (string)Get(k, "Label")).Distinct().ToList();
                Assert.That(labels, Has.None.EqualTo("Hum time").Or.EqualTo("Hum vel").Or.EqualTo("Acc pulses").Or.EqualTo("Acc rot").Or.EqualTo("Acc vel").Or.EqualTo("Rot").Or.EqualTo("Div").Or.EqualTo("Ratchet %").Or.EqualTo("Fill"));
                Assert.That(labels, Is.SupersetOf(new[] { "Humanize time", "Humanize velocity", "Fill chance", "Accent pulses", "Accent rotation", "Accent velocity", "Ratchet chance" }));
                foreach (var knob in Controls(e.Editor, "ParamKnob").Where(k => k.IsEffectivelyVisible))
                    Assert.That((double)Get(knob, "LabelWidth"), Is.LessThanOrEqualTo(knob.Bounds.Width + 0.5), $"{Get(knob, "Label")} fits its knob's cell");
            }
            finally { Close(e); }
        }

        [AvaloniaTest]
        public void NeoPulsesEmptyStepCellsHaveABorderOf3To1InBothThemes()
        {
            var e = Open("Neo Pulse");
            var asm = e.Editor.GetType().Assembly;
            var tokens = asm.GetType("NeoBuzz.Editor.Tokens", true)!;
            var palette = asm.GetType("NeoBuzz.Editor.Palette", true)!;
            var grid = asm.GetType("NeoBuzz.Pulse.PulseLaneGrid", true)!;
            bool wasLight = (bool)tokens.GetProperty("IsLight", Any)!.GetValue(null)!;
            try
            {
                Assert.Multiple(() =>
                {
                    foreach (bool light in new[] { false, true })
                    {
                        tokens.GetMethod("SetLight", Any)!.Invoke(null, new object[] { light });
                        var edge = Plain(grid.GetProperty("EmptyStepEdge", Any)!.GetValue(null)!);
                        foreach (var behind in new[] { "Background", "Panel" })
                            Assert.That(Contrast.Ratio(edge, Plain(palette.GetProperty(behind, Any)!.GetValue(null)!)), Is.GreaterThanOrEqualTo(3.0), $"{(light ? "light" : "dark")}: the border against the {behind}");
                    }
                });
            }
            finally
            {
                tokens.GetMethod("SetLight", Any)!.Invoke(null, new object[] { wasLight });
                Close(e);
            }
        }

        // ------------------------------------------------------------------ Neo Harmony

        [AvaloniaTest]
        public void NeoHarmonysVoiceTitlesShareOneAccentAndEachVoiceHasItsDot()
        {
            var e = Open("Neo Harmony");
            try
            {
                string[] titles = { "Voice 1", "Voice 2", "Voice 3", "Voice 4" };
                var brushes = titles.Select(t => ((TextBlock)Controls(Section(e.Editor, t), "TextBlock").First()).Foreground).ToList();
                var colors = brushes.Select(b => ((Avalonia.Media.ISolidColorBrush)b!).Color).Distinct().ToList();
                Assert.That(colors, Has.Count.EqualTo(1), "the four titles are one colour");
                Assert.That(((Avalonia.Media.ISolidColorBrush)((TextBlock)Controls(Section(e.Editor, "Notes"), "TextBlock").First()).Foreground!).Color, Is.EqualTo(colors[0]), "the colour of the other titles");
                for (int v = 1; v <= 4; v++)
                {
                    var dots = Controls(Section(e.Editor, "Voice " + v), "ColorDot").ToList();   // UX49: the kit's color dot, no longer a GraphView chip
                    Assert.That(dots, Has.Count.EqualTo(1), $"voice {v} has its dot");
                    Assert.That(Avalonia.Controls.ToolTip.GetTip(dots[0]), Is.EqualTo($"The color of voice {v} on the keyboard."));
                }
            }
            finally { Close(e); }
        }

        [AvaloniaTest]
        public void NeoHarmonysKeyboardIsAsWideAsItsPanelAndAmountAndMixComeFirstInOutput()
        {
            var e = Open("Neo Harmony");
            try
            {
                var notes = Section(e.Editor, "Notes");
                var keys = Controls(notes, "GraphView").Single();
                Assert.That(In(notes, e.Window).Right - In(keys, e.Window).Right, Is.InRange(0, 14), "the keyboard ends at its panel's padding");
                Assert.That(keys.Bounds.Width, Is.GreaterThan(In(notes, e.Window).Width - 30), "and starts there");
                var names = Controls(Section(e.Editor, "Output"), "ParamKnob").Select(k => AutomationProperties.GetName(k)).ToList();
                Assert.That(names.Take(2), Is.EqualTo(new[] { "Amount", "Mix" }), "the kit's Output section");
                Assert.That(names, Is.SupersetOf(new[] { "Glide", "Expression", "Dry level" }));
            }
            finally { Close(e); }
        }

        // ------------------------------------------------------------------ Neo Chord

        [AvaloniaTest]
        public void NeoChordsButtonsAreTheirTextPlus12PtAndItsKeyboardIsAsWideAsItsPanel()
        {
            var e = Open("Neo Chord");
            try
            {
                Assert.Multiple(() =>
                {
                    foreach (var choice in Controls(e.Editor, "ParamChoice").Where(c => !(bool)Get(c, "IsToggle")))
                    {
                        var canvas = Get(choice, "canvas");
                        var measure = canvas.GetType().GetMethod("MeasureText")!;
                        var param = Global(e.Machine, (string)Get(Get(Get(choice, "Binding"), "Def"), "Name"));
                        for (int i = 0; i < param.MaxValue - param.MinValue + 1; i++)
                        {
                            string text = param.DescribeValue(param.MinValue + i);
                            double w = (double)measure.Invoke(canvas, new object[] { text, 11.0, false })!;
                            var cell = (Rect)choice.GetType().GetMethod("CellBounds")!.Invoke(choice, new object[] { i })!;
                            Assert.That(cell.Width, Is.GreaterThanOrEqualTo(w + 12), $"\"{text}\" in {AutomationProperties.GetName(choice)}");
                        }
                    }
                });
                var board = Section(e.Editor, "Chord sent");
                var keys = Controls(board, "GraphView").Single();
                Assert.That(In(board, e.Window).Right - In(keys, e.Window).Right, Is.InRange(0, 14), "the keyboard ends at its panel's padding");
                Assert.That(keys.Bounds.Width, Is.GreaterThan(In(board, e.Window).Width - 30), "and starts there");
            }
            finally { Close(e); }
        }

        [AvaloniaTest]
        public void NeoChordsLitKeysAreLegibleAgainstTheirKeysInBothThemes()
        {
            var e = Open("Neo Chord");
            try
            {
                var asm = e.Editor.GetType().Assembly;
                var editor = asm.GetType("NeoBuzz.Chord.NeoChordEditor", true)!;
                var keyColors = editor.GetMethod("KeyColors", Any)!;
                var white = Plain(NeoColorOf(asm, 0xE6E8EE));
                var black = Plain(NeoColorOf(asm, 0x23252B));
                Assert.Multiple(() =>
                {
                    foreach (var (name, accent) in new[] { ("dark", Tokens.Dark.Identity[(int)MachineCategory.Control]), ("light", Tokens.Light.Identity[(int)MachineCategory.Control]), ("the classic", NeoColor.FromRgb(0x8C, 0x9C, 0xF0)) })
                    {
                        var c = keyColors.Invoke(null, new[] { NeoColorOf(asm, accent.Argb & 0xFFFFFF) })!;
                        var litWhite = Plain(Get(c, "Item1")); var litBlack = Plain(Get(c, "Item2"));
                        var soundingWhite = Plain(Get(c, "Item3")); var soundingBlack = Plain(Get(c, "Item4"));
                        Assert.That(Contrast.Ratio(litWhite, white), Is.GreaterThanOrEqualTo(3.0), $"{name}: a lit white key against an unlit one");
                        Assert.That(Contrast.Ratio(litBlack, black), Is.GreaterThanOrEqualTo(3.0), $"{name}: a lit black key against an unlit one");
                        Assert.That(Contrast.Ratio(soundingWhite, white), Is.GreaterThanOrEqualTo(3.0), $"{name}: a sounding white key");
                        Assert.That(Contrast.Ratio(soundingBlack, black), Is.GreaterThanOrEqualTo(3.0), $"{name}: a sounding black key");
                        Assert.That(Contrast.Ratio(soundingWhite, litWhite), Is.GreaterThan(1.3), $"{name}: sounding differs from lit on a white key");
                        Assert.That(Contrast.Ratio(soundingBlack, litBlack), Is.GreaterThan(1.3), $"{name}: sounding differs from lit on a black key");
                    }
                });
                var octaves = editor.GetMethod("OctavesAt", Any)!;
                Assert.That(octaves.Invoke(null, new object[] { 401.0 }), Is.EqualTo(3), "three octaves at the least width");
                Assert.That((int)octaves.Invoke(null, new object[] { 1160.0 })!, Is.GreaterThan(3), "more where the panel is wide");
            }
            finally { Close(e); }
        }

        // ------------------------------------------------------------------ Neo Notes

        [AvaloniaTest]
        public void NeoNotesStagesHaveTheirOnSwitchAtTheRightOfTheirTitleAndTheSwitchWorks()
        {
            var e = Open("Neo Notes");
            try
            {
                string[] stages = { "Transpose", "Scale", "Spread", "Velocity", "Length", "Echo", "Humanize" };
                Assert.Multiple(() =>
                {
                    for (int i = 0; i < stages.Length; i++)
                    {
                        var section = Section(e.Editor, stages[i]);
                        Assert.That(stages[i].Split(' ').Length, Is.LessThanOrEqualTo(3), "a short title");
                        var sw = Controls(section, "ParamChoice").Single(c => AutomationProperties.GetName(c) == "On");
                        var title = Controls(section, "TextBlock").First();
                        var button = (Rect)sw.GetType().GetMethod("CellBounds")!.Invoke(sw, new object[] { 0 })!;
                        var swBox = new Rect(sw.TranslatePoint(button.TopLeft, e.Window)!.Value, button.Size);
                        var titleBox = new Rect(In(title, e.Window).TopLeft, new Size(title.DesiredSize.Width, title.Bounds.Height));   // the text, not the width the panel gives it
                        var box = In(section, e.Window);
                        Assert.That(swBox.Center.Y, Is.InRange(titleBox.Top - 4, titleBox.Bottom + 4), $"{stages[i]}: On stands on the title's line");
                        Assert.That(box.Right - swBox.Right, Is.InRange(0, 16), $"{stages[i]}: at the right of the section");
                        Assert.That(swBox.Left, Is.GreaterThan(titleBox.Right), $"{stages[i]}: beside the title, not over it");
                        // A click on the switch (where the pointer finds it, in the title's line) turns the stage on or off.
                        var p = Global(e.Machine, stages[i]);
                        int was = p.GetValue(0);
                        Click(e.Window, swBox.Center);
                        Assert.That(p.GetValue(0), Is.Not.EqualTo(was), $"{stages[i]}: a click on On switches it");
                    }
                });
                Assert.That(Section(e.Editor, "Notes"), Is.Not.Null, "the strip's panel is called Notes");
            }
            finally { Close(e); }
        }

        [AvaloniaTest]
        public void NeoNotesControlsOfASectionShareARow()
        {
            var e = Open("Neo Notes");
            try
            {
                Assert.Multiple(() =>
                {
                    foreach (var title in new[] { "Transpose", "Spread", "Velocity", "Humanize" })
                    {
                        var tops = Controls(Section(e.Editor, title), "ParamKnob").Select(k => Math.Round(In(k, e.Window).Top)).Distinct().ToList();
                        Assert.That(tops, Has.Count.EqualTo(1), $"{title}: its knobs stand on one line");
                    }
                    var labels = Controls(e.Editor, "ParamKnob").Select(k => (string)Get(k, "Label")).ToList();
                    Assert.That(labels, Has.None.EqualTo("Humanize time").Or.EqualTo("Humanize velocity").Or.EqualTo("Echo length").Or.EqualTo("Fixed velocity"), "labels do not repeat their section");
                });
            }
            finally { Close(e); }
        }
    }
}
