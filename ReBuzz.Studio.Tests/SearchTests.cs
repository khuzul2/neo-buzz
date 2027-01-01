// Fork (docs/specs/ux-overhaul.md): unit and headless UI tests for SearchModel and SearchBox.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Commands;

namespace ReBuzz.Studio.Tests
{
    public class SearchTests
    {
        static SearchItem Item(string title, string detail = "", string kind = "Command", string extra = "", string keys = "", Func<bool> canRun = null, Func<bool> isChecked = null, Action run = null) =>
            new SearchItem
            {
                Title = title,
                Detail = detail,
                Kind = kind,
                Extra = extra,
                Keys = keys,
                CanRun = canRun,
                IsChecked = isChecked,
                Run = run,
            };

        [Test]
        public void FromMenusWalksTreeSkipsSeparatorsServicesAndEmptySubmenusAndDeduplicates()
        {
            var saveGesture = KeyText.Parse("Cmd+S", KeyText.IsMac);
            var menus = new[]
            {
                new MenuEntry
                {
                    Header = "_File",
                    Items = () => new[]
                    {
                        new MenuEntry { Header = "_Save", Gesture = saveGesture },
                        MenuEntry.Separator,
                        new MenuEntry { Header = "Save _As…" },
                        new MenuEntry { Header = "_Export Audio…" },
                        new MenuEntry { Header = "Two__Under_scores" },
                        new MenuEntry { Header = "Empty Submenu", Items = () => Array.Empty<MenuEntry>() },
                        new MenuEntry { Header = "Services", IsServices = true, Items = () => new[] { new MenuEntry { Header = "Hidden" } } },
                    },
                },
                new MenuEntry
                {
                    Header = "_View",
                    Items = () => new[]
                    {
                        new MenuEntry { Header = "_Clip" },
                        new MenuEntry
                        {
                            Header = "_Detail",
                            Items = () => new[]
                            {
                                new MenuEntry { Header = "_Clip" },
                                new MenuEntry { Header = "D_evice" },
                            },
                        },
                    },
                },
                new MenuEntry
                {
                    Header = "_Transport",
                    Items = () => new[]
                    {
                        new MenuEntry { Header = "_Record (R)", KeyInText = true, KeySuffix = " (R)", Gesture = new KeyGesture(Key.R) },
                    },
                },
            };

            var items = SearchModel.FromMenus(menus);

            Assert.That(items.Select(i => i.Title), Is.EqualTo(new[]
            {
                "Save", "Save As…", "Export Audio…", "Two_Underscores", "Clip", "Device", "Record",
            }));

            var save = items.Single(i => i.Title == "Save");
            Assert.That(save.Detail, Is.EqualTo("File menu"));
            Assert.That(save.Keys, Is.EqualTo(KeyText.Of(saveGesture, KeyText.IsMac)));
            Assert.That(save.Kind, Is.EqualTo("Command"));

            var export = items.Single(i => i.Title == "Export Audio…");
            Assert.That(export.Extra, Is.EqualTo(StudioKeymap.Get("file.export").Help));

            var clip = items.Single(i => i.Title == "Clip");
            Assert.That(clip.Detail, Is.EqualTo("View menu"));

            var device = items.Single(i => i.Title == "Device");
            Assert.That(device.Detail, Is.EqualTo("View menu, Detail"));
        }

        [Test]
        public void FindRanksMatchesInOrder()
        {
            var all = new[]
            {
                Item("Unrelated", "Other", extra: "alpha beta"),            // rank 5: Extra only
                Item("Alpha", "Beta menu"),                                 // rank 4: Title + Detail
                Item("Myalpha Mybeta", "Menu"),                             // rank 3: every word inside Title
                Item("First Alpha Second Beta", "Menu"),                    // rank 2: every word starts a word of Title
                Item("Alpha Beta Gamma", "Menu"),                           // rank 1: Title starts with query
                Item("Alpha Beta", "Menu"),                                 // rank 0: Title equals query
            };

            var found = SearchModel.Find(all, "alpha beta");
            Assert.That(found.Select(i => i.Title), Is.EqualTo(new[]
            {
                "Alpha Beta",
                "Alpha Beta Gamma",
                "First Alpha Second Beta",
                "Myalpha Mybeta",
                "Alpha",
                "Unrelated",
            }));
        }

