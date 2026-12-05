// Fork (UX4 of #246): one dialog and one tool-window header. A dialog has its title in the body, one default button and a Close or Cancel;
// StudioDialog.Compose refuses to build one without. The studio's questions, errors, prompts and About are checked as built; a ratchet
// scan says every file that opens a window as a dialog composes it so (the files not yet moved are in Baselines/Dialogs.txt).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ReBuzz.Core;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Shell.Tools;

namespace ReBuzz.Studio.Tests.Ux
{
    public class DialogTests
    {
        static void Settle() => Dispatcher.UIThread.RunJobs();

        static List<T> All<T>(Window w) where T : Visual => w.GetVisualDescendants().OfType<T>().ToList();

        static string TitleOf(Window w) => All<TextBlock>(w).First(t => Equals(t.Tag, StudioDialog.TitleTag)).Text;

        static (Window Window, List<Window> Opened) Show(Window w)
        {
            w.Show();
            Settle();
            return (w, null);
        }

        [AvaloniaTest]
        public void EveryQuestionHasATitleADefaultAndACancel()
        {
            foreach (var (buttons, choices) in new (UserButtons, DialogChoices)[]
            {
                (UserButtons.Ok, null), (UserButtons.OkCancel, null), (UserButtons.YesNo, null), (UserButtons.YesNoCancel, null),
                (UserButtons.YesNoCancel, DialogChoices.SaveChanges), (UserButtons.YesNoCancel, DialogChoices.Recover),
                (UserButtons.YesNo, DialogChoices.TurnOff), (UserButtons.YesNo, DialogChoices.Revert), (UserButtons.YesNo, DialogChoices.Restore), (UserButtons.YesNo, DialogChoices.Delete),
            })
                foreach (bool mac in new[] { true, false })
                {
                    var w = Dialogs.Build("Is this a question?", "Question", buttons, choices, mac, _ => { });
                    try
                    {
                        Show(w);
                        Assert.That(StudioDialog.Problems(w), Is.Empty, $"{buttons} {choices?.Title} mac={mac}");
                        Assert.That(TitleOf(w), Is.EqualTo(choices?.Title ?? "Question"), "the title in the body: what is asked");
                    }
                    finally { w.Close(); }
                }
        }

        [AvaloniaTest]
        public void AnInformationDialogsButtonSaysOKNotOk()
        {
            var w = Dialogs.Build("Done.", "NeoBuzz Live", UserButtons.Ok, null, false, _ => { });
            try
            {
                Show(w);
                var only = All<Button>(w).Single();
                Assert.That(only.Content, Is.EqualTo("OK"));
                Assert.That((only.IsDefault, only.IsCancel), Is.EqualTo((true, true)), "Return and Escape both close it");
            }
            finally { w.Close(); }
        }

        [AvaloniaTest]
        public void AnErrorHasATitleOKAndDetailsAsADisclosureClosedAtFirst()
        {
            var w = Dialogs.BuildError("“Broken.nbl” couldn't be opened.", "Open Song", "System.Exception: boom");
            try
            {
                Show(w);
                Assert.That(StudioDialog.Problems(w), Is.Empty);
                Assert.That(TitleOf(w), Is.EqualTo("Open Song"));
                Assert.That(All<Button>(w).Where(b => b.GetType() == typeof(Button)).Select(b => b.Content), Does.Contain("OK"));
                var details = All<Expander>(w).Single();
                Assert.That((details.Header as string, details.IsExpanded), Is.EqualTo(("Details", false)));
                Assert.That(details.Background, Is.EqualTo(Avalonia.Media.Brushes.Transparent), "a flat disclosure, not a box");
                var plain = Dialogs.BuildError("x", "t", null);
                try
                {
                    Show(plain);
                    Assert.That(All<Expander>(plain).Single().IsVisible, Is.False, "no details, no disclosure");
                }
                finally { plain.Close(); }
            }
            finally { w.Close(); }
        }

