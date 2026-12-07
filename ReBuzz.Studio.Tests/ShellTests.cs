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

        // ---- UX44: the app menus, the keymap and the Shortcuts window

        static System.Collections.Generic.IEnumerable<string> TextsOf(System.Collections.Generic.IEnumerable<MenuEntry> items) =>
            items.Where(e => !e.IsSeparator).Select(e => e.Text);

        [Test]
        public void NoShortcutIsUsedTwice([Values(true, false)] bool mac)
        {
            // The app menu's Preferences… and About are the Edit and Help items on a Mac: the same command, not a second key.
            var used = new System.Collections.Generic.Dictionary<(Key, KeyModifiers), string>();
            foreach (var c in ReBuzz.Studio.Shell.Commands.StudioKeymap.Commands.Where(c => c.Menu != "App"))
            {
                foreach (var g in c.Gestures(mac).Where(g => g != null))
                {
                    Assert.That(used.TryGetValue((g.Key, g.KeyModifiers), out var other), Is.False, $"{c.Id} and {other} both use {ReBuzz.Studio.Shell.Commands.KeyText.Of(g, mac)}");
                    used[(g.Key, g.KeyModifiers)] = c.Id;
                }
            }
        }

        [Test]
        public void TheFiveDetailPagesHaveConsecutiveKeysInTabOrder([Values(true, false)] bool mac)
        {
            var keymap = ReBuzz.Studio.Shell.Commands.StudioKeymap.DetailPages;
            Assert.That(keymap.Length, Is.EqualTo(5));
            var mods = KeyModifiers.Alt | (mac ? KeyModifiers.Meta : KeyModifiers.Control);
            for (int i = 0; i < 5; i++)
            {
                var key = ReBuzz.Studio.Shell.Commands.StudioKeymap.DetailKey(i, mac);
                Assert.That(key, Is.EqualTo(new KeyGesture(Key.D1 + i, mods)), $"page {i + 1}: {keymap[i]}");
            }
            Assert.That(keymap.Select(id => ReBuzz.Studio.Shell.Commands.StudioKeymap.Get(id).Text),
                Is.EqualTo(new[] { "Tracker", "Piano Roll", "Device", "Audio", "Mixer" }), "in the panel's tab order");
            Assert.That(new[] { Views.Detail.DetailPanel.TrackerTab, Views.Detail.DetailPanel.RollTab, Views.Detail.DetailPanel.DeviceTab, Views.Detail.DetailPanel.AudioTab, Views.Detail.DetailPanel.MixerTab },
                Is.EqualTo(keymap.Select(id => ReBuzz.Studio.Shell.Commands.StudioKeymap.Get(id).Text)), "the tabs and the menu say the same words");
        }

        [AvaloniaTest]
        public void TheViewMenuHasTheDetailGroupAndOneMixer([Values(true, false)] bool mac)
        {
            var window = Open();
            try
            {
                var view = AppMenu.Find(window.MenuModel(mac), "View");
                var top = view.Items().ToList();
                var detail = top.Single(e => !e.IsSeparator && e.Text == "Detail");
                var pages = detail.Items().Where(e => !e.IsSeparator).ToList();
                Assert.That(pages.Select(e => e.Text), Is.EqualTo(new[] { "Show Detail Panel", "Tracker", "Piano Roll", "Device", "Audio", "Mixer" }));
                Assert.That(pages.Skip(1).Select(e => e.Gesture), Is.EqualTo(Enumerable.Range(0, 5).Select(i => ReBuzz.Studio.Shell.Commands.StudioKeymap.DetailKey(i, mac))), "consecutive, in tab order");
                var every = top.Concat(detail.Items()).Where(e => !e.IsSeparator).Select(e => e.Text).ToList();
                Assert.That(every.Count(t => t.Contains("Mixer")), Is.EqualTo(1), "one Mixer item: " + string.Join(", ", every));
                Assert.That(every.Count(t => t == "Tracker"), Is.EqualTo(1).Or.EqualTo(2), "the Tracker is the fourth view and the Detail panel's first page");
                Assert.That(every.Count(t => t == "Piano Roll"), Is.EqualTo(1), "one spelling");
                Assert.That(every, Does.Not.Contain("Piano roll"));
            }
            finally { window.Close(); }
        }

        [AvaloniaTest]
        public void TheTransportMenuHasOnePlayOrStopItemAndTheSingleKeysAsHints()
        {
            var window = Open();
            try
            {
                foreach (bool mac in new[] { true, false })
                {
                    var texts = TextsOf(AppMenu.Find(window.MenuModel(mac), "Transport").Items()).ToList();
                    Assert.That(texts.Where(t => t.StartsWith("Play") || t.StartsWith("Stop")), Is.EqualTo(new[] { mac ? "Play or Stop (Space)" : "Play or Stop" }), "one Play or Stop item");
                }
                // The Mac's items drawn as the window's own menu (the gallery does the same): the key right-aligned, not in the text.
                var bar = AppMenu.ToMenu(window.MenuModel(mac: true));
                var transport = bar.Items.OfType<MenuItem>().Single(i => (string)i.Tag == "Transport");
                var record = transport.Items.OfType<MenuItem>().Single(i => (string)i.Tag == "Record (R)");
                Assert.That(record.Header, Is.EqualTo("_Record"));
                Assert.That(record.InputGesture, Is.EqualTo(new KeyGesture(Key.R)), "R as the hint");
                var native = AppMenu.ToNativeMenu(window.MenuModel(mac: true)).Items.OfType<NativeMenuItem>().Single(i => i.Header == "Transport").Menu;
                Assert.That(native.Items.OfType<NativeMenuItem>().Any(i => i.Header == "Record (R)" && i.Gesture == null), Is.True, "the menu bar can't draw a hint: it keeps the key in the text, and takes no R from a text box");
            }
            finally { window.Close(); }
        }

        [AvaloniaTest]
        public void TheHelpMenuHasTheGuideTheShortcutsAndTheWaysToReportAProblem()
        {
            var window = Open();
            var link = HelpActions.LaunchLink;
            var folder = HelpActions.LaunchFolder;
            try
            {
                var help = AppMenu.Find(window.MenuModel(mac: false), "Help").Items().Where(e => !e.IsSeparator).ToList();
                Assert.That(help.Select(e => e.Text), Is.EqualTo(new[] { "NeoBuzz Live Guide", "Keyboard Shortcuts…", "Report a Problem…", "Show Log Folder", "About NeoBuzz Live" }));
                Uri opened = null;
                HelpActions.LaunchLink = (top, uri) => opened = uri;
                help.Single(e => e.Text == "NeoBuzz Live Guide").Run();
                Assert.That(opened?.ToString(), Is.EqualTo(HelpActions.GuideUrl));
                help.Single(e => e.Text == "Report a Problem…").Run();
                Assert.That(opened?.AbsoluteUri, Does.StartWith(HelpActions.ReportUrl + "?title=").And.Contain("body="));
                string shown = null;
                HelpActions.LaunchFolder = (top, f) => shown = f;
                string dir = TestTemp.Path("ux44-logs-" + System.Environment.ProcessId);
                Directory.CreateDirectory(dir);
                HelpActions.ShowLogFolder(window, dir);
                Assert.That(shown, Is.EqualTo(dir));
                shown = null;
                HelpActions.ShowLogFolder(window, Path.Combine(dir, "missing"));
                Assert.That(shown, Is.Null, "no folder, nothing opened");
            }
            finally
            {
                HelpActions.LaunchLink = link;
                HelpActions.LaunchFolder = folder;
                window.Close();
            }
        }

        [Test]
        public void RecentSongsShowTheNameAndAFolderShortenedInTheMiddle()
        {
            Assert.That(RecentFiles.Label("/Users/ana/Music/Night Drive.nbl", "/Users/ana"), Is.EqualTo("Night Drive.nbl — ~/Music"), "the home folder is ~");
            string longer = RecentFiles.Label("/var/folders/zz/abcdefghijklmnop/T/rebuzz-studio-songs/Night Drive.nbl", "/Users/ana");
            Assert.That(longer, Does.StartWith("Night Drive.nbl — /var/").And.Contain("/…/").And.EndWith("rebuzz-studio-songs"));
            Assert.That(longer.Length, Is.LessThanOrEqualTo("Night Drive.nbl — ".Length + RecentFiles.FolderWidth + 2));
            Assert.That(RecentFiles.ShortFolder(@"C:\Users\ana\Documents\Songs\Demos\2026\December", @"D:\"), Is.EqualTo(@"C:\…\Songs\Demos\2026\December"));
            Assert.That(RecentFiles.ShortFolder("/a", null), Is.EqualTo("/a"));
        }

        [AvaloniaTest]
        public void TheWindowMenuNamesTheSongAndSaysEdited()
        {
            var window = Open();
            var core = Studio.Host.Core;
            try
            {
                Dialogs.Responder = (m, c, b) => UserAnswer.No;
                SongFiles.New().Wait();
                window.RefreshNow();
                Assert.That(TextsOf(AppMenu.Find(window.MenuModel(mac: false), "Window").Items()), Does.Contain("Untitled").And.Not.Contain("Untitled • — NeoBuzz Live"));
                core.Modified = true;
                Assert.That(TextsOf(AppMenu.Find(window.MenuModel(mac: false), "Window").Items()), Does.Contain("Untitled — edited"));
            }
            finally
            {
                core.Modified = false;
                Dialogs.Responder = null;
                window.Close();
            }
        }

        [Test]
        public void TheShortcutsListIsOneShortLinePerCommandUnderTheViewsNames([Values(true, false)] bool mac)
        {
            var rows = ReBuzz.Studio.Shell.Commands.ShortcutsWindow.AllRows(mac);
            // The Clip editor's rows are its own help panel's (another file); everything else is the keymap's.
            foreach (var r in rows.Where(r => r.Section != "Clip"))
            {
                Assert.That(r.What.Length, Is.LessThanOrEqualTo(52), $"{r.Section}: {r.What}");
                Assert.That(r.What, Does.Not.Contain("\n").And.Not.Contain(". "), $"{r.Section}: {r.What} is one line, a fragment");
                Assert.That(char.IsUpper(r.What[0]) || char.IsDigit(r.What[0]), Is.True, $"{r.Section}: {r.What} starts with a capital");
            }
            var allowed = new[] { "File", "Edit", "Transport", "View", "Window", "Help", "App", "Machines", "Mixer", "Arrangement", "Session", "Piano Roll", "Envelopes", "Audio", "Song Notes", "Machine Windows", "Clip" };
            Assert.That(rows.Select(r => r.Section).Distinct().Except(allowed), Is.Empty, "a menu's name or a view's");
            Assert.That(rows.Any(r => r.What.Contains("agent", StringComparison.OrdinalIgnoreCase) || r.What.Contains("export_audio")), Is.False, "no agent tool in a list of keys");
        }

        [AvaloniaTest]
        public void TheShortcutsWindowIsAToolWindowWithTheOneHeader()
        {
            var window = Open();
            try
            {
                var shortcuts = ReBuzz.Studio.Shell.Commands.ShortcutsWindow.Open(window, Studio.Host);
                Assert.That(shortcuts, Is.InstanceOf<ReBuzz.Studio.Shell.Tools.ToolWindow>());
                var texts = shortcuts.GetVisualDescendants().OfType<TextBlock>().ToList();
                Assert.That(texts.Any(t => (string)t.Tag == ReBuzz.Studio.Shell.Design.ToolWindowHeader.TitleTag && t.Text == "Keyboard Shortcuts"), Is.True, "the tool window's title");
                Assert.That(shortcuts.GetVisualDescendants().OfType<Button>().Any(b => b.Content as string == "Close"), Is.True, "and its Close");
                Assert.That(shortcuts.Shown.Select(r => r.Section).Distinct(), Is.SupersetOf(new[] { "Arrangement", "Piano Roll", "Mixer" }));
            }
            finally
            {
                ReBuzz.Studio.Shell.Commands.ShortcutsWindow.Current?.Close();
                window.Close();
            }
        }

        [AvaloniaTest]
        public void SaveAsThenOpenGivesTheSongBack()
        {
            using var newSongAfter = Studio.NewSongAfter();   // AUD2 CR12, AGT-19: what this test saved, opened or changed does not stay for the tests after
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
