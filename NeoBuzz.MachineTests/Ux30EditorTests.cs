using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NeoBuzz.Editor;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// UX30 of the UI polish (#277; B-009, B-041, B-042, B-043): Neo Chop, Neo Prism and Neo Shift. The colours of the pictures' legends and
    /// second curves come from the tokens and read in both themes; the editors' source follows the house rules the blocks name.
    /// </summary>
    [TestFixture]
    public class Ux30EditorTests
    {
        static string RepoFile(params string[] parts)
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "ReBuzz.sln"))) d = d.Parent;
            return Path.Combine(new[] { d!.FullName }.Concat(parts).ToArray());
        }

        static string Source(string machine) => File.ReadAllText(RepoFile("Machines", "Neo" + machine, $"Neo{machine}Editor.cs"));

        static void BothThemes(Action<string> check)
        {
            try
            {
                foreach (bool light in new[] { false, true })
                {
                    Tokens.SetLight(light);
                    check(light ? "light" : "dark");
                }
            }
            finally
            {
                Tokens.SetLight(false);
            }
        }

        static NeoColor[] Grounds => new[] { Tokens.SurfaceBase, Tokens.SurfaceView, Tokens.SurfacePanel };

        // ---- block 1: legends and second curves in Tokens.Overlay

        [Test]
        public void EveryColourOfTheLegendsReadsAtFourAndAHalfToOneInBothThemes() => BothThemes(theme =>
        {
            // Prism: "Delay 224 ms → 447 ms" in the overlay. Shift: "In · Shifted · Out" in the dim text, the overlay and the accent (the Modulation identity).
            var legend = new[] { ("the overlay (the second curve's legend)", Tokens.Overlay), ("the dim text (In and the dots)", Tokens.TextSecondary), ("the accent (Out)", Tokens.Identity(MachineCategory.Modulation)) };
            foreach (var (what, colour) in legend)
                foreach (var ground in Grounds)
                    Assert.That(Tokens.ContrastOf(colour, ground), Is.GreaterThanOrEqualTo(4.5), $"{theme}: {what} on {ground}");
        });

        [TestCase("Prism")]
        [TestCase("Shift")]
        [TestCase("Chop")]
        public void TheEditorsAccentIsReadWhenDrawnNotOnceInTheDarkTheme(string machine)
        {
            string source = Source(machine);
            Assert.That(source, Does.Contain("static NeoColor AccentColor => Tokens.Identity("), "a property: a light theme gets the light identity");
            Assert.That(source, Does.Not.Contain("static readonly NeoColor AccentColor"));
        }

        [TestCase("Prism")]
        [TestCase("Shift")]
        public void ThePicturesSecondCurveAndLegendAreTheOverlayTokenNotAFixedColour(string machine)
        {
            string source = Source(machine);
            Assert.That(source, Does.Contain("Tokens.Overlay"));
            Assert.That(source, Does.Not.Contain("NeoColor.FromRgb(0xFF, 0xB0, 0x40)"), "the amber that read 2.72:1 in the light theme");
            Assert.That(source, Does.Not.Contain("WithAlpha(0x70)"), "a dimmed legend read 1.54:1 in the light theme: a section that is off draws none");
        }

        [Test]
        public void TheShiftPicturesTextGoesThroughTheFormatter()
        {
            string source = Source("Shift");
            Assert.That(source, Does.Not.Contain("\"-30\""), "a real minus, from ValueFormat");
            Assert.That(source, Does.Not.Match(@"\{[^}]*:\+0"), "no hand-made format string for a signed number");
            Assert.That(source, Does.Contain("ValueFormat."));
        }

        // ---- block 2: Shift's Output through OutputSection, Root's `when`

        [Test]
        public void ShiftsOutputIsTheKitsOutputSectionAndTheEditorLaysOutInRows()
        {
            string source = Source("Shift");
            Assert.That(source, Does.Contain("OutputSection.Create(ctx"));
            Assert.That(source, Does.Contain("Layout.Rows("));
            Assert.That(source, Does.Not.Contain("new ParamKnob(ctx, P.Amount"), "Amount and Mix come from the section, first and at one size");
            Assert.That(source, Does.Not.Contain("new ParamKnob(ctx, P.Mix"));
        }

        [Test]
        public void ShiftsRootAppliesOnlyWhileFollowNotesIsOn()
        {
            int follow = 0;
            int Raw(int p) => p == NeoBuzz.Shift.P.Follow ? follow : 0;
            Assert.That(NeoBuzz.Shift.ParamRules.Applies(NeoBuzz.Shift.P.Root, Raw), Is.False, "Follow notes off");
            follow = 1;
            Assert.That(NeoBuzz.Shift.ParamRules.Applies(NeoBuzz.Shift.P.Root, Raw), Is.True, "Follow notes on");
            Assert.That(NeoBuzz.Shift.ParamRules.When(NeoBuzz.Shift.P.Root), Is.EqualTo("Applies when Follow notes is On"));
            foreach (var d in NeoBuzz.Shift.Params.Table.Where(d => d.Index != NeoBuzz.Shift.P.Root))
                Assert.That(NeoBuzz.Shift.ParamRules.Applies(d.Index, _ => 0), Is.True, $"{d.Name} always applies");
        }
    }
}
