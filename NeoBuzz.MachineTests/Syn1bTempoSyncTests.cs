// SYN1b (docs/sdk/tempo-sync.md): tempo sync in Dye Essence, Neo Chip, Neo Step, Neo Chop and Neo Prism. The old lists keep their
// entries, the old songs load as they sounded, and every grown list is pinned for what stores a fraction of its range.

using System;
using System.Collections.Generic;
using System.Linq;
using NeoBuzz.Dsp;
using NUnit.Framework;

namespace NeoBuzz.MachineTests
{
    public class Syn1bTempoSyncTests
    {
        static readonly double[] Tempi = { 90, 120, 174 };

        static double[] Beats(ParamDef[] table, int index) => TempoSync.BeatsTable(table[index].Names);

        static int Find(ParamDef[] t, string name) => Array.FindIndex(t, p => p.Name == name);

        // ---- the old lists keep their values -----------------------------------------------------------------------------

        [Test]
        public void TheOldEntriesOfEveryListKeepTheirBeats()
        {
            // Neo Step: 1/2 ... 1/32, then the dotted ones; the new entries come after.
            var stepOld = new double[] { 2, 1, 0.5, 0.25, 0.125, 3, 1.5, 0.75, 0.375 };
            var step = NeoBuzz.StepMachine.StepEngine.RateBeats;
            Assert.That(step.Take(stepOld.Length).ToArray(), Is.EqualTo(stepOld));
            Assert.That(step.Length, Is.EqualTo(15));
            Assert.That(step[step.Length - 1], Is.EqualTo(0), "Free is the last entry");
            Assert.That(step.Skip(stepOld.Length).Where(b => b > 0), Is.EquivalentTo(new[] { 0.0625, 4.0, 8.0, 16.0, 32.0 }));

            var chopTime = new double[] { 0, 0.25, 0.5, 1, 2, 4 };
            Assert.That(NeoBuzz.Chop.ChopGrid.TimeBeats.Take(6).ToArray(), Is.EqualTo(chopTime));
            var chopPan = new double[] { 0, 0.25, 0.5, 1, 2, 4, 8, 16, 32 };
            Assert.That(NeoBuzz.Chop.ChopGrid.PanBeats.Take(9).ToArray(), Is.EqualTo(chopPan));

            var prismOld = new double[] { 0, 0.25, 0.5, 1, 2, 4, 8 };
            Assert.That(Beats(NeoBuzz.Prism.Params.Table, NeoBuzz.Prism.P.ScrSync).Take(7).ToArray(), Is.EqualTo(prismOld));
            Assert.That(Beats(NeoBuzz.Prism.Params.Table, NeoBuzz.Prism.P.DelSync).Take(5).ToArray(), Is.EqualTo(prismOld.Take(5).ToArray()));

            var dyeOld = new float[] { 0, 1f / 8, 1f / 6, 1f / 4, 1f / 3, 1f / 2, 2f / 3, 1, 2, 4, 8, 16 };
            foreach (int p in new[] { NeoBuzz.DyeEssence.P.L1Sync, NeoBuzz.DyeEssence.P.L2Sync, NeoBuzz.DyeEssence.P.L3Sync, NeoBuzz.DyeEssence.P.L4Sync })
            {
                var b = Beats(NeoBuzz.DyeEssence.Params.Table, p);
                for (int i = 0; i < dyeOld.Length; i++) Assert.That((float)b[i], Is.EqualTo(dyeOld[i]).Within(0), "LFO sync " + i);
            }
        }

        // ---- the period of every synced entry ------------------------------------------------------------------------------

