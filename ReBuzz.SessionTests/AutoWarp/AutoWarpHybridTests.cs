using ReBuzz.Core.Clips;

namespace ReBuzz.SessionTests.AutoWarp
{
    /// <summary>
    /// AW4c (docs/specs/neo-audio.md, AW4c as built): today's auto-warp finds the beats, the pretrained network's downbeats vote on where bar 1 and the bar lines are. The vote (what lands on
    /// the beats, the confidence, the strength), that beat times, tempo and the steady or loop choice stay today's bit for bit whatever the vote says, that a weak vote keeps today's bar 1,
    /// the fallbacks, and (where the weights are here) the real network.
    /// </summary>
    [TestFixture, NonParallelizable]
    public class AutoWarpHybridTests
    {
        IDisposable? noNetwork;
        Func<AudioSource, DownbeatHint>? hint;
        double minVote, minOctave;

        [SetUp]
        public void SetUp()
        {
            noNetwork = BeatThis.Scope(null);      // these tests inject the vote; the real network has its own tests below
            hint = BeatThis.HintOverride;
            minVote = AudioAnalysis.BarVoteMin;
            minOctave = AudioAnalysis.OctaveMin;
        }

        [TearDown]
        public void TearDown()
        {
            BeatThis.HintOverride = hint;
            AudioAnalysis.BarVoteMin = minVote;
            AudioAnalysis.OctaveMin = minOctave;
            noNetwork?.Dispose();
            noNetwork = null;
        }

        static AudioSource Source(WarpLine line) => new AudioSource(line.Audio, line.Audio, line.Rate);

        static DownbeatHint Hint(IEnumerable<double> samples, double conf = 0.9) { var s = samples.ToArray(); return new DownbeatHint { Samples = s, Conf = s.Select(_ => conf).ToArray(), Bpm = 120 }; }

        static double[] Grid(int n, double gap = 1000, double from = 0) => Enumerable.Range(0, n).Select(i => from + i * gap).ToArray();

        // ---- the vote ----

        [Test]
        public void TheVoteIsThePhaseOfTheDownbeatsThatLandOnTheBeats()
        {
            var beats = Grid(40);
            int phase = AudioAnalysis.VoteBarPhase(beats, 4, Hint(Grid(10, 4000, 2000 + 30)), out double strength, out int snapped);
            Assert.That(phase, Is.EqualTo(2), "beats 2, 6, 10... (30 samples late is well inside a quarter of a beat)");
            Assert.That(snapped, Is.EqualTo(10));
            Assert.That(strength, Is.EqualTo(1).Within(1e-9), "every downbeat landed and they all agree");
        }

        [Test]
        public void ADownbeatFartherThanAQuarterOfABeatFromEveryBeatIsDropped()
        {
            var beats = Grid(40);
            // Phase 1 at 400 samples (0.4 of a beat) off: dropped. Phase 3 at 240 off (0.24): votes.
            var h = new DownbeatHint { Samples = new[] { 1400.0, 5400, 9400, 3240, 7240 }, Conf = new[] { 0.9, 0.9, 0.9, 0.5, 0.5 } };
            int phase = AudioAnalysis.VoteBarPhase(beats, 4, h, out double strength, out int snapped);
            Assert.That(snapped, Is.EqualTo(2), "the two within a quarter of a beat");
            Assert.That(phase, Is.EqualTo(3));
            Assert.That(strength, Is.EqualTo((1.0) / (0.9 * 3 + 1.0)).Within(1e-9), "the lead over the second phase, as a share of every downbeat's confidence, the dropped ones included");
        }

        [Test]
        public void TwoDownbeatsOnOneBeatCountOnceAndTheVoteIsWeightedByConfidence()
        {
            var beats = Grid(40);
            // Two downbeats on beat 2 (conf 0.4 and 0.6: one vote of 0.6), one on beat 5 (conf 0.5): phase 2 has 0.6, phase 1 has 0.5.
            var h = new DownbeatHint { Samples = new[] { 2000.0, 2010, 5000 }, Conf = new[] { 0.4, 0.6, 0.5 } };
            int phase = AudioAnalysis.VoteBarPhase(beats, 4, h, out double strength, out int snapped);
            Assert.That(phase, Is.EqualTo(2));
            Assert.That(snapped, Is.EqualTo(2));
            Assert.That(strength, Is.EqualTo((0.6 - 0.5) / 1.5).Within(1e-9));
            // The same downbeats with the confidences the other way round vote for the other phase: it is the confidence that decides.
            var swapped = new DownbeatHint { Samples = new[] { 2000.0, 5000 }, Conf = new[] { 0.3, 0.8 } };
            Assert.That(AudioAnalysis.VoteBarPhase(beats, 4, swapped, out _, out _), Is.EqualTo(1));
        }