        [AvaloniaTest]
        public void APromptNamesTheActionAndLabelsItsField()
        {
            var w = Dialogs.BuildText("Rename Lead", "Lead", null, "Name", null, out var result);
            try
            {
                Show(w);
                Assert.That(StudioDialog.Problems(w), Is.Empty);
                Assert.That(TitleOf(w), Is.EqualTo("Rename Lead"));
                var box = All<TextBox>(w).Single();
                Assert.That(Avalonia.Automation.AutomationProperties.GetName(box), Is.EqualTo("Name"));
                Assert.That(All<TextBlock>(w).Select(t => t.Text), Does.Contain("Name"), "a label over the field");
                box.Text = "Bass";
                All<Button>(w).Single(b => b.IsDefault).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Assert.That(result.Value, Is.EqualTo("Bass"));
            }
            finally { w.Close(); }

            var checkedPrompt = Dialogs.BuildText("Set Time Signature", "4/4", "Beats per bar.", "Time Signature", t => t == "4/4" ? null : "Not a time signature.", out _);
            try
            {
                Show(checkedPrompt);
                Assert.That(StudioDialog.Problems(checkedPrompt), Is.Empty);
                var ok = All<Button>(checkedPrompt).Single(b => b.IsDefault);
                All<TextBox>(checkedPrompt).Single().Text = "9/9";
                Settle();
                Assert.That(ok.IsEnabled, Is.False, "OK waits until it is right");
                Assert.That(All<TextBlock>(checkedPrompt).Select(t => t.Text), Does.Contain("Not a time signature."));
            }
            finally { checkedPrompt.Close(); }
        }

        [AvaloniaTest]
        public void AboutHasANameAndVersionHeadingAOneLineSummaryALinkTheCopyrightAndClose()
        {
            var w = AboutWindow.Open();
            try
            {
                Settle();
                Assert.That(StudioDialog.Problems(w), Is.Empty);
                string heading = TitleOf(w);
                Assert.That(heading, Does.StartWith("NeoBuzz Live"));
                string number = BuildInfo.Number?.Trim();
                if (!string.IsNullOrEmpty(number)) Assert.That(heading, Does.Contain("build " + number));
                var texts = All<TextBlock>(w).Select(t => t.Text).ToList();
                Assert.That(texts, Does.Contain(AboutWindow.Tagline));
                Assert.That(texts.Any(t => t != null && t.StartsWith("© ") && t.Contains("MIT license")), Is.True, "the copyright line");
                Assert.That(All<Button>(w).Any(b => b.Content as string == "github.com/wasteddesign/ReBuzz"), Is.True, "the link is a button");
                var close = All<Button>(w).Single(b => b.Content as string == "Close");
                Assert.That((close.IsDefault, close.IsCancel), Is.EqualTo((true, true)));
                Assert.That(w.Text, Does.Not.Contain("on Avalonia"), "no framework tagline");
            }
            finally { w.Close(); }
        }

        [Test]
        public void ComposeRefusesADialogWithoutATitleADefaultOrACancel()
        {
            Assert.Throws<ArgumentException>(() => StudioDialog.Compose("", Array.Empty<Avalonia.Controls.Control>(), StudioDialog.Primary()), "no title");
            Assert.Throws<ArgumentException>(() => StudioDialog.Compose("T", Array.Empty<Avalonia.Controls.Control>(), StudioDialog.Secondary()), "no default");
            Assert.Throws<ArgumentException>(() => StudioDialog.Compose("T", Array.Empty<Avalonia.Controls.Control>(), StudioDialog.Primary(), StudioDialog.Primary("Other")), "two defaults");
            Assert.Throws<ArgumentException>(() => StudioDialog.Compose("T", Array.Empty<Avalonia.Controls.Control>(), StudioDialog.Primary()), "no Close or Cancel");
            Assert.DoesNotThrow(() => StudioDialog.Compose("T", Array.Empty<Avalonia.Controls.Control>(), StudioDialog.Primary(), StudioDialog.Secondary()));
        }

        [AvaloniaTest]
        public void AToolWindowStartsWithItsTitleAndAClose()
        {
            var w = new Window { Width = 400, Height = 300 };
            w.Content = ToolWindowHeader.Wrap(w, "Samples", new TextBlock { Text = "body" });
            w.Show();
            Settle();
            var title = All<TextBlock>(w).Single(t => Equals(t.Tag, ToolWindowHeader.TitleTag));
            Assert.That(title.Text, Is.EqualTo("Samples"));
            var close = All<Button>(w).Single(b => b.Content as string == "Close");
            Assert.That(close.IsCancel, Is.True, "Escape closes it");
            Assert.That(close.Bounds.Height, Is.EqualTo(24));
            bool closed = false;
            w.Closed += (s, e) => closed = true;
            close.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.That(closed, Is.True);
        }