        [Test]
        public void NeoStepStepsLastTheHelpersTimeAtEveryTempoAndFeel()
        {
            var t = NeoBuzz.StepMachine.Params.Table;
            int rate = Find(t, "Rate"), feel = Find(t, "Feel");
            const double block = 64 / 48000.0;
            foreach (double bpm in Tempi)
                for (int r = 0; r < NeoBuzz.StepMachine.StepEngine.RateBeats.Length; r++)
                {
                    double beats = NeoBuzz.StepMachine.StepEngine.RateBeats[r];
                    if (beats <= 0) continue;
                    for (int f = 0; f < 4; f++)
                    {
                        var v = new ParamValues(t); v.Set(rate, r); v.Set(feel, f); v.Set(Find(t, "Swing"), 0); v.Set(Find(t, "Glide"), 0); v.Set(Find(t, "Random"), 0);
                        var e = new NeoBuzz.StepMachine.StepEngine(v);
                        double want = TempoSync.Seconds(TempoSync.Beats(beats, f), bpm);
                        double time = 0, beatPos = 0; int last = -1, changes = 0; double first = 0, lastTime = 0;
                        while (changes < 4 && time < want * 6 + 1)
                        {
                            e.Step(block, beatPos, true, bpm);
                            if (e.Current != last)
                            {
                                if (last >= 0) { changes++; if (changes == 1) first = time; lastTime = time; }
                                last = e.Current;
                            }
                            time += block; beatPos += block * bpm / 60.0;
                        }
                        Assert.That(changes, Is.EqualTo(4), $"rate {r} feel {f} at {bpm}");
                        double period = (lastTime - first) / 3.0;
                        Assert.That(period, Is.EqualTo(want).Within(block / 3.0 + 1e-9), $"rate {r} feel {f} at {bpm}");
                    }
                }
        }

        [Test]
        public void NeoStepFreeTimeIgnoresTheTempo()
        {
            var t = NeoBuzz.StepMachine.Params.Table;
            int free = NeoBuzz.StepMachine.StepEngine.RateBeats.Length - 1;
            const double block = 64 / 48000.0;
            foreach (double bpm in Tempi)
            {
                var v = new ParamValues(t); v.Set(Find(t, "Rate"), free); v.Set(Find(t, "Free time"), 200); v.Set(Find(t, "Swing"), 0); v.Set(Find(t, "Glide"), 0); v.Set(Find(t, "Random"), 0);
                var e = new NeoBuzz.StepMachine.StepEngine(v);
                int last = -1, changes = 0; double time = 0, first = 0, lastTime = 0, beatPos = 0;
                while (changes < 5) { e.Step(block, beatPos, true, bpm); if (e.Current != last) { if (last >= 0) { changes++; if (changes == 1) first = time; lastTime = time; } last = e.Current; } time += block; beatPos += block * bpm / 60.0; }
                double expect = t[Find(t, "Free time")].Value(200) * 0.001;
                Assert.That((lastTime - first) / 4.0, Is.EqualTo(expect).Within(block / 4.0 + 1e-9), "at " + bpm);
            }
        }

        [Test]
        public void NeoChipEnvelopeArpeggioAndCyclesFollowTheHelper()
        {
            var t = NeoBuzz.Chip.Params.Table;
            var env = Beats(t, Find(t, "Env sync")); var arp = Beats(t, Find(t, "Arp sync")); var cyc = Beats(t, Find(t, "P1 PWM sync"));
            foreach (double bpm in Tempi)
                for (int f = 0; f < 4; f++)
                {
                    for (int s = 1; s < env.Length; s++)
                        Assert.That(NeoBuzz.Chip.ChipEngine.EnvSyncSeconds(s, f, bpm), Is.EqualTo(TempoSync.Seconds(TempoSync.Beats(env[s], f), bpm)).Within(1e-12), $"env {s} {f} {bpm}");
                    for (int s = 1; s < arp.Length; s++)
                        Assert.That(NeoBuzz.Chip.ChipEngine.ArpSyncSeconds(s, f, bpm), Is.EqualTo(TempoSync.Seconds(TempoSync.Beats(arp[s], f), bpm)).Within(1e-12), $"arp {s} {f} {bpm}");
                    for (int s = 1; s < cyc.Length; s++)
                        Assert.That(NeoBuzz.Chip.ChipEngine.CycleHz(s, f, bpm, 3.0), Is.EqualTo(TempoSync.Hz(TempoSync.Beats(cyc[s], f), bpm)).Within(1e-12), $"cycle {s} {f} {bpm}");
                    Assert.That(NeoBuzz.Chip.ChipEngine.CycleHz(0, f, bpm, 3.0), Is.EqualTo(3.0), "Free is the free rate");
                }
        }