        [Test]
        public void FindBreaksTiesByKindOrderThenOriginalOrder()
        {
            var all = new[]
            {
                Item("Gain", "Control 1", kind: "Control"),
                Item("Gain", "Settings 1", kind: "Settings"),
                Item("Gain", "Add 1", kind: "Add"),
                Item("Gain", "Track 1", kind: "Track"),
                Item("Gain", "Command 1", kind: "Command"),
                Item("Gain", "Command 2", kind: "Command"),
            };

            var found = SearchModel.Find(all, "gain");
            Assert.That(found.Select(i => i.Detail), Is.EqualTo(new[]
            {
                "Command 1", "Command 2", "Track 1", "Add 1", "Settings 1", "Control 1",
            }));
        }

        [Test]
        public void FindIsCaseAndAccentInsensitiveAndMatchesMultipleWords()
        {
            var all = new[]
            {
                Item("Café Synth", "Instrument"),
                Item("Résumé Export", "File menu"),
                Item("Show Detail Panel", "View menu"),
                Item("Uber Bass", "Track", kind: "Track"),
            };

            Assert.That(SearchModel.Find(all, "cafe").Select(i => i.Title), Is.EqualTo(new[] { "Café Synth" }));
            Assert.That(SearchModel.Find(all, "RESUME file").Select(i => i.Title), Is.EqualTo(new[] { "Résumé Export" }));
            Assert.That(SearchModel.Find(all, "det pan").Select(i => i.Title), Is.EqualTo(new[] { "Show Detail Panel" }));
            Assert.That(SearchModel.Find(all, "über").Select(i => i.Title), Is.EqualTo(new[] { "Uber Bass" }));
        }

        [Test]
        public void FindReturnsEmptyOnNoMatchAndEmptyQueryReturnsCommandsAndTracks()
        {
            var all = new[]
            {
                Item("One", kind: "Control"),
                Item("Two", kind: "Command"),
                Item("Three", kind: "Add"),
                Item("Four", kind: "Track"),
                Item("Five", kind: "Settings"),
                Item("Six", kind: "Command"),
            };

            Assert.That(SearchModel.Find(all, "nonexistent"), Is.Empty);
            Assert.That(SearchModel.Find(all, "", max: 2).Select(i => i.Title), Is.EqualTo(new[] { "Two", "Four" }));
            Assert.That(SearchModel.Find(all, "   ", max: 10).Select(i => i.Title), Is.EqualTo(new[] { "Two", "Four", "Six" }));
        }

        [Test]
        public void FindHandlesTwentyThousandItemsUnderTwoHundredMilliseconds()
        {
            var all = new SearchItem[20_000];
            for (int i = 0; i < all.Length; i++)
            {
                all[i] = Item(
                    $"Parameter {i} Cutoff",
                    $"Track {i % 100} · Neo Poly",
                    kind: (i % 5) switch { 0 => "Command", 1 => "Track", 2 => "Add", 3 => "Settings", _ => "Control" },
                    extra: "filter resonance envelope modulation");
            }

            // Warm fold once, then time the search.
            var first = SearchModel.Find(all, "cutoff 19999");
            Assert.That(first, Has.Count.EqualTo(1));

            var sw = Stopwatch.StartNew();
            var found = SearchModel.Find(all, "parameter cutoff");
            sw.Stop();

            Assert.That(found, Has.Count.EqualTo(40));
            Assert.That(sw.ElapsedMilliseconds, Is.LessThan(200), $"20,000-item search took {sw.ElapsedMilliseconds} ms");
        }