        [Test]
        public void TheRecoveryQuestionWritesTheDateInTheCurrentCulture()
        {
            var moment = new DateTime(2026, 11, 30, 19, 6, 0);
            Assert.That(Autosave.When(moment, new CultureInfo("en-US")), Does.StartWith("11/30/2026 7:06"), "month first, 12 hours");
            Assert.That(Autosave.When(moment, new CultureInfo("de-DE")), Is.EqualTo("30.11.2026 19:06"));
            Assert.That(Autosave.When(moment, new CultureInfo("en-GB")), Does.StartWith("30/11/2026"));
            var old = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("de-DE");
                Assert.That(Autosave.When(moment), Is.EqualTo("30.11.2026 19:06"), "by default the system's");
            }
            finally { CultureInfo.CurrentCulture = old; }
        }

        // ------------------------------------------------------------------ UX48: tool windows, Export and the credits

        [AvaloniaTest]
        public void TheCreditsHoldEveryNameOfTheThirdPartyList()
        {
            var w = AboutWindow.Open();
            try
            {
                Settle();
                Assert.That(AboutWindow.ThirdParty.Select(c => c.Name), Is.Unique);
                Assert.That(AboutWindow.ThirdParty.Select(c => c.Name), Is.SupersetOf(new[]
                {
                    "Ableton Link", "Demucs", "BS-RoFormer", "VST3", "CLAP", "Model Context Protocol",
                }), "the sync, the stem models, the plug-in formats and the agent protocol");
                var rolling = All<TextBlock>(w).Select(t => t.Text).First(t => t != null && t.Contains(AboutWindow.ThirdPartyHeading));
                foreach (string text in new[] { w.Text, rolling })
                    foreach (var c in AboutWindow.ThirdParty)
                    {
                        Assert.That(text, Does.Contain(c.Name));
                        Assert.That(text, Does.Contain(c.License), c.Name + "'s license");
                    }
                Assert.That(All<Button>(w).Select(b => b.Content as string), Does.Not.Contain("Third-party software"), "no new button, page or menu item");
            }
            finally { w.Close(); }
        }

        [AvaloniaTest]
        public void AnErrorWhoseCaptionIsTheAppNameIsHeadedSomethingWentWrong()
        {
            foreach (string caption in new[] { Product.Name, "", null })
            {
                var w = Dialogs.BuildError("The song couldn't be saved.", caption, "System.Exception: boom");
                try
                {
                    Show(w);
                    Assert.That(StudioDialog.Problems(w), Is.Empty);
                    Assert.That(TitleOf(w), Is.EqualTo("Something went wrong"), $"caption \"{caption}\"");
                }
                finally { w.Close(); }
            }
            var named = Dialogs.BuildError("x", "Open Song", null);
            try
            {
                Show(named);
                Assert.That(TitleOf(named), Is.EqualTo("Open Song"), "a caption that names the action stays");
            }
            finally { named.Close(); }
        }

        [AvaloniaTest]
        public void TheToolWindowsStartWithTheToolWindowHeader()
        {
            var window = UxP4aTests.SongWith("Neo Poly", 8);
            using var restore = Studio.AfterTest(() =>
            {
                PianoKeyboardWindow.Current?.Close();
                UxP4aTests.Restore(window, null);
            });
            var voice = Studio.Host.Core.SongCore.MachinesList.First(m => m.Name == "Voice");
            Studio.Host.Core.MIDIFocusMachine = voice;
            foreach (var (name, open) in new (string, Func<Window>)[]
            {
                ("CPU Monitor", () => CpuMonitorWindow.Open(Studio.Host, window)),
                ("Signal Analysis: Voice", () => SignalAnalysisWindow.Open(Studio.Host, voice, window)),
                ("Hard Disk Recorder", () => HardDiskRecorderWindow.Open(Studio.Host, window)),
                ("MIDI Bindings", () => MidiBindingsWindow.Open(Studio.Host, window)),
                ("Piano Keyboard", () => PianoKeyboardWindow.Open(Studio.Host, window)),
            })
            {
                var w = open();
                try
                {
                    Settle();
                    Assert.That(All<TextBlock>(w).Single(t => Equals(t.Tag, ToolWindowHeader.TitleTag)).Text, Is.EqualTo(name));
                    var close = All<Button>(w).Single(b => b.Content as string == "Close");
                    Assert.That(close.IsCancel, Is.True, name + ": Escape closes it");
                }
                finally { w.Close(); }
            }
        }