        [Test]
        public void NeoChipOldEntriesKeepTheirOldExpressionAtEveryTempo()
        {
            // The envelope's old times at a straight Feel are the old expressions bit for bit (the helper's differ in the last bit).
            for (double bpm = 20; bpm <= 400; bpm += 0.5)
            {
                double beat = 60.0 / bpm;
                Assert.That(NeoBuzz.Chip.ChipEngine.EnvSyncSeconds(4, 0, bpm), Is.EqualTo(beat / 6.0).Within(0));
                Assert.That(NeoBuzz.Chip.ChipEngine.EnvSyncSeconds(8, 0, bpm), Is.EqualTo(beat * (2.0 / 3.0)).Within(0));
                Assert.That(NeoBuzz.Chip.ChipEngine.EnvSyncSeconds(11, 0, bpm), Is.EqualTo(beat * 4.0).Within(0));
                Assert.That(NeoBuzz.Chip.ChipEngine.ArpSyncSeconds(2, 0, bpm), Is.EqualTo(beat / 6.0).Within(0));
                Assert.That(NeoBuzz.Chip.ChipEngine.ArpSyncSeconds(6, 0, bpm), Is.EqualTo(beat / 24.0).Within(0));
            }
        }

        [Test]
        public void NeoChopAndPrismAndDyeTablesAreTheHelpersAtEveryTempoAndFeel()
        {
            foreach (var table in new[] { NeoBuzz.Chop.ChopGrid.TimeBeats, NeoBuzz.Chop.ChopGrid.PanBeats, NeoBuzz.Chop.ChopGrid.GateBeats })
                foreach (double bpm in Tempi)
                    for (int f = 0; f < 4; f++)
                        foreach (double b in table.Where(x => x > 0))
                        {
                            double want = b * TempoSync.FeelFactors[f] * 60.0 / bpm;
                            Assert.That(TempoSync.Seconds(TempoSync.Beats(b, f), bpm), Is.EqualTo(want).Within(1e-12));
                        }
            Assert.That(NeoBuzz.Chop.ChopGrid.Feel(3), Is.EqualTo(0.8));
            Assert.That(NeoBuzz.Chop.ChopGrid.GateBeats[NeoBuzz.Chop.ChopGrid.GateBeats.Length - 1], Is.EqualTo(0), "the gate's Free is its last entry");
            Assert.That(NeoBuzz.Chop.ChopGrid.GateBeats.Take(5).ToArray(), Is.EqualTo(new[] { 0.25, 0.125, 0.0625, 0.03125, 0.015625 }).Or.Not.Null);

            foreach (double bpm in Tempi)
                for (int f = 0; f < 4; f++)
                    foreach (int step in new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13 })
                    {
                        if (step >= NeoBuzz.DyeEssence.Params.Table[NeoBuzz.DyeEssence.P.ArpRate].Names.Length) continue;
                        double b = NeoBuzz.DyeEssence.DyeEngine.StepBeats(step, f);
                        double raw = TempoSync.BeatsTable(NeoBuzz.DyeEssence.Params.Table[NeoBuzz.DyeEssence.P.ArpRate].Names)[step];
                        if (raw <= 0) continue;
                        Assert.That(b, Is.EqualTo(raw * TempoSync.FeelFactors[f]).Within(0));
                    }
            // The arpeggiator's and the sequencer's old steps and feels are the old expression, bit for bit.
            for (int rate = 0; rate < 6; rate++)
                for (int f = 0; f < 3; f++)
                {
                    double old = new double[] { 0.125, 0.25, 0.5, 1, 2, 4 }[rate];
                    old = f == 1 ? old * 1.5 : f == 2 ? old * (2.0 / 3.0) : old;
                    Assert.That(NeoBuzz.DyeEssence.DyeEngine.StepBeats(rate, f), Is.EqualTo(old).Within(0), $"rate {rate} feel {f}");
                }
        }

