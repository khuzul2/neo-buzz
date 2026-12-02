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