        [Test]
        public void ANetworkAtDoubleOrHalfTheTempoVotesWithTheDownbeatsThatLandOnTheBeats()
        {
            var beats = Grid(64);                                   // today's beats: 1000 apart
            // Double time: the network has a beat every 500 and a bar every 2000: its downbeats land on every second one of ours, 2000 apart, on the beats of phase 1 and 3 alternately.
            // Those on a beat vote; the ones between (at 500 off) are dropped.
            var twice = new List<double>();
            for (int b = 0; b < 30; b++) twice.Add(1000.0 + b * 2000 + (b % 2 == 0 ? 0 : 0));
            var h = Hint(twice);
            int phase = AudioAnalysis.VoteBarPhase(beats, 4, h, out double strength, out _);
            Assert.That(phase, Is.GreaterThanOrEqualTo(0));
            // Half time: its bars are 8 of our beats long, its downbeats land on every 8th beat: they vote for the phase of those beats.
            var half = Hint(Grid(7, 8000, 3000));
            Assert.That(AudioAnalysis.VoteBarPhase(beats, 4, half, out _, out _), Is.EqualTo(3));
            // At an offset of half a beat nothing lands: no vote at all.
            Assert.That(AudioAnalysis.VoteBarPhase(beats, 4, Hint(Grid(10, 4000, 500)), out double none, out int snapped), Is.EqualTo(-1));
            Assert.That(snapped, Is.EqualTo(0));
            Assert.That(none, Is.EqualTo(0));
        }

        [Test]
        public void ADisagreementOrATieIsAWeakVote()
        {
            var beats = Grid(40);
            // Half the downbeats on phase 0, half on phase 2: a tie, strength 0.
            var h = Hint(new[] { 0.0, 2000, 4000, 6000, 8000, 10000 });
            Assert.That(AudioAnalysis.VoteBarPhase(beats, 4, h, out double s, out _), Is.GreaterThanOrEqualTo(0));
            Assert.That(s, Is.EqualTo(0).Within(1e-12), "a tie is no strength");
            Assert.That(AudioAnalysis.VoteBarPhase(beats, 4, null, out _, out _), Is.EqualTo(-1), "no network, no vote");
            Assert.That(AudioAnalysis.VoteBarPhase(beats, 1, h, out _, out _), Is.EqualTo(-1), "a bar of one beat has no phase");
        }

        // ---- what the vote moves: bar 1 and the bar lines only ----

        /// <summary>A hint whose downbeats are the tracker's beats of this phase.</summary>
        static DownbeatHint HintForPhase(double[] trackBeats, int phase, int bpb = 4, double conf = 0.9, double shift = 0) =>
            Hint(trackBeats.Where((_, i) => i % bpb == phase).Select(v => v + shift), conf);

        /// <summary>The map the clip plays with: the markers, or a straight one from the tempo when there are none (as the layout makes it).</summary>
        static WarpMap MapOf(AutoWarpResult r, AudioSource s) =>
            r.Markers.Count >= 2 ? new WarpMap(r.Markers.Select(m => new WarpMarker(m.Sample, m.Beat))) : WarpMap.Straight(s.Length, s.Seconds * r.Bpm / 60);

        static bool SameBits(double[] a, double[] b) => a.Length == b.Length && a.Zip(b).All(p => BitConverter.DoubleToInt64Bits(p.First) == BitConverter.DoubleToInt64Bits(p.Second));

