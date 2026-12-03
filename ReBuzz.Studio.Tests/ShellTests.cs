// Fork (docs/specs/studio-mvp.md S0): the main window, the transport and song files, headless.

using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia;
using Avalonia.VisualTree;
using System;
using ReBuzz.Core;
using ReBuzz.Studio.Shell;
using NeoBuzz.TestSupport;

namespace ReBuzz.Studio.Tests
{
    public class ShellTests
    {
        static MainWindow Open()
        {
            var window = new MainWindow(Studio.Host) { Width = 1280, Height = 800 };
            window.Show();
            return window;
        }

        [AvaloniaTest]
        public void TheEngineStartsWithTheNeoMachinesAndTheWindowShowsItsViews()
        {
            var host = Studio.Host;
            Assert.That(host.Core, Is.Not.Null);
            Assert.That(host.Core.MachineDLLs.Keys, Does.Contain("Neo Poly").And.Contain("Neo Verb"), "the portable Neo machines are installed");
            var window = Open();
            // Fork (ux-overhaul.md §4): the three main views first, so ⌘1–⌘3 are theirs; the window opens on the machines.
            Assert.That(window.Tabs.Items.Cast<TabItem>().Select(t => (string)t.Header), Is.EqualTo(new[] { "Arrangement", "Session", "Machines" }));
            Assert.That((window.Tabs.SelectedItem as TabItem)?.Header, Is.EqualTo("Machines"));
            Assert.That(window.Health.Text, Is.EqualTo("No audio output"), "the audio-health badge (ux-overhaul.md P1)");
            Studio.Screenshot(window, "studio-main");
            window.Close();
        }

        // ---- UX23: the shell's chrome

        /// <summary>The bar's controls that are on the row: arranged with a real size, inside the bar.</summary>
        static bool Shown(Avalonia.Controls.Control c, Avalonia.Controls.Control bar) =>
            c.IsVisible && c.Bounds.Width > 0 && c.TranslatePoint(new Avalonia.Point(0, 0), bar) is { } at && at.X >= 0 && at.X + c.Bounds.Width <= bar.Bounds.Width + 1;

        [AvaloniaTest]
        public void TheTopBarIsOneRowAt1024And1280And1440PointsAndTheMeterStays([Values(1024, 1280, 1440)] int width)
        {
            var window = new MainWindow(Studio.Host) { Width = width, Height = 800 };
            window.Show();
            try
            {
                window.RefreshNow();
                window.UpdateLayout();
                var bar = window.Transport;
                var buttons = new Avalonia.Controls.Control[] { bar.StartButton, bar.PlayButton, bar.StopButton, bar.RecordButton, bar.LoopButton, bar.Meter };
                double top = bar.PlayButton.TranslatePoint(new Avalonia.Point(0, 0), bar)!.Value.Y;
                foreach (var c in buttons)
                {
                    Assert.That(Shown(c, bar), Is.True, $"{c.GetType().Name} is on the bar at {width} pt");
                    Assert.That(c.TranslatePoint(new Avalonia.Point(0, 0), bar)!.Value.Y + c.Bounds.Height, Is.LessThanOrEqualTo(bar.Bounds.Height + 1), "and inside its row");
                }
                Assert.That(bar.Bounds.Height, Is.LessThan(bar.PlayButton.Bounds.Height * 1.6), $"one row at {width} pt, not two: {bar.Bounds.Height} pt high");
                Assert.That(bar.Meter.Bounds.Right, Is.LessThanOrEqualTo(bar.Bounds.Width + 1), "the meter is on the row");
                var midi = bar.MidiFocus;
                Assert.That(midi.Bounds.Right, Is.LessThanOrEqualTo(bar.Bounds.Width + 1), "the MIDI group never leaves the bar");
                // The rule: Keys goes first, then Lock, then the machine chooser; whatever went is in the "⋯" menu.
                Assert.That(!midi.KeysHidden || midi.LockHidden || !midi.MachinesHidden, Is.True, "a hidden chooser means a hidden Lock (priority)");
                Assert.That(!midi.LockHidden || midi.KeysHidden, Is.True, "a hidden Lock means a hidden Keys (priority)");
                if (midi.KeysHidden || midi.LockHidden || midi.MachinesHidden)
                {
                    Assert.That(Shown(midi.More, bar), Is.True, $"the overflow button is there: bar {bar.Bounds.Width}, row {bar.Row.Bounds.Width} (dropped {bar.Row.DroppedCount}), midi {midi.Bounds}, more {midi.More.Bounds} visible {midi.More.IsVisible}, meter {bar.Meter.Bounds}");
                    Assert.That(midi.MoreMenu().Items.Count, Is.GreaterThan(0));
                }
                if (width >= 1440) Assert.That(midi.KeysHidden || midi.LockHidden || midi.MachinesHidden, Is.False, "at 1440 pt everything fits");
                if (width <= 1024) Assert.That(midi.KeysHidden, Is.True, "at 1024 pt Keys is in the menu");
            }
            finally { window.Close(); }
        }

