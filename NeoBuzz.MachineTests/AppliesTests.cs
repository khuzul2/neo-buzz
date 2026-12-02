using NeoBuzz.Filter;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// "Applies when" and editor labels in Params.def (UX13, machines.md §3): the generated <c>ParamRules.Applies</c> and
    /// <c>ParamRules.Label</c> of Neo Filter, the machine that proves them. Editors dim a control where its parameter does nothing.
    /// </summary>
    [TestFixture]
    public class AppliesTests
    {
        static readonly string[] Types = { "Ladder 24", "Ladder 12", "SVF LP", "SVF BP", "SVF HP", "SVF Notch", "SVF Peak", "Vowel" };

        /// <summary>The raw values of a Filter set at its defaults, with Type (and LfoSync) as asked.</summary>
        static Func<int, int> State(int type = 0, int sync = 0)
        {
            var raw = new int[Params.Table.Length];
            for (int i = 0; i < raw.Length; i++) raw[i] = Params.Table[i].Default;
            raw[P.Type] = type;
            raw[P.LfoSync] = sync;
            return i => raw[i];
        }

        [Test]
        public void TheTypeNamesAreTheOnesTheseTestsAssume()
        {
            // The expectations below are written by type name: if the enumeration changes, they have to be looked at again.
            Assert.That(Params.Table[P.Type].Names, Is.EqualTo(Types));
        }

        [TestCase(0, false, "Ladder 24: the ladder has no slope choice")]
        [TestCase(1, false, "Ladder 12")]
        [TestCase(2, true, "SVF low-pass")]
        [TestCase(3, true, "SVF band-pass")]
        [TestCase(4, true, "SVF high-pass")]
        [TestCase(5, true, "SVF notch")]
        [TestCase(6, false, "SVF peak ignores the slope")]
        [TestCase(7, false, "Vowel has three fixed formants")]
        public void SlopeAppliesInTheStateVariableTypesThatHaveOne(int type, bool applies, string why)
        {
            Assert.That(ParamRules.Applies(P.Slope, State(type)), Is.EqualTo(applies), why);
        }

        [TestCase(0, false)]
        [TestCase(1, false)]
        [TestCase(2, false)]
        [TestCase(3, false)]
        [TestCase(4, false)]
        [TestCase(5, false)]
        [TestCase(6, false)]
        [TestCase(7, true)]
        public void TheVowelControlsApplyInTheVowelTypeOnly(int type, bool applies)
        {
            Assert.Multiple(() =>
            {
                foreach (int p in new[] { P.Vowel, P.Voice, P.VowelMod })
                    Assert.That(ParamRules.Applies(p, State(type)), Is.EqualTo(applies), $"{Params.Table[p].Name} in {Types[type]}");
            });
        }

        [Test]
        public void TheLfoRateAppliesInFreeAndTheFeelInSync()
        {
            Assert.Multiple(() =>
            {
                for (int sync = 0; sync <= 19; sync++)
                {
                    string at = $"LFO sync {Params.Table[P.LfoSync].Names[sync]}";
                    Assert.That(ParamRules.Applies(P.LfoRate, State(0, sync)), Is.EqualTo(sync == 0), "LFO rate, " + at);
                    Assert.That(ParamRules.Applies(P.LfoFeel, State(0, sync)), Is.EqualTo(sync != 0), "LFO feel, " + at);
                }
            });
        }

        [Test]
        public void EveryOtherParameterAppliesInEveryTypeAndSync()
        {
            var ruled = new HashSet<int> { P.Slope, P.Vowel, P.Voice, P.VowelMod, P.LfoRate, P.LfoFeel };
            Assert.Multiple(() =>
            {
                for (int p = 0; p < Params.Table.Length; p++)
                {
                    if (ruled.Contains(p)) continue;
                    for (int type = 0; type < Types.Length; type++)
                        for (int sync = 0; sync <= 19; sync += 19)
                            Assert.That(ParamRules.Applies(p, State(type, sync)), Is.True, $"{Params.Table[p].Name} in {Types[type]}, sync {sync}");
                }
            });
        }

        [Test]
        public void TheRulesReadTheStateTheyAreGivenNotTheDefaults()
        {
            // The same parameter, two states: the answer follows the state (a preset, automation or an agent moves Type under the editor).
            Assert.That(ParamRules.Applies(P.Slope, State(2)), Is.True);
            Assert.That(ParamRules.Applies(P.Slope, State(7)), Is.False);
            Assert.That(ParamRules.Applies(P.Slope, State(2)), Is.True, "and back");
        }

        [Test]
        public void TheRulesSayWhenInWordsForTheTooltip()
        {
            Assert.That(ParamRules.When(P.Slope), Is.EqualTo("Applies when Type is SVF LP, SVF BP, SVF HP or SVF Notch"));
            Assert.That(ParamRules.When(P.Voice), Is.EqualTo("Applies when Type is Vowel"));
            Assert.That(ParamRules.When(P.LfoRate), Is.EqualTo("Applies when LFO sync is Free"));
            Assert.That(ParamRules.When(P.LfoFeel), Is.EqualTo("Applies when LFO sync is not Free"));
            Assert.That(ParamRules.When(P.Cutoff), Is.Null, "a parameter with no rule says nothing");
        }

        [Test]
        public void LabelsAreForTheEditorOnlyTheNamesStay()
        {
            var labels = new Dictionary<int, string>
            {
                [P.EnvAmount] = "Amount", [P.EnvSens] = "Sensitivity", [P.EnvAttack] = "Attack", [P.EnvRelease] = "Release",
                [P.LfoRate] = "Rate", [P.LfoShape] = "Shape", [P.LfoDepth] = "Depth", [P.LfoSpread] = "Spread", [P.LfoRetrig] = "Retrig", [P.LfoPhase] = "Phase",
                [P.VowelMod] = "Mod",
            };
            Assert.Multiple(() =>
            {
                for (int p = 0; p < Params.Table.Length; p++)
                    Assert.That(ParamRules.Label(p), Is.EqualTo(labels.GetValueOrDefault(p)), Params.Table[p].Name);
                // The full names stay in the table: automation, the Device panel and the manifest read them.
                Assert.That(Params.Table[P.EnvAmount].Name, Is.EqualTo("Env amount"));
                Assert.That(Params.Table[P.LfoRetrig].Name, Is.EqualTo("LFO retrig"));
                Assert.That(Params.Table[P.VowelMod].Name, Is.EqualTo("Vowel mod"));
            });
        }
    }
}