        [Test]
        public void ABarPhaseVotedForMovesBarOneAndNothingElse_AFileThatWanders()
        {
            var line = WarpSignals.Make(WarpSignals.Tempo.Drift, WarpSignals.Style.Drums, 48, seed: 1);
            var src = Source(line);
            var today = AudioAnalysis.AutoWarp(src, 4);
            Assert.That(today.Found && !today.Steady, "a drifting line gets a marker on every bar");
            for (int other = 0; other < 4; other++)
            {
                if (other == today.TodayPhase) continue;
                var r = AudioAnalysis.AutoWarp(src, 4, 0, HintForPhase(today.TrackBeats, other));
                Assert.That(r.Found && r.PhaseFromNetwork, Is.True, $"phase {other}");
                Assert.That(r.Phase, Is.EqualTo(other));
                Assert.That(r.TodayPhase, Is.EqualTo(today.TodayPhase));
                Assert.That(SameBits(r.TrackBeats, today.TrackBeats), "the tracker's beat times are today's, bit for bit");
                Assert.That(r.Bpm, Is.EqualTo(today.Bpm), "the tempo is today's");
                Assert.That(r.Steady, Is.EqualTo(today.Steady));
                // Bar 1 is the first beat of the voted phase; the markers are on the bar lines of that phase.
                int first = Enumerable.Range(0, today.TrackBeats.Length).First(i => i % 4 == other && today.TrackBeats[i] >= -0.02 * line.Rate);
                Assert.That(r.Beats[0], Is.EqualTo(today.TrackBeats[first]));
                Assert.That(r.Markers[0], Is.EqualTo((today.TrackBeats[first], 0.0)));
                var bars = r.Markers.Where(m => m.Beat % 4 == 0).ToList();
                Assert.That(bars.Count, Is.GreaterThan(5), "a marker on every bar line");
                foreach (var (sample, beat) in bars)
                    Assert.That(today.TrackBeats.Any(v => v == sample), "on a beat of the tracker");
            }
        }

        [Test]
        public void ABarPhaseVotedForMovesBarOneAndNothingElse_ASteadyFile()
        {
            var line = WarpSignals.Make(WarpSignals.Tempo.Steady, WarpSignals.Style.Drums, 41, seed: 2);
            var src = Source(line);
            var today = AudioAnalysis.AutoWarp(src, 4);
            Assert.That(today.Found && today.Steady && !today.Loop, "a steady line that is not a whole number of bars: one tempo and its first downbeat");
            for (int other = 0; other < 4; other++)
            {
                if (other == today.TodayPhase) continue;
                var r = AudioAnalysis.AutoWarp(src, 4, 0, HintForPhase(today.TrackBeats, other));
                Assert.That(r.PhaseFromNetwork, Is.True);
                Assert.That(SameBits(r.TrackBeats, today.TrackBeats));
                Assert.That(r.Bpm, Is.EqualTo(today.Bpm), "the tempo, bit for bit");
                Assert.That(r.Steady, Is.True);
                // Today's line, numbered from another beat: every beat of the one is a beat of the other.
                int shift = other - today.TodayPhase;
                var a = MapOf(today, src);
                var b = MapOf(r, src);
                for (int k = -2; k < 40; k++)
                    Assert.That(b.SampleAt(k), Is.EqualTo(a.SampleAt(k + shift)).Within(1e-6), $"beat {k} of the voted grid is beat {k + shift} of today's");
                Assert.That(r.Markers.Count, Is.EqualTo(2));
                Assert.That(r.Markers[0].Beat, Is.EqualTo(0));
            }
        }

        [Test]
        public void AWeakVoteKeepsTodaysBarOneAndAStrongOneMovesIt()
        {
            var line = WarpSignals.Make(WarpSignals.Tempo.Drift, WarpSignals.Style.Drums, 48, seed: 1);
            var src = Source(line);
            var today = AudioAnalysis.AutoWarp(src, 4);
            int other = (today.TodayPhase + 2) % 4;
            // Eight of the ten network downbeats say "other", two say today's phase: a lead of 6 of the 10.
            var beats = today.TrackBeats;
            var mixed = HintForPhase(beats, other).Samples.Take(8).Concat(HintForPhase(beats, today.TodayPhase).Samples.Take(2)).OrderBy(v => v).ToArray();
            var h = Hint(mixed);
            AudioAnalysis.BarVoteMin = 0.5;
            var strong = AudioAnalysis.AutoWarp(src, 4, 0, h);
            Assert.That(strong.VoteStrength, Is.EqualTo(0.6).Within(1e-9));
            Assert.That(strong.PhaseFromNetwork, Is.True, "0.6 is over the minimum of 0.5");
            AudioAnalysis.BarVoteMin = 0.7;
            var weak = AudioAnalysis.AutoWarp(src, 4, 0, h);
            Assert.That(weak.VoteStrength, Is.EqualTo(0.6).Within(1e-9));
            Assert.That(weak.PhaseFromNetwork, Is.False, "0.6 is under 0.7: today's bar 1 stays");
            Assert.That(weak.Phase, Is.EqualTo(today.TodayPhase));
            Assert.That(weak.Markers.SequenceEqual(today.Markers), "and so do today's markers, exactly");
        }

