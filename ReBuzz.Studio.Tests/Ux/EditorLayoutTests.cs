// UX6 (#245): the editor kit's layout, and a ratchet on every Neo editor's rows.
//
// The kit tests build panels by hand and check what the kit promises: Layout.Rows gives every row the
// widest row's width, the last (or a marked) Section takes the slack, a Section is as tall as its row, a
// GraphView marked Stretch fills the room it is given, a Meter draws its caption, and OutputSection puts
// Amount, Mix, Output and the extras in that order with the meters at the right edge.
//
// EveryNeoEditorsRowsEndTogetherAndNoPanelIsClipped opens each Neo editor and finds its panels (Sections
// that are not inside another Section). Panels that overlap in height are one row; the row's right edge is
// the right-most panel's. A violation is a row that ends more than 1 pt from the widest row ("ragged"), or a
// panel that sticks out of its editor or whose content sticks out of the panel ("clipped"). It is a ratchet:
// Baselines/editor-layout.txt holds the violations that exist (one count for each machine and rule); the test
// fails when a machine has more than its baseline says. An editor task leaves its machine out of the baseline.
// The coordinator regenerates it with NEOBUZZ_WRITE_BASELINES=1; UX51 deletes it.

using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NeoBuzz.Dsp;
using NeoBuzz.Editor;
using ReBuzz.Studio.Platform;

namespace ReBuzz.Studio.Tests.Ux
{
    // Inside the namespace: the engine's ReBuzz.Control namespace would hide Avalonia's Control.
    using Control = Avalonia.Controls.Control;

    [TestFixture]
    public class EditorLayoutTests
    {
        static readonly NeoColor Accent = NeoColor.FromRgb(0x4C, 0x8D, 0xF6);

        // ------------------------------------------------------------------ helpers

        static Section Box(string title, double w, double h, bool stretch = false) =>
            new Section(title, Accent, new Border { Width = w, Height = h }) { Stretch = stretch };

        static Window Host(Control content, double width = 900, double height = 700)
        {
            content.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
            content.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
            var window = new Window { Width = width, Height = height, Content = content };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            return window;
        }

        static Rect In(Control c, Visual window) => new Rect(c.TranslatePoint(new Point(0, 0), window) ?? default, c.Bounds.Size);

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

        // ------------------------------------------------------------------ Layout.Rows

        [AvaloniaTest]
        public void RowsGiveEveryRowTheWidthOfTheWidestAndTheLastSectionTakesTheRest()
        {
            var a = Box("A", 100, 40); var b = Box("B", 100, 40);
            var c = Box("C", 60, 40);
            var d = Box("D", 50, 40);
            var rows = Layout.Rows(Layout.Row(a, b), Layout.Row(c), d);
            var window = Host(rows);
            try
            {
                var ra = In(a, window); var rb = In(b, window); var rc = In(c, window); var rd = In(d, window);
                Assert.Multiple(() =>
                {
                    Assert.That(rc.Right, Is.EqualTo(rb.Right).Within(0.5), "the shorter row's last Section reaches the widest row's right edge");
                    Assert.That(rd.Right, Is.EqualTo(rb.Right).Within(0.5), "a lone Section is a row, as wide as the widest");
                    Assert.That(rc.Left, Is.EqualTo(ra.Left).Within(0.5), "content starts at the left");
                    Assert.That(rb.Width, Is.EqualTo(ra.Width).Within(0.5), "the widest row's Sections keep their size");
                    Assert.That(rc.Width, Is.GreaterThan(82 + 5), "C grew past its own size (60 + padding and border)");
                    Assert.That(rc.Top, Is.GreaterThan(ra.Bottom - 1), "rows stack");
                });
            }
            finally { window.Close(); }
        }

        [AvaloniaTest]
        public void AMarkedSectionTakesTheSlackInsteadOfTheLastOne()
        {
            var a = Box("A", 100, 40); var b = Box("B", 100, 40); var c = Box("C", 100, 40);
            var d = Box("D", 60, 40, stretch: true); var e = Box("E", 100, 40);
            var window = Host(Layout.Rows(Layout.Row(a, b, c), Layout.Row(d, e)));
            try
            {
                Assert.Multiple(() =>
                {
                    Assert.That(In(e, window).Width, Is.EqualTo(In(a, window).Width).Within(0.5), "the last Section is not the one that grew");
                    Assert.That(In(d, window).Width, Is.GreaterThan(200), "D took the slack (82 wide on its own)");
                    Assert.That(In(e, window).Right, Is.EqualTo(In(c, window).Right).Within(0.5), "the row still ends with the widest");
                });
            }
            finally { window.Close(); }
        }

