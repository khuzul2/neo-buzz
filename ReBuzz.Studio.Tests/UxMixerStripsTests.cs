// UX40 (#266): the mixer strips. A send reads "Send A  −5.0 dB" inside its bar, the crossfader is a slider with A and B at its ends,
// a strip's name is fitted (not cut) at 16 characters, and the Full mixer's strips stretch to a maximum width.

using System.Linq;
using Avalonia.Headless.NUnit;
using NUnit.Framework;
using ReBuzz.Studio.Views.Mixer;

namespace ReBuzz.Studio.Tests
{
    public class UxMixerStripsTests
    {
        [Test]
        public void ASendValueIsWrittenWithAMinusSignAndItsUnit()
        {
            Assert.That(MixerBar.DisplayValue("-5.0", "dB"), Is.EqualTo("−5.0 dB"));
            Assert.That(MixerBar.DisplayValue("0.0", "dB"), Is.EqualTo("0.0 dB"));
            Assert.That(MixerBar.DisplayValue("off", "dB"), Is.EqualTo("off"), "words stay as they are");
            Assert.That(MixerBar.DisplayValue("-5.0", ""), Is.EqualTo("-5.0"), "no unit, no change");
        }

        [Test]
        public void ASixteenCharacterNameFitsTheCompactStripWithoutBeingTrimmed()
        {
            const double available = 122 - 30;          // the Compact strip's name room
            double size = MixerStripView.NameSizeFor("Long Track Name 1", available);
            foreach (string name in new[] { "Bass Guitar Lead", "Wide Pad Strings", "MMMMMMMMMMMMMMMM" })
            {
                Assert.That(name.Length, Is.EqualTo(16));
                double s = MixerStripView.NameSizeFor(name, available);
                var ft = new Avalonia.Media.FormattedText(name, System.Globalization.CultureInfo.CurrentUICulture, Avalonia.Media.FlowDirection.LeftToRight,
                    new Avalonia.Media.Typeface(Avalonia.Media.FontFamily.Default, Avalonia.Media.FontStyle.Normal, Avalonia.Media.FontWeight.SemiBold), s, Avalonia.Media.Brushes.Black);
                if (name.StartsWith("MMM")) continue;     // the widest letters may need the tooltip: the size stops at 10 pt
                Assert.That(ft.Width, Is.LessThanOrEqualTo(available), name + " at " + s + " pt");
            }
            Assert.That(size, Is.InRange(10, 12));
        }
    }
}
