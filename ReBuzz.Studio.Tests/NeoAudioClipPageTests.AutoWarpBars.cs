// Fork addition (neo-buzz, docs/specs/neo-audio.md, AW4c as built): auto-warp as a hybrid. Today's auto-warp finds the beats and puts the markers at once; the pretrained network's downbeats
// (here a fake one, made slow or fast by the test) then decide where bar 1 and the bar lines are, in the background, as one undo step of their own, that is not made when the markers were
// edited in the meantime. The UI thread never waits for the network.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using BuzzGUI.Interfaces;
using NUnit.Framework;
using ReBuzz.Core;
using ReBuzz.Core.Clips;
using ReBuzz.Core.Session;
using ReBuzz.SessionTests.AutoWarp;

namespace ReBuzz.Studio.Tests
{
    public partial class NeoAudioClipPageTests
    {
        /// <summary>A network that answers with downbeats on the beats of another bar phase than today's (<paramref name="offset"/> beats on), after <paramref name="gate"/> opens.</summary>
        sealed class FakeNetwork : IDisposable
        {
            readonly ManualResetEventSlim gate;
            readonly Func<AudioSource, DownbeatHint> was = BeatThis.HintOverride;
            public int Asked;
            public int Offset;
            public FakeNetwork(int offset, ManualResetEventSlim gate = null)
            {
                Offset = offset;
                this.gate = gate;
                BeatThis.HintOverride = src =>
                {
                    Interlocked.Increment(ref Asked);
                    gate?.Wait();
                    var today = AudioAnalysis.AutoWarp(src, 4);
                    int phase = (today.TodayPhase + Offset) % 4;
                    var s = today.TrackBeats.Where((_, i) => i % 4 == phase).ToArray();
                    return new DownbeatHint { Samples = s, Conf = s.Select(_ => 0.9).ToArray(), Bpm = today.Bpm };
                };
            }
            public void Dispose() => BeatThis.HintOverride = was;
        }

        /// <summary>Runs the UI's jobs until every bar-phase step is over (the worker thread's answer comes back as one).</summary>
        static void WaitBarPhase(int seconds = 120)
        {
            var until = DateTime.UtcNow.AddSeconds(seconds);
            while (Layout.BarPhasePending > 0)
            {
                Dispatcher.UIThread.RunJobs();
                if (DateTime.UtcNow > until) Assert.Fail("the bar-phase step did not finish");
                Thread.Sleep(2);
            }
            Settle();
        }

        static (double Sample, double Beat)[] Marks(IClip c) => Audio(c).Markers.ToArray();

        [AvaloniaTest]
        public void TheNetworkNeverBlocksTheUiOnATenMinuteFileAndTheBarLinesFollowWhenItIsDone()
        {
            using var off = new WarpModeScope(AutoWarpMode.Off);
            var line = WarpSignals.Make(WarpSignals.Tempo.Drift, WarpSignals.Style.Mix, 600, rate: 11025);
            var stereo = new float[line.Audio.Length * 2];
            for (int i = 0; i < line.Audio.Length; i++) stereo[2 * i] = stereo[2 * i + 1] = line.Audio[i];
            string file = Work("ten-minutes.wav");
            WriteWav(file, line.Rate, stereo);
            using var rig = new Rig(file);
            var clip = rig.SessionClip;
            using var gate = new ManualResetEventSlim(false);
            using var net = new FakeNetwork(2, gate);
            var sw = Stopwatch.StartNew();
            Layout.AutoWarp(clip, 0, out string error);
            sw.Stop();
            Assert.That(error, Is.Null);
            // Today's result is in at once; the network is still "running" (its gate is shut): the call returned without it.
            Assert.That(Layout.BarPhasePending, Is.EqualTo(1), "the network is asked in the background");
            var today = Marks(clip);
            Assert.That(today.Length, Is.GreaterThan(100), "a marker on the bars of ten minutes");
            // The UI thread is free while it runs: jobs run, and a whole second goes by without the step landing.
            var t0 = DateTime.UtcNow;
            while ((DateTime.UtcNow - t0).TotalSeconds < 1) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
            Assert.That(Layout.BarPhasePending, Is.EqualTo(1), "still waiting for the network");
            Assert.That(Marks(clip), Is.EqualTo(today), "the clip is as today's auto-warp made it");
            gate.Set();
            WaitBarPhase();
            var moved = Marks(clip);
            Assert.That(moved, Is.Not.EqualTo(today), "the bar lines moved");
            // The markers are one on every bar line and one more wherever a beat of a bar is more than 10 ms off the line of its bar (AudioAnalysis.Split). Another bar 1 puts other beats in each bar, so
            // the bar-line markers are the same count (one more or fewer at the ends) and only the extra ones, which depend on which beats share a bar, differ (340 and 350 on CI).
            int barsToday = today.Count(m => m.Beat % 4 == 0), barsMoved = moved.Count(m => m.Beat % 4 == 0);
            Assert.That(barsMoved, Is.EqualTo(barsToday).Within(1), "a marker on every bar line, as many as before");
            Assert.That(moved.Length - barsMoved, Is.LessThanOrEqualTo(3 * barsMoved), "and the extra ones inside a bar are at most one for every beat of it but the first");
            Assert.That(WarpMath.Validate(moved.ToList()), Is.Null, "markers that can be played");
            // One undo step: one undo is today's auto-warp, the next is before it.
            rig.Undo();
            Assert.That(Marks(clip), Is.EqualTo(today), "the bar-phase step is one undo step");
            rig.Undo();
            Assert.That(Marks(clip), Is.Empty, "and the next one is the auto-warp itself");
        }

