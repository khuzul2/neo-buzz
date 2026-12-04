// Fork (UX2 of the UI polish, #241; PA-1, A-085, A-086, A-103): one accent and one "on" style. Every checked control (toggle button,
// check box, radio button, switch), every selected row and every slider resolves to the studio's tokens in both themes, none draws
// Fluent's #0078D7 or the old pale #7FA7D9, the text on the selection fill is 4.5:1 or more, and a scroll bar has no arrow buttons.

using System;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NUnit.Framework;
using ReBuzz.Studio.Shell.Design;

namespace ReBuzz.Studio.Tests.Ux
{
    public class AccentTests
    {
        static readonly AppearanceTheme[] Themes = { AppearanceTheme.Dark, AppearanceTheme.Light };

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

        static int Near(uint[] pixels, uint rgb, int tolerance = 10)
        {
            int n = 0;
            foreach (var p in pixels)
            {
                int d = Math.Abs((int)((p >> 16) & 0xFF) - (int)((rgb >> 16) & 0xFF)) + Math.Abs((int)((p >> 8) & 0xFF) - (int)((rgb >> 8) & 0xFF)) + Math.Abs((int)(p & 0xFF) - (int)(rgb & 0xFF));
                if (d <= tolerance) n++;
            }
            return n;
        }

        static uint Rgb(Color c) => (uint)((c.R << 16) | (c.G << 8) | c.B);

        static void Use(AppearanceTheme theme)
        {
            StudioTheme.Kind = theme;
            StudioTheme.Refresh();
            Dispatcher.UIThread.RunJobs();
        }

        const uint FluentBlue = 0x0078D7, PaleBlue = 0x7FA7D9;

        [AvaloniaTest]
        public void EveryCheckedControlResolvesToTheTokenAccentInBothThemes()
        {
            var was = StudioTheme.Kind;
            using var restore = Studio.AfterTest(() => Use(was));
            var toggle = new ToggleButton { Content = "Lit", IsChecked = true, Width = 90, Height = 30 };
            var box = new CheckBox { Content = "Ticked", IsChecked = true };
            var radio = new RadioButton { Content = "Chosen", IsChecked = true };
            var slider = new Slider { Minimum = 0, Maximum = 10, Value = 6, Width = 160 };
            var list = new ListBox { Width = 160, Height = 80, ItemsSource = new[] { "One", "Two", "Three" }, SelectedIndex = 1 };
            var field = new TextBox { Text = "Focused" };
            var window = new Window
            {
                Width = 360, Height = 340,
                Content = new StackPanel { Spacing = 6, Children = { toggle, box, radio, slider, list, field } },
            };
            window.Show();
            field.Focus();
            try
            {
                foreach (var theme in Themes)
                {
                    Use(theme);
                    window.UpdateLayout();
                    var variant = window.ActualThemeVariant;
                    var fill = StudioTokens.SelectionFill;
                    var accent = StudioTokens.Accent;

                    Color Resolved(string key)
                    {
                        Assert.That(window.TryFindResource(key, variant, out var v), Is.True, $"{theme}: {key} is defined");
                        return v is ISolidColorBrush b ? b.Color : (Color)v!;
                    }

                    foreach (var key in new[] { "ToggleButtonBackgroundChecked", "ToggleButtonBackgroundCheckedPointerOver", "ToggleButtonBackgroundCheckedPressed",
                                                "CheckBoxCheckBackgroundFillChecked", "CheckBoxCheckBackgroundFillCheckedPointerOver", "RadioButtonOuterEllipseCheckedFill",
                                                "ToggleSwitchFillOn", "ComboBoxItemBackgroundSelected", "SystemControlHighlightAccentBrush", "SystemAccentColor" })
                        Assert.That(Resolved(key), Is.EqualTo(fill), $"{theme}: {key} is the selection fill");
                    foreach (var key in new[] { "SliderThumbBackground", "SliderTrackValueFill", "SliderThumbBackgroundPointerOver" })
                        Assert.That(Resolved(key), Is.EqualTo(accent), $"{theme}: {key} is the accent");
                    foreach (var key in new[] { "ToggleButtonForegroundChecked", "CheckBoxCheckGlyphForegroundChecked", "RadioButtonCheckGlyphFill" })
                        Assert.That(Resolved(key), Is.EqualTo(Colors.White), $"{theme}: {key} is white");

                    // What is drawn: the lit toggle and the selected row are the selection fill, and no pixel is Fluent's blue or the pale blue.
                    var f = Frame(window);
                    var at = toggle.TranslatePoint(new Point(6, 15), window)!.Value;     // inside the toggle, left of its text
                    Assert.That(f.Pixels[(int)at.Y * f.Width + (int)at.X], Is.EqualTo(Rgb(fill)), $"{theme}: the lit toggle is the selection fill");
                    var row = list.GetVisualDescendants().OfType<ListBoxItem>().First(i => i.IsSelected);
                    var rat = row.TranslatePoint(new Point(row.Bounds.Width - 6, row.Bounds.Height / 2), window)!.Value;
                    Assert.That(f.Pixels[(int)rat.Y * f.Width + (int)rat.X], Is.EqualTo(Rgb(fill)), $"{theme}: the selected row is the selection fill");
                    Assert.That(Near(f.Pixels, FluentBlue, 2), Is.EqualTo(0), $"{theme}: no #0078D7 pixel");
                    Assert.That(Near(f.Pixels, PaleBlue, 2), Is.EqualTo(0), $"{theme}: no #7FA7D9 pixel");
                    Assert.That(Near(f.Pixels, Rgb(accent), 4), Is.GreaterThan(0), $"{theme}: the slider is the accent");
                }
            }
            finally
            {
                window.Close();
            }
        }