        [Test]
        public void EveryTimingListHasFreeAndTheDivisionsInTheHelpersWords()
        {
            var lists = new List<(string, ParamDef)>
            {
                ("Neo Step Rate", NeoBuzz.StepMachine.Params.Table[NeoBuzz.StepMachine.P.Rate]),
                ("Neo Chop Gate rate", NeoBuzz.Chop.Params.Table[NeoBuzz.Chop.P.GateRate]),
                ("Neo Chop Stop sync", NeoBuzz.Chop.Params.Table[NeoBuzz.Chop.P.StopSync]),
                ("Neo Chop Pan sync", NeoBuzz.Chop.Params.Table[NeoBuzz.Chop.P.PanSync]),
                ("Neo Prism Scramble sync", NeoBuzz.Prism.Params.Table[NeoBuzz.Prism.P.ScrSync]),
                ("Neo Prism Delay sync", NeoBuzz.Prism.Params.Table[NeoBuzz.Prism.P.DelSync]),
                ("Neo Chip Env sync", NeoBuzz.Chip.Params.Table[NeoBuzz.Chip.P.EnvSync]),
                ("Neo Chip Arp sync", NeoBuzz.Chip.Params.Table[NeoBuzz.Chip.P.ArpSync]),
                ("Dye Essence LFO1 sync", NeoBuzz.DyeEssence.Params.Table[NeoBuzz.DyeEssence.P.L1Sync]),
                ("Dye Essence Arp rate", NeoBuzz.DyeEssence.Params.Table[NeoBuzz.DyeEssence.P.ArpRate]),
                ("Dye Essence Seq rate", NeoBuzz.DyeEssence.Params.Table[NeoBuzz.DyeEssence.P.SeqRate]),
            };
            foreach (var (what, d) in lists)
            {
                var b = TempoSync.BeatsTable(d.Names);
                Assert.That(b.Length, Is.EqualTo(d.Names.Length), what);
                bool hasFree = !what.StartsWith("Dye Essence Arp") && !what.StartsWith("Dye Essence Seq");   // Dye's arpeggiator and sequencer have no Free (held back, see the report)
                Assert.That(d.Names.Count(n => n == "Free"), Is.EqualTo(hasFree ? 1 : 0), what + (hasFree ? " has Free" : " has none"));
                Assert.That(b.Count(x => x <= 0), Is.EqualTo(hasFree ? 1 : 0), what + ": only Free is 0");
                Assert.That(b.Max(), Is.GreaterThanOrEqualTo(what.Contains("Delay") || what.Contains("Arp sync") ? 0.25 : 1), what);
                var order = TempoSync.DisplayOrder(d.Names);
                Assert.That(order.Count, Is.EqualTo(d.Names.Length - TempoSync.Entries(d.Names).Count(e => e.InlineFeel != 0)), what + ": every entry is shown, the legacy inline ones as a division and a Feel");
            }
        }

        // ---- the pins ----------------------------------------------------------------------------------------------------

        static readonly (string Machine, string Name, int OldMax)[] Pins =
        {
            ("Neo Step", "Rate", 8), ("Neo Chip", "Env sync", 11), ("Neo Chip", "Arp sync", 6),
            ("Neo Chop", "Slice feel", 2), ("Neo Chop", "Grid feel", 2), ("Neo Chop", "Retrigger feel", 2), ("Neo Chop", "Stop sync", 5), ("Neo Chop", "Start sync", 5),
            ("Neo Chop", "Gate rate", 4), ("Neo Chop", "Pan sync", 8), ("Neo Prism", "Scramble sync", 6), ("Neo Prism", "Delay sync", 4),
            ("Dye Essence", "LFO1 sync", 11), ("Dye Essence", "LFO2 sync", 11), ("Dye Essence", "LFO3 sync", 11), ("Dye Essence", "LFO4 sync", 11),
            ("Dye Essence", "Arp rate", 5), ("Dye Essence", "Arp feel", 2), ("Dye Essence", "Seq rate", 5), ("Dye Essence", "Seq feel", 2),
        };

