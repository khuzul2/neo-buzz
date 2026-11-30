using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NeoBuzz.Editor;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// UX7 of the UI polish (#241; BP-3, BP-11, BP-12, BP-15, B-007, B-008, B-060, B-061): the editors' accents come from the tokens
    /// (their category's identity), the warning is the token, and every pair the kit draws together reads in both themes: text 4.5:1,
    /// parts 3:1, on the panel colours. Built here without AVALONIA: the tokens are the same; only the classic palette differs.
    /// </summary>
    [TestFixture]
    public class EditorContrastTests
    {
        /// <summary>The 16 of the 18 editors that hard-coded their accent (Eq and Tune wait for NeoEditorTests, which counts their old #4FB3FF and #E8A33D pixels), and the three whose warning was hard-coded (machine folder → manifest category).</summary>
        static readonly string[] AccentEditors =
        {
            "AudioToMidi", "VoiceToMidi", "Utility", "Clipper", "DeEsser", "Dither", "Exciter",
            "Gate", "Imager", "Limiter", "LowEnd", "Spectral", "Strip", "Tape", "Transient", "Wave",
        };
        static readonly string[] WarnEditors = { "Space", "Vocoder", "Groove" };

        static readonly Dictionary<string, MachineCategory> Categories = new Dictionary<string, MachineCategory>
        {
            ["Synths"] = MachineCategory.Synth, ["Drums"] = MachineCategory.Drums, ["Samplers"] = MachineCategory.Sampler,
            ["Dynamics"] = MachineCategory.Dynamics, ["EQ & Filter"] = MachineCategory.EqFilter, ["Delay & Reverb"] = MachineCategory.DelayReverb,
            ["Modulation"] = MachineCategory.Modulation, ["Distortion"] = MachineCategory.Distortion, ["Utility"] = MachineCategory.Utility,
            ["Control"] = MachineCategory.Control,
        };

        static string RepoFile(params string[] parts)
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "ReBuzz.sln"))) d = d.Parent;
            return Path.Combine(new[] { d!.FullName }.Concat(parts).ToArray());
        }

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

        static NeoColor Over(NeoColor top, NeoColor ground)
        {
            double a = top.A / 255.0;
            byte C(byte t, byte g) => (byte)Math.Round(t * a + g * (1 - a));
            return NeoColor.FromRgb(C(top.R, ground.R), C(top.G, ground.G), C(top.B, ground.B));
        }

        static NeoColor[] Panels => new[] { Tokens.SurfaceBase, Tokens.SurfaceView, Tokens.SurfacePanel };

        [Test]
        public void TheEditorsTakeTheirAccentFromTheirCategorysIdentity()
        {
            foreach (var m in AccentEditors)
            {
                string source = File.ReadAllText(RepoFile("Machines", "Neo" + m, $"Neo{m}Editor.cs"));
                var match = Regex.Match(source, @"static NeoColor AccentColor => Tokens\.Identity\(MachineCategory\.(\w+),");
                Assert.That(match.Success, Is.True, $"Neo {m}: AccentColor is Tokens.Identity(its category, classic)");
                Assert.That(source, Does.Not.Contain("static readonly NeoColor AccentColor = NeoColor.FromRgb"), $"Neo {m}: a fixed colour is a dark theme's, read once");
                var manifest = Directory.GetFiles(RepoFile("Machines", "Neo" + m), "*.machine.json").Single();
                string category = Regex.Match(File.ReadAllText(manifest), "\"category\"\\s*:\\s*\"([^\"]+)\"").Groups[1].Value;
                Assert.That(Categories.ContainsKey(category), Is.True, $"Neo {m}: manifest category {category}");
                Assert.That(Enum.Parse<MachineCategory>(match.Groups[1].Value), Is.EqualTo(Categories[category]), $"Neo {m}: the identity of its manifest category ({category})");
            }
        }

        [Test]
        public void TheWarningsAreTheWarningToken()
        {
            foreach (var m in WarnEditors)
            {
                string source = File.ReadAllText(RepoFile("Machines", "Neo" + m, $"Neo{m}Editor.cs"));
                Assert.That(source, Does.Contain("static NeoColor WarnColor => Tokens.Warning;"), $"Neo {m}");
            }
        }

        [Test]
        public void EveryIdentityReadsAsTextAndAsAPartOnThePanelColoursInBothThemes() => BothThemes(theme =>
        {
            foreach (var category in Enum.GetValues<MachineCategory>())
            {
                var accent = Tokens.Identity(category);
                foreach (var ground in Panels)
                {
                    Assert.That(Tokens.ContrastOf(accent, ground), Is.GreaterThanOrEqualTo(4.5), $"{theme} {category}: text (a title, Save, a panel title) on {ground}");
                    Assert.That(Tokens.ContrastOf(accent, ground), Is.GreaterThanOrEqualTo(3.0), $"{theme} {category}: a part (a border, a lamp, a curve) on {ground}");
                }
            }
        });

        [Test]
        public void WarningAndOverlayReadAsTextOnThePanelColoursInBothThemes() => BothThemes(theme =>
        {
            foreach (var ground in Panels)
            {
                Assert.That(Tokens.ContrastOf(Tokens.Warning, ground), Is.GreaterThanOrEqualTo(4.5), $"{theme}: a warning on {ground}");
                Assert.That(Tokens.ContrastOf(Tokens.Overlay, ground), Is.GreaterThanOrEqualTo(4.5), $"{theme}: the overlay (a second curve's legend) on {ground}");
            }
            Assert.That(Tokens.Overlay, Is.Not.EqualTo(Tokens.Warning), $"{theme}: the overlay is its own token");
        });

        [Test]
        public void ASelectedSegmentIsTheThemesTextOnTheAccentsTintForEveryIdentity() => BothThemes(theme =>
        {
            // ChoiceStrip: fill = the accent at alpha 0x38 over the panel, text = TextPrimary (Palette.Text), accent border.
            foreach (var category in Enum.GetValues<MachineCategory>())
            {
                var accent = Tokens.Identity(category);
                foreach (var ground in new[] { Tokens.SurfaceView, Tokens.SurfacePanel, Tokens.SurfaceBase })
                {
                    var fill = Over(accent.WithAlpha(0x38), ground);
                    Assert.That(Tokens.ContrastOf(Tokens.TextPrimary, fill), Is.GreaterThanOrEqualTo(4.5), $"{theme} {category}: selected text on its tint over {ground}");
                    Assert.That(Tokens.ContrastOf(accent, ground), Is.GreaterThanOrEqualTo(3.0), $"{theme} {category}: the selected border on {ground}");
                }
            }
        });

        [Test]
        public void ADimmedControlsLabelAndValueAreNeverUnder3To1() => BothThemes(theme =>
        {
            foreach (var ground in new[] { Tokens.SurfaceView, Tokens.SurfacePanel, Tokens.SurfaceBase })
            {
                var alpha = (byte)Math.Round(Tokens.DimmedOpacity * 255);
                Assert.That(Tokens.ContrastOf(Over(Tokens.TextPrimary.WithAlpha(alpha), ground), ground), Is.GreaterThanOrEqualTo(3.0), $"{theme}: a dimmed label on {ground}");
                Assert.That(Tokens.ContrastOf(Over(Tokens.TextSecondary.WithAlpha(alpha), ground), ground), Is.GreaterThanOrEqualTo(3.0), $"{theme}: a dimmed value on {ground}");
            }
        });

        [Test]
        public void TheKnobTrackIsOneStepStrongerInLightAndReadsAsAPart() => BothThemes(theme =>
        {
            double floor = theme == "light" ? 3.5 : 3.4;
            Assert.That(Tokens.ContrastOf(Tokens.ControlTrack, Tokens.SurfaceView), Is.GreaterThanOrEqualTo(floor), $"{theme}: the track on a view");
            Assert.That(Tokens.ContrastOf(Tokens.ControlTrack, Tokens.SurfacePanel), Is.GreaterThanOrEqualTo(3.0), $"{theme}: the track on a panel");
        });

        [Test]
        public void ThePresetBarGrowsToTheNameUpToTheFreeWidth()
        {
            var measure = new Measure();
            double usual = PresetBarFace.NameWidthFor(measure, "Warm", false, 400);
            Assert.That(usual, Is.EqualTo(PresetBarFace.NameW), "a short name keeps the usual field");
            string longName = "Sweep — Ladder Low-Pass Wide Open";
            double grown = PresetBarFace.NameWidthFor(measure, longName, false, 600);
            Assert.That(grown, Is.GreaterThan(PresetBarFace.NameW), "a long name grows the field");
            Assert.That(grown, Is.GreaterThanOrEqualTo(measure.MeasureText(longName, 12) + 12), "to the whole name");
            double capped = PresetBarFace.NameWidthFor(measure, longName, false, 300);
            Assert.That(PresetBarFace.WidthFor(capped), Is.LessThanOrEqualTo(Math.Max(300, PresetBarFace.Width)), "never past the free header width");
            Assert.That(PresetBarFace.NameWidthFor(measure, longName, true, 600), Is.GreaterThan(grown), "the edited mark takes room too");
            Assert.That(PresetBarFace.ZoneAt(PresetBarFace.ArrowW + grown - 3, grown), Is.EqualTo(PresetBarFace.Zone.List), "the grown field is the list's");
            Assert.That(PresetBarFace.ZoneAt(PresetBarFace.WidthFor(grown) - 3, grown), Is.EqualTo(PresetBarFace.Zone.Save));
            Assert.That(PresetBarFace.Placeholder, Is.EqualTo("Presets"), "one placeholder");
        }

        sealed class Measure : INeoTextMeasure
        {
            public double MeasureText(string text, double size, bool bold = false) => text.Length * size * 0.55;
        }
    }
}
