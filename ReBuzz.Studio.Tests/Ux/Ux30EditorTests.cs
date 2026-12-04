// UX30 (#277; B-009, B-041, B-042, B-043): Neo Chop, Neo Prism and Neo Shift, headless. The gate's sixteen steps are one cell each that a
// click cycles Off, On, Accent, with the numbers centred over the cells and dimmed (not disabled) while Gate is off; Neo Prism's picture
// draws no delay curve and no legend while its Delay section is off; the pictures' legends read in both themes.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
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
using ReBuzz.Studio.Shell.Design;

namespace ReBuzz.Studio.Tests.Ux
{
    using Control = Avalonia.Controls.Control;

    public class Ux30EditorTests
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        static IParameter Global(IMachine m, string name) =>
            m.ParameterGroups.First(g => g.Type == ParameterGroupType.Global).Parameters.First(p => p.Name == name);

        static void Pump()
        {
            for (int i = 0; i < 3; i++)
            {
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
        }

        /// <summary>One UI tick of the editor's look at its parameters (a value set from outside shows on it, as in NeoEditorTests.UiTick).</summary>
        static void UiTick(Window window)
        {
            var editor = window.GetVisualDescendants().OfType<Control>().First(c => c.GetType().BaseType?.Name == "NeoEditor" || c.GetType().BaseType?.BaseType?.Name == "NeoEditor");
            editor.GetType().GetMethod("PollNow", Any)!.Invoke(editor, null);
            Pump();
        }

        static Control Steps(Window window) =>
            window.GetVisualDescendants().OfType<Control>().Single(c => c.GetType().Name == "InteractiveGraph" && Avalonia.Automation.AutomationProperties.GetName(c) == "Gate steps");

        /// <summary>The window's point over cell <paramref name="i"/> of the gate steps (the cells' geometry is the editor's own).</summary>
        static Point Cell(Window window, int i)
        {
            var graph = Steps(window);
            var type = graph.GetType().Assembly.GetTypes().Single(t => t.Name == "ChopStepInput");
            double x = (double)type.GetMethod("CellCentre")!.Invoke(null, new object[] { i, graph.Bounds.Width })!;
            double y = (double)type.GetField("CellMiddleY")!.GetValue(null)!;
            return graph.TranslatePoint(new Point(x, y), window)!.Value;
        }

        static void Click(Window window, Point p, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.MouseDown(p, MouseButton.Left, modifiers);
            window.MouseUp(p, MouseButton.Left, modifiers);
            Pump();
        }

        // ---- Chop: the gate steps

        [AvaloniaTest]
        public void AClickOnAGateStepCyclesItOffOnAccentAndShiftClickGoesBack()
        {
            var m = NeoEditorTests.Add("Neo Chop", "Ux30 Chop");
            try
            {
                var window = NeoEditorTests.OpenEditor(m);
                var step = Global(m, "Step 3");
                step.SetValue(0, 0);
                Pump();
                var p = Cell(window, 2);
                Click(window, p);
                Assert.That(step.GetValue(0), Is.EqualTo(1), "Off to On");
                Click(window, p);
                Assert.That(step.GetValue(0), Is.EqualTo(2), "On to Accent");
                Click(window, p);
                Assert.That(step.GetValue(0), Is.EqualTo(0), "Accent to Off");
                Click(window, p, RawInputModifiers.Shift);
                Assert.That(step.GetValue(0), Is.EqualTo(2), "Shift-click: back, Off to Accent");
                Assert.That(Global(m, "Step 4").GetValue(0), Is.EqualTo(1), "its neighbour is as it was");
            }
            finally
            {
                NeoEditorTests.Remove(m);
            }
        }

        [AvaloniaTest]
        public void TheStepNumbersAreCentredOverTheirCellsAndThereAreSixteenCells()
        {
            var m = NeoEditorTests.Add("Neo Chop", "Ux30 Chop Numbers");
            try
            {
                var window = NeoEditorTests.OpenEditor(m);
                var graph = Steps(window);
                var type = graph.GetType().Assembly.GetTypes().Single(t => t.Name == "ChopStepInput");
                var geometry = type.GetMethod("Geometry")!;
                var left = type.GetMethod("CellLeft")!;
                var args = new object[] { graph.Bounds.Width, 0.0, 0.0 };
                geometry.Invoke(null, args);
                double cell = (double)args[1], first = (double)args[2];
                for (int i = 0; i < 16; i++)
                {
                    double l = (double)left.Invoke(null, new object[] { i, cell, first })!;
                    double centre = (double)type.GetMethod("CellCentre")!.Invoke(null, new object[] { i, graph.Bounds.Width })!;
                    Assert.That(centre, Is.EqualTo(l + cell / 2).Within(1e-9), $"the number of step {i + 1} is centred on its cell");
                    if (i > 0)
                        Assert.That(l, Is.GreaterThanOrEqualTo((double)left.Invoke(null, new object[] { i - 1, cell, first })! + cell), "the cells do not overlap");
                }
                double last = (double)left.Invoke(null, new object[] { 15, cell, first })! + cell;
                Assert.That(last, Is.LessThanOrEqualTo(graph.Bounds.Width), "all sixteen fit the picture");
                Assert.That(first, Is.EqualTo(graph.Bounds.Width - last).Within(1.5), "the block of cells is centred");
            }
            finally
            {
                NeoEditorTests.Remove(m);
            }
        }

        [AvaloniaTest]
        public void TheStepsAreDimmedWhileGateIsOffButStillTakeTheClick()
        {
            var m = NeoEditorTests.Add("Neo Chop", "Ux30 Chop Dim");
            try
            {
                var window = NeoEditorTests.OpenEditor(m);
                var graph = Steps(window);
                Global(m, "Gate").SetValue(0, 0);
                Pump();
                Assert.That(graph.Opacity, Is.EqualTo(Tokens.DimmedOpacity), "Gate off: dimmed");
                var step = Global(m, "Step 1");
                int before = step.GetValue(0);
                Click(window, Cell(window, 0));
                Assert.That(step.GetValue(0), Is.Not.EqualTo(before), "dim-only: the click still edits");
                Global(m, "Gate").SetValue(0, 1);
                UiTick(window);
                Assert.That(graph.Opacity, Is.EqualTo(1.0), "Gate on: lit");
                string tip = Avalonia.Controls.ToolTip.GetTip(graph) as string ?? "";
                Assert.That(tip, Does.Contain("Applies when Gate is On"), "the tooltip says when the steps apply");
            }
            finally
            {
                NeoEditorTests.Remove(m);
            }
        }

        // ---- Prism and Shift: the overlay

        static (uint[] Pixels, int Width, int Height) Frame(Window window)
        {
            foreach (var v in window.GetVisualDescendants()) v.InvalidateVisual();
            Dispatcher.UIThread.RunJobs();
            var bitmap = window.CaptureRenderedFrame();
            Assert.That(bitmap, Is.Not.Null);
            using var fb = bitmap!.Lock();
            int w = fb.Size.Width, h = fb.Size.Height;
            bool rgba = fb.Format == Avalonia.Platform.PixelFormat.Rgba8888;
            var pixels = new uint[w * h];
            var row = new int[w];
            for (int y = 0; y < h; y++)
            {
                Marshal.Copy(fb.Address + y * fb.RowBytes, row, 0, w);
                for (int x = 0; x < w; x++)
                {
                    uint p = (uint)row[x];
                    pixels[y * w + x] = rgba ? ((p & 0xFF) << 16) | (p & 0xFF00) | ((p >> 16) & 0xFF) : p & 0xFFFFFF;
                }
            }
            return (pixels, w, h);
        }

        /// <summary>How many pixels of the editor's picture are (nearly) the overlay colour.</summary>
        static int OverlayPixels(Window window)
        {
            var graph = window.GetVisualDescendants().OfType<Control>().First(c => c.GetType().Name == "GraphView");
            var box = new Rect(graph.TranslatePoint(new Point(0, 0), window)!.Value, graph.Bounds.Size);
            var (pixels, w, h) = Frame(window);
            var o = Tokens.Overlay;
            double scale = w / window.Bounds.Width;
            int n = 0;
            for (int y = (int)(box.Top * scale); y < Math.Min(h, (int)(box.Bottom * scale)); y++)
                for (int x = (int)(box.Left * scale); x < Math.Min(w, (int)(box.Right * scale)); x++)
                {
                    uint p = pixels[y * w + x];
                    int dr = (int)((p >> 16) & 0xFF) - o.R, dg = (int)((p >> 8) & 0xFF) - o.G, db = (int)(p & 0xFF) - o.B;
                    if (Math.Abs(dr) + Math.Abs(dg) + Math.Abs(db) < 24) n++;
                }
            return n;
        }

        [AvaloniaTest]
        public void PrismsDelayCurveAndLegendAreDrawnOnlyWhileTheDelayIsOnInBothThemes()
        {
            try
            {
                foreach (bool light in new[] { false, true })
                {
                    StudioTheme.Kind = light ? AppearanceTheme.Light : AppearanceTheme.Dark;
                    string theme = light ? "light" : "dark";
                    var m = NeoEditorTests.Add("Neo Prism", "Ux30 Prism " + theme);
                    try
                    {
                        Global(m, "Delay").SetValue(0, 0);
                        var window = NeoEditorTests.OpenEditor(m);
                        Pump();
                        Assert.That(OverlayPixels(window), Is.EqualTo(0), $"{theme}: Delay off: no curve, no legend");
                        Global(m, "Delay").SetValue(0, 1);
                        UiTick(window);
                        Assert.That(OverlayPixels(window), Is.GreaterThan(20), $"{theme}: Delay on: the curve and its legend in the overlay colour");
                    }
                    finally
                    {
                        NeoEditorTests.Remove(m);
                    }
                }
            }
            finally
            {
                StudioTheme.Kind = AppearanceTheme.Dark;
            }
        }

        [AvaloniaTest]
        public void ShiftsSecondCurveAndLegendAreTheOverlayColourInBothThemes()
        {
            try
            {
                foreach (bool light in new[] { false, true })
                {
                    StudioTheme.Kind = light ? AppearanceTheme.Light : AppearanceTheme.Dark;
                    var m = NeoEditorTests.Add("Neo Shift", "Ux30 Shift " + (light ? "light" : "dark"));
                    try
                    {
                        var window = NeoEditorTests.OpenEditor(m);
                        Pump();
                        Assert.That(OverlayPixels(window), Is.GreaterThan(20), (light ? "light" : "dark") + ": the moved line and the legend's Shifted");
                    }
                    finally
                    {
                        NeoEditorTests.Remove(m);
                    }
                }
            }
            finally
            {
                StudioTheme.Kind = AppearanceTheme.Dark;
            }
        }
    }
}