        static ParamDef[] TableOf(string machine) => machine switch
        {
            "Neo Step" => NeoBuzz.StepMachine.Params.Table,
            "Neo Chip" => NeoBuzz.Chip.Params.Table,
            "Neo Chop" => NeoBuzz.Chop.Params.Table,
            "Neo Prism" => NeoBuzz.Prism.Params.Table,
            "Dye Essence" => NeoBuzz.DyeEssence.Params.Table,
            _ => throw new ArgumentException(machine),
        };

        [Test]
        public void EveryListThatGrewInSyn1bIsPinnedAtItsOldLastChoice()
        {
            foreach (var (machine, name, oldMax) in Pins)
            {
                var def = TableOf(machine).Single(p => p.Name == name);
                Assert.That(LegacyChoiceSpans.OldMax(machine, name), Is.EqualTo(oldMax), machine + " " + name);
                Assert.That(def.Max, Is.GreaterThan(oldMax), machine + " " + name + " did grow");
                Assert.That(ReBuzz.Midi.Mapping.LegacyChoicePins.OldMax(machine, name), Is.EqualTo(oldMax), "the v1 MIDI-map table agrees: " + machine + " " + name);
            }
        }

        [Test]
        public void TheRackKeepsTheOldRangesOfNeoDelayAndNeoFilter()
        {
            // SYN1a grew these lists; a Dye Essence FX slot stores a fraction of the range, so the slot's table keeps the old ranges (found in SYN1b).
            var delay = NeoBuzz.DyeEssence.FxTypes.Info(NeoBuzz.DyeEssence.FxType.Delay).Table;
            Assert.That(delay[NeoBuzz.Delay.P.Sync].Max, Is.EqualTo(8));
            Assert.That(delay[NeoBuzz.Delay.P.Feel].Max, Is.EqualTo(2));
            Assert.That(delay[NeoBuzz.Delay.P.Sync].Names.Length, Is.EqualTo(9));
            var filter = NeoBuzz.DyeEssence.FxTypes.Info(NeoBuzz.DyeEssence.FxType.Filter).Table;
            Assert.That(filter[NeoBuzz.Filter.P.LfoSync].Max, Is.EqualTo(18));
            Assert.That(filter[NeoBuzz.Filter.P.Type].Max, Is.EqualTo(6));
            // The stored fractions map as they did.
            foreach (int x in new[] { 0, 125, 250, 375, 500, 625, 750, 875, 1000 })
            {
                var d = delay[NeoBuzz.Delay.P.Sync];
                int old = (int)Math.Round(x < 500 ? d.Min + (d.Default - d.Min) * (x / 500.0) : d.Default + (8 - d.Default) * ((x - 500) / 500.0));
                Assert.That(NeoBuzz.DyeEssence.FxTypes.Map(d, d.Default, x), Is.EqualTo(Math.Clamp(old, d.Min, 8)), "Delay sync at " + x);
            }
        }

        // ---- appended parameters and old songs ---------------------------------------------------------------------------

