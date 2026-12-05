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

        // ---- block 3: Chop's gate steps

        static NeoColor Over(NeoColor top, NeoColor ground)
        {
            double a = top.A / 255.0;
            byte C(byte t, byte g) => (byte)Math.Round(t * a + g * (1 - a));
            return NeoColor.FromRgb(C(top.R, ground.R), C(top.G, ground.G), C(top.B, ground.B));
        }

        [Test]
        public void TheGateStepCellsReadInBothThemes() => BothThemes(theme =>
        {
            // ChopStepInput.TintAlpha: the accent's tint of each state; the word in the cell is the text colour (On, Acc) or the dim text (Off).
            var m = Regex.Match(File.ReadAllText(RepoFile("Machines", "NeoChop", "NeoChopEditor.cs")), @"TintAlpha = \{ 0x([0-9A-Fa-f]{2}), 0x([0-9A-Fa-f]{2}), 0x([0-9A-Fa-f]{2}) \}");
            Assert.That(m.Success, Is.True, "the cells' tints are in the editor");
            var accent = Tokens.Identity(MachineCategory.Modulation);
            foreach (var ground in new[] { Tokens.SurfacePanel, Tokens.SurfaceView })
            {
                for (int state = 1; state <= 2; state++)
                {
                    byte alpha = Convert.ToByte(m.Groups[state + 1].Value, 16);
                    Assert.That(Tokens.ContrastOf(Tokens.TextPrimary, Over(accent.WithAlpha(alpha), ground)), Is.GreaterThanOrEqualTo(4.5), $"{theme}: the word of state {state} on its tint over {ground}");
                }
                Assert.That(Tokens.ContrastOf(Tokens.TextSecondary, ground), Is.GreaterThanOrEqualTo(4.5), $"{theme}: Off and the step numbers on {ground}");
                Assert.That(Tokens.ContrastOf(Tokens.ControlTrack, ground), Is.GreaterThanOrEqualTo(3.0), $"{theme}: an Off cell's outline on {ground}");
                Assert.That(Tokens.ContrastOf(accent, ground), Is.GreaterThanOrEqualTo(3.0), $"{theme}: a lit cell's border on {ground}");
            }
        });

        [Test]
        public void ChopsStepsAreDimmedUnlessGateIsOnAndItsLockReadsSongOff()
        {
            // Params.def: every step applies only while Gate is on.
            for (int i = 0; i < 16; i++)
            {
                int step = NeoBuzz.Chop.P.Step1 + i;
                Assert.That(NeoBuzz.Chop.ParamRules.Applies(step, p => p == NeoBuzz.Chop.P.GateOn ? 0 : 1), Is.False, $"Step {i + 1}: Gate off");
                Assert.That(NeoBuzz.Chop.ParamRules.Applies(step, p => p == NeoBuzz.Chop.P.GateOn ? 1 : 0), Is.True, $"Step {i + 1}: Gate on");
                Assert.That(NeoBuzz.Chop.ParamRules.When(step), Is.EqualTo("Applies when Gate is On"));
            }
            foreach (var d in NeoBuzz.Chop.Params.Table.Where(d => d.Index < NeoBuzz.Chop.P.Step1 || d.Index > NeoBuzz.Chop.P.Step16))
                Assert.That(NeoBuzz.Chop.ParamRules.Applies(d.Index, _ => 0), Is.True, $"{d.Name} is not dimmed by the Gate switch");
            string source = Source("Chop");
            Assert.That(source, Does.Contain("LockNames = { \"Song\", \"Off\" }"));
            Assert.That(source, Does.Contain("names: LockNames"));
            Assert.That(source, Does.Not.Contain("StepNames"), "the sixteen steps are one cell each, not three buttons each");
            Assert.That(source, Does.Contain("OutputSection.Create(ctx"));
            Assert.That(source, Does.Contain("Layout.Rows("));
        }

        // ---- block 4: Prism's Delay time

        [Test]
        public void PrismsDelayTimeIsTheStandardTempoTimeControlNamedTimeAndOutputIsTheKitsSection()
        {
            string source = Source("Prism");
            Assert.That(source, Does.Contain("Division = P.DelSync, Feel = P.DelFeel, RateLabel = \"Time\""));
            Assert.That(source, Does.Not.Contain("Text = \"Time\""), "no caption over the control: its knob is the division's and says Time itself (UX49)");
            Assert.That(source, Does.Not.Contain("Round to"));
            Assert.That(source, Does.Contain("OutputSection.Create(ctx"));
            Assert.That(source, Does.Contain("Layout.Rows("));
            Assert.That(source, Does.Not.Contain("new ParamKnob(ctx, P.Amount"), "Amount and Mix come from the section, first and at one size");
            Assert.That(source, Does.Not.Contain("new ParamKnob(ctx, P.Mix"));
        }
    }
}
