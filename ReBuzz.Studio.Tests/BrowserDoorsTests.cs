// #373: tests for the six-doors browser, More Places, catalog tag chips, row star, plug-ins inside Instruments and
// Effects with "Neo Plug - <name>" and preserved favorite keys, first-start open, saved closed, no rail, narrow window.

using System;
using System.IO;
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using BuzzGUI.Interfaces;
using NUnit.Framework;
using ReBuzz.Agent.Browser;
using ReBuzz.Core;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Commands;
using ReBuzz.Studio.Views.Browser;
using static ReBuzz.Studio.Tests.MachineViewTests;

namespace ReBuzz.Studio.Tests
{
    public class BrowserDoorsTests
    {
        static ReBuzzCore Core => Studio.Host.Core;
        static MachineBrowserModel Model => MachineBrowserModel.For(Core, Studio.Host.Registry);

        static System.Collections.Generic.List<Instrument> InstrumentList =>
            (System.Collections.Generic.List<Instrument>)typeof(ReBuzzCore).GetProperty("InstrumentList", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(Core)!;

        static void PutBack()
        {
            var r = Studio.Host.Registry;
            r.Write(BrowserPanel.OpenKey, false, BrowserPanel.RegistrySection);
            r.Write(BrowserPanel.WidthKey, BrowserPanel.DefaultWidth, BrowserPanel.RegistrySection);
            r.Write(BrowserPanel.SourceKey, BrowserDoors.DefaultSource, BrowserPanel.RegistrySection);
            r.Write(BrowserPanel.TreeKey, true, BrowserPanel.RegistrySection);
            r.Write(MachineBrowserModel.FavouritesKey, "", MachineBrowserModel.RegistrySection);
            r.Write(MachineBrowserModel.RecentsKey, "", MachineBrowserModel.RegistrySection);
            r.Write(BrowserCollections.SettingsKey, "", BrowserPanel.RegistrySection);
            r.Write(BrowserLibrary.PlacesKey, "", BrowserPanel.RegistrySection);
            Model.Reload();
            Model.Collections.Reload();
            Model.Library.Reload();
        }

        static void ClickControl(Window window, Avalonia.Controls.Control control)
        {
            control.BringIntoView();
            Settle();
            var pt = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window);
            Assert.That(pt, Is.Not.Null, "control must be laid out in window");
            window.MouseMove(pt!.Value);
            window.MouseDown(pt.Value, MouseButton.Left);
            window.MouseUp(pt.Value, MouseButton.Left);
            Settle();
        }

        static string Temp(string name) => NeoBuzz.TestSupport.TestTemp.Path("doors-" + name + "-" + Guid.NewGuid().ToString("N")[..8]);

