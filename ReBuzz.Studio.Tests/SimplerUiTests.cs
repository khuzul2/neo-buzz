// Fork (docs/specs/ux-overhaul.md, #367): the simpler interface, step 1. The record light is red where anything records, the Arrangement's highlighted
// track is the one the Device panel shows, a clip's notes read on every clip colour, and the hint line says what is under the mouse.

using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BuzzGUI.Interfaces;
using NUnit.Framework;
using ReBuzz.Core;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Commands;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Views;
using ReBuzz.Studio.Views.Device;
using ReBuzz.Studio.Views.Sequence;

namespace ReBuzz.Studio.Tests
{
    public class SimplerUiTests
    {
        static ReBuzzCore Core => Studio.Host.Core;

        static void Settle()
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }

        static MainWindow Open(params string[] machines)
        {
            Dialogs.Responder = (m, c, b) => UserAnswer.No;
            Core.ExecuteCommand(BuzzCommand.Stop);
            Core.Modified = false;
            Core.ExecuteCommand(BuzzCommand.NewFile);
            Settle();
            foreach (var name in machines) ArrangementViewTests.Rig.Machine(name);
            var window = new MainWindow(Studio.Host) { Width = 1280, Height = 800 };
            window.Show();
            Settle();
            return window;
        }

        static SequenceView Arrangement(MainWindow window)
        {
            window.ShowView("Arrangement");
            Settle();
            return window.Tabs.Items.Cast<TabItem>().Select(t => t.Content).OfType<SequenceView>().Single();
        }

        /// <summary>The colour a button is really filled with (its template's presenter), not the resource it was given.</summary>
        static Color FillOf(ToggleButton b) =>
            ((ISolidColorBrush)b.GetVisualDescendants().OfType<ContentPresenter>().First(p => p.Name == "PART_ContentPresenter").Background).Color;

        [AvaloniaTest]
        public void RecordIsRedInTheTopBarAndInTheArrangementAndOtherSwitchesKeepTheSelectionFill()
        {
            var window = Open("Lead");
            try
            {
                var bar = window.Transport;
                foreach (var b in new[] { bar.RecordButton, bar.LoopButton }) b.Transitions = null;
                bar.RecordButton.IsChecked = true;
                Settle();
                Assert.That(FillOf(bar.RecordButton), Is.EqualTo(StudioTokens.Record));
                bar.RecordButton.IsChecked = false;

                var record = Arrangement(window).GetVisualDescendants().OfType<ToggleButton>().Single(b => b.Content as string == "● Record");
                record.IsChecked = true;
                Settle();
                Assert.That(FillOf(record), Is.EqualTo(StudioTokens.Record));
                record.IsChecked = false;

                var plain = window.GetVisualDescendants().OfType<ToggleButton>().First(b => b.Content as string == "Overdub" && b.IsEffectivelyVisible);
                plain.IsChecked = true;
                Settle();
                Assert.That(FillOf(plain), Is.EqualTo(((ISolidColorBrush)StudioTokens.SelectionFillBrush).Color), "a switch with no colour of its own");
                plain.IsChecked = false;
            }
            finally { Core.Modified = false; window.Close(); }
        }

        [AvaloniaTest]
        public void TheArrangementsHighlightedTrackIsTheOneTheDevicePanelShows()
        {
            var window = Open("Bass", "Lead");
            try
            {
                var view = Arrangement(window);
                var lane = Core.SongCore.Sequences.Single(s => s.Machine.Name == "Lead");
                view.Arrangement.MoveCursor(0, lane);
                window.ShowView("Machines");
                Settle();
                StudioSelection.For(Core).Clear(this);
                Arrangement(window);
                Assert.That(view.Arrangement.CursorLane, Is.SameAs(lane), "the track is still highlighted");
                Assert.That(StudioSelection.For(Core).Machine?.Name, Is.EqualTo("Lead"));
                window.ShowDevice();
                Settle();
                Assert.That(window.GetVisualDescendants().OfType<DeviceDock>().First().Machine?.Name, Is.EqualTo("Lead"));
            }
            finally { Core.Modified = false; window.Close(); }
        }

        [Test]
        public void NotesReadOnEveryClipColour()
        {
            var colours = SequenceSongState.Palette.Select(p => Color.FromUInt32(p.Argb)).ToList();
            Assert.That(colours, Is.Not.Empty);
            for (int r = 0; r < 256; r += 51) for (int g = 0; g < 256; g += 51) for (int b = 0; b < 256; b += 51) colours.Add(Color.FromRgb((byte)r, (byte)g, (byte)b));
            foreach (var c in colours)
                Assert.That(StudioTokens.Contrast(ArrangementCanvas.NoteShade(c), c), Is.GreaterThanOrEqualTo(3), $"notes on {c}");
        }

        [AvaloniaTest]
        public void TheDevicePanelShowsATrackWhenTheSelectedMachineGoesWhileTheArrangementIsOpen()
        {
            var window = Open("Bass", "Lead");
            try
            {
                var view = Arrangement(window);
                view.Arrangement.MoveCursor(0, Core.SongCore.Sequences.Single(s => s.Machine.Name == "Lead"));
                window.ShowDevice();
                Settle();
                // The selection goes with no word to the Arrangement, as when its machine is deleted or a song is loaded.
                StudioSelection.For(Core).Clear(this);
                for (int i = 0; i < 40 && StudioSelection.For(Core).Machine == null; i++) { System.Threading.Thread.Sleep(25); Settle(); }
                Assert.That(StudioSelection.For(Core).Machine, Is.Not.Null.And.SameAs(view.Arrangement.CursorLane.Machine));
                Assert.That(window.GetVisualDescendants().OfType<DeviceDock>().First().Machine, Is.SameAs(view.Arrangement.CursorLane.Machine));
            }
            finally { Core.Modified = false; window.Close(); }
        }