        [AvaloniaTest]
        public void RowsLeaveContentThatIsNotASectionAtItsSizeAtTheLeft()
        {
            var knob = new Border { Width = 30, Height = 30 };
            var wide = Box("Wide", 300, 40);
            var window = Host(Layout.Rows(Layout.Row(knob), Layout.Row(wide)));
            try
            {
                var r = In(knob, window);
                Assert.That(r.Left, Is.EqualTo(0).Within(0.5), "left-aligned");
                Assert.That(r.Width, Is.EqualTo(30).Within(0.5), "not stretched");
            }
            finally { window.Close(); }
        }

        [AvaloniaTest]
        public void ASectionIsAsTallAsItsRowEvenInAColumnBesideATallerOne()
        {
            var tall = Box("Tall", 100, 200);
            var s1 = Box("S1", 100, 30); var s2 = Box("S2", 100, 30);
            var justified = Host(Layout.Rows(Layout.Row(tall, Layout.Column(s1, s2))));
            Rect t, r2;
            try
            {
                t = In(tall, justified); r2 = In(s2, justified);
                Assert.That(r2.Bottom, Is.EqualTo(t.Bottom).Within(1), "the column's last Section reaches the row's bottom");
                Assert.That(In(s1, justified).Top, Is.EqualTo(t.Top).Within(1), "and the first starts at its top");
            }
            finally { justified.Close(); }

            // Outside Layout.Rows nothing changes: a Row and a Column lay out as they always did.
            var tall2 = Box("Tall", 100, 200);
            var u1 = Box("S1", 100, 30); var u2 = Box("S2", 100, 30);
            var plain = Host(Layout.Row(tall2, Layout.Column(u1, u2)));
            try
            {
                Assert.That(In(u2, plain).Bottom, Is.LessThan(In(tall2, plain).Bottom - 20), "a plain Row keeps the Sections at their size");
            }
            finally { plain.Close(); }
        }

        [AvaloniaTest]
        public void AGraphViewMarkedStretchFillsItsSectionAndOneNotMarkedKeepsItsSize()
        {
            var fixedView = new GraphView(80, 40, (c, r) => { });
            var fillView = new GraphView(80, 40, (c, r) => { }) { Stretch = true };
            var big = Box("Big", 400, 220);
            var fixedSection = new Section("Fixed", Accent, fixedView);
            var fillSection = new Section("Fill", Accent, fillView);
            var window = Host(Layout.Rows(Layout.Row(big, fixedSection), Layout.Row(fillSection)));
            try
            {
                var fixedRect = In(fixedView, window); var fillRect = In(fillView, window);
                Assert.Multiple(() =>
                {
                    Assert.That(fixedRect.Width, Is.EqualTo(80).Within(0.5), "an unmarked picture keeps its width");
                    Assert.That(fixedRect.Height, Is.EqualTo(40).Within(0.5), "and its height");
                    Assert.That(fillRect.Width, Is.GreaterThan(300), "a marked one takes the Section's width, which is the row's");
                    Assert.That(fillRect.Height, Is.EqualTo(40).Within(0.5), "its own row is as tall as it asks");
                });
            }
            finally { window.Close(); }

            // Beside a taller Section, a stretching picture takes the height the row has.
            var view = new GraphView(80, 40, (c, r) => { }) { Stretch = true };
            var side = new Section("Side", Accent, view);
            var tall = Box("Tall", 100, 220);
            var window2 = Host(Layout.Rows(Layout.Row(tall, side)));
            try
            {
                Assert.That(In(view, window2).Height, Is.GreaterThan(150), "the picture fills its Section's height");
                Assert.That(In(side, window2).Bottom, Is.EqualTo(In(tall, window2).Bottom).Within(1));
            }
            finally { window2.Close(); }
        }

        // ------------------------------------------------------------------ Meter captions