        [Test]
        public void ALoopOfWholeBarsKeepsItsStartAsBarOne()
        {
            var line = WarpSignals.Make(WarpSignals.Tempo.Steady, WarpSignals.Style.Drums, 32, seed: 4);       // 16 bars at 120 BPM: a loop
            var src = Source(line);
            var today = AudioAnalysis.AutoWarp(src, 4);
            Assert.That(today.Loop, Is.True);
            var r = AudioAnalysis.AutoWarp(src, 4, 0, HintForPhase(today.TrackBeats, (today.TodayPhase + 1) % 4));
            Assert.That(r.Loop && !r.PhaseFromNetwork, "the start of a loop is its bar 1");
            Assert.That(r.Markers, Is.Empty);
            Assert.That(r.Bpm, Is.EqualTo(today.Bpm));
        }

        // ---- AW4d: the metrical level ----

        /// <summary>A network that hears the given beats (a confidence in each) and downbeats on today's beats of a phase of the new level.</summary>
        static DownbeatHint NetworkWith(double[] netBeats, int downPhase, int bpb = 4, double conf = 0.9)
        {
            var downs = netBeats.Where((_, i) => i % bpb == downPhase).ToArray();
            return new DownbeatHint { Beats = netBeats, BeatConf = netBeats.Select(_ => conf).ToArray(), Samples = downs, Conf = downs.Select(_ => conf).ToArray(), Bpm = 120 };
        }

        static double[] Between(double[] b) => Enumerable.Range(0, 2 * b.Length - 1).Select(i => i % 2 == 0 ? b[i / 2] : 0.5 * (b[i / 2] + b[i / 2 + 1])).ToArray();

        [Test]
        public void ANetworkAtDoubleTimeThatIsSureGivesADoubleLevelOfTodaysBeatsWithOneBetweenEachTwo()
        {
            var line = WarpSignals.Make(WarpSignals.Tempo.Drift, WarpSignals.Style.Drums, 48, seed: 1);
            var src = Source(line);
            var today = AudioAnalysis.AutoWarp(src, 4);
            var twice = Between(today.TrackBeats);
            AudioAnalysis.OctaveMin = 0.9;
            var r = AudioAnalysis.AutoWarp(src, 4, 0, NetworkWith(twice.Select(v => v + 5).ToArray(), 1));     // 5 samples off: well inside a quarter of a beat
            Assert.That(r.OctaveKind, Is.EqualTo(1));
            Assert.That(r.OctaveAgree, Is.GreaterThan(0.99));
            Assert.That(SameBits(r.TrackBeats, twice), "today's beats, with their midpoints");
            Assert.That(r.Bpm, Is.EqualTo(2 * today.Bpm).Within(0.02 * today.Bpm), "the tempo follows the level");
            Assert.That(r.Phase, Is.EqualTo(1), "bar 1 on the network's downbeats of the doubled beats");
            Assert.That(r.Markers.Count, Is.GreaterThan(today.Markers.Count), "markers on the bars of the new level, twice as many");
        }

        [Test]
        public void ANetworkAtHalfTimeKeepsEverySecondBeatOfTodaysTheOnesItsBeatsSitOn()
        {
            var line = WarpSignals.Make(WarpSignals.Tempo.Drift, WarpSignals.Style.Drums, 48, seed: 1);
            var src = Source(line);
            var today = AudioAnalysis.AutoWarp(src, 4);
            for (int off = 0; off < 2; off++)
            {
                var kept = today.TrackBeats.Where((_, i) => i % 2 == off).ToArray();
                var r = AudioAnalysis.AutoWarp(src, 4, 0, NetworkWith(kept, 0));
                Assert.That(r.OctaveKind, Is.EqualTo(-1), $"offset {off}");
                Assert.That(SameBits(r.TrackBeats, kept), "every second beat of today's, the ones the network's beats sit on");
                Assert.That(r.Bpm, Is.EqualTo(today.Bpm / 2).Within(0.02 * today.Bpm));
            }
        }