        static (Window Window, SearchBox Box) OpenBox(IReadOnlyList<SearchItem> items)
        {
            var box = new SearchBox(() => items);
            var window = new Window { Width = 700, Height = 520, Content = box };
            window.Show();
            box.Open();
            window.UpdateLayout();
            return (window, box);
        }

        [AvaloniaTest]
        public void TypingFiltersResultsAndShowsNothingFound()
        {
            var items = new[]
            {
                Item("Export Audio…", "File menu"),
                Item("Save As…", "File menu"),
                Item("Show Detail Panel", "View menu", isChecked: () => true),
            };
            var (window, box) = OpenBox(items);
            try
            {
                Assert.That(box.Results, Has.Count.EqualTo(3));
                Assert.That(box.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "✓" && t.IsVisible), Is.True);

                box.Query = "export";
                window.UpdateLayout();
                Assert.That(box.Results.Select(r => r.Title), Is.EqualTo(new[] { "Export Audio…" }));
                Assert.That(box.Selected, Is.EqualTo(0));

                box.Query = "zzzzzz";
                window.UpdateLayout();
                Assert.That(box.Results, Is.Empty);
                Assert.That(box.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Nothing found" && t.IsVisible), Is.True);
            }
            finally { window.Close(); }
        }

        [AvaloniaTest]
        public void ArrowsMoveAndWrapAndPageKeysMoveEight()
        {
            var items = Enumerable.Range(0, 12).Select(i => Item($"Action {i}", "Menu")).ToList();
            var (window, box) = OpenBox(items);
            try
            {
                Assert.That(box.Selected, Is.EqualTo(0));

                window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
                Assert.That(box.Selected, Is.EqualTo(1));

                window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
                Assert.That(box.Selected, Is.EqualTo(0));

                window.KeyPressQwerty(PhysicalKey.ArrowUp, RawInputModifiers.None);
                Assert.That(box.Selected, Is.EqualTo(11), "Up from first wraps to last");

                window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
                Assert.That(box.Selected, Is.EqualTo(0), "Down from last wraps to first");

                window.KeyPressQwerty(PhysicalKey.PageDown, RawInputModifiers.None);
                Assert.That(box.Selected, Is.EqualTo(8));

                window.KeyPressQwerty(PhysicalKey.PageUp, RawInputModifiers.None);
                Assert.That(box.Selected, Is.EqualTo(0));
            }
            finally { window.Close(); }
        }

        [AvaloniaTest]
        public void EnterRaisesClosedBeforeRunningTheSelectedItem()
        {
            var log = new List<string>();
            var items = new[]
            {
                Item("Play", "Transport menu", run: () => log.Add("run")),
            };
            var (window, box) = OpenBox(items);
            try
            {
                box.Closed += () => log.Add("closed");
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                Assert.That(log, Is.EqualTo(new[] { "closed", "run" }));
            }
            finally { window.Close(); }
        }

        [AvaloniaTest]
        public void DimmedRowDoesNotRunOnEnter()
        {
            bool closed = false;
            bool ran = false;
            var items = new[]
            {
                Item("Revert to Saved", "File menu", canRun: () => false, run: () => ran = true),
            };
            var (window, box) = OpenBox(items);
            try
            {
                box.Closed += () => closed = true;
                var dimmedRow = box.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => Math.Abs(b.Opacity - 0.45) < 0.001);
                Assert.That(dimmedRow, Is.Not.Null, "disabled row is dimmed to 0.45 opacity");

                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                Assert.That(closed, Is.False);
                Assert.That(ran, Is.False);
            }
            finally { window.Close(); }
        }

        [AvaloniaTest]
        public void EscapeClosesSearchBox()
        {
            bool closed = false;
            var items = new[] { Item("Save", "File menu") };
            var (window, box) = OpenBox(items);
            try
            {
                box.Closed += () => closed = true;
                window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                Assert.That(closed, Is.True);
            }
            finally { window.Close(); }
        }
    }
}