        [AvaloniaTest]
        public void TheCpuMonitorsBarsAreAControlTrackWithAnAccentFillAndItsColumnsHaveTips()
        {
            var window = UxP4aTests.SongWith("Neo Poly", 8);
            using var restore = Studio.AfterTest(() => UxP4aTests.Restore(window, null));
            var w = CpuMonitorWindow.Open(Studio.Host, window);
            try
            {
                Settle();
                w.Tick();
                Settle();
                var heads = All<TextBlock>(w).Where(t => new[] { "Machine", "Load", "CPU", "Cycles", "Longest Hold" }.Contains(t.Text)).ToList();
                Assert.That(heads.Select(t => t.Text), Is.EquivalentTo(new[] { "Machine", "Load", "CPU", "Cycles", "Longest Hold" }));
                Assert.That(heads.All(t => !string.IsNullOrEmpty(ToolTip.GetTip(t) as string)), Is.True, "a tip on each column name");
                var tracks = All<Border>(w).Where(b => b.Height == 10 && b.Child is Border).ToList();
                Assert.That(tracks, Is.Not.Empty);
                foreach (var track in tracks)
                {
                    Assert.That(track.Background, Is.SameAs(StudioTokens.SurfaceControlBrush), "the track is the control color");
                    Assert.That(((Border)track.Child).Background, Is.SameAs(StudioTokens.AccentBrush), "the fill is the accent");
                }
                Assert.That(w.TotalText, Does.Not.Contain(": -"));
            }
            finally { w.Close(); }
        }

        [AvaloniaTest]
        public void SignalAnalysisSaysHannDrawsLAndRFromTheTokensAndHasALegend()
        {
            var window = UxP4aTests.SongWith("Neo Poly", 8);
            using var restore = Studio.AfterTest(() => UxP4aTests.Restore(window, null));
            var master = Studio.Host.Core.SongCore.Machines.First(m => m.Name == "Master");
            var w = SignalAnalysisWindow.Open(Studio.Host, master, window);
            try
            {
                Settle();
                Assert.That(Spectrum.Windows[0], Is.EqualTo("Hann"));
                Assert.That(Spectrum.Windows, Does.Not.Contain("Hanning"));
                Assert.That(w.WindowChoice.SelectedItem, Is.EqualTo("Hann"));
                var legend = All<StackPanel>(w).Single(p => Equals(p.Tag, "legend"));
                var names = legend.Children.OfType<StackPanel>().Select(i => ((TextBlock)i.Children[1]).Text).ToList();
                Assert.That(names, Is.EqualTo(new[] { "L", "R", "Peak" }));
                var swatches = legend.Children.OfType<StackPanel>().Select(i => ((Border)i.Children[0]).Background).ToList();
                Assert.That(swatches[0], Is.SameAs(SignalAnalysisWindow.LeftBrush));
                Assert.That(swatches[1], Is.SameAs(SignalAnalysisWindow.RightBrush));
                Assert.That(swatches[0], Is.Not.SameAs(StudioTokens.PlayBrush), "green is the play color");
                Assert.That(swatches[1], Is.Not.SameAs(StudioTokens.AccentBrush));
                Assert.That(((Avalonia.Media.SolidColorBrush)swatches[0]).Color, Is.Not.EqualTo(((Avalonia.Media.SolidColorBrush)swatches[1]).Color), "two colors");
            }
            finally { w.Close(); }
        }

        [AvaloniaTest]
        public void TheRecorderGivesTheReasonFirstWithAButtonToPreferencesAudio()
        {
            var window = UxP4aTests.SongWith("Neo Poly", 8);
            using var restore = Studio.AfterTest(() => { ReBuzz.Studio.Shell.Preferences.PreferencesWindow.Current?.Close(); UxP4aTests.Restore(window, null); });
            var w = HardDiskRecorderWindow.Open(Studio.Host, window);
            try
            {
                Settle();
                w.Tick();
                Settle();
                if (w.HasOutput) { Assert.That(w.OpenAudio.IsVisible, Is.False, "an output is open: nothing to explain"); return; }
                Assert.That(w.Status.Text, Does.Contain("Preferences \u25B8 Audio"));
                Assert.That(w.Status.Text, Does.Not.Contain("Preferences, Audio"));
                Assert.That(w.OpenAudio.IsVisible, Is.True);
                double reason = w.Status.TranslatePoint(new Avalonia.Point(0, 0), w)!.Value.Y;
                Assert.That(w.Record.TranslatePoint(new Avalonia.Point(0, 0), w)!.Value.Y, Is.GreaterThan(reason), "the reason is above the buttons it explains");
                w.OpenAudio.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Settle();
                Assert.That(ReBuzz.Studio.Shell.Preferences.PreferencesWindow.Current, Is.Not.Null, "the button opens Preferences");
            }
            finally { w.Close(); }
        }