        [Test]
        public void ANetworkThatIsNotSureOrNotAtDoubleOrHalfLeavesTheLevelAsAW4cHasIt()
        {
            var line = WarpSignals.Make(WarpSignals.Tempo.Drift, WarpSignals.Style.Drums, 48, seed: 1);
            var src = Source(line);
            var today = AudioAnalysis.AutoWarp(src, 4);
            var h4c = HintForPhase(today.TrackBeats, (today.TodayPhase + 1) % 4);
            var as4c = AudioAnalysis.AutoWarp(src, 4, 0, h4c);
            // Half a gap off the new level's beats: nothing lands, not sure.
            var twice = Between(today.TrackBeats);
            var off = NetworkWith(twice.Select((v, i) => v + 0.5 * (i + 1 < twice.Length ? twice[i + 1] - twice[i] : 0)).ToArray(), 0);
            var r = AudioAnalysis.AutoWarp(src, 4, 0, off);
            Assert.That(r.OctaveKind, Is.EqualTo(0));
            Assert.That(r.OctaveAgree, Is.LessThan(0.5));
            // A period of 1.5x today's is not a level to take.
            var threeHalves = Enumerable.Range(0, today.TrackBeats.Length * 2 / 3).Select(i => today.TrackBeats[0] + i * 1.5 * (today.TrackBeats[1] - today.TrackBeats[0])).ToArray();
            var r15 = AudioAnalysis.AutoWarp(src, 4, 0, NetworkWith(threeHalves, 0));
            Assert.That(r15.OctaveKind, Is.EqualTo(0));
            Assert.That(r15.OctaveAgree, Is.EqualTo(-1), "not tested");
            // A hint with downbeats only, or the minimum raised above 1: the same as AW4c, bit for bit.
            Assert.That(AudioAnalysis.AutoWarp(src, 4, 0, h4c).Markers.SequenceEqual(as4c.Markers));
            AudioAnalysis.OctaveMin = 2;
            var never = AudioAnalysis.AutoWarp(src, 4, 0, NetworkWith(twice, 0));
            Assert.That(never.OctaveKind, Is.EqualTo(0));
            Assert.That(SameBits(never.TrackBeats, today.TrackBeats), "the minimum above 1 never changes the level");
            Assert.That(never.Bpm, Is.EqualTo(today.Bpm));
        }

        [Test]
        public void AfterTheLevelChangesTheBarLinesFollowTheNetworksDownbeatsOfThatLevel()
        {
            var line = WarpSignals.Make(WarpSignals.Tempo.Steady, WarpSignals.Style.Drums, 41, seed: 2);
            var src = Source(line);
            var today = AudioAnalysis.AutoWarp(src, 4);
            var twice = Between(today.TrackBeats);
            AudioAnalysis.BarVoteMin = 0;
            AudioAnalysis.OctaveMin = 0.9;
            for (int p = 0; p < 4; p++)
            {
                var r = AudioAnalysis.AutoWarp(src, 4, 0, NetworkWith(twice, p));
                Assert.That(r.OctaveKind, Is.EqualTo(1));
                Assert.That(r.Phase, Is.EqualTo(p), "bar 1 is the network's, on the doubled beats");
            }
        }

        // ---- fallbacks ----

        [Test]
        public void WithoutTheNetworkTheHybridIsTodaysAutoWarp()
        {
            var line = WarpSignals.Make(WarpSignals.Tempo.Drift, WarpSignals.Style.Mix, 48, seed: 3);
            var a = AudioAnalysis.AutoWarp(Source(line), 4);
            BeatThis.HintOverride = null;
            var b = AudioAnalysis.AutoWarpHybrid(Source(line), 4);                  // no file: BeatThis.Current is null in this scope
            Assert.That(b.Markers.SequenceEqual(a.Markers) && b.Bpm == a.Bpm && b.Steady == a.Steady && b.Phase == a.Phase && !b.PhaseFromNetwork && b.VoteStrength == -1);
            Assert.That(AudioAnalysis.CanVoteOnBars, Is.False);
        }