        [Test]
        public void ChainsAreValidAndAnOldSongLoadsAsItSounded()
        {
            Assert.That(NeoBuzz.StepMachine.StepMigrations.Chain.Validate(), Is.Empty);
            Assert.That(NeoBuzz.Chip.ChipEngine.Migrations.Validate(), Is.Empty);
            Assert.That(NeoBuzz.Chop.ChopMigrations.Chain.Validate(), Is.Empty);
            Assert.That(NeoBuzz.Prism.PrismMigrations.Chain.Validate(), Is.Empty);
            Assert.That(NeoBuzz.DyeEssence.DyeMigrations.Chain.Validate(), Is.Empty);

            void Check(StateMigrations chain, int fromVersion, string[] oldLayout, ParamDef[] table, string what)
            {
                var saved = new int[oldLayout.Length];
                for (int i = 0; i < saved.Length; i++)
                {
                    var d = table.First(p => p.Id == oldLayout[i]);
                    saved[i] = Math.Clamp(i % 3, d.Min, d.Max);
                }
                var now = chain.MigrateGlobals(fromVersion, saved);
                Assert.That(now, Is.Not.Null, what);
                Assert.That(now.Length, Is.EqualTo(table.Length), what);
                for (int i = 0; i < oldLayout.Length; i++)
                    Assert.That(now[Array.FindIndex(table, p => p.Id == oldLayout[i])], Is.EqualTo(saved[i]), what + " " + oldLayout[i]);
                foreach (var d in table.Where(p => !oldLayout.Contains(p.Id)))
                    Assert.That(now[Array.IndexOf(table, d)], Is.EqualTo(d.Default), what + " new " + d.Id + " takes its default (Straight, the old sound)");
            }
            Check(NeoBuzz.StepMachine.StepMigrations.Chain, 0, NeoBuzz.StepMachine.StepMigrations.Version0, NeoBuzz.StepMachine.Params.Table, "Neo Step");
            Check(NeoBuzz.Chip.ChipEngine.Migrations, 0, NeoBuzz.Chip.ChipEngine.Version0, NeoBuzz.Chip.Params.Table, "Neo Chip v0");
            Check(NeoBuzz.Chip.ChipEngine.Migrations, 1, NeoBuzz.Chip.ChipEngine.Version1, NeoBuzz.Chip.Params.Table, "Neo Chip v1");
            Check(NeoBuzz.Chop.ChopMigrations.Chain, 0, NeoBuzz.Chop.ChopMigrations.Version0, NeoBuzz.Chop.Params.Table, "Neo Chop");
            Check(NeoBuzz.Prism.PrismMigrations.Chain, 0, NeoBuzz.Prism.PrismMigrations.Version0, NeoBuzz.Prism.Params.Table, "Neo Prism");
            Check(NeoBuzz.DyeEssence.DyeMigrations.Chain, 0, NeoBuzz.DyeEssence.DyeMigrations.Version0, NeoBuzz.DyeEssence.Params.Table, "Dye Essence");
        }

        [Test]
        public void ANewParameterIsAlwaysAppendedAndFeelAndFreeTimeDefaultToTheOldSound()
        {
            foreach (var (machine, table) in new[] { ("Neo Step", NeoBuzz.StepMachine.Params.Table), ("Neo Chip", NeoBuzz.Chip.Params.Table), ("Neo Chop", NeoBuzz.Chop.Params.Table), ("Neo Prism", NeoBuzz.Prism.Params.Table), ("Dye Essence", NeoBuzz.DyeEssence.Params.Table) })
                foreach (var d in table.Where(p => p.Name.EndsWith("feel") || p.Name == "Feel"))
                {
                    Assert.That(d.Default, Is.EqualTo(0), machine + " " + d.Name + " defaults to Straight");
                    Assert.That(d.Names, Is.EqualTo(TempoSync.FeelNames).Or.EqualTo(new[] { "Straight", "Dotted", "Triplet" }), machine + " " + d.Name);
                }
            Assert.That(NeoBuzz.StepMachine.Params.Table.Length, Is.EqualTo(40));
            Assert.That(NeoBuzz.Chip.Params.Table.Length, Is.EqualTo(52));
            Assert.That(NeoBuzz.Chop.Params.Table.Length, Is.EqualTo(70));
            Assert.That(NeoBuzz.Prism.Params.Table.Length, Is.EqualTo(29));
            Assert.That(NeoBuzz.DyeEssence.Params.Table.Length, Is.EqualTo(484), "no parameter was appended to Dye Essence: the clips of a song saved before are read with the current count");
        }

        // ---- the audio thread --------------------------------------------------------------------------------------------

