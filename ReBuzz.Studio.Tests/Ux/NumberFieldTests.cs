// Fork (UX3 of #246): the studio's one number field. Typing, dragging, the wheel and the keys, the limits, and no clipped digits at the
// widest value of every range the studio uses; and the style rule that no file under ReBuzz.Studio/ builds Avalonia's NumericUpDown (the
// tracker's is in Baselines/NumericUpDown.txt until UX20).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using ReBuzz.Studio.Shell.Design;

namespace ReBuzz.Studio.Tests.Ux
{
    public class NumberFieldTests
    {
        static (Window Window, StudioNumberField Field) Stage(Action<StudioNumberField> setup = null)
        {
            var field = new StudioNumberField { Minimum = 0, Maximum = 100, Increment = 1, Value = 50 };
            setup?.Invoke(field);
            var window = new Window { Width = 400, Height = 200, Content = new StackPanel { Margin = new Thickness(20), Children = { field } } };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            return (window, field);
        }

        static Point Centre(Window w, Avalonia.Controls.Control c) => c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), w)!.Value;

        static void Settle() => Dispatcher.UIThread.RunJobs();

        [AvaloniaTest]
        public void ItIsTwentyFourPointsHighWithNoSteppersByDefault()
        {
            var (window, field) = Stage();
            try
            {
                Assert.That(field.Bounds.Height, Is.EqualTo(StudioNumberField.FieldHeight));
                Assert.That(field.ShowSteppers, Is.False);
            }
            finally { window.Close(); }
        }

        [AvaloniaTest]
        public void TypingTakesANumberAndAWrongOneIsPutBack()
        {
            var (window, field) = Stage();
            try
            {
                var edits = new List<decimal>();
                field.Edited += v => edits.Add(v);
                field.BeginEdit();
                Settle();
                Assert.That(field.Box.IsFocused, Is.True, "double-click and BeginEdit focus the text");
                field.Box.Text = "42";
                field.Commit();
                Assert.That(field.Value, Is.EqualTo(42m));
                Assert.That(edits, Is.EqualTo(new[] { 42m }));

                field.Box.Text = "abc";
                field.Commit();
                Assert.That(field.Value, Is.EqualTo(42m), "no number: the old one stays");
                Assert.That(field.Box.Text, Is.EqualTo("42"));

                field.Box.Text = "−15";
                field.Commit();
                Assert.That(field.Value, Is.EqualTo(0m), "a typed minus (U+2212 too) is read, and the minimum holds");
            }
            finally { window.Close(); }
        }

        [AvaloniaTest]
        public void EnterKeepsAndEscapeUndoes()
        {
            var (window, field) = Stage();
            try
            {
                field.BeginEdit();
                Settle();
                field.Box.Text = "77";
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                Settle();
                Assert.That(field.Value, Is.EqualTo(77m));

                field.BeginEdit();
                Settle();
                field.Box.Text = "12";
                window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                Settle();
                Assert.That(field.Value, Is.EqualTo(77m), "Esc puts the old number back");
                Assert.That(field.Box.Text, Is.EqualTo("77"));
            }
            finally { window.Close(); }
        }

        [AvaloniaTest]
        public void DraggingUpRaisesAndShiftGoesTenTimesAsFar()
        {
            var (window, field) = Stage();
            try
            {
                var p = Centre(window, field);
                window.MouseDown(p, MouseButton.Left);
                window.MouseMove(new Point(p.X, p.Y - 3 * StudioNumberField.PixelsPerStep), RawInputModifiers.LeftMouseButton);
                Settle();
                Assert.That(field.Value, Is.EqualTo(53m), "three steps up");
                window.MouseMove(new Point(p.X, p.Y + 2 * StudioNumberField.PixelsPerStep), RawInputModifiers.LeftMouseButton);
                Assert.That(field.Value, Is.EqualTo(48m), "two below where it started");
                window.MouseMove(new Point(p.X, p.Y - StudioNumberField.PixelsPerStep), RawInputModifiers.LeftMouseButton | RawInputModifiers.Shift);
                Assert.That(field.Value, Is.EqualTo(60m), "Shift: ten per step");
                window.MouseUp(new Point(p.X, p.Y - StudioNumberField.PixelsPerStep), MouseButton.Left);
                window.MouseMove(new Point(p.X, p.Y - 30), RawInputModifiers.None);
                Assert.That(field.Value, Is.EqualTo(60m), "released: moving changes nothing");
            }
            finally { window.Close(); }
        }

        [AvaloniaTest]
        public void TheWheelStepsByTheIncrementAndShiftByTen()
        {
            var (window, field) = Stage(f => f.Increment = 5);
            try
            {
                var p = Centre(window, field);
                window.MouseWheel(p, new Vector(0, 1));
                Assert.That(field.Value, Is.EqualTo(55m));
                window.MouseWheel(p, new Vector(0, -1));
                window.MouseWheel(p, new Vector(0, -1));
                Assert.That(field.Value, Is.EqualTo(45m));
                window.MouseWheel(p, new Vector(0, 1), RawInputModifiers.Shift);
                Assert.That(field.Value, Is.EqualTo(95m), "Shift: ten increments");
            }
            finally { window.Close(); }
        }

        [AvaloniaTest]
        public void TheLimitsHoldForEveryWayOfChangingIt()
        {
            var (window, field) = Stage(f => { f.Minimum = -100; f.Maximum = 100; f.Value = 98; });
            try
            {
                var p = Centre(window, field);
                window.MouseWheel(p, new Vector(0, 1), RawInputModifiers.Shift);
                Assert.That(field.Value, Is.EqualTo(100m), "the wheel stops at the maximum");
                field.Value = 5000;
                Assert.That(field.Value, Is.EqualTo(100m), "code is clamped too");
                field.Value = -5000;
                Assert.That(field.Value, Is.EqualTo(-100m));
                field.Maximum = 50;
                field.Minimum = -50;
                Assert.That(field.Value, Is.EqualTo(-50m), "a range that narrows takes the value with it");
                field.BeginEdit();
                field.Box.Text = "9999";
                field.Commit();
                Assert.That(field.Value, Is.EqualTo(50m), "typed numbers are clamped");
                window.MouseDown(p, MouseButton.Left);
                window.MouseMove(new Point(p.X, p.Y - 3000), RawInputModifiers.LeftMouseButton);
                Assert.That(field.Value, Is.EqualTo(50m), "a long drag stops at the maximum");
                window.MouseUp(new Point(p.X, p.Y - 3000), MouseButton.Left);
            }
            finally { window.Close(); }
        }

        [AvaloniaTest]
        public void ValueChangedFiresForCodeAndForThePerson()
        {
            var (window, field) = Stage();
            try
            {
                var seen = new List<(decimal?, decimal?)>();
                field.ValueChanged += (s, e) => seen.Add((e.OldValue, e.NewValue));
                field.Value = 60;
                field.Value = 60;
                window.MouseWheel(Centre(window, field), new Vector(0, 1));
                Assert.That(seen, Is.EqualTo(new[] { ((decimal?)50, (decimal?)60), (60, 61) }), "once for a change, never for the same value");
            }
            finally { window.Close(); }
        }

        [AvaloniaTest]
        public void SteppersStepAndTheNameReachesTheTextBox()
        {
            var (window, field) = Stage(f => f.ShowSteppers = true);
            try
            {
                Avalonia.Automation.AutomationProperties.SetName(field, "Depth");
                Assert.That(Avalonia.Automation.AutomationProperties.GetName(field.Box), Is.EqualTo("Depth"));
                var buttons = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(field).OfType<Avalonia.Controls.RepeatButton>().ToList();
                Assert.That(buttons, Has.Count.EqualTo(2));
                Assert.That(buttons.All(b => b.Bounds.Height <= StudioNumberField.FieldHeight / 2 && b.IsEffectivelyVisible), Is.True, "small: two in the field's height");
                buttons[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.RepeatButton.ClickEvent));
                Assert.That(field.Value, Is.EqualTo(51m));
                buttons[1].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.RepeatButton.ClickEvent));
                buttons[1].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.RepeatButton.ClickEvent));
                Assert.That(field.Value, Is.EqualTo(49m));
            }
            finally { window.Close(); }
        }

        [AvaloniaTest]
        public void TheWidestValueOfEveryRangeFitsWithNoClipping()
        {
            // The ranges of the studio's fields: slot positions, a root note, a depth in percent, a knob count, a percent of range.
            var ranges = new (decimal Min, decimal Max, int? Digits, bool Steppers)[]
            {
                (0, 127, null, true), (-100, 100, null, true), (0, 64, null, true), (0, 100, null, false), (0, int.MaxValue / 2, 10, true), (-9999, 99999, null, true),
            };
            foreach (var r in ranges)
            {
                var (window, field) = Stage(f => { f.Minimum = r.Min; f.Maximum = r.Max; f.Digits = r.Digits; f.ShowSteppers = r.Steppers; });
                try
                {
                    foreach (decimal v in new[] { r.Min, r.Max })
                    {
                        field.Value = v;
                        Settle();
                        var text = new FormattedText(field.Box.Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(field.Box.FontFamily), field.Box.FontSize, Brushes.Black);
                        double room = field.Box.Bounds.Width - field.Box.Padding.Left - field.Box.Padding.Right;
                        Assert.That(text.Width, Is.LessThanOrEqualTo(room), $"{field.Box.Text} in {r.Min}..{r.Max} is not clipped");
                        var inside = field.Box.TranslatePoint(new Point(0, 0), field)!.Value;
                        Assert.That(inside.X, Is.GreaterThanOrEqualTo(0), "the text box starts inside the field, not past its left edge");
                        Assert.That(inside.X + field.Box.Bounds.Width, Is.LessThanOrEqualTo(field.Bounds.Width - (r.Steppers ? StudioNumberField.StepperWidth : 0)), "and ends inside it");
                        Assert.That(field.Bounds.Height, Is.EqualTo(StudioNumberField.FieldHeight));
                        Assert.That(field.Bounds.Right, Is.LessThanOrEqualTo(window.Bounds.Width), "and it is on screen");
                    }
                    Assert.That(field.Box.Text.Length, Is.GreaterThan(0));
                }
                finally { window.Close(); }
            }
        }

        // ------------------------------------------------------------------ the style rule

        static string RepoRoot()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "ReBuzz.sln"))) return dir.FullName;
            return null;
        }

        /// <summary>The baseline's lines (repo-relative paths), blank lines and # comments left out. Its own loader: each check has its own file.</summary>
        static HashSet<string> Baseline(string root)
        {
            string path = Path.Combine(root, "ReBuzz.Studio.Tests", "Ux", "Baselines", "NumericUpDown.txt");
            if (!File.Exists(path)) return new HashSet<string>();
            return File.ReadAllLines(path).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToHashSet(StringComparer.Ordinal);
        }

        [Test]
        public void NoFileBuildsAStockNumericUpDownOutsideTheBaseline()
        {
            string root = RepoRoot();
            Assert.That(root, Is.Not.Null, "the repo root (ReBuzz.sln) is above the test's output");
            var baseline = Baseline(root);
            var use = new Regex(@"\bNumericUpDown\b");
            var found = new List<string>();
            foreach (string dir in new[] { "ReBuzz.Studio", "ModernPatternEditor" })
            {
                string top = Path.Combine(root, dir);
                if (!Directory.Exists(top)) continue;
                foreach (string file in Directory.EnumerateFiles(top, "*.cs", SearchOption.AllDirectories))
                {
                    string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                    if (rel.Contains("/obj/") || rel.Contains("/bin/")) continue;
                    // Code only: a comment that names the control it replaced is not a use.
                    bool uses = File.ReadLines(file).Any(l => use.IsMatch(l.Split("//")[0]));
                    if (uses && !baseline.Contains(rel)) found.Add(rel);
                }
            }
            Assert.That(found, Is.Empty, "use StudioNumberField (Shell/Design/StudioNumberField.cs); the tracker is baselined until UX20");
        }
    }
}
