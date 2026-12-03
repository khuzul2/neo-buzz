// UX55 (#272): wave 3 leftovers and the text sweep. The empty state's steps (one row or one column, never a 2 + 1 wrap), the track arrows'
// disabled look, the device names the app shows, and the rest of the sweep's checks, one test group per block.

using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Core.Clips;
using ReBuzz.Core.Session;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Commands;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Views.Audio;
using ReBuzz.Studio.Views.Detail;
using ReBuzz.Studio.Views.Sequence;

namespace ReBuzz.Studio.Tests.Ux
{
    using Control = Avalonia.Controls.Control;

    [TestFixture]
    public class Ux55Tests
    {
        // ------------------------------------------------------------------ 2: the empty state's steps

        [AvaloniaTest]
        public void TheEmptyStatesStepsAreOneRowOrOneColumnNeverAWrap()
        {
            var empty = new EmptyState(Studio.Host.Core);
            var next = new (string, System.Action)[] { ("Add machine…", () => { }) };
            foreach (double width in new[] { 260.0, 300.0, 340.0, 460.0, 900.0 })
            {
                empty.Update(true, "w" + width, "Nothing yet", "Add something.", next, starters: true);
                var window = new Window { Width = width + 40, Height = 400, Content = new Border { Child = empty, Width = width } };
                window.Show();
                try
                {
                    window.UpdateLayout();
                    var tops = empty.Buttons.Select(b => b.TranslatePoint(new Point(0, 0), window)!.Value.Y).Distinct().Count();
                    var lefts = empty.Buttons.Select(b => b.TranslatePoint(new Point(0, 0), window)!.Value.X).Distinct().Count();
                    Assert.That(empty.Buttons.Count, Is.GreaterThanOrEqualTo(3), "the starters and Add machine");
                    if (empty.StepsAreAColumn)
                    {
                        Assert.That(lefts, Is.EqualTo(1), $"a column at {width}: one left edge");
                        Assert.That(tops, Is.EqualTo(empty.Buttons.Count), $"a column at {width}: one button to a line");
                        var widths = empty.Buttons.Select(b => System.Math.Round(b.Bounds.Width)).Distinct().Count();
                        Assert.That(widths, Is.EqualTo(1), "the column's buttons are one width");
                    }
                    else
                        Assert.That(tops, Is.EqualTo(1), $"a row at {width}: every step on one line, not wrapped");
                }
                finally { window.Close(); }
            }
        }

        [AvaloniaTest]
        public void TheEmptyStatesStepsAreOneRowAtTheDefaultWidthAndAColumnWhenNarrow()
        {
            var empty = new EmptyState(Studio.Host.Core);
            empty.Update(true, "a", "t", "x", new (string, System.Action)[] { ("Add machine…", () => { }) }, starters: true);
            var wide = new Window { Width = 700, Height = 300, Content = new Border { Child = empty, Width = 460 } };
            wide.Show();
            wide.UpdateLayout();
            Assert.That(empty.StepsAreAColumn, Is.False, "the default width holds them in one row");
            wide.Content = null;
            wide.Close();
            var narrow = new Window { Width = 300, Height = 300, Content = new Border { Child = empty, Width = 220 } };
            narrow.Show();
            narrow.UpdateLayout();
            Assert.That(empty.StepsAreAColumn, Is.True, "a narrow panel gets one deliberate column");
            narrow.Close();
        }

        // ------------------------------------------------------------------ 3: the track arrows

        [AvaloniaTest]
        public void TheTrackArrowsHaveNoLocalOpacityWhenDisabled()
        {
            var core = Studio.Host.Core;
            var selector = new TrackSelector(() => core);
            selector.Refresh();
            Assert.That(selector.PreviousButton.Opacity, Is.EqualTo(1.0), "dimmed by the style's disabled look");
            Assert.That(selector.NextButton.Opacity, Is.EqualTo(1.0));
            Assert.That(selector.PreviousButton.IsEnabled, Is.EqualTo(core.MidiMapping.Tracks.Count > 0));
        }

        // ------------------------------------------------------------------ 4: audio device names