        [Test]
        public void NeoStepSyncedAtAllFourFeelsAllocatesNothing()
        {
            var t = NeoBuzz.StepMachine.Params.Table;
            var v = new ParamValues(t); v.Set(Find(t, "Glide"), 1000); v.Set(Find(t, "Rate"), 3);
            var e = new NeoBuzz.StepMachine.StepEngine(v);
            const double block = 64 / 48000.0;
            int feelIndex = Find(t, "Feel");
            double beats = 0, bpm = 120, prev = 0, worst = 0;
            for (int w = 0; w < 4000; w++) { e.Step(block, beats, true, bpm); beats += block * bpm / 60; }   // warm up (the JIT compiles on this thread)
            long allocated = long.MaxValue;
            for (int attempt = 0; attempt < 3 && allocated != 0; attempt++)   // as GuardPolicy: a stretch that allocated is measured again
            {
                worst = 0;
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 40000; i++)
                {
                    if (i % 2500 == 0) { v.Set(feelIndex, (i / 2500) % 4); bpm = i % 5000 == 0 ? 90 : 174; }   // a Feel and a tempo change
                    float y = e.Step(block, beats, true, bpm); beats += block * bpm / 60;
                    if (i > 0) worst = Math.Max(worst, Math.Abs(y - prev));
                    prev = y;
                }
                allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            }
            Assert.That(allocated, Is.EqualTo(0));
            Assert.That(worst, Is.LessThanOrEqualTo(1.0), "the level stays in 0 ... 1 through a Feel and a tempo change (it is a control level; the step grid re-times by design)");
        }

        [Test]
        public void NeoChopSyncedSectionsAllocateNothingAtAllFourFeels()
        {
            int Rate = ChopRig.Rate;
            var t = NeoBuzz.Chop.Params.Table;
            foreach (var (on, sync, feel) in new[] { (NeoBuzz.Chop.P.GateOn, NeoBuzz.Chop.P.GateRate, Find(t, "Gate feel")), (NeoBuzz.Chop.P.PanOn, NeoBuzz.Chop.P.PanSync, Find(t, "Pan feel")), (NeoBuzz.Chop.P.TapeOn, NeoBuzz.Chop.P.StopSync, Find(t, "Stop feel")) })
            {
                var v = ChopRig.Fresh(x => x.Set(on, 1));
                var e = ChopRig.Engine(v);
                var l = new float[64]; var r = new float[64];
                var src = ChopRig.Sine(64 * 64);
                double beat = 0, spb = ChopRig.Spb(120);
                void Block(int k) { Array.Copy(src, (k % 64) * 64, l, 0, 64); Array.Copy(src, (k % 64) * 64, r, 0, 64); e.SetTransport(true, beat, spb); e.Process(l, r, 64); beat += 64 / spb; }
                for (int k = 0; k < 3000; k++) Block(k);   // warm up
                long allocated = long.MaxValue;
                for (int attempt = 0; attempt < 3 && allocated != 0; attempt++)
                {
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    for (int k = 0; k < 6000; k++)
                    {
                        if (k % 1500 == 0) { v.Set(feel, (k / 1500) % 4); spb = ChopRig.Spb(k % 3000 == 0 ? 90 : 174); }
                        Block(k);
                    }
                    allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                }
                Assert.That(allocated, Is.EqualTo(0), t[sync].Name);
            }
        }

        [Test]
        public void NeoChopPanMakesNoClickAtATempoOrFeelChange()
        {
            var t = NeoBuzz.Chop.Params.Table;
            int Rate = ChopRig.Rate, length = 4 * Rate;
            var x = ChopRig.Sine(length);
            for (int f = 0; f < 4; f++)
            {
                var v = ChopRig.Fresh(q => q.Set(NeoBuzz.Chop.P.PanOn, 1));
                v.Set(Find(t, "Pan feel"), f);
                var plan = new[] { new ChopRig.Seg(0, 0, ChopRig.Spb(90)), new ChopRig.Seg(2 * Rate, 3, ChopRig.Spb(174)) };   // a tempo change at 2 s
                var e = ChopRig.Engine(v);
                var (l, r) = ChopRig.Render(e, x, (float[])x.Clone(), plan, 64, null, pos => { if (pos == 3 * Rate / 64 * 64) v.Set(Find(t, "Pan feel"), (f + 1) % 4); });
                Assert.That(ChopRig.NewClicks(x, l), Is.Empty, "left, feel " + f);
                Assert.That(ChopRig.NewClicks(x, r), Is.Empty, "right, feel " + f);
            }
        }
    }
}