        [Test]
        public void AMeterGetsItsCaptionFromItsLabel()
        {
            Assert.Multiple(() =>
            {
                Assert.That(Meter.CaptionFor("Input", false), Is.EqualTo("In"));
                Assert.That(Meter.CaptionFor("Output", false), Is.EqualTo("Out"));
                Assert.That(Meter.CaptionFor("Output (true peak)", false), Is.EqualTo("Out"));
                Assert.That(Meter.CaptionFor("Output L", false), Is.EqualTo("L"));
                Assert.That(Meter.CaptionFor("Output R", false), Is.EqualTo("R"));
                Assert.That(Meter.CaptionFor("Gain reduction", true), Is.EqualTo("GR"));
                Assert.That(Meter.CaptionFor("Ducking", true), Is.EqualTo("GR"));
                Assert.That(Meter.CaptionFor("Envelope", false), Is.EqualTo(""), "a label the kit does not know has no caption");
                Assert.That(Meter.CaptionFor("", false), Is.EqualTo(""));
            });
        }

        [AvaloniaTest]
        public void AMeterDrawsItsCaptionUnderTheBarAndKeepsItsSize()
        {
            var withCaption = new Meter("Output", () => 0f, Palette.DimText, 120);
            var without = new Meter("Output", () => 0f, Palette.DimText, 120, caption: "");
            var panel = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 20, Margin = new Thickness(10) };
            panel.Children.Add(withCaption);
            panel.Children.Add(without);
            var window = Host(panel);
            try
            {
                Assert.That(withCaption.Bounds.Size, Is.EqualTo(without.Bounds.Size), "the caption sits inside the meter's height");
                Assert.That(withCaption.Bounds.Height, Is.EqualTo(120).Within(0.5));
                var f = Frame(window);
                int Marks(Control m)
                {
                    var r = In(m, window);
                    int n = 0;
                    uint bg = f.Pixels[(int)(r.Bottom - 3) * f.Width + (int)(r.Left + 1)];
                    for (int y = (int)(r.Bottom - 11); y < (int)(r.Bottom - 2); y++)
                        for (int x = (int)(r.Left + 3); x < (int)(r.Right - 3); x++)
                        {
                            uint p = f.Pixels[y * f.Width + x];
                            int d = Math.Abs((int)((p >> 16) & 0xFF) - (int)((bg >> 16) & 0xFF)) + Math.Abs((int)((p >> 8) & 0xFF) - (int)((bg >> 8) & 0xFF)) + Math.Abs((int)(p & 0xFF) - (int)(bg & 0xFF));
                            if (d > 60) n++;
                        }
                    return n;
                }
                Assert.That(Marks(withCaption), Is.GreaterThan(5), "the word is drawn under the bar");
                Assert.That(Marks(without), Is.EqualTo(0), "a meter without a caption is the bar as before");
            }
            finally { window.Close(); }
        }

        // ------------------------------------------------------------------ OutputSection