        [Test]
        public void ANetworkThatFailsOrFindsNoDownbeatsLeavesTodaysResult()
        {
            var line = WarpSignals.Make(WarpSignals.Tempo.Drift, WarpSignals.Style.Mix, 48, seed: 3);
            var a = AudioAnalysis.AutoWarp(Source(line), 4);
            BeatThis.HintOverride = _ => throw new InvalidOperationException("the network failed");
            var b = AudioAnalysis.AutoWarpHybrid(Source(line), 4);
            Assert.That(b.Markers.SequenceEqual(a.Markers) && b.Bpm == a.Bpm && !b.PhaseFromNetwork);
            BeatThis.HintOverride = _ => null;
            Assert.That(AudioAnalysis.AutoWarpHybrid(Source(line), 4).Markers.SequenceEqual(a.Markers));
            BeatThis.HintOverride = _ => new DownbeatHint();
            Assert.That(AudioAnalysis.AutoWarpHybrid(Source(line), 4).Markers.SequenceEqual(a.Markers));
        }

        [Test]
        public void TheSourceSettingKeepsTheNetworkOutOfTheVote()
        {
            var line = WarpSignals.Make(WarpSignals.Tempo.Drift, WarpSignals.Style.Drums, 48, seed: 1);
            var src = Source(line);
            var today = AudioAnalysis.AutoWarp(src, 4);
            BeatThis.HintOverride = _ => HintForPhase(today.TrackBeats, (today.TodayPhase + 1) % 4);
            Assert.That(AudioAnalysis.AutoWarpHybrid(Source(line), 4).PhaseFromNetwork, Is.True);
            var old = AutoWarpPolicy.Source;
            try
            {
                AutoWarpPolicy.Source = BeatSource.Aw2;
                Assert.That(AudioAnalysis.AutoWarpHybrid(Source(line), 4).PhaseFromNetwork, Is.False, "Aw2: today's auto-warp only");
                Assert.That(AudioAnalysis.CanVoteOnBars, Is.False);
            }
            finally { AutoWarpPolicy.Source = old; }
        }

        [Test]
        public void TheTrackersBeatsDoNotDependOnTheNetworkBeingHere()
        {
            // AutoWarpTests turn the network off for AW1 and AW2; with it on (here: whatever file is installed) the tracker's beats must be the same bits.
            var net = BeatThis.Found();
            if (net == null) Assert.Ignore("the beat network's file is not here");
            foreach (var kind in new[] { WarpSignals.Tempo.Steady, WarpSignals.Tempo.Drift, WarpSignals.Tempo.Ritardando })
            {
                var line = WarpSignals.Make(kind, WarpSignals.Style.Mix, 48, seed: 5);
                BeatTrack off, on;
                using (BeatThis.Scope(null)) off = BeatTracker.Of(Source(line));
                using (BeatThis.Scope(net)) on = BeatTracker.Of(Source(line));
                Assert.That(on.Source, Is.Not.EqualTo("beatthis"), kind.ToString());
                Assert.That(SameBits(on.Beats, off.Beats), kind.ToString());
            }
        }

        // ---- with the weights ----

        [Test]
        public void TheRealNetworkChangesNoBeatTimeTempoOrSteadiness()
        {
            var net = BeatThis.Found();
            if (net == null) Assert.Ignore("the beat network's file is not here (tools/autowarp/beat_this_model.py fetch OUT, then NEO_BEAT_THIS_MODEL=OUT/beat_this_small.onnx)");
            foreach (var (kind, style, seed) in new[] { (WarpSignals.Tempo.Drift, WarpSignals.Style.Mix, 1), (WarpSignals.Tempo.Step, WarpSignals.Style.Drums, 2), (WarpSignals.Tempo.Steady, WarpSignals.Style.Mix, 3), (WarpSignals.Tempo.Ritardando, WarpSignals.Style.Drums, 4) })
            {
                var line = WarpSignals.Make(kind, style, 60, seed: seed);
                var today = AudioAnalysis.AutoWarp(Source(line), 4);
                AutoWarpResult hy;
                AudioAnalysis.BarVoteMin = 0;
                using (BeatThis.Scope(net)) hy = AudioAnalysis.AutoWarpHybrid(Source(line), 4);
                Assert.That(hy.VoteStrength, Is.GreaterThanOrEqualTo(0), $"{kind} {style}: the network voted");
                Assert.That(SameBits(hy.TrackBeats, today.TrackBeats), $"{kind} {style}: beat times");
                Assert.That(hy.Bpm, Is.EqualTo(today.Bpm), $"{kind} {style}: tempo");
                Assert.That(hy.Steady, Is.EqualTo(today.Steady));
                Assert.That(hy.Loop, Is.EqualTo(today.Loop));
                Assert.That(hy.Source, Is.Not.EqualTo("beatthis"));
            }
        }
    }
}
