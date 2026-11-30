// UX11 (issue #242, AUD1 A-001, A-002, A-018, A-051): the notes' headings, the fader cap and the muted machine's name read in both
// themes, and the Song Notes view's Edit / Preview switch.

using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Media;
using NeoBuzz.Editor;
using NUnit.Framework;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Views.Machines;
using ReBuzz.Studio.Views.Notes;
using static ReBuzz.Studio.Tests.MachineViewTests;

namespace ReBuzz.Studio.Tests.Ux
{
    public class LegibilityTests
    {
        static Color Plain(NeoColor c) => Color.FromRgb(c.R, c.G, c.B);

        static readonly (string Name, TokenSet Set, Color Strip)[] Themes =
        {
            ("dark", Tokens.Dark, Color.Parse("#202024")),       // SessionPalette.MixerBack
            ("light", Tokens.Light, Color.Parse("#EDEDF2")),
        };

        [Test]
        public void TheNotesHeadingIsThePrimaryTextOnThePageInBothThemes()
        {
            foreach (var (name, set, _) in Themes)
                Assert.That(StudioTokens.Contrast(Plain(set.TextPrimary), Plain(set.SurfaceView)), Is.GreaterThanOrEqualTo(4.5), $"a heading on the notes' page, {name}");
        }

        [AvaloniaTest]
        public void TheNotesHeadingIsDrawnWithThePrimaryTextToken()
        {
            var view = new SongNotesView(Studio.Host.Core);
            var window = new Window { Content = view, Width = 800, Height = 400 };
            window.Show();
            string before = view.Editor.Text ?? "";
            try
            {
                view.Editor.Text = "# Night Drive\n\nSome text";
                Settle();
                var headings = view.Page.Children.OfType<SelectableTextBlock>().Where(t => t.FontWeight == FontWeight.Bold).ToList();
                Assert.That(headings, Is.Not.Empty, "a heading is on the page");
                Assert.That(headings.All(h => ReferenceEquals(h.Foreground, StudioTokens.TextPrimaryBrush)), Is.True, "in the primary text token, not white");
            }
            finally
            {
                view.Editor.Text = before;
                window.Close();
            }
        }

        [Test]
        public void TheFaderCapReadsOnTheStripInBothThemes()
        {
            foreach (var (name, set, strip) in Themes)
                Assert.That(StudioTokens.Contrast(Plain(set.TextSecondary), strip), Is.GreaterThanOrEqualTo(3.0), $"the cap (text secondary) on the mixer strip, {name}");
        }

        [Test]
        public void TheMutedMachinesNameIsWhiteOnTheAlarmFillInBothThemes()
        {
            foreach (var (name, set, _) in Themes)
                Assert.That(StudioTokens.Contrast(Colors.White, Plain(set.Diverged)), Is.GreaterThanOrEqualTo(4.5), $"the name on the alarm fill, {name}");
            var normal = StudioTokens.TextPrimaryBrush;
            Assert.That(MachineCanvas.NameBrush(true, normal), Is.Not.SameAs(normal), "a muted machine's name has its own brush");
            Assert.That(MachineCanvas.NameBrush(false, normal), Is.SameAs(normal));
            Assert.That(MachineCanvas.MutedCaption, Is.EqualTo("Muted: too loud"));
        }

        [AvaloniaTest]
        public void TheSongNotesToolbarWrapsAndHasAnEditPreviewSwitch()
        {
            var view = new SongNotesView(Studio.Host.Core);
            Assert.That(view.Toolbar, Is.InstanceOf<WrapPanel>(), "the toolbar wraps, it is not cut at the edge");
            Assert.That(view.Mode, Is.EqualTo(SongNotesView.NotesMode.Both));
            view.Mode = SongNotesView.NotesMode.Edit;
            Assert.That(view.Editor.IsVisible, Is.True);
            Assert.That(view.ModeButton(SongNotesView.NotesMode.Edit).IsChecked, Is.True);
            view.Mode = SongNotesView.NotesMode.Preview;
            Assert.That(view.Editor.IsVisible, Is.False, "Preview hides the source");
            Assert.That(view.ModeButton(SongNotesView.NotesMode.Preview).IsChecked, Is.True);
            Assert.That(view.ModeButton(SongNotesView.NotesMode.Edit).IsChecked, Is.False);
            view.Mode = SongNotesView.NotesMode.Both;
            Assert.That(view.Editor.IsVisible, Is.True);
        }
    }
}