        [TestCase("PortAudio: MacBook Pro Speakers (Core Audio)", false, "MacBook Pro Speakers")]
        [TestCase("PortAudio: External Headphones (Core Audio)", false, "External Headphones")]
        [TestCase("PortAudio: USB Audio (2) (ALSA)", false, "USB Audio (2)")]
        [TestCase("PortAudio: default", false, "System default")]
        [TestCase("PortAudio: default", true, "System default")]
        [TestCase("PortAudio: Speakers (Windows WDM-KS)", true, "Speakers (direct)")]
        [TestCase("PortAudio: Speakers (MME)", true, "Speakers (compatible)")]
        [TestCase("PortAudio: Speakers (Windows WASAPI)", true, "Speakers (shared)")]
        [TestCase("PortAudio: Speakers (ASIO)", true, "Speakers (low latency)")]
        [TestCase("PortAudio: Odd Device (Strange API)", true, "Odd Device")]
        [TestCase("WASAPI: Shared, low latency - Speakers", true, "Speakers (low latency)")]
        [TestCase("WASAPI: Shared - Speakers", true, "Speakers (shared)")]
        [TestCase("WASAPI: Exclusive (other apps go silent) - Speakers", true, "Speakers (exclusive)")]
        [TestCase("WASAPI: Shared, low latency", true, "System default (low latency)")]
        [TestCase("WASAPI: Exclusive (other apps go silent)", true, "System default (exclusive)")]
        [TestCase("Focusrite USB ASIO", true, "Focusrite USB ASIO")]
        [TestCase("", false, "")]
        public void ADeviceIsShownByItsNameWithNoDriverAndNoHostApi(string stored, bool windows, string shown)
        {
            Assert.That(DeviceNames.Display(stored, windows), Is.EqualTo(shown));
            Assert.That(DeviceNames.Display(stored, windows), Does.Not.Contain("PortAudio").And.Not.Contain("WASAPI:").And.Not.Contain("Core Audio"));
        }

        [Test]
        public void OnAMacTheBracketIsDroppedForEveryHostApi()
        {
            foreach (var api in new[] { "Core Audio", "ALSA", "JACK", "PulseAudio", "Windows WDM-KS", "MME" })
                Assert.That(DeviceNames.Display($"PortAudio: Some Device ({api})", windows: false), Is.EqualTo("Some Device"), api);
        }

        // ------------------------------------------------------------------ 7: the envelope bar folds to one row

        sealed class FixedAxis : IEnvelopeAxis
        {
            public double Gutter => 0;
            public int GridUnits => ClipEvent.TimeBase;
            public int BeatUnits => ClipEvent.TimeBase * 4;
            public int BarUnits => ClipEvent.TimeBase * 16;
            public (int From, int To)? Loop => null;
            public int Playhead => -1;
            public event System.Action Changed { add { } remove { } }
            public double X(int time) => time * 0.1;
            public int TimeAt(double x) => (int)(x / 0.1);
            public void Zoom(double factor) { }
            public void ScrollBy(double pixels) { }
        }

        [AvaloniaTest]
        public void AClipWithNoEnvelopeShowsOnlyAPlusEnvelopeRowUntilALaneIsAdded()
        {
            using var rig = new SessionRig("Lead");
            var clip = rig.Clip(rig.Machine("Lead"), "Bare", SessionRig.Bar);
            var stack = new EnvelopeStack(rig.Core, new FixedAxis());
            var window = new Window { Width = 800, Height = 400, Content = stack };
            window.Show();
            try
            {
                stack.Show(clip);
                window.UpdateLayout();
                Assert.That(stack.Lanes, Is.Empty);
                Assert.That(stack.IsFolded, Is.True);
                Assert.That(stack.AddButton.IsVisible && stack.AddButton.IsEnabled, Is.True, "+ Envelope is there and live");
                Assert.That(stack.AddButton.Content, Is.EqualTo("+ Envelope"));
                Assert.That(stack.AddButton.Flyout, Is.Not.Null, "it opens the parameter list");
                Assert.That(new Control[] { stack.Chooser, stack.RampButton, stack.StepButton, stack.HintBlock, stack.MoreButton }.Select(c => c.IsVisible), Has.All.False,
                    "the chooser, Ramp, Step and the hint wait for the first lane");
                double folded = stack.DesiredSize.Height;
                Assert.That(folded, Is.LessThan(40), "one row");

                var key = AutomationParams.List(clip.Machine).First().Key;
                stack.AddLane(key);
                window.UpdateLayout();
                Assert.That(stack.IsFolded, Is.False);
                Assert.That(stack.Lanes.Count, Is.EqualTo(1));
                Assert.That(stack.Chooser.IsVisible && stack.RampButton.IsVisible && stack.HintBlock.IsVisible, Is.True);
                Assert.That(stack.DesiredSize.Height, Is.GreaterThan(folded + 40));

                stack.RemoveLane(key);
                window.UpdateLayout();
                Assert.That(stack.IsFolded, Is.True, "no lane: one row again");
            }
            finally { window.Close(); }
        }