        [AvaloniaTest]
        public void TheBarLinesFollowTheVoteAndOnlyThatChangesTheBeatsAreToday()
        {
            using var off = new WarpModeScope(AutoWarpMode.Off);
            using var rig = new Rig(WarpFile("bars-drift.wav", WarpSignals.Tempo.Drift, 48));
            var clip = rig.SessionClip;
            using var net = new FakeNetwork(1);
            Layout.AutoWarp(clip, 0, out _);
            var today = Marks(clip);
            var src = Layout.AudioSourceOf(clip)!;
            var todayResult = AudioAnalysis.AutoWarp(src, 4);
            WaitBarPhase();
            var after = Marks(clip);
            var voted = AudioAnalysis.AutoWarp(src, 4, 0, BeatThis.HintOverride!(src));
            Assert.That(voted.PhaseFromNetwork, Is.True);
            Assert.That(after, Is.EqualTo(voted.Markers.ToArray()), "what the same command would have made with the voted bar phase");
            Assert.That(after[0].Sample, Is.EqualTo(voted.FirstDownbeat), "bar 1 is the network's");
            Assert.That(after[0].Sample, Is.Not.EqualTo(today[0].Sample), "and not today's");
            Assert.That(Audio(clip).Bpm, Is.EqualTo(todayResult.Bpm), "the tempo is today's");
            Assert.That(todayResult.TrackBeats.Contains(after[0].Sample), Is.True, "bar 1 is one of today's beats");
        }

        [AvaloniaTest]
        public void MarkersEditedWhileTheNetworkRunsAreKeptAndNoStepIsMade()
        {
            using var off = new WarpModeScope(AutoWarpMode.Off);
            using var rig = new Rig(WarpFile("bars-edit.wav", WarpSignals.Tempo.Drift, 48));
            var clip = rig.SessionClip;
            using var gate = new ManualResetEventSlim(false);
            using var net = new FakeNetwork(2, gate);
            Layout.AutoWarp(clip, 0, out _);
            var today = Marks(clip);
            // The user moves a marker before the network is done.
            var edited = today.ToList();
            edited[3] = (edited[3].Sample + 100, edited[3].Beat);
            Assert.That(Layout.EditAudio(clip, new AudioClipEdit { Markers = edited }, null), Is.Null);
            string state = State("A", clip.Name);
            gate.Set();
            WaitBarPhase();
            Assert.That(Marks(clip), Is.EqualTo(edited.ToArray()), "the user's markers are what is there");
            Assert.That(State("A", clip.Name), Is.EqualTo(state));
            rig.Undo();
            Assert.That(Marks(clip), Is.EqualTo(today), "the last undo step is the user's edit: nothing was put on the stack after it");
        }