        [AvaloniaTest]
        public void SongPropertiesWritesThePlaybackSpeedAsAPercentOfNormal()
        {
            var window = UxP4aTests.SongWith("Neo Poly", 8);
            var core = Studio.Host.Core;
            using var restore = Studio.AfterTest(() => { core.Speed = 0; UxP4aTests.Restore(window, null); });
            core.Speed = 0;
            var d = new SongPropertiesDialog(core);
            try
            {
                Show(d);
                Assert.That(d.Speed.Text, Is.EqualTo("100%"), "normal speed reads as 100%");
                Assert.That(StudioDialog.Problems(d), Is.Empty);
                d.Speed.Text = "50";
                Assert.That(d.Apply(), Is.True);
                Assert.That(core.Speed, Is.EqualTo(20), "half speed is the engine's 20");
                d.Speed.Text = "1%";
                Assert.That(d.Ok.IsEnabled, Is.False);
                Assert.That(d.Problem.Text, Does.Contain("2%").And.Contain("100%"));
                d.Speed.Text = "101";
                Assert.That(d.Ok.IsEnabled, Is.False, "faster than normal is not a thing the engine does");
                d.Speed.Text = "100%";
                Assert.That(d.Apply(), Is.True);
                Assert.That(core.Speed, Is.EqualTo(0));
            }
            finally { d.Close(); }
            core.Speed = 7;
            var untouched = new SongPropertiesDialog(core);
            try
            {
                Show(untouched);
                Assert.That(untouched.Speed.Text, Is.EqualTo("74.1%"));
                Assert.That(untouched.Apply(), Is.True);
                Assert.That(core.Speed, Is.EqualTo(7), "a box nobody touched leaves the setting as it was");
            }
            finally { untouched.Close(); }
        }

        [AvaloniaTest]
        public void ExportSaysDitherTpdfAFileForEachTrackAndMinusOneDbfs()
        {
            var window = UxP4aTests.SongWith("Neo Poly", 8);
            using var restore = Studio.AfterTest(() => UxP4aTests.Restore(window, null));
            var sheet = new ExportSheet(Studio.Host.Core);
            try
            {
                Show(sheet);
                Assert.That(StudioDialog.Problems(sheet), Is.Empty);
                Assert.That(sheet.Dither.Content, Is.EqualTo("Dither (TPDF)"));
                Assert.That(sheet.Normalise.Content, Is.EqualTo("Normalize to \u22121\u00A0dBFS"));
                Assert.That(sheet.Stems.Items.Cast<string>(), Is.EqualTo(new[] { "No stems", "A file for each track", "A file for each machine" }));
            }
            finally { sheet.Close(); }
        }

        // ------------------------------------------------------------------ the ratchet

        static string RepoRoot()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "ReBuzz.sln"))) return dir.FullName;
            return null;
        }

        /// <summary>The baseline's lines (repo-relative paths), blank lines and # comments left out. Its own loader: each check has its own file.</summary>
        static HashSet<string> Baseline(string root)
        {
            string path = Path.Combine(root, "ReBuzz.Studio.Tests", "Ux", "Baselines", "Dialogs.txt");
            if (!File.Exists(path)) return new HashSet<string>();
            return File.ReadAllLines(path).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToHashSet(StringComparer.Ordinal);
        }

        [Test]
        public void EveryFileThatOpensADialogComposesItWithAStudioDialogOutsideTheBaseline()
        {
            string root = RepoRoot();
            Assert.That(root, Is.Not.Null);
            var baseline = Baseline(root);
            var found = new List<string>();
            foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "ReBuzz.Studio"), "*.cs", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (rel.Contains("/obj/") || rel.Contains("/bin/") || rel == "ReBuzz.Studio/Shell/Design/StudioDialog.cs") continue;
                string text = File.ReadAllText(file);
                bool opens = text.Contains(".ShowDialog(") || text.Contains("StudioDialog.Run(");
                bool composes = text.Contains("StudioDialog.Compose(") || text.Contains("StudioDialog.ComposeFill(");
                if (opens && !composes && !baseline.Contains(rel)) found.Add(rel);
            }
            Assert.That(found, Is.Empty, "compose it with StudioDialog.Compose: a title in the body, a default button and a Close or Cancel");
        }
    }
}