        [AvaloniaTest]
        public void TheTopBarPutsKeysThenLockThenTheChooserInTheMenuAsTheRoomShrinks()
        {
            var window = new MainWindow(Studio.Host) { Width = 1440, Height = 800 };
            window.Show();
            try
            {
                window.RefreshNow();
                var midi = window.Transport.MidiFocus;
                var seen = new System.Collections.Generic.List<string>();
                for (int width = 1440; width >= 700; width -= 20)
                {
                    window.Width = width;
                    window.UpdateLayout();
                    string state = (midi.KeysHidden ? "K" : "") + (midi.LockHidden ? "L" : "") + (midi.MachinesHidden ? "M" : "");
                    if (seen.Count == 0 || seen[^1] != state) seen.Add(state);
                    Assert.That(window.Transport.Bounds.Height, Is.LessThan(window.Transport.PlayButton.Bounds.Height * 1.6), $"one row at {width} pt");
                }
                Assert.That(seen, Is.EqualTo(new[] { "", "K", "KL", "KLM" }), "Keys, then Lock, then the chooser");
            }
            finally { window.Close(); }
        }

        [AvaloniaTest]
        public void TheTopBarNamesTheMidiTargetAndTheLimiterAndTheTrackSelector()
        {
            var window = new MainWindow(Studio.Host) { Width = 1440, Height = 800 };
            window.Show();
            try
            {
                window.RefreshNow();
                window.UpdateLayout();
                var texts = window.Transport.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>().Select(t => t.Text).ToList();
                Assert.That(texts, Does.Contain("MIDI to:"), "the right group is captioned");
                Assert.That(texts, Does.Contain("Limiter").And.Not.Contain("LIM"), "LIM is the word Limiter");
                Assert.That(window.Transport.Tracks.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>().Select(t => t.Text), Does.Contain("Track"), "the track selector's caption");
                Assert.That(window.Transport.Meter.LimiterOn, Is.EqualTo(Studio.Host.Core.SafeMaster.LimiterOn));
                // the arrows are dimmed and dead with no track to go to
                var core = Studio.Host.Core;
                if (core.MidiMapping.Tracks.Count == 0)
                {
                    window.Transport.Tracks.Refresh();
                    Assert.That(window.Transport.Tracks.PreviousButton.IsEnabled, Is.False);
                    Assert.That(window.Transport.Tracks.NextButton.IsEnabled, Is.False);
                    Assert.That(window.Transport.Tracks.PreviousButton.Opacity, Is.EqualTo(1), "dimmed by the style's disabled look, not by a local opacity");
                }
            }
            finally { window.Close(); }
        }

        [Test]
        public void TheStatusBarSaysTheAudioInRealUnits()
        {
            Assert.That(MainWindow.AudioStatusText(48000, 256, 7), Is.EqualTo("48\u00A0kHz · 256 frames · CPU 7%"), "no space before %, a no-break space before kHz");
            Assert.That(MainWindow.AudioStatusText(44100, 512, null), Is.EqualTo("44.1\u00A0kHz · 512 frames"), "no CPU figure until it is measured");
        }

        [AvaloniaTest]
        public void TheStatusLineNeverSaysDropoutsTwice()
        {
            var window = new MainWindow(Studio.Host) { Width = 1280, Height = 800 };
            window.Show();
            try
            {
                window.RefreshNow();
                string status = window.StatusText + " | " + window.Health.Text;
                int count = System.Text.RegularExpressions.Regex.Matches(status, "dropout").Count;
                Assert.That(count, Is.LessThanOrEqualTo(1), "one dropout count in the status bar and the badge together: " + status);
                Assert.That(window.StatusText, Does.Not.Contain("48000 Hz"));
            }
            finally { window.Close(); }
        }