        [AvaloniaTest]
        public void NoNetworkAndANetworkThatFailsLeaveTodaysResultWithNoStep()
        {
            using var off = new WarpModeScope(AutoWarpMode.Off);
            using var rig = new Rig(WarpFile("bars-none.wav", WarpSignals.Tempo.Drift, 48));
            var clip = rig.SessionClip;
            Layout.AutoWarp(clip, 0, out _);
            Assert.That(Layout.BarPhasePending, Is.EqualTo(0), "no network file: nothing is asked");
            var today = Marks(clip);
            rig.Undo();
            Assert.That(Marks(clip), Is.Empty, "one undo takes the auto-warp back: no other step");
            rig.Redo();

            var was = BeatThis.HintOverride;
            BeatThis.HintOverride = _ => throw new InvalidOperationException("the network failed");
            try
            {
                Layout.AutoWarp(clip, 0, out string error);
                Assert.That(error, Is.Null);
                WaitBarPhase();
                Assert.That(Marks(clip), Is.EqualTo(today), "the same today's result");
            }
            finally { BeatThis.HintOverride = was; }
        }

        [AvaloniaTest]
        public void AutoWarpToGridUsesTheBarPhaseOfTheVote()
        {
            using var off = new WarpModeScope(AutoWarpMode.Off);
            using var rig = new Rig(WarpFile("bars-grid.wav", WarpSignals.Tempo.Drift, 48));
            var clip = rig.SessionClip;
            var src = Layout.AudioSourceOf(clip)!;
            Layout.AutoWarp(clip, 0, out _, toGrid: true);
            var today = Marks(clip);
            var todayMap = WarpMath.Effective(today.ToList(), src.Length, src.SampleRate, Audio(clip).Bpm);
            var todayResult = AudioAnalysis.AutoWarp(src, 4);
            rig.Undo();
            Assert.That(Marks(clip), Is.Empty);
            using var net = new FakeNetwork(3);
            Layout.AutoWarp(clip, 0, out _, toGrid: true);
            WaitBarPhase();
            var grid = Marks(clip);
            var map = WarpMath.Effective(grid.ToList(), src.Length, src.SampleRate, Audio(clip).Bpm);
            var voted = AudioAnalysis.AutoWarp(src, 4, 0, BeatThis.HintOverride!(src));
            Assert.That(voted.PhaseFromNetwork, Is.True);
            Assert.That(WarpMath.Validate(grid.ToList()), Is.Null);
            Assert.That(grid.Length, Is.GreaterThan(todayResult.Markers.Count), "the transients have markers too");
            // Beat 0 of the clip is the network's bar 1: within a few ms of the sample the hybrid's auto-warp put it at.
            Assert.That(WarpMath.SampleAt(map, 0), Is.EqualTo(voted.FirstDownbeat).Within(0.005 * src.SampleRate), "bar 1 is the network's");
            Assert.That(Math.Abs(WarpMath.SampleAt(map, 0) - WarpMath.SampleAt(todayMap, 0)), Is.GreaterThan(0.2 * src.SampleRate), "not today's");
            // The bar lines are today's beats, numbered from the other phase: bar k of the hybrid is a bar's length from bar k-1 as today's are.
            int shift = voted.Phase - todayResult.TodayPhase;
            for (int k = 1; k < 8; k++)
                Assert.That(WarpMath.SampleAt(map, 4 * k), Is.EqualTo(WarpMath.SampleAt(todayMap, 4 * k + shift)).Within(0.015 * src.SampleRate), $"bar {k + 1}");
            // One undo step for the bar lines, then the auto-warp to grid, as before.
            rig.Undo();
            Assert.That(Marks(clip).Length, Is.EqualTo(today.Length).Within(Math.Max(3, today.Length / 5)), "the auto-warp to grid itself");
        }

        [AvaloniaTest]
        public void AnImportedLongFileGetsTheNetworksBarLinesAfterwardsAsOneStep()
        {
            using var on = new WarpModeScope(AutoWarpMode.Beat);
            using var rig = new Rig();
            int track = Layout.FirstTrackOf(rig.A);
            using var net = new FakeNetwork(1);
            var clip = Layout.ImportAudio(track, 1, WarpFile("bars-import.wav", WarpSignals.Tempo.Drift, 48), out string error);
            Assert.That(clip, Is.Not.Null, error);
            var today = Marks(clip);
            Assert.That(today.Length, Is.GreaterThan(4), "today's markers are there as the import returns");
            WaitBarPhase();
            var after = Marks(clip);
            Assert.That(after, Is.Not.EqualTo(today), "bar 1 and the bar lines moved");
            var src = Layout.AudioSourceOf(clip)!;
            var voted = AudioAnalysis.AutoWarp(src, 4, 0, BeatThis.HintOverride!(src));
            Assert.That(after, Is.EqualTo(voted.Markers.ToArray()));
            rig.Undo();
            Assert.That(Marks(clip), Is.EqualTo(today), "one undo is today's import");
        }
    }
}