        [Test]
        public void TextOnTheSelectionFillIsReadable()
        {
            foreach (var (name, set) in new[] { ("Dark", NeoBuzz.Editor.Tokens.Dark), ("Light", NeoBuzz.Editor.Tokens.Light) })
            {
                var fill = Color.FromRgb(set.SelectionFill.R, set.SelectionFill.G, set.SelectionFill.B);
                Assert.That(StudioTokens.Contrast(Colors.White, fill), Is.GreaterThanOrEqualTo(4.5), $"{name}: white on the selection fill");
            }
        }

        [AvaloniaTest]
        public void TheLitToggleBrushIsTheSelectionFillAndTheFaderIsTheAccent()
        {
            // SessionPalette.Fader was #7FA7D9 (dark) with dark text: the lit toggles' "on" is the selection fill, the fader the accent.
            var was = StudioTheme.Kind;
            using var restore = Studio.AfterTest(() => Use(was));
            foreach (var theme in Themes)
            {
                Use(theme);
                var on = (ISolidColorBrush)Views.Session.SessionPalette.On;
                Assert.That(on.Color, Is.EqualTo(StudioTokens.SelectionFill), theme.ToString());
                Assert.That(((ISolidColorBrush)Views.Session.SessionPalette.TextOn(on)).Color, Is.EqualTo(Colors.White), theme.ToString());
                Assert.That(((ISolidColorBrush)Views.Session.SessionPalette.Fader).Color, Is.EqualTo(StudioTokens.Accent), theme.ToString());
            }
        }

        [AvaloniaTest]
        public void AScrollBarIsThinAndHidesWhenIdleWithoutArrowButtons()
        {
            var scroll = new ScrollViewer
            {
                Width = 120, Height = 60,
                Content = new Border { Width = 400, Height = 400 },
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            };
            var window = new Window { Width = 200, Height = 120, Content = scroll };
            window.Show();
            try
            {
                window.UpdateLayout();
                var bars = scroll.GetVisualDescendants().OfType<ScrollBar>().ToList();
                Assert.That(bars, Is.Not.Empty);
                foreach (var bar in bars)
                {
                    Assert.That(bar.AllowAutoHide, Is.True);
                    foreach (var button in bar.GetVisualDescendants().OfType<RepeatButton>().Where(b => b.Name is "PART_LineUpButton" or "PART_LineDownButton" or "PART_LineLeftButton" or "PART_LineRightButton"))
                        Assert.That(button.IsVisible, Is.False, button.Name);
                }
            }
            finally
            {
                window.Close();
            }
        }
    }
}