        [AvaloniaTest]
        public void OutputSectionPutsAmountMixOutputAndTheExtrasInOrderWithTheMetersAtTheRightEdge()
        {
            var m = NeoEditorTests.Add("Neo Comp", "Layout Comp");
            try
            {
                // The studio's own copy of the kit, over a table of four parameters (the machine's first four stand behind them).
                var table = new[]
                {
                    new ParamDef(0, "attack", "Attack", 0, 1000, 500, MapKind.Linear, 0, 1),
                    new ParamDef(1, "mix", "Mix", 0, 1000, 500, MapKind.Linear, 0, 1),
                    new ParamDef(2, "output", "Output", 0, 1000, 500, MapKind.Linear, 0, 1),
                    new ParamDef(3, "amount", "Amount", 0, 2000, 1000, MapKind.Linear, 0, 2),
                };
                var ctx = new EditorContext(m, table, Accent);
                int attack = OutputSection.IndexOf(ctx, "Attack");
                Assert.That(attack, Is.EqualTo(0));
                var meters = new Control[] { new Meter("Input", () => 0f, Palette.DimText, 100), new Meter("Output", () => 0f, ctx.Accent, 100) };
                var section = OutputSection.Create(ctx, new Control[] { new ParamKnob(ctx, attack, diameter: 40) }, meters);
                var wide = Box("Wide", 600, 40);
                var window = Host(Layout.Rows(Layout.Row(wide), Layout.Row(section)));
                try
                {
                    var knobs = section.GetVisualDescendants().OfType<ParamKnob>().OrderBy(k => In(k, window).Left).ToList();
                    var names = knobs.Select(k => k.Label).ToList();
                    Assert.Multiple(() =>
                    {
                        Assert.That(names.Take(2), Is.EqualTo(new[] { "Amount", "Mix" }), "Amount, then Mix, first");
                        Assert.That(names.Last(), Is.EqualTo("Attack"), "the extras after them");
                        Assert.That(knobs.Select(k => k.Bounds.Width).Distinct().Count(), Is.EqualTo(1), "one size");
                        var last = In(meters[1], window);
                        Assert.That(In(section, window).Right - last.Right, Is.LessThan(14), "the meters end at the section's right edge");
                        Assert.That(In(meters[0], window).Right, Is.LessThan(last.Left + 1), "In before Out");
                        Assert.That(((Meter)meters[0]).Caption, Is.EqualTo("In"));
                        Assert.That(((Meter)meters[1]).Caption, Is.EqualTo("Out"));
                        Assert.That(In(section, window).Right, Is.EqualTo(In(wide, window).Right).Within(0.5), "the section takes the row's slack");
                        Assert.That(knobs.Select(k => Math.Round(In(k, window).Top)).Distinct().Count(), Is.EqualTo(1), "no columns argument (UX31): the knobs stay in one row");
                    });
                }
                finally { window.Close(); }
                // UX31: with columns, the same knobs in the same order fill a grid of that many columns.
                var gridded = OutputSection.Create(ctx, new Control[] { new ParamKnob(ctx, attack, diameter: 40) }, null, columns: 2);
                var window2 = Host(Layout.Rows(Layout.Row(gridded)));
                try
                {
                    var k2 = gridded.GetVisualDescendants().OfType<ParamKnob>().OrderBy(k => In(k, window2).Top).ThenBy(k => In(k, window2).Left).ToList();
                    Assert.Multiple(() =>
                    {
                        Assert.That(k2.Select(k => k.Label), Is.EqualTo(new[] { "Amount", "Mix", "Output", "Attack" }), "Amount, Mix, Output, then the extras, row by row");
                        Assert.That(k2.Select(k => Math.Round(In(k, window2).Left)).Distinct().Count(), Is.EqualTo(2), "two columns");
                        Assert.That(k2.Select(k => Math.Round(In(k, window2).Top)).Distinct().Count(), Is.EqualTo(2), "two rows");
                    });
                }
                finally { window2.Close(); }
            }
            finally
            {
                NeoEditorTests.Remove(m);
            }
        }

        // ------------------------------------------------------------------ every Neo editor

        sealed record Violation(string Machine, string Rule, string Detail);

        static List<Violation> Check(string machine, Control editor)
        {
            var found = new List<Violation>();
            var root = TopLevel.GetTopLevel(editor) as Visual ?? editor;
            // The editor is built into its machine's assembly with its own copy of the kit: its panels are found by name.
            static bool IsSection(Visual v) => v is Border && v.GetType().Name == "Section";
            var all = editor.GetVisualDescendants().Where(IsSection).Cast<Border>().Where(s => s.IsEffectivelyVisible && s.Bounds.Width > 0 && s.Bounds.Height > 0).ToList();
            var panels = all.Where(s => !s.GetVisualAncestors().Any(IsSection)).ToList();
            static string TitleOf(Border s) => Avalonia.Automation.AutomationProperties.GetName(s) ?? "";
            var box = In(editor, root);

            // Rows: panels whose heights overlap are one row, chained (a column of two beside a tall one is one row).
            var rects = panels.Select(p => (Panel: p, Rect: In(p, root))).OrderBy(x => x.Rect.Top).ThenBy(x => x.Rect.Left).ToList();
            var rows = new List<List<(Border Panel, Rect Rect)>>();
            double bottom = double.NegativeInfinity;
            foreach (var x in rects)
            {
                if (rows.Count == 0 || x.Rect.Top >= bottom - 1) { rows.Add(new List<(Border, Rect)>()); bottom = double.NegativeInfinity; }
                rows[^1].Add(x);
                bottom = Math.Max(bottom, x.Rect.Bottom);
            }
            if (rows.Count > 1)
            {
                double widest = rows.Max(r => r.Max(x => x.Rect.Right));
                foreach (var r in rows)
                {
                    double end = r.Max(x => x.Rect.Right);
                    if (Math.Abs(end - widest) > 1)
                        found.Add(new Violation(machine, "ragged", $"the row of {string.Join(", ", r.Select(x => TitleOf(x.Panel)))} ends at x {end:0} of {widest:0}"));
                }
            }

            // Clipped: a panel outside its editor, or its content outside the panel.
            foreach (var p in all)
            {
                var pr = In(p, root);
                if (pr.Right > box.Right + 1 || pr.Bottom > box.Bottom + 1 || pr.Left < box.Left - 1 || pr.Top < box.Top - 1)
                    found.Add(new Violation(machine, "clipped", $"{TitleOf(p)} sticks out of the editor"));
                if (p.Child is Panel body && body.Children.Count > 1)
                {
                    var content = In(body.Children[1], root);
                    if (content.Right > pr.Right + 1 || content.Bottom > pr.Bottom + 1)
                        found.Add(new Violation(machine, "clipped", $"the content of {TitleOf(p)} sticks out of it ({content.Right - pr.Right:0}, {content.Bottom - pr.Bottom:0})"));
                }
            }
            return found;
        }