        // ------------------------------------------------------------------ 9: the Samples waveform

        [Test]
        public void TheSamplesWaveformIsNotTheTextColorAndSoNotPureWhite()
        {
            Assert.That(ReBuzz.Studio.Views.Samples.WaveformView.WaveBrush, Is.SameAs(StudioTokens.AccentBrush), "the theme's accent, as the Audio page's wave");
            Assert.That(ReBuzz.Studio.Views.Samples.WaveformView.WaveBrush, Is.Not.SameAs(StudioTokens.TextPrimaryBrush));
        }

        // ------------------------------------------------------------------ 10: dB readouts

        [TestCase(-3.3, "\u22123.3")]
        [TestCase(1.24, "+1.2")]
        [TestCase(0.01, "0.0")]
        [TestCase(-6.0, "\u22126.0")]
        public void ADbValueWritesTheTrueMinusAndNoHyphen(double db, string text)
        {
            Assert.That(SessionMixer.FormatDb(db), Is.EqualTo(text));
            Assert.That(SessionMixer.FormatDbWithUnit(db), Is.EqualTo(text + "\u00A0dB"), "a no-break space before the unit");
            Assert.That(SessionMixer.FormatDbWithUnit(db), Does.Not.Contain("-").And.Not.Contain(" "));
        }

        [Test]
        public void SilenceAndTheMasterVolumeWriteTheSameWay()
        {
            Assert.That(SessionMixer.FormatAmp(0), Is.EqualTo("\u2212\u221E"));
            Assert.That(SessionMixer.FormatAmpWithUnit(0), Is.EqualTo("\u2212\u221E\u00A0dB"));
            Assert.That(SessionMixer.MasterVolumeText(0x4000, 0x4000), Is.EqualTo("\u2212\u221E\u00A0dB"));
            Assert.That(SessionMixer.FormatAmp(SessionMixer.UnityAmp / 2), Is.EqualTo("\u22126.0"));
        }

        [AvaloniaTest]
        public void TheStripsLevelAndPeakReadoutsHaveNoHyphenAndNoPlainSpace()
        {
            using var rig = new SessionRig("Lead");
            var view = rig.Show();
            var strips = view.GetVisualDescendants().OfType<ReBuzz.Studio.Views.Mixer.MixerStripView>().ToList();
            Assume.That(strips, Is.Not.Empty, "the Session View shows its mixer");
            foreach (var s in strips)
                Assert.That(s.DbText, Does.Not.Contain("-").And.Not.Contain(" "), s.DbText);
        }

        // ------------------------------------------------------------------ 13, 15: Title Case and "center" in the menus