        [AvaloniaTest]
        public void TheHintLineNamesWhatIsUnderTheMouseFromItsTooltip()
        {
            var window = Open("Lead");
            try
            {
                var at = window.Transport.LoopButton.TranslatePoint(new Point(5, 5), window)!.Value;
                window.MouseMove(at, RawInputModifiers.None);
                Settle();
                Assert.That(window.Hint.Shown, Is.EqualTo(ToolTip.GetTip(window.Transport.LoopButton) as string));
                Assert.That(window.Hint.Line, Does.StartWith("Loop (C)"));
                Assert.That(window.Health.IsEffectivelyVisible, Is.True, "the audio's health stays");
                Assert.That(window.StatusText, Does.Contain("dropouts"), "and so do the engine's figures");

                window.Hint.Show("Stop (F8)\nStop again to silence everything\nclick it");
                Assert.That(window.Hint.Line, Is.EqualTo("Stop (F8)   Stop again to silence everything · click it"));
            }
            finally { Core.Modified = false; window.Close(); }
        }

        [AvaloniaTest]
        public void AStillMouseCostsTheHintLineNothing()
        {
            var line = new HintLine();
            string tip = "Loop (C)\nPlays the loop again and again";
            line.Show(tip);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++) line.Show(tip);
            Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.Zero);
        }

        // ---- search everything

        static SearchItem Found(MainWindow window, string query, Func<SearchItem, bool> which = null) =>
            SearchModel.Find(window.SearchItems(), query).FirstOrDefault(which ?? (_ => true));

        [AvaloniaTest]
        public void EveryCommandOfTheKeymapIsFoundByItsMenuName()
        {
            var window = Open("Lead");
            try
            {
                var all = window.SearchItems();
                foreach (var c in StudioKeymap.Commands)
                {
                    // The box itself; the old name of Show Detail Panel; and what only the Mac's menus have.
                    if (c.Id is "edit.search" or "view.inspector") continue;
                    if (!App.MacMenus && c.Id == "window.front") continue;
                    string name = c.Id == "file.close" ? "Close Song" : c.Text.TrimEnd('…');   // on the main window it closes the song, and says so
                    Assert.That(SearchModel.Find(all, name).Any(i => i.Kind == "Command" && i.Title.TrimEnd('…').StartsWith(name, StringComparison.Ordinal)), Is.True, $"{c.Id} ({name})");
                }
            }
            finally { Core.Modified = false; window.Close(); }
        }

        [AvaloniaTest]
        public void TheSearchFindsTracksControlsSoundsAndSettingsAndShowsThem()
        {
            var window = Open("Bass", "Lead");
            try
            {
                Found(window, "lead", i => i.Kind == "Track").Run();
                Settle();
                Assert.That(StudioSelection.For(Core).Machine?.Name, Is.EqualTo("Lead"));
                Assert.That(window.Detail.IsDevice, Is.True, "its device shows");

                var control = Found(window, "bass cutoff", i => i.Kind == "Control") ?? window.SearchItems().First(i => i.Kind == "Control" && i.Detail.StartsWith("Bass"));
                control.Run();
                Settle();
                var dock = window.GetVisualDescendants().OfType<DeviceDock>().First();
                Assert.That(dock.Machine?.Name, Is.EqualTo("Bass"));
                Assert.That(dock.Page.Parameters.Query, Is.EqualTo(control.Title), "the Device panel shows that control");

                int before = Core.SongCore.MachinesList.Count;
                Found(window, "add neo verb", i => i.Kind == "Add").Run();
                Settle();
                Assert.That(Core.SongCore.MachinesList.Count, Is.EqualTo(before + 1));

                Assert.That(Found(window, "sub-tick timing")?.Detail, Is.EqualTo("Preferences, Advanced"));
                Assert.That(Found(window, "controllers", i => i.Kind == "Settings")?.Title, Is.EqualTo("Controllers"));
            }
            finally { Core.Modified = false; window.Close(); }
        }

        [AvaloniaTest]
        public void TheShortcutOpensTheBoxEnterRunsAndEscCloses()
        {
            var window = Open("Lead");
            try
            {
                var cmd = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
                window.KeyPress(Key.P, cmd | RawInputModifiers.Shift, PhysicalKey.P, "p");
                Settle();
                Assert.That(window.SearchBox, Is.Not.Null);
                Assert.That(window.SearchBox.Box.IsFocused, Is.True);
                window.KeyTextInput("arrangement");
                Settle();
                Assert.That(window.SearchBox.Results[0].Title, Is.EqualTo("Arrangement"));
                Studio.Screenshot(window, "search-everything");
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Settle();
                Assert.That(window.SearchBox, Is.Null, "it closes");
                Assert.That((window.Tabs.SelectedItem as TabItem)?.Header, Is.EqualTo("Arrangement"), "and has run");

                window.OpenSearch();
                Settle();
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Settle();
                Assert.That(window.SearchBox, Is.Null);
            }
            finally { Core.Modified = false; window.Close(); }
        }

        [AvaloniaTest]
        public void TheSearchOpensQuicklyInALargeSong()
        {
            var window = Open(Enumerable.Range(1, 40).Select(i => "Synth " + i).ToArray());
            try
            {
                window.SearchItems();   // the presets' files are read once
                var clock = System.Diagnostics.Stopwatch.StartNew();
                window.OpenSearch();
                long open = clock.ElapsedMilliseconds;
                TestContext.Out.WriteLine($"{window.SearchItems().Count} things to find, open in {open} ms");
                Assert.That(open, Is.LessThan(400), "100 ms on a desk computer; the test runners are slower");
            }
            finally { Core.Modified = false; window.Close(); }
        }
    }
}
