// UX55 (#272): wave 3 leftovers and the text sweep. The empty state's steps (one row or one column, never a 2 + 1 wrap), the track arrows'
// disabled look, the device names the app shows, and the rest of the sweep's checks, one test group per block.

using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.VisualTree;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Core.Clips;
using ReBuzz.Core.Session;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Views.Detail;
using ReBuzz.Studio.Views.Sequence;

namespace ReBuzz.Studio.Tests.Ux
{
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
    }
}