        static string RepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AGENTS.md"))) dir = dir.Parent;
            Assert.That(dir, Is.Not.Null, "the repository root (AGENTS.md) above the test output");
            return dir!.FullName;
        }

        static string BaselinePath(string root) => Path.Combine(root, "ReBuzz.Studio.Tests", "Ux", "Baselines", "editor-layout.txt");

        static Dictionary<(string Machine, string Rule), int> LoadBaseline(string path)
        {
            var d = new Dictionary<(string, string), int>();
            if (!File.Exists(path)) return d;
            foreach (var raw in File.ReadAllLines(path))
            {
                if (raw.Length == 0 || raw[0] == '#') continue;
                var p = raw.Split('\t');
                Assert.That(p.Length, Is.EqualTo(3), "Baselines/editor-layout.txt: a line is 'machine<TAB>rule<TAB>count': " + raw);
                d[(p[0], p[1])] = int.Parse(p[2], System.Globalization.CultureInfo.InvariantCulture);
            }
            return d;
        }

        [AvaloniaTest]
        public void EveryNeoEditorsRowsEndTogetherAndNoPanelIsClipped()
        {
            var all = new List<Violation>();
            foreach (var e in NeoEditorTests.Editors)
            {
                var m = NeoEditorTests.Add(e.Machine, "Layout " + e.Machine);
                try
                {
                    var window = NeoEditorTests.OpenEditor(m);
                    NeoEditorTests.WaitReady(m, window);
                    var editor = StudioMachineUiHost.ContentOf(window)!;
                    var found = Check(e.Machine, editor);
                    TestContext.Out.WriteLine($"{e.Machine}: {found.Count(v => v.Rule == "ragged")} ragged, {found.Count(v => v.Rule == "clipped")} clipped");
                    foreach (var v in found) TestContext.Out.WriteLine($"    {v.Rule}: {v.Detail}");
                    all.AddRange(found);
                }
                finally
                {
                    NeoEditorTests.Remove(m);
                }
            }

            var path = BaselinePath(RepoRoot());
            if (Environment.GetEnvironmentVariable("NEOBUZZ_WRITE_BASELINES") == "1")
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var sb = new StringBuilder();
                sb.Append("# The editor layout violations that exist (EditorLayoutTests, UX6): machine, rule, how many. A machine may have fewer, never more.\n");
                sb.Append("# The coordinator regenerates it: NEOBUZZ_WRITE_BASELINES=1 dotnet test --filter EditorLayoutTests. UX51 deletes it.\n");
                foreach (var g in all.GroupBy(v => (v.Machine, v.Rule)).OrderBy(g => g.Key.Machine, StringComparer.Ordinal).ThenBy(g => g.Key.Rule, StringComparer.Ordinal))
                    sb.Append(g.Key.Machine).Append('\t').Append(g.Key.Rule).Append('\t').Append(g.Count()).Append('\n');
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
                TestContext.Out.WriteLine($"wrote {path}: {all.Count} violations");
                return;
            }

            var baseline = LoadBaseline(path);
            var report = new List<string>();
            foreach (var g in all.GroupBy(v => (v.Machine, v.Rule)).OrderBy(g => g.Key.Machine, StringComparer.Ordinal))
            {
                baseline.TryGetValue(g.Key, out int allowed);
                if (g.Count() <= allowed) continue;
                report.Add($"{g.Key.Machine}: {g.Count()} {g.Key.Rule} (baseline {allowed})");
                foreach (var v in g.Take(8)) report.Add("    " + v.Detail);
            }
            Assert.That(report, Is.Empty,
                "Editor layout violations beyond the baseline. Build the editor's panels with Layout.Rows (every row ends with the widest) and keep each panel inside its editor:\n" + string.Join("\n", report));
            TestContext.Out.WriteLine($"{all.Count} violations, all in the baseline ({baseline.Values.Sum()} allowed for {baseline.Count} machine and rule pairs)");
        }
    }
}