        static string RepoRoot()
        {
            for (var dir = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory); dir != null; dir = dir.Parent)
                if (System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "ReBuzz.sln"))) return dir.FullName;
            return null;
        }

        static readonly string[] SmallWords = { "a", "an", "and", "as", "at", "by", "for", "in", "of", "on", "or", "the", "to", "with" };

        /// <summary>terms.md section 2: every word starts with a capital, but the small words inside a title.</summary>
        static bool IsTitleCase(string text)
        {
            var words = text.Split(' ', System.StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < words.Length; i++)
            {
                string w = words[i].TrimStart('(', '"');
                if (w.Length == 0 || !char.IsLetter(w[0]) || w.Contains('{')) continue;       // numbers, symbols and interpolations
                if (i > 0 && System.Array.IndexOf(SmallWords, w) >= 0) continue;
                if (char.IsLower(w[0]) && !(w.StartsWith("dB") || w == "iOS")) return false;
            }
            return true;
        }

        [TestCase("ReBuzz.Studio/Views/Audio/WarpEditor.cs")]
        [TestCase("ReBuzz.Studio/Shell/AutoWarpFlow.cs")]
        [TestCase("ReBuzz.Studio/Views/Session/SessionMixerView.cs")]
        [TestCase("ReBuzz.Studio/Views/Mixer/MixerStripView.cs")]
        [TestCase("ReBuzz.Studio/Views/Session/SessionView.cs")]
        [TestCase("ReBuzz.Studio/Shell/SliceFlow.cs")]
        public void TheMenuItemsOfTheseFilesAreTitleCase(string file)
        {
            string root = RepoRoot();
            Assume.That(root, Is.Not.Null);
            string src = System.IO.File.ReadAllText(System.IO.Path.Combine(root, file));
            // Item("…", Check("…", Entry("…", Header = "…" and MenuLabel = "…": the first literal is the item's name; a disabled sentence (a hint) has a verb and says so with a colon or "are made".
            var literals = System.Text.RegularExpressions.Regex.Matches(src, @"(?:\bItem\(|\bCheck\(|\bEntry\(|Header = |MenuLabel = |ShowMidiOnlyMenu\([^;]*?, )\$?""([^""\r\n]+)""")
                .Select(m => m.Groups[1].Value).Where(s => !s.Contains("are made") && !s.StartsWith("(") && !s.Contains(": ")).Distinct().ToList();
            Assume.That(literals, Is.Not.Empty);
            Assert.That(literals.Where(l => !IsTitleCase(l)), Is.Empty, file + ": every menu item and heading is Title Case");
        }

        [TestCase("ReBuzz.Studio/Views/Mixer/MixerStripView.cs")]
        [TestCase("ReBuzz.Studio/Views/Session/SessionMixerView.cs")]
        public void TheMixerSaysCenterNeverCentre(string file)
        {
            string src = System.IO.File.ReadAllText(System.IO.Path.Combine(RepoRoot() ?? "", file));
            Assert.That(src, Does.Not.Match("(?i)\"[^\"\\r\\n]*centre"), "no string says centre");
            Assert.That(src, Does.Not.Match("(?i)\"[^\"\\r\\n]*colour"), "nor colour");
        }

        // ------------------------------------------------------------------ 14: one notation for the shortcuts in the context menus

        static void Settle()
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }

        /// <summary>The shortcut texts a menu shows beside its items, all the way down its submenus.</summary>
        static IEnumerable<string> Hints(ItemsControl menu)
        {
            foreach (var item in menu.Items.OfType<MenuItem>())
            {
                if (item.Header is DockPanel row)
                    foreach (var t in row.Children.OfType<TextBlock>().SkipLast(1)) yield return t.Text;
                if (item.InputGesture != null) yield return item.InputGesture.ToString();
                foreach (var h in Hints(item)) yield return h;
            }
        }

        static void NoMenuHintIsInAnotherPlatformsNotation(ItemsControl menu, string what)
        {
            var hints = Hints(menu).ToList();
            Assert.That(hints, Is.Not.Empty, what + " shows shortcuts");
            string other = KeyText.IsMac ? "Cmd+" : "\u2318";
            Assert.That(hints, Has.None.Contain(other), what + ": a shortcut in the platform's notation");
            Assert.That(hints, Has.None.Contain("Shift+Cmd").And.None.Contain("Cmd"), what);
            Assert.That(menu.Items.OfType<MenuItem>().Where(i => i.InputGesture != null), Is.Empty, what + ": the control does not write a second notation beside the item");
        }

        [AvaloniaTest]
        public void EveryContextMenuWritesItsShortcutsInThePlatformsNotation()
        {
            // The waveform's menu (was "Cmd+B", "Shift+Cmd+B").
            var wave = new WarpEditor();
            var window = new Window { Width = 600, Height = 300, Content = wave };
            ToolTip.SetServiceEnabled(window, false);
            window.Show();
            Settle();
            try
            {
                var p = wave.TranslatePoint(new Point(wave.Bounds.Width / 2, wave.Bounds.Height / 2), window)!.Value;
                window.MouseDown(p, MouseButton.Right);
                window.MouseUp(p, MouseButton.Right);
                Settle();
                Assert.That(wave.LastMenu, Is.Not.Null);
                NoMenuHintIsInAnotherPlatformsNotation(wave.LastMenu!, "the waveform's menu");
                var texts = Hints(wave.LastMenu!).ToList();
                Assert.That(texts, Does.Contain(KeyText.Of("Shift+Cmd+B")), "Insert a Marker on Every Bar");
                wave.LastMenu!.Close();
            }
            finally { window.Close(); }

            // The Session View's clip menu (the formatter it already used).
            using (var rig = new SessionRig("Drums"))
            {
                rig.Clip(rig.Machine("Drums"), "Beat", SessionRig.Bar, (0, 36));
                rig.Layout.Ensure();
                var view = rig.Show();
                rig.Click(view.SlotAt(0, 0), MouseButton.Right, fx: 0.6);
                NoMenuHintIsInAnotherPlatformsNotation(view.LastMenu, "the Session clip menu");
                view.LastMenu.Close();
            }
        }
    }
}