        [AvaloniaTest]
        public void TheBrowserHasTheModeButtonInTheSearchRowAndNamesTheVendorNeoBuzz()
        {
            var window = new MainWindow(Studio.Host) { Width = 1440, Height = 900 };
            window.Show();
            try
            {
                window.Browser.Open();
                window.RefreshNow();
                window.UpdateLayout();
                var search = window.Browser.Search;
                var mode = window.Browser.TreeToggle;
                Assert.That(mode.GetVisualAncestors().Contains(search.GetVisualParent()), Is.True, "the mode button is in the search box's row");
                double Y(Avalonia.Controls.Control c) => c.TranslatePoint(new Avalonia.Point(0, c.Bounds.Height / 2), window)!.Value.Y;
                Assert.That(Math.Abs(Y(mode) - Y(search)), Is.LessThan(4), "on the same line");
                var entries = window.Browser.Model.Entries.Where(e => e.Brand is { Length: > 0 }).ToList();
                Assert.That(entries, Is.Not.Empty);
                foreach (var entry in entries)
                {
                    string line = ReBuzz.Studio.Views.Browser.BrowserRows.TagLineOf(entry);
                    Assert.That(line, Does.Not.Contain("neo-buzz"), entry.Name);
                    Assert.That(line.Split("  ·  ").Length, Is.LessThanOrEqualTo(3), "the vendor and two tags: " + line);
                }
            }
            finally { window.Close(); }
        }

        [AvaloniaTest]
        public void PlayAndStopDriveTheTransport()
        {
            var host = Studio.Host;
            var window = Open();
            window.KeyPressQwerty(PhysicalKey.F5, RawInputModifiers.None);
            Assert.That(host.Core.PlayRequested, Is.True, "F5 plays");
            window.Transport.Stop();
            Assert.That(host.Core.PlayRequested, Is.False, "stop stops");
            window.Close();
        }

        [AvaloniaTest]
        public void SaveAsThenOpenGivesTheSongBack()
        {
            var host = Studio.Host;
            var core = host.Core;
            string dir = TestTemp.Path("rebuzz-studio-songs-" + System.Environment.ProcessId);
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "round trip.nbl");
            var window = Open();
            try
            {
                SongFiles.Picker = save => path;
                Dialogs.Responder = (m, c, b) => UserAnswer.No;     // never keep unsaved changes here
                core.BPM = 137;
                Assert.That(SongFiles.SaveAs().Result, Is.True);
                Assert.That(File.Exists(path), Is.True);
                Assert.That(core.SongCore.SongName, Is.EqualTo(path));
                Assert.That(core.Modified, Is.False);

                SongFiles.New().Wait();
                Assert.That(core.SongCore.SongName, Is.Null, "a new song has no file");
                Assert.That(core.BPM, Is.Not.EqualTo(137));

                Assert.That(SongFiles.Open(path).Result, Is.True);
                Assert.That(core.BPM, Is.EqualTo(137));
                Assert.That(core.SongCore.SongName, Is.EqualTo(path));
                Studio.Screenshot(window, "studio-song-open");
                window.RefreshNow();        // the title follows the song on the window's 100 ms timer: not timed here
                Assert.That(window.Title, Does.StartWith("round trip.nbl"));
            }
            finally
            {
                SongFiles.Picker = null;
                Dialogs.Responder = null;
                window.Close();
            }
        }
    }
}

namespace ReBuzz.Studio.Tests
{
    public class MachineWindowTests
    {
        [AvaloniaTest]
        public void AMachinesWindowsOpenThroughTheEngineAndCloseWithIt()
        {
            var core = Studio.Host.Core;
            core.SongCore.CreateMachine("Neo Poly", null, "Window Poly", null, null, null, -1, 0.2f, 0.2f);
            var machine = core.SongCore.MachinesList.First(m => m.Name == "Window Poly");
            // Neo Poly's GUI is its editor (S1, NeoEditorTests); its parameter window is its own.
            core.UiHost.OpenGui(machine, null);
            var window = ReBuzz.Studio.Platform.StudioMachineUiHost.GuiWindowOf(machine);
            Assert.That(window, Is.Not.Null);
            Assert.That(window!.IsVisible, Is.True);
            Assert.That(core.UiHost.GetWindowState(machine).GuiWindowVisible, Is.True, "songs save it as open");
            core.UiHost.ReleaseMachine(machine);
            Assert.That(window.IsVisible, Is.False);
            core.SongCore.DeleteMachines(new[] { machine });
        }
    }
}