        static void WriteSine(string path, double seconds = 0.25, int rate = 44100)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            int frames = (int)(seconds * rate);
            using var w = new BinaryWriter(File.Create(path));
            w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + frames * 2); w.Write(Encoding.ASCII.GetBytes("WAVE"));
            w.Write(Encoding.ASCII.GetBytes("fmt ")); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write(Encoding.ASCII.GetBytes("data")); w.Write(frames * 2);
            for (int i = 0; i < frames; i++) w.Write((short)(Math.Sin(2 * Math.PI * 440 * i / rate) * 16000));
        }

        [AvaloniaTest]
        public void EachDoorAndEveryOldSourceIsReachedAndListsExpectedItems()
        {
            using var restore = Studio.AfterTest(PutBack);
            PutBack();

            string samples = Temp("samples");
            WriteSine(Path.Combine(samples, "Kit", "Kick.wav"));

            var (window, _) = OpenEmpty();
            try
            {
                var panel = window.Browser;
                panel.Open();
                panel.AddPlaceFolder(samples);
                Assert.That(panel.Model.Library.WaitForScan(), Is.True);
                Settle();

                // Click each of the six doors with real pointer events.
                Assert.That(panel.Doors.DoorButtons.Count, Is.EqualTo(6));

                ClickControl(window, panel.Doors.DoorButtons["cat:instruments"]);
                Assert.That(panel.CurrentSource, Is.EqualTo("cat:instruments"));
                Assert.That(panel.Rows, Does.Contain("gear:Neo Poly").And.Not.Contain("gear:Neo Drums"));

                ClickControl(window, panel.Doors.DoorButtons["cat:drums"]);
                Assert.That(panel.CurrentSource, Is.EqualTo("cat:drums"));
                Assert.That(panel.Rows, Does.Contain("gear:Neo Drums"));

                ClickControl(window, panel.Doors.DoorButtons["cat:effects"]);
                Assert.That(panel.CurrentSource, Is.EqualTo("cat:effects"));
                Assert.That(panel.Rows, Does.Contain("gear:Neo EQ").And.Contain("gear:Neo Verb"));

                ClickControl(window, panel.Doors.DoorButtons["cat:control"]);
                Assert.That(panel.CurrentSource, Is.EqualTo("cat:control"));
                Assert.That(panel.Rows, Does.Contain("gear:Neo Arp"));

                ClickControl(window, panel.Doors.DoorButtons["cat:samples"]);
                Assert.That(panel.CurrentSource, Is.EqualTo("cat:samples"));
                Assert.That(panel.Rows.Any(r => r.StartsWith("audio:")), Is.True);

                ClickControl(window, panel.Doors.DoorButtons["cat:clips"]);
                Assert.That(panel.CurrentSource, Is.EqualTo("cat:clips"));

                // Expand More Places and verify every remaining source from Sources() is reachable.
                ClickControl(window, panel.Doors.MoreToggleButton);
                Assert.That(panel.Doors.MoreExpanded, Is.True);

                var expectedInMore = panel.Model.Sources()
                    .Where(s => !BrowserDoors.IsDoor(s.Id))
                    .Select(s => s.Id)
                    .ToList();
                foreach (var srcId in expectedInMore)
                    Assert.That(panel.Doors.MoreSourceButtons.ContainsKey(srcId), Is.True, "More Places missing " + srcId);

                Assert.That(panel.Doors.AddFolderButton.IsEffectivelyVisible, Is.True, "Add a Folder is reachable");

                // Click Presets, Favorites, All, and user Place in More Places.
                ClickControl(window, panel.Doors.MoreSourceButtons["cat:presets"]);
                Assert.That(panel.CurrentSource, Is.EqualTo("cat:presets"));
                Assert.That(panel.Rows.Any(r => r.StartsWith("preset:")), Is.True);

                ClickControl(window, panel.Doors.MoreSourceButtons[BrowserSource.All]);
                Assert.That(panel.CurrentSource, Is.EqualTo(BrowserSource.All));
                Assert.That(panel.Rows, Does.Contain("gear:Neo Poly").And.Contain("gear:Neo EQ"));

                ClickControl(window, panel.Doors.MoreSourceButtons["place:" + samples]);
                Assert.That(panel.CurrentSource, Is.EqualTo("place:" + samples));
                Assert.That(panel.Rows.Any(r => r.Contains("Kick.wav")), Is.True);
            }
            finally { Close(window); }
        }

        [AvaloniaTest]
        public void TagChipsFilterAndSecondClickClears()
        {
            using var restore = Studio.AfterTest(PutBack);
            PutBack();

            var (window, _) = OpenEmpty();
            try
            {
                var panel = window.Browser;
                panel.Open();
                Settle();

                ClickControl(window, panel.Doors.DoorButtons["cat:effects"]);
                var tags = panel.Doors.TagButtons;
                Assert.That(tags.Count, Is.InRange(1, BrowserTags.MaxChips));
                int allEffectsCount = panel.Rows.Count(r => r.StartsWith("gear:"));
                Assert.That(allEffectsCount, Is.GreaterThan(3));

                var spaceChip = tags.FirstOrDefault(b => b.Content as string == "Space") ?? tags[0];
                ClickControl(window, spaceChip);
                Assert.That(panel.Doors.ActiveTag, Is.Not.Null);
                int filteredCount = panel.Rows.Count(r => r.StartsWith("gear:"));
                Assert.That(filteredCount, Is.InRange(1, allEffectsCount - 1), "clicking a tag chip narrows the list");

                // Second click clears the filter.
                ClickControl(window, spaceChip);
                Assert.That(panel.Doors.ActiveTag, Is.Null);
                Assert.That(panel.Rows.Count(r => r.StartsWith("gear:")), Is.EqualTo(allEffectsCount));
            }
            finally { Close(window); }
        }

        [AvaloniaTest]
        public void RowStarTogglesFavorite()
        {
            using var restore = Studio.AfterTest(PutBack);
            PutBack();

            var (window, _) = OpenEmpty();
            try
            {
                var panel = window.Browser;
                panel.Open();
                ClickControl(window, panel.Doors.DoorButtons["cat:instruments"]);
                panel.Search.Text = "neo poly";
                Settle();

                var polyRow = panel.List.Items.OfType<ListBoxItem>().First(i => i.Tag as string == "gear:Neo Poly");
                Assert.That(polyRow.Bounds.Height, Is.GreaterThanOrEqualTo(38), "row height ~40");
                var star = polyRow.GetVisualDescendants().OfType<Button>().First(b => b.Content is "☆" or "★");
                Assert.That(Model.IsFavourite(Model.Find("Neo Poly")!), Is.False);

                ClickControl(window, star);
                Assert.That(Model.IsFavourite(Model.Find("Neo Poly")!), Is.True, "clicking star adds favorite");

                polyRow = panel.List.Items.OfType<ListBoxItem>().First(i => i.Tag as string == "gear:Neo Poly");
                star = polyRow.GetVisualDescendants().OfType<Button>().First(b => b.Content is "☆" or "★");
                ClickControl(window, star);
                Assert.That(Model.IsFavourite(Model.Find("Neo Poly")!), Is.False, "clicking star again removes favorite");
            }
            finally { Close(window); }
        }

        [AvaloniaTest]
        public void FakePluginsAppearInInstrumentsAndEffectsWithSharedNameAndPreservedFavoriteKey()
        {
            using var restore = Studio.AfterTest(PutBack);
            PutBack();

            // Build fake Neo Plug (generator) and Neo Plug FX (effect) instruments using fictional names.
            var genDll = Core.Instruments.First(i => i.Type == InstrumentType.Generator && i.MachineDLL?.Info != null).MachineDLL;
            var fxDll = Core.Instruments.First(i => i.Type == InstrumentType.Effect && i.MachineDLL?.Info != null).MachineDLL;
            var fakePlugDll = new FakeMachineDll(genDll, "Neo Plug");
            var fakePlugFxDll = new FakeMachineDll(fxDll, "Neo Plug FX");

            var fakeSynth = new Instrument { Name = "SynthCo/Pulse Synth", Path = "", MachineDLL = fakePlugDll, Type = InstrumentType.Generator };
            var fakeFx = new Instrument { Name = "FxCo/Tape Echo", Path = "", MachineDLL = fakePlugFxDll, Type = InstrumentType.Effect };

            // Pre-save favorite under the OLD key ("Pulse Synth"), before opening the browser.
            Studio.Host.Registry.Write(MachineBrowserModel.FavouritesKey, "Pulse Synth", MachineBrowserModel.RegistrySection);
            Model.Reload();

            InstrumentList.Add(fakeSynth);
            InstrumentList.Add(fakeFx);
            try
            {
                // Shared display name function.
                Assert.That(ReBuzz.Core.Drop.GearNames.DisplayName(fakeSynth), Is.EqualTo("Neo Plug - Pulse Synth"));
                Assert.That(ReBuzz.Core.Drop.GearNames.DisplayName(fakeFx), Is.EqualTo("Neo Plug - Tape Echo"));
                Assert.That(ReBuzz.Studio.Views.Device.ChainAdd.DisplayNameOf(fakeFx), Is.EqualTo("Neo Plug - Tape Echo"));

                // Search Everything uses the same display name.
                var searchTitles = SearchSources.Sounds(Model, _ => { }).Select(s => s.Title).ToList();
                Assert.That(searchTitles, Does.Contain("Add Neo Plug - Pulse Synth").And.Contain("Add Neo Plug - Tape Echo"));

                var (window, _) = OpenEmpty();
                try
                {
                    var panel = window.Browser;
                    panel.Open();
                    Settle();

                    // Listed inside Instruments with "Neo Plug - Pulse Synth" and vendor "SynthCo" on the quiet line.
                    ClickControl(window, panel.Doors.DoorButtons["cat:instruments"]);
                    Assert.That(panel.Rows, Does.Contain("gear:Pulse Synth"), "row tag keeps old key");
                    var synthRow = panel.List.Items.OfType<ListBoxItem>().First(i => i.Tag as string == "gear:Pulse Synth");
                    var synthTexts = synthRow.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
                    Assert.That(synthTexts, Does.Contain("Neo Plug - Pulse Synth").And.Contain("SynthCo"));

                    // Old favorite key is still recognized as favorited!
                    var entry = Model.Find("Pulse Synth")!;
                    Assert.That(Model.IsFavourite(entry), Is.True, "old favorite key still set");
                    panel.List.ScrollIntoView(synthRow);
                    Settle();
                    var star = synthRow.GetVisualDescendants().OfType<Button>().First(b => b.Content is "☆" or "★");
                    Assert.That(star.Content, Is.EqualTo("★"));

                    // Listed inside Effects with "Neo Plug - Tape Echo" and vendor "FxCo".
                    ClickControl(window, panel.Doors.DoorButtons["cat:effects"]);
                    Assert.That(panel.Rows, Does.Contain("gear:Tape Echo"), "row tag keeps old key");
                    var fxRow = panel.List.Items.OfType<ListBoxItem>().First(i => i.Tag as string == "gear:Tape Echo");
                    var fxTexts = fxRow.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
                    Assert.That(fxTexts, Does.Contain("Neo Plug - Tape Echo").And.Contain("FxCo"));

                    // Searching for "pulse" or "neo plug" finds it.
                    panel.Search.Text = "pulse";
                    Settle();
                    Assert.That(panel.Rows, Does.Contain("gear:Pulse Synth"));

                    panel.Search.Text = "neo plug";
                    Settle();
                    Assert.That(panel.Rows, Does.Contain("gear:Pulse Synth").And.Contain("gear:Tape Echo"));
                }
                finally { Close(window); }
            }
            finally
            {
                InstrumentList.Remove(fakeSynth);
                InstrumentList.Remove(fakeFx);
            }
        }

        [AvaloniaTest]
        public void FirstStartOpensWhenRoomExistsSavedClosedStaysClosedNoRailAndNarrowWindowTakesZero()
        {
            using var restore = Studio.AfterTest(PutBack);
            PutBack();

            // Delete BrowserOpen so it simulates a true first start.
            Studio.Host.Registry.DeleteCurrentUserValue(BrowserPanel.OpenKey, BrowserPanel.RegistrySection);
            Studio.Host.Registry.DeleteCurrentUserValue(BrowserPanel.SourceKey, BrowserPanel.RegistrySection);

            using (var song = new SessionRig("Bass"))
            {
                var win = new MainWindow(Studio.Host) { Width = 1280, Height = 800 };
                win.Show();
                Settle();
                try
                {
                    Assert.That(win.Browser.IsOpen, Is.True, "first start opens the browser");
                    Assert.That(win.Browser.CurrentSource, Is.EqualTo("cat:instruments"), "first start opens on Instruments");
                    Assert.That(win.Browser.EffectiveWidth, Is.EqualTo(BrowserPanel.DefaultWidth).Within(1), "default width 320");
                    Assert.That(BrowserPanel.DefaultWidth, Is.EqualTo(320));

                    // Narrow window shrinks the browser; squeezed below MinPanelWidth takes 0 (no rail).
                    win.Width = 640;
                    Settle();
                    Assert.That(win.Browser.EffectiveWidth, Is.LessThanOrEqualTo(640 - MainWindow.MinMainWidth + 1));

                    win.Browser.Fit(BrowserPanel.MinPanelWidth - 20);
                    Settle();
                    Assert.That(win.Browser.IsSqueezed, Is.True);
                    Assert.That(win.Browser.EffectiveWidth, Is.EqualTo(0), "squeezed takes 0");
                    Assert.That(win.Browser.Bounds.Width, Is.EqualTo(0).Within(1));

                    // Wide again restores width.
                    win.Width = 1280;
                    win.Browser.Fit(double.PositiveInfinity);
                    Settle();
                    Assert.That(win.Browser.IsSqueezed, Is.False);
                    Assert.That(win.Browser.EffectiveWidth, Is.EqualTo(BrowserPanel.DefaultWidth).Within(1));

                    // Closing leaves 0 width (no rail) and saves closed state.
                    ClickControl(win, win.Browser.CollapseButton);
                    Assert.That(win.Browser.IsOpen, Is.False);
                    Assert.That(win.Browser.EffectiveWidth, Is.EqualTo(0), "no rail when closed");
                    Assert.That(win.Browser.Bounds.Width, Is.EqualTo(0).Within(1));
                }
                finally { win.Close(); Settle(); }

                // Reopening with saved closed state keeps it closed and width 0.
                var win2 = new MainWindow(Studio.Host) { Width = 1280, Height = 800 };
                win2.Show();
                Settle();
                try
                {
                    Assert.That(win2.Browser.IsOpen, Is.False, "saved closed state is kept");
                    Assert.That(win2.Browser.EffectiveWidth, Is.EqualTo(0));
                }
                finally { win2.Close(); Settle(); }
            }
        }

        sealed class FakeMachineDll : IMachineDLL
        {
            readonly IMachineDLL inner;
            public FakeMachineDll(IMachineDLL inner, string name) { this.inner = inner; Name = name; }
            public IBuzz Buzz => inner.Buzz;
            public string Name { get; }
            public string Path => inner.Path;
            public string SHA1Hash => inner.SHA1Hash;
            public IntPtr ModuleHandle => inner.ModuleHandle;
            public IMachineInfo Info => inner.Info;
            public System.Collections.ObjectModel.ReadOnlyCollection<string> Presets => inner.Presets;
            public bool IsLoaded => inner.IsLoaded;
            public bool IsCrashed => false;
            public bool IsMissing => false;
            public bool IsOutOfProcess => inner.IsOutOfProcess;
            public bool IsManaged => inner.IsManaged;
            public IMachineGUIFactory GUIFactory => inner.GUIFactory;
            public MachineGUIFactoryDecl GUIFactoryDecl => inner.GUIFactoryDecl;
            public void Load() => inner.Load();
            public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged { add { } remove { } }
        }
    }
}
