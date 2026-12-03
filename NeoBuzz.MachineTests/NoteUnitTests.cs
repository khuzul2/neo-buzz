// UX15 (#254): the note parameters of the Neo machines (Shift Root, Dye roots, FM6 Break, Harmony Lowest and Highest) name a note as the
// machine keyboard does, in each naming the app has. Display only: the raw values and ranges are the ones saved songs hold.

using BuzzGUI.Common;
using NeoBuzz.Dsp;
using NeoBuzz.Editor;

namespace NeoBuzz.MachineTests
{
    [TestFixture]
    public class NoteUnitTests
    {
        static void InEachNaming(System.Action check)
        {
            var was = NoteText.Source;
            var naming = NoteNames.Naming;
            try
            {
                NoteText.Source = NoteNames.Name;      // what the studio sets at start
                foreach (var n in new[] { NoteNaming.C3, NoteNaming.Scientific, NoteNaming.Buzz }) { NoteNames.Naming = n; check(); }
            }
            finally { NoteNames.Naming = naming; NoteText.Source = was; }
        }

        [Test]
        public void Fm6BreakAtRaw39ShowsTheKeyboardsNameForMiddleC()
        {
            NeoBuzz.Fm6.FmText.Install();
            var p = NeoBuzz.Fm6.Params.Table[NeoBuzz.Fm6.FmEngine.OpParam(0, NeoBuzz.Fm6.P.O1Break - NeoBuzz.Fm6.P.O1On)];
            Assert.That(p.Default, Is.EqualTo(39));
            InEachNaming(() => Assert.That(p.Describe(39), Is.EqualTo("39 · " + KeyboardFace.NoteName(60))));
        }

        [Test]
        public void HarmonyRangeShowsNoteNames()
        {
            var low = NeoBuzz.Harmony.Params.Table[NeoBuzz.Harmony.P.LowNote];
            var high = NeoBuzz.Harmony.Params.Table[NeoBuzz.Harmony.P.HighNote];
            Assert.That(low.Min, Is.EqualTo(24)); Assert.That(high.Max, Is.EqualTo(96));   // the raw range is unchanged
            InEachNaming(() =>
            {
                Assert.That(low.Describe(45), Is.EqualTo(KeyboardFace.NoteName(45)));
                Assert.That(high.Describe(84), Is.EqualTo(KeyboardFace.NoteName(84)));
            });
        }

        [Test]
        public void ShiftAndDyeRootsShowNoteNames()
        {
            var shift = NeoBuzz.Shift.Params.Table[NeoBuzz.Shift.P.Root];
            var dye = NeoBuzz.DyeEssence.Params.Table[NeoBuzz.DyeEssence.P.ASmpRoot];
            InEachNaming(() =>
            {
                Assert.That(shift.Describe(60), Is.EqualTo(KeyboardFace.NoteName(60)));
                Assert.That(dye.Describe(60), Is.EqualTo(KeyboardFace.NoteName(60)));
            });
        }
    }
}
