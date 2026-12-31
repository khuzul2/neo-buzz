// AUD3-01 (#347): engine core, real-time audio loop, disk streaming autosave recovery, UTF-8 snapshots,
// secondary/mono output scaling, burst protection DSP, and core hygiene gates.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using Buzz.MachineInterface;
using BuzzGUI.Common;
using BuzzGUI.Common.Settings;
using BuzzGUI.Interfaces;
using libsndfile;
using NeoBuzz.TestSupport;
using NUnit.Framework;
using ReBuzz.Audio;
using ReBuzz.Audio.BurstProtection;
using ReBuzz.Audio.Engine;
using ReBuzz.Core;
using ReBuzz.Core.AudioLibrary;
using ReBuzz.Core.SongHistory;
using ReBuzz.FileOps;
using ReBuzz.FileOps.Nbl;
using ReBuzz.ManagedMachine;
using ReBuzz.Studio.Shell;

namespace ReBuzz.Studio.Tests
{
    public class Aud3EnginePersistenceTests
    {
        static string WorkDir(string name)
        {
            string dir = TestTemp.Path($"aud3-347-{Environment.ProcessId}-{name}-{Guid.NewGuid().ToString("N")[..6]}");
            Directory.CreateDirectory(dir);
            return dir;
        }

        static bool WaitFor(Func<bool> predicate, int timeoutMs = 60_000)
        {
            var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < until)
            {
                if (predicate()) return true;
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(10);
            }
            return predicate();
        }

        // ------------------------------------------------------------------ 1. WaveLayerCore

        [Test]
        public void WaveLayerCoreClampsFloatWritesReadsInt24FinalSampleAndDisposesMappedViews()
        {
            var wave = new WaveCore(null);
            foreach (var format in new[] { WaveFormat.Int16, WaveFormat.Int24, WaveFormat.Int32 })
            {
                foreach (bool stereo in new[] { false, true })
                {
                    foreach (int sampleCount in new[] { 1, 3, 5, 8 })
                    {
                        int size16 = WavetableCore.Size16Bit(sampleCount, format);
                        var layer = new WaveLayerCore(wave, "", format, 48, stereo, size16);
                        try
                        {
                            Assert.That(layer.SampleCount, Is.EqualTo(sampleCount), $"{format} stereo={stereo} n={sampleCount}");

                            var src = new float[sampleCount];
                            for (int i = 0; i < sampleCount; i++)
                            {
                                src[i] = (i % 5) switch
                                {
                                    0 => 1.0f,
                                    1 => 1.2f,
                                    2 => -1.0f,
                                    3 => -1.2f,
                                    _ => float.NaN,
                                };
                            }

                            int chCount = stereo ? 2 : 1;
                            for (int ch = 0; ch < chCount; ch++)
                                layer.SetDataAsFloat(src, 0, 1, ch, 0, sampleCount);

                            for (int ch = 0; ch < chCount; ch++)
                            {
                                var dst = new float[sampleCount];
                                layer.GetDataAsFloat(dst, 0, 1, ch, 0, sampleCount);
                                for (int i = 0; i < sampleCount; i++)
                                {
                                    switch (i % 5)
                                    {
                                        case 0:
                                        case 1:
                                            Assert.That(dst[i], Is.GreaterThan(0.9999f).And.LessThanOrEqualTo(1.0f),
                                                $"{format} ch={ch} idx={i}: +1.0f/+1.2f must clamp positive, never wrap negative");
                                            break;
                                        case 2:
                                        case 3:
                                            Assert.That(dst[i], Is.EqualTo(-1.0f).Within(1e-4f), $"{format} ch={ch} idx={i}");
                                            break;
                                        default:
                                            Assert.That(dst[i], Is.EqualTo(0f), $"{format} ch={ch} idx={i}: NaN scrubs to 0");
                                            break;
                                    }
                                }

                                // Read ONLY the final sample right at bufferSize boundary (verifies 3-byte final Int24 read).
                                var finalOnly = new float[] { -99f };
                                layer.GetDataAsFloat(finalOnly, 0, 1, ch, sampleCount - 1, 1);
                                Assert.That(finalOnly[0], Is.EqualTo(dst[sampleCount - 1]).Within(1e-6f));

                                // One sample past the end must return 0f without OOB read.
                                var pastEnd = new float[] { 42f };
                                layer.GetDataAsFloat(pastEnd, 0, 1, ch, sampleCount, 1);
                                Assert.That(pastEnd[0], Is.EqualTo(0f));
                            }

                            var raw = layer.GetRawByteData();
                            Assert.Throws<ArgumentOutOfRangeException>(() => layer.SetRawByteData(new byte[raw.Length + 1]));
                        }
                        finally
                        {
                            layer.Release();
                        }
                    }
                }
            }

            // Repeated CreateBuffer / Release cycles must release pointer and dispose MemoryMappedViewAccessor every cycle.
            var cycled = new WaveLayerCore(wave, "", WaveFormat.Int24, 48, true, WavetableCore.Size16Bit(64, WaveFormat.Int24));
            for (int c = 0; c < 100; c++)
            {
                Assert.That(cycled.HasMappedView, Is.True);
                Assert.That(cycled.IsReleased, Is.False);
                cycled.Release();
                Assert.That(cycled.HasMappedView, Is.False);
                Assert.That(cycled.IsReleased, Is.True);
                cycled.CreateBuffer();
            }
            cycled.Release();
            Assert.That(cycled.HasMappedView, Is.False);
        }

        // ------------------------------------------------------------------ 2. WorkManager SubTick

        [AvaloniaTest]
        public void WorkManagerMidSubTickTempoIncreaseNeitherHangsNorEmitsUnscaledSamplesAndResetsSubTickAtTickEnd()
        {
            using var untitled = SnapshotTests.Untitled(out _);
            using var rig = SnapshotTests.Song("Lead");
            var core = rig.Core;
            bool wasSubTick = core.EngineSettings.SubTickTiming;
            using var cleanup = Studio.AfterTest(() =>
            {
                core.Playing = false;
                core.EngineSettings.SubTickTiming = wasSubTick;
                core.UpdateMasterInfo();
                Dispatcher.UIThread.RunJobs();
            });

            core.EngineSettings.SubTickTiming = true;
            using var work = new WorkManager(core, new WorkThreadEngine(1), 0, core.EngineSettings);
            var buffer = new float[512];

            core.Playing = true;
            core.SongCore.PlayPosition = 0;
            ReBuzzCore.masterInfo.PosInTick = 0;
            ReBuzzCore.subTickInfo.PosInSubTick = 0;

            lock (ReBuzzCore.AudioLock)
            {
                // Render one normal block so Lead voices are actively sounding at Buzz scale internally.
                Assert.That(work.MainAudioFillBuffer(buffer, 0, 512), Is.EqualTo(512));

                // Case A: Mid-buffer subtick shortening where PosInSubTick exceeds SamplesPerSubTick after rendering part of a buffer.
                // Place PosInTick near the start of a tick, render 64 frames into the first subtick, then simulate BPM/TPB increase
                // having shrunk SamplesPerSubTick below PosInSubTick (previously returned 0 mid-buffer before scaling by 1/32768f!).
                ReBuzzCore.masterInfo.SamplesPerTick = 2000;
                ReBuzzCore.masterInfo.PosInTick = 100;
                ReBuzzCore.subTickInfo.SamplesPerSubTick = 40;
                ReBuzzCore.subTickInfo.PosInSubTick = 95; // > SamplesPerSubTick -> framesToProcess < 0

                Array.Clear(buffer, 0, buffer.Length);
                int gotA = work.MainAudioFillBuffer(buffer, 0, 512);
                Assert.That(gotA, Is.EqualTo(512), "must recover and complete the full buffer");
                Assert.That(buffer.All(x => float.IsFinite(x) && MathF.Abs(x) <= 1.5f), Is.True,
                    "no unscaled ±32768 samples may leak when PosInSubTick > SamplesPerSubTick");

                // Case B: PosInSubTick == SamplesPerSubTick (framesToProcess == 0) and SamplesPerSubTick == 0 must not spin.
                ReBuzzCore.masterInfo.SamplesPerTick = 2000;
                ReBuzzCore.masterInfo.PosInTick = 100;
                ReBuzzCore.subTickInfo.SamplesPerSubTick = 80;
                ReBuzzCore.subTickInfo.PosInSubTick = 80;
                int gotB = work.MainAudioFillBuffer(buffer, 0, 512);
                Assert.That(gotB, Is.EqualTo(512));
                Assert.That(buffer.All(x => float.IsFinite(x) && MathF.Abs(x) <= 1.5f), Is.True);

                // Case C: Tick boundary resets PosInSubTick and SubTickReminderCounter to 0 (phase-aligned downbeat).
                ReBuzzCore.masterInfo.SamplesPerTick = 500;
                ReBuzzCore.masterInfo.PosInTick = 490; // 10 frames until EndTick
                ReBuzzCore.subTickInfo.SamplesPerSubTick = 260;
                ReBuzzCore.subTickInfo.PosInSubTick = 123;
                ReBuzzCore.subTickInfo.SubTickReminderCounter = 3;
                // Ask for exactly 20 floats = 10 stereo frames so the block ends right at EndTick.
                int gotC = work.MainAudioFillBuffer(buffer, 0, 20);
                Assert.That(gotC, Is.EqualTo(20));
                Assert.That(ReBuzzCore.masterInfo.PosInTick, Is.EqualTo(0));
                Assert.That(ReBuzzCore.subTickInfo.PosInSubTick, Is.EqualTo(0), "PosInSubTick resets at tick boundary");
                Assert.That(ReBuzzCore.subTickInfo.CurrentSubTick, Is.EqualTo(0));
                Assert.That(ReBuzzCore.subTickInfo.SubTickReminderCounter, Is.EqualTo(0));
            }
        }

        // ------------------------------------------------------------------ 3. SongAutosave.Recover + Streamed Audio

        [AvaloniaTest]
        public void SongAutosaveRecoverPreservesStreamedAudioBitExactAfterCacheEvictionAndSave()
        {
            string dir = WorkDir("autosave-stream");
            string cacheDir = Path.Combine(dir, "cache");
            string autosaveDir = Path.Combine(dir, "autosave");
            Directory.CreateDirectory(cacheDir);
            Directory.CreateDirectory(autosaveDir);

            string oldCache = AudioCache.DataFolder;
            long oldThreshold = StreamingPolicy.ThresholdBytes;
            bool oldEnabled = StreamingPolicy.Enabled;
            string oldAutosave = SongAutosave.Folder;

            AudioCache.DataFolder = cacheDir;
            StreamingPolicy.ThresholdBytes = 1024 * 1024;
            StreamingPolicy.Enabled = true;
            SongAutosave.Folder = autosaveDir;

            using var untitled = SnapshotTests.Untitled(out _);
            using var rig = new SessionRig();
            var core = rig.Core;
            using var cleanup = Studio.AfterTest(() =>
            {
                Dialogs.Responder = null;
                core.Modified = false;
                AudioCache.DataFolder = oldCache;
                StreamingPolicy.ThresholdBytes = oldThreshold;
                StreamingPolicy.Enabled = oldEnabled;
                SongAutosave.Folder = oldAutosave;
                try { Directory.Delete(dir, true); } catch (IOException) { }
            });

            Dialogs.Responder = (m, c, b) => UserAnswer.No;

            // Create a 14 s stereo float WAV (> 1 MiB threshold so it streams from disk).
            string wavPath = Path.Combine(dir, "source.wav");
            int rate = 32000, frames = rate * 14;
            var interleaved = new float[frames * 2];
            for (int i = 0; i < frames; i++)
            {
                interleaved[2 * i] = (float)(0.45 * Math.Sin(2 * Math.PI * 330 * i / rate));
                interleaved[2 * i + 1] = (float)(0.30 * Math.Cos(2 * Math.PI * 550 * i / rate));
            }
            using (var sf = SoundFile.Create(wavPath, rate, 2, Format.SF_FORMAT_WAV | Format.SF_FORMAT_FLOAT))
                sf.WriteFloat(interleaved, 0, frames);

            var layout = rig.Layout;
            layout.Ensure();
            var audioMachine = layout.NewAudioTrack("Vox")!;
            var clip = layout.ImportAudio(layout.FirstTrackOf(audioMachine), 0, wavPath, out string importErr);
            Assert.That(clip, Is.Not.Null, importErr);

            var originalAsset = core.AudioAssets.All.Single();
            var (expectedL, expectedR) = originalAsset.Source.ToArrays();
            Assert.That(expectedL.Max(MathF.Abs), Is.GreaterThan(0.4f));
            Assert.That(WaitFor(() => originalAsset.Storage == AssetStorage.Streaming), Is.True, "asset streams from cache");

            // Delete original external WAV so FileRecipe cannot be used — only NblRecipe can rebuild!
            File.Delete(wavPath);

            // Autosave the unsaved session, then stage the leftover as an abrupt crash would leave it.
            core.Modified = true;
            Assert.That(core.Autosave.SaveNow(DateTime.UtcNow), Is.True);
            string autoPath = core.Autosave.Current;
            Assert.That(File.Exists(autoPath), Is.True);
            string crashCopy = Path.Combine(dir, "crash.nbl");
            string crashTxt = Path.Combine(dir, "crash.txt");
            File.Copy(autoPath, crashCopy, true);
            File.Copy(autoPath + ".txt", crashTxt, true);

            core.Modified = false;
            core.NewSong();
            File.Copy(crashCopy, autoPath, true);
            File.Copy(crashTxt, autoPath + ".txt", true);

            var leftover = SongAutosave.FindLeftovers().Single();
            Assert.That(core.Autosave.Recover(leftover), Is.True, "autosave recovers cleanly");
            Dispatcher.UIThread.RunJobs();
            Assert.That(core.Autosave.RecoveredBackingPath, Is.Not.Null.And.Not.Empty);
            Assert.That(File.Exists(core.Autosave.RecoveredBackingPath), Is.True, "backing copy stays alive while recovered session is unsaved");

            var recoveredAsset = core.AudioAssets.All.Single();
            Assert.That(WaitFor(() => recoveredAsset.Storage == AssetStorage.Streaming), Is.True);
            Assert.That(recoveredAsset.Source.InMemory, Is.False);

            // Evict/clear the .nbdc / .f32 audio cache completely (close open file handle + delete every cache file).
            recoveredAsset.ReleaseStream();
            foreach (var f in Directory.GetFiles(cacheDir))
                File.Delete(f);
            Assert.That(Directory.GetFiles(cacheDir), Is.Empty, "audio cache folder is completely empty");

            // Save the recovered session to a new .nbl: NblAudio must rebuild from RecoveredBackingPath bit-for-bit!
            string savedNbl = Path.Combine(dir, "recovered-saved.nbl");
            core.SongCore.SongName = savedNbl;
            Assert.That(core.SaveSongFile(savedNbl), Is.True, "SaveSongFile succeeds after cache eviction");
            Assert.That(core.Autosave.RecoveredBackingPath, Is.Null, "temporary recovered backing file is deleted after purposeful save");

            // Clear cache again and reopen savedNbl from scratch to prove savedNbl contains the exact non-zero samples bit-for-bit.
            core.Modified = false;
            core.NewSong();
            foreach (var f in Directory.GetFiles(cacheDir))
                File.Delete(f);

            Assert.That(core.TryOpenSongFile(savedNbl), Is.True);
            var finalAsset = core.AudioAssets.All.Single();
            var (actualL, actualR) = finalAsset.Source.ToArrays();
            Assert.That(actualL, Is.EqualTo(expectedL), "left channel preserved bit-for-bit");
            Assert.That(actualR, Is.EqualTo(expectedR), "right channel preserved bit-for-bit");
        }

        // ------------------------------------------------------------------ 4. SongSnapshots UTF-8, Legacy Latin-1 & Cleanup

        [AvaloniaTest]
        public void SongSnapshotsPreserveUtf8NamesAcrossStoppedAndLiveRestoreAndCleanUpUntitledAndUnpinnedIds()
        {
            using var untitled = SnapshotTests.Untitled(out string untitledRoot);
            using var rig = new SessionRig();
            var core = rig.Core;
            using var cleanup = Studio.AfterTest(() =>
            {
                SnapshotTests.Silence(core);
                core.Modified = false;
            });

            const string utf8LeadName = "Lead — Warm 琴";
            const string utf8PadName = "Pad — 響";
            const string utf8ClipName = "Clip — 琴";

            var lead = rig.Add("Neo Poly", utf8LeadName, track: true);
            var pad = rig.Add("Neo Poly", utf8PadName, track: false);
            var clip = rig.Clip(lead, utf8ClipName, SessionRig.Bar, (0, 60), (4, 64), (8, 67), (12, 72));
            core.SongCore.SequencesList.First(s => s.Machine == lead).SetEvent(0, new SequenceEvent(SequenceEventType.PlayClip, clip));

            var param = lead.ParameterGroupsList[1].ParametersList.OfType<ParameterCore>()
                .First(p => p.Flags.HasFlag(ParameterFlags.State) && p.Type == ParameterType.Word && p.MaxValue - p.MinValue > 100);
            int origVal = param.GetValue(0);

            core.Snapshots.Bind(null);
            var snap = core.Snapshots.Capture("utf8-snap");
            core.Snapshots.Flush();
            Assert.That(snap.IsUtf8, Is.True);

            // Mutate names, parameter, and delete Pad, then do a stopped restore.
            param.SetValue(0, origVal < (param.MinValue + param.MaxValue) / 2 ? param.MaxValue - 2 : param.MinValue + 2);
            clip.Name = "Renamed ASCII";
            core.SongCore.DeleteMachines(new IMachine[] { pad });

            var stoppedRes = core.Snapshots.Restore(snap);
            Assert.That(stoppedRes.Mode, Is.EqualTo("applied"));
            var restoredLead = core.SongCore.MachinesList.FirstOrDefault(m => m.Name == utf8LeadName);
            var restoredPad = core.SongCore.MachinesList.FirstOrDefault(m => m.Name == utf8PadName);
            Assert.That(restoredLead, Is.Not.Null, "stopped restore preserves UTF-8 machine name");
            Assert.That(restoredPad, Is.Not.Null, "stopped restore recreates deleted UTF-8 machine");
            Assert.That(restoredLead!.ClipsList.Select(c => c.Name), Does.Contain(utf8ClipName), "stopped restore preserves UTF-8 clip name");

            // Now test LiveRestore while playing on the UTF-8 machines!
            var liveParam = restoredLead.ParameterGroupsList[1].ParametersList.OfType<ParameterCore>()
                .First(p => p.Name == param.Name);
            int changedVal = origVal < (liveParam.MinValue + liveParam.MaxValue) / 2 ? liveParam.MaxValue - 3 : liveParam.MinValue + 3;
            liveParam.SetValue(0, changedVal);
            core.SongCore.DeleteMachines(new IMachine[] { restoredPad! });

            core.Playing = true;
            rig.RunTicks(2);
            var liveRes = core.Snapshots.Restore(snap, RestoreQuantize.Beat);
            Assert.That(liveRes.Mode, Is.EqualTo("live"), liveRes.Reason);
            for (int i = 0; i < 200 && core.Snapshots.LiveActive; i++)
            {
                rig.RunTicks(1);
                core.Snapshots.Pump();
                Thread.Sleep(1);
            }
            Assert.That(core.Snapshots.LiveActive, Is.False);
            SnapshotTests.Silence(core);

            Assert.That(core.SongCore.MachinesList.Any(m => m.Name == utf8LeadName), Is.True);
            Assert.That(core.SongCore.MachinesList.Any(m => m.Name == utf8PadName), Is.True);
            Assert.That(liveParam.GetValue(0), Is.EqualTo(origVal));
            Assert.That(core.Snapshots.Diff(snap, null), Is.Empty);

            // Verify RestoreAction pins snapshots while on ManagedActionStack and unpins them when Clear() / eviction drops them.
            Assert.That(core.Snapshots.IsPinned(snap.Id), Is.True);
            core.SongCore.ActionStack.Clear();
            Assert.That(core.Snapshots.IsPinned(snap.Id), Is.False, "clearing ManagedActionStack unpins RestoreAction snapshot IDs");

            // Clean song reset (NewSong) deletes the outgoing untitled-<guid> snapshot folder.
            Assert.That(Directory.Exists(core.Snapshots.Folder), Is.True);
            string outgoingUntitled = core.Snapshots.Folder;
            core.Modified = false;
            core.NewSong();
            Assert.That(Directory.Exists(outgoingUntitled), Is.False, "NewSong cleans up unused untitled-<guid> snapshot folder");
            Assert.That(Directory.Exists(untitledRoot) ? Directory.GetDirectories(untitledRoot).Length : 0, Is.EqualTo(0));

            // Legacy Version 1 Latin-1 raw snapshot bytes still load cleanly when utf8: false.
            core.SongCore.CreateMachine("Neo Poly", null, "Synth \u00E9", null, null, null, -1, 0.2f, 0.2f);
            var latin1Machine = core.SongCore.MachinesList.First(m => m.Name == "Synth \u00E9");
            byte[] legacyBytes = NblCoreSections.Assemble(core.CaptureSongSections(utf8: false));
            core.SongCore.DeleteMachines(new IMachine[] { latin1Machine });
            Assert.That(core.RestoreSongBytes(legacyBytes, core.SongCore.SongName, utf8: false), Is.True);
            Assert.That(core.SongCore.MachinesList.Any(m => m.Name == "Synth \u00E9"), Is.True);
        }

        sealed class SecondaryChannelSender
        {
            public CommonAudioProvider Provider;
            public bool SineMode;
            public int Phase;

            public bool Work(Sample[] output, int n, WorkModes mode)
            {
                var p = Provider;
                if (p == null) return false;
                var sec = new Sample[n];
                if (SineMode)
                {
                    for (int i = 0; i < n; i++, Phase++)
                    {
                        float s = MathF.Sin(2f * MathF.PI * 1000f * Phase / 48000f) * 16384f; // 0.5 amplitude in Buzz scale
                        sec[i] = new Sample(s, -s);
                    }
                }
                else
                {
                    for (int i = 0; i < n; i++)
                        sec[i] = new Sample(16384f, -8192f); // +0.5 L, -0.25 R in Buzz scale
                }
                p.FillChannel(1, sec, n);
                return false;
            }
        }

        // ------------------------------------------------------------------ 5. CommonAudioProvider & BurstProtectionEngine

        [AvaloniaTest]
        public void CommonAudioProviderSecondaryOutputsPlayAtUnityMonoDownmixesAndReadOverrideChunks()
        {
            using var rig = new SessionRig();
            var core = rig.Core;
            var wasBurst = core.EngineSettings.BurstProtectionAudioOutput;
            bool wasLimiter = core.SafeMaster.LimiterOn;
            int wasRate = core.SelectedAudioDriverSampleRate;
            using var cleanup = Studio.AfterTest(() =>
            {
                core.EngineSettings.BurstProtectionAudioOutput = wasBurst;
                core.SafeMaster.LimiterOn = wasLimiter;
                core.SelectedAudioDriverSampleRate = wasRate;
                core.Playing = false;
                core.Modified = false;
            });

            core.SafeMaster.LimiterOn = false;

            var gen = rig.Add("Neo Poly", "MultiSender", track: false);
            var genHost = core.MachineManager.ManagedMachines[gen];
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
            var genBlockField = typeof(ManagedMachineHost).GetField("GeneratorBlockWork", flags)!;
            var savedGenBlock = genBlockField.GetValue(genHost);
            var sender = new SecondaryChannelSender();
            genBlockField.SetValue(genHost, Delegate.CreateDelegate(genBlockField.FieldType, sender, nameof(SecondaryChannelSender.Work)));

            try
            {
                // Test 4-channel CommonAudioProvider secondary output pair (ch 2 & 3) with BurstProtection both Off and LimitTo0dB.
                foreach (var mode in new[] { BurstProtectionType.Off, BurstProtectionType.LimitTo0dB })
                {
                    core.EngineSettings.BurstProtectionAudioOutput = mode;
                    var provider = new CommonAudioProvider(core, core.EngineSettings, 48000, channels: 4, bufferSize: 64, doubleBuffer: false, core.SettingsRegistry);
                    sender.Provider = provider;
                    sender.SineMode = mode != BurstProtectionType.Off;
                    sender.Phase = 0;
                    try
                    {
                        var outBuf = new float[64 * 4];
                        for (int b = 0; b < 20; b++)
                            Assert.That(provider.Read(outBuf), Is.EqualTo(outBuf.Length));

                        if (mode == BurstProtectionType.Off)
                        {
                            float secL = outBuf[32 * 4 + 2];
                            float secR = outBuf[32 * 4 + 3];
                            Assert.That(secL, Is.EqualTo(0.5f).Within(1e-4f), "secondary L plays at unity (0.5), not -90.3 dB");
                            Assert.That(secR, Is.EqualTo(-0.25f).Within(1e-4f), "secondary R plays at unity (-0.25)");
                        }
                        else
                        {
                            float peakL = 0f, peakR = 0f;
                            for (int f = 0; f < 64; f++)
                            {
                                peakL = MathF.Max(peakL, MathF.Abs(outBuf[f * 4 + 2]));
                                peakR = MathF.Max(peakR, MathF.Abs(outBuf[f * 4 + 3]));
                            }
                            Assert.That(peakL, Is.InRange(0.48f, 0.52f), "secondary AC output with LimitTo0dB plays at unity (~0.5), not -90.3 dB");
                            Assert.That(peakR, Is.InRange(0.48f, 0.52f));
                        }

                        // Test ReadOverride with count > BufferSizeSamples (64*2 = 128 floats -> request 1024 floats!).
                        var bigStereo = new float[1024];
                        Assert.That(provider.ReadOverride(bigStereo, 0, bigStereo.Length, multiChannel: false), Is.EqualTo(1024));

                        int prevTap = core.MasterTapChannelCount;
                        core.MasterTapChannelCount = 4;
                        try
                        {
                            var bigMulti = new float[2048]; // 512 frames * 4 channels > BufferSizeSamples
                            Assert.That(provider.ReadOverride(bigMulti, 0, bigMulti.Length, multiChannel: true), Is.EqualTo(2048));
                        }
                        finally
                        {
                            core.MasterTapChannelCount = prevTap;
                        }
                    }
                    finally
                    {
                        sender.Provider = null;
                        provider.Stop();
                    }
                }
            }
            finally
            {
                genBlockField.SetValue(genHost, savedGenBlock);
            }

            // Test mono hardware output (OutputChannels == 1): must not overflow buffer and must return exact mono frame count.
            core.EngineSettings.BurstProtectionAudioOutput = BurstProtectionType.Off;
            var monoProvider = new CommonAudioProvider(core, core.EngineSettings, 48000, channels: 1, bufferSize: 64, doubleBuffer: false, core.SettingsRegistry);
            try
            {
                var monoBuf = new float[96];
                int read = monoProvider.Read(monoBuf);
                Assert.That(read, Is.EqualTo(96));
                Assert.That(monoBuf.All(float.IsFinite), Is.True);
            }
            finally
            {
                monoProvider.Stop();
            }
        }

        [AvaloniaTest]
        public void BurstProtectionPasses1kHzMinus1dBfsSineWithoutSlewTriangleDistortionAndMatchesEnvelopeAcrossBlockWidths()
        {
            var core = Studio.Host.Core;
            var wasBurst = core.EngineSettings.BurstProtectionAudioOutput;
            int wasRate = core.SelectedAudioDriverSampleRate;
            using var cleanup = Studio.AfterTest(() =>
            {
                core.EngineSettings.BurstProtectionAudioOutput = wasBurst;
                core.SelectedAudioDriverSampleRate = wasRate;
            });

            const int sampleRate = 48000;
            core.SelectedAudioDriverSampleRate = sampleRate;
            core.EngineSettings.BurstProtectionAudioOutput = BurstProtectionType.LimitTo0dB;

            var bp = new BurstProtectionEngine(core, applyToAudioOutput: true);
            try
            {
                int totalFrames = 4800; // 100 exact 48-sample cycles of 1 kHz at 48 kHz
                float amp = MathF.Pow(10f, -1f / 20f); // -1 dBFS = 0.8912509f
                var buf = new float[totalFrames * 2];
                for (int f = 0; f < totalFrames; f++)
                {
                    float s = (float)(amp * Math.Sin(2.0 * Math.PI * 1000.0 * f / sampleRate));
                    buf[2 * f] = s;
                    buf[2 * f + 1] = -s;
                }

                bp.Process(buf, 0, buf.Length, active: true, buzzScale: false);

                // Measure steady-state region [2880..4800) = 1920 frames (exact 40 cycles of 48 samples) after 5 ms attack & DC settling.
                int start = 2880;
                int n = totalFrames - start;
                double sumSin = 0, sumCos = 0, signalPower = 0;
                float peak = 0f;
                for (int k = 0; k < n; k++)
                {
                    int f = start + k;
                    float y = buf[2 * f];
                    peak = MathF.Max(peak, MathF.Abs(y));
                    double angle = 2.0 * Math.PI * 1000.0 * f / sampleRate;
                    sumSin += y * Math.Sin(angle);
                    sumCos += y * Math.Cos(angle);
                    signalPower += (double)y * y;
                }

                // Exact integer-period Fourier projection onto 1 kHz: any slew triangle or cubic clipping leaves huge harmonic residual.
                double fitA = 2.0 * sumSin / n;
                double fitB = 2.0 * sumCos / n;
                double fittedAmp = Math.Sqrt(fitA * fitA + fitB * fitB);
                double residualPower = 0;
                for (int k = 0; k < n; k++)
                {
                    int f = start + k;
                    double angle = 2.0 * Math.PI * 1000.0 * f / sampleRate;
                    double fitted = fitA * Math.Sin(angle) + fitB * Math.Cos(angle);
                    double err = buf[2 * f] - fitted;
                    residualPower += err * err;
                }

                double thdDb = 10.0 * Math.Log10(Math.Max(1e-20, residualPower) / Math.Max(1e-20, signalPower));
                Assert.That(peak, Is.EqualTo(amp).Within(0.01f), "1 kHz -1 dBFS sine is neither slew-crushed nor cubic-compressed");
                Assert.That(fittedAmp, Is.EqualTo(amp).Within(0.01f));
                Assert.That(thdDb, Is.LessThan(-80.0), $"1 kHz -1 dBFS sine must pass with < -80 dB distortion (got {thdDb:F1} dB)");

                // NaN/Infinity burst scrubbing must not poison subsequent clean frames.
                var burst = new float[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity, 50f, 0.25f, -0.25f, 0.25f, -0.25f };
                bp.Process(burst, 0, burst.Length, active: true, buzzScale: false);
                Assert.That(burst.All(x => float.IsFinite(x) && MathF.Abs(x) <= 1.0001f), Is.True);

                // ISA-independent envelope timing: SIMD block call vs 1-frame (2-float scalar tail) calls must match sample-for-sample!
                var bpSimd = new BurstProtectionEngine(core, applyToAudioOutput: true);
                var bpScalar = new BurstProtectionEngine(core, applyToAudioOutput: true);
                try
                {
                    var a = new float[512];
                    var b = new float[512];
                    for (int i = 0; i < a.Length; i++)
                        a[i] = b[i] = 0.5f * MathF.Sin(2f * MathF.PI * 440f * (i / 2) / sampleRate);

                    bpSimd.Process(a, 0, a.Length, active: true, buzzScale: false);
                    for (int i = 0; i < b.Length; i += 2)
                        bpScalar.Process(b, i, 2, active: true, buzzScale: false);

                    for (int i = 0; i < a.Length; i++)
                        Assert.That(a[i], Is.EqualTo(b[i]).Within(1e-6f), $"SIMD vs scalar envelope mismatch at {i}");
                }
                finally
                {
                    bpSimd.Release();
                    bpScalar.Release();
                }
            }
            finally
            {
                bp.Release();
            }
        }

        // ------------------------------------------------------------------ 6. Core Hygiene & Persistence Hardening

        sealed class GrowingSweepAction : IAction, IHistoryAction, ICoalescingAction
        {
            public long Bytes;
            public GrowingSweepAction(long bytes) { Bytes = bytes; }
            public string HistoryName => "Sweep";
            public long HistoryBytes => Bytes;
            public IEnumerable<KeyValuePair<object, long>> HistoryBlobs => null;
            public void Do() { }
            public void Undo() { }
            public bool TryMerge(IAction next)
            {
                if (next is not GrowingSweepAction g) return false;
                Bytes += g.Bytes;
                return true;
            }
        }

        sealed class EffectProbe
        {
            public int Calls;
            public Sample Work(Sample s) { Calls++; return new Sample(s.L + 1f, s.R + 2f); }
        }

        sealed class ParamProbeAction : IAction
        {
            readonly ParameterCore param;
            readonly int from, to;
            public ParamProbeAction(ParameterCore param, int from, int to) { this.param = param; this.from = from; this.to = to; }
            public void Do() => param.SetValue(0, to);
            public void Undo() => param.SetValue(0, from);
        }

        [AvaloniaTest]
        public void CoreHygieneFixesHoldAcrossParametersConnectionsHostSafeMasterActionStackAndImport()
        {
            string dir = WorkDir("hygiene");
            using var untitled = SnapshotTests.Untitled(out _);
            using var rig = new SessionRig("Lead");
            var core = rig.Core;
            using var cleanup = Studio.AfterTest(() =>
            {
                Dialogs.Responder = null;
                core.Modified = false;
                try { Directory.Delete(dir, true); } catch (IOException) { }
            });

            Dialogs.Responder = (m, c, b) => UserAnswer.No;
            var lead = rig.Machine("Lead");

            // 1. ParameterCore.SubscribeEvents / UnsubscribeEvents valueDescriptionChanged fix + Note clamping & track bounds.
            var wordParam = lead.ParameterGroupsList[1].ParametersList.OfType<ParameterCore>()
                .First(p => p.Flags.HasFlag(ParameterFlags.State) && p.Type == ParameterType.Word);
            int valCalls = 0, descCalls = 0;
            Action<IParameter, int> onVal = (_, _) => valCalls++;
            Action<IParameter, int> onDesc = (_, _) => descCalls++;
            wordParam.SubscribeEvents(0, onVal, onDesc);
            wordParam.InvokeEvents(core, 0);
            UiEventQueue.For(core.dispatcher).Drain();
            Assert.That(valCalls, Is.EqualTo(1));
            Assert.That(descCalls, Is.EqualTo(1), "valueDescriptionChanged handler must be invoked");
            wordParam.UnsubscribeEvents(0, null, onDesc);
            wordParam.InvokeEvents(core, 0);
            UiEventQueue.For(core.dispatcher).Drain();
            Assert.That(valCalls, Is.EqualTo(2));
            Assert.That(descCalls, Is.EqualTo(1), "valueDescriptionChanged handler must unsubscribe cleanly");
            wordParam.UnsubscribeEvents(0, onVal, null);

            // Out-of-range track indices in SetValue must not throw or corrupt track 0.
            int beforeTrack0 = wordParam.GetValue(0);
            Assert.DoesNotThrow(() => wordParam.SetValue(-5, wordParam.MaxValue));
            Assert.DoesNotThrow(() => wordParam.SetValue(300, wordParam.MaxValue));
            Assert.That(wordParam.GetValue(0), Is.EqualTo(beforeTrack0));

            var noteParam = ParameterCore.GetMidiParameter(lead, core.dispatcher);
            noteParam.SetValue(0, 999999);
            Assert.That(noteParam.GetValue(0), Is.EqualTo(noteParam.MaxValue), "Note parameter pre-clamps before storing in values[]");

            // 2. MachineCore "Latency" PropertyChanged name (no leading space) & MachineConnectionCore DTO constructor + zero-alloc DoTap.
            bool wasMdc = core.EngineSettings.MachineDelayCompensation;
            core.EngineSettings.MachineDelayCompensation = true;
            var changedProps = new List<string>();
            lead.PropertyChanged += (_, e) => changedProps.Add(e.PropertyName);
            int origLatency = lead.Latency;
            try
            {
                lead.Latency = origLatency + 64;
                Assert.That(changedProps, Does.Contain("Latency"));
                Assert.That(changedProps, Does.Not.Contain(" Latency"));
            }
            finally
            {
                lead.Latency = origLatency;
                core.EngineSettings.MachineDelayCompensation = wasMdc;
            }

            var master = core.SongCore.MachinesList.First(m => m.DLL.Info.Type == MachineType.Master);
            var dtoConn = new MachineConnectionCore(lead, new[] { 0 }, master, new[] { 0 }, 0x4000, 0x4000, core.dispatcher, core.EngineSettings);
            Assert.That(dtoConn.CMachineConnection, Is.Not.EqualTo(IntPtr.Zero));
            var sampleBuf = new Sample[256];
            var st = new SongTime();
            int tapCount = 0;
            dtoConn.Tap += (s, _, _) => { if (s.Length == 512) tapCount++; };
            dtoConn.DoTap(sampleBuf, 256, true, st); // warm up
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 50; i++)
                dtoConn.DoTap(sampleBuf, 256, true, st);
            long allocDelta = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
            Assert.That(tapCount, Is.EqualTo(51));
            Assert.That(allocDelta, Is.EqualTo(0), "preallocated DoTap buffer allocates 0 bytes on 256-sample blocks");
            Assert.DoesNotThrow(() => dtoConn.ClearEvents());

            // 3. SafeMaster atomic peak tracking: TakePeaks resets cleanly and a subsequent quiet block does not resurrect the old peak.
            var sm = new SafeMaster { LimiterOn = false };
            sm.Process(new float[] { 0.8f, -0.7f }, 2, 48000);
            Assert.That(sm.TakePeaks().Left, Is.EqualTo(0.8f).Within(1e-5f));
            sm.Process(new float[] { 0.1f, -0.05f }, 2, 48000);
            var peaksAfter = sm.TakePeaks();
            Assert.That(peaksAfter.Left, Is.EqualTo(0.1f).Within(1e-5f));
            Assert.That(peaksAfter.Right, Is.EqualTo(0.05f).Within(1e-5f));

            // 4. ManagedMachineHost: EffectWork with samples == null does not throw NRE, and >256-sample blocks chunk cleanly.
            var filter = rig.Add("Neo Filter", "ChunkFilter", track: false);
            var host = core.MachineManager.ManagedMachines[filter];
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
            var effectBlockField = typeof(ManagedMachineHost).GetField("EffectBlockWork", flags)!;
            var effectField = typeof(ManagedMachineHost).GetField("EffectWork", flags)!;
            var savedEffectBlock = effectBlockField.GetValue(host);
            var savedEffect = effectField.GetValue(host);
            try
            {
                // Test >256 sample chunking on EffectBlockWork:
                var largeSamples = new Sample[600];
                for (int i = 0; i < largeSamples.Length; i++)
                    largeSamples[i] = new Sample(0.25f * 32768f, -0.25f * 32768f);
                Assert.DoesNotThrow(() => host.Work(largeSamples, 600, WorkModes.WM_READWRITE));

                // Test EffectWork with samples == null (previously threw NullReferenceException at ManagedMachineHost.cs:534):
                effectBlockField.SetValue(host, null);
                var probe = new EffectProbe();
                effectField.SetValue(host, Delegate.CreateDelegate(effectField.FieldType, probe, nameof(EffectProbe.Work)));
                Assert.DoesNotThrow(() => host.Work(null, 16, WorkModes.WM_READWRITE));
                Assert.That(probe.Calls, Is.EqualTo(16));
            }
            finally
            {
                effectBlockField.SetValue(host, savedEffectBlock);
                effectField.SetValue(host, savedEffect);
                core.SongCore.DeleteMachines(new IMachine[] { filter });
            }

            // 5. ManagedActionStack: coalesced byte accounting + BeginActionGroup notification batching.
            long clockMs = 0;
            var stack = new ManagedActionStack { Clock = () => clockMs, MaxBytes = 5000 };
            stack.RecordCoalesced(new GrowingSweepAction(1000), "k", TimeSpan.FromSeconds(1));
            Assert.That(stack.UsedBytes, Is.EqualTo(1000));
            clockMs += 50;
            stack.RecordCoalesced(new GrowingSweepAction(2500), "k", TimeSpan.FromSeconds(1));
            Assert.That(stack.UsedBytes, Is.EqualTo(3500), "RecordCoalesced updates UsedBytes after TryMerge");

            int appliedEvents = 0, changedEvents = 0, immediatePostCallbacks = 0;
            int lastBatchLen = 0;
            stack.Applied += c => { appliedEvents++; lastBatchLen = c.Actions.Count; };
            stack.Changed += () => changedEvents++;

            stack.BeginActionGroup();
            Action<IEnumerable<IAction>, bool> scopedCounter = (acts, done) => { if (done) immediatePostCallbacks += acts.Count(); };
            stack.PostDoOrUndoGroup += scopedCounter;
            stack.Do(new GrowingSweepAction(100));
            stack.Do(new GrowingSweepAction(100));
            stack.Do(new GrowingSweepAction(100));
            stack.PostDoOrUndoGroup -= scopedCounter;
            Assert.That(immediatePostCallbacks, Is.EqualTo(3), "scoped listener inside Begin/EndActionGroup (as AgentHost uses) receives each action immediately");
            Assert.That(appliedEvents, Is.EqualTo(0), "Applied and Changed notifications wait until EndActionGroup");
            Assert.That(changedEvents, Is.EqualTo(0));
            stack.EndActionGroup();
            Assert.That(appliedEvents, Is.EqualTo(1));
            Assert.That(lastBatchLen, Is.EqualTo(3));
            Assert.That(changedEvents, Is.EqualTo(1));
            Assert.That(immediatePostCallbacks, Is.EqualTo(3), "EndActionGroup does not double-fire PostDoOrUndoGroup");

            // Verify AgentHost partial-mutation rollback and param_set Modified tracking end-to-end.
            var agentHost = Studio.Host.Agent.Host;
            int beforeAgentVal = wordParam.MinValue + 17;
            wordParam.SetValue(0, beforeAgentVal);
            Dispatcher.UIThread.RunJobs();
            core.SongCore.ActionStack.Clear();
            core.Modified = false;

            // Partial mutation inside AgentHost.Engine(..., changes: true) that applies one action and then throws ToolError must roll back!
            var partialFailTask = agentHost.Engine<bool>("partial_fail_probe", true, _ =>
            {
                int prev = wordParam.GetValue(0);
                core.SongCore.ActionStack.Do(new ParamProbeAction(wordParam, prev, wordParam.MaxValue - 3));
                Assert.That(wordParam.GetValue(0), Is.EqualTo(wordParam.MaxValue - 3));
                throw new ReBuzz.Agent.Mcp.ToolError("simulated mid-call failure");
            }, CancellationToken.None);
            while (!partialFailTask.IsCompleted) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(2); }
            Assert.Throws<ReBuzz.Agent.Mcp.ToolError>(() => partialFailTask.GetAwaiter().GetResult());
            Assert.That(wordParam.GetValue(0), Is.EqualTo(beforeAgentVal), "AgentHost rolls back partial action when mutation throws ToolError");

            // MCP param_set with [valid change, nonexistent param] fails cleanly with no edit, and valid param_set sets core.Modified == true.
            System.Text.Json.Nodes.JsonObject RunMcpTool(string toolName, System.Text.Json.Nodes.JsonObject toolArgs)
            {
                var req = new System.Text.Json.Nodes.JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = 1,
                    ["method"] = "tools/call",
                    ["params"] = new System.Text.Json.Nodes.JsonObject { ["name"] = toolName, ["arguments"] = toolArgs },
                };
                var task = agentHost.Server.HandleAsync(req, new ReBuzz.Agent.Mcp.McpSession(), _ => System.Threading.Tasks.Task.CompletedTask, CancellationToken.None);
                while (!task.IsCompleted) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(2); }
                return task.GetAwaiter().GetResult()!["result"]!.AsObject();
            }

            var badParamSet = RunMcpTool("param_set", new System.Text.Json.Nodes.JsonObject
            {
                ["machine"] = lead.Name,
                ["changes"] = new System.Text.Json.Nodes.JsonArray(
                    new System.Text.Json.Nodes.JsonObject { ["param"] = wordParam.Name, ["value"] = $"raw:{wordParam.MaxValue - 9}" },
                    new System.Text.Json.Nodes.JsonObject { ["param"] = "No such", ["value"] = 1 }),
            });
            Assert.That(badParamSet["isError"]?.GetValue<bool>(), Is.True);
            Assert.That(wordParam.GetValue(0), Is.EqualTo(beforeAgentVal), "failed param_set leaves parameter unchanged");

            core.Modified = false;
            int targetAgentRaw = wordParam.MaxValue - 11;
            var okParamSet = RunMcpTool("param_set", new System.Text.Json.Nodes.JsonObject
            {
                ["machine"] = lead.Name,
                ["changes"] = new System.Text.Json.Nodes.JsonArray(
                    new System.Text.Json.Nodes.JsonObject { ["param"] = wordParam.Name, ["value"] = $"raw:{targetAgentRaw}" }),
            });
            Assert.That(okParamSet["isError"]?.GetValue<bool>() ?? false, Is.False);
            Assert.That(wordParam.GetValue(0), Is.EqualTo(targetAgentRaw));
            Assert.That(core.Modified, Is.True, "succeeding param_set marks core.Modified == true via PostDoOrUndoGroup step counting");

            // 6. ChunkStore zip-bomb inflation cap, NblCoreSections bounds checks, UpdateMasterInfo zero-BPM guard, BackupPathFor, and ApplyKeyed on import.
            using (var bombStream = new MemoryStream())
            {
                using (var deflate = new DeflateStream(bombStream, CompressionLevel.Fastest, leaveOpen: true))
                    deflate.Write(new byte[32_768]);
                byte[] compressedZeros = bombStream.ToArray();
                Assert.Throws<InvalidDataException>(() => ChunkStore.Inflate(compressedZeros, maxBytes: 4096));
            }

            // NblCoreSections ParseSubSections negative length guard.
            using (var badIugb = new MemoryStream())
            {
                NblCoreSections.WriteString(badIugb, "Sub");
                NblCoreSections.WriteInt(badIugb, -10);
                Assert.Throws<InvalidDataException>(() => NblCoreSections.ParseSubSections(badIugb.ToArray()));
            }

            // ReBuzzCore.BackupPathFor handles 1-char and extensionless names safely.
            Assert.That(ReBuzzCore.BackupPathFor("a"), Is.EqualTo("a.backup"));
            Assert.That(ReBuzzCore.BackupPathFor(Path.Combine(dir, "song.nbl")), Is.EqualTo(Path.Combine(dir, "song.backup")));

            // NblFile import applies keyed parameters to renamed imported machine ("Lead2") without overwriting host's "Lead".
            int hostVal = wordParam.MinValue + 5;
            int importedVal = wordParam.MaxValue - 5;
            wordParam.SetValue(0, importedVal);
            string importNbl = Path.Combine(dir, "to-import.nbl");
            core.SaveSongCopy(importNbl);

            wordParam.SetValue(0, hostVal);
            Assert.That(wordParam.GetValue(0), Is.EqualTo(hostVal));

            var importFile = new NblFile(core, Global.BuzzPath, core.dispatcher, null, core.EngineSettings);
            var importAction = new ReBuzz.Core.Actions.GraphActions.ImportSongAction(core, importFile, importNbl, 0.5f, 0.5f, core.dispatcher, core.EngineSettings);
            core.SongCore.ActionStack.Do(importAction);

            var importedMachine = core.SongCore.MachinesList.FirstOrDefault(m => m != lead && m.Name.StartsWith("Lead"));
            Assert.That(importedMachine, Is.Not.Null);
            var importedParam = importedMachine!.ParameterGroupsList[1].ParametersList.First(p => p.Name == wordParam.Name);
            Assert.That(wordParam.GetValue(0), Is.EqualTo(hostVal), "host song's existing Lead parameter is untouched by import");
            Assert.That(importedParam.GetValue(0), Is.EqualTo(importedVal), "renamed imported machine receives its keyed versioned parameter");

            // 7. ClipCore.PlayPosition raised while holding AudioLock defers listener delivery off AudioLock via UiEventQueue.
            var testClip = rig.Clip(lead, "EventClip", 16);
            bool sawAudioLockInCallback = false;
            int startEvents = 0;
            Action<IClip> onClipStart = _ =>
            {
                sawAudioLockInCallback |= Monitor.IsEntered(ReBuzzCore.AudioLock);
                startEvents++;
            };
            testClip.OnClipPlayStart += onClipStart;
            try
            {
                testClip.PlayPosition = int.MinValue;
                lock (ReBuzzCore.AudioLock)
                {
                    testClip.PlayPosition = 120;
                    Assert.That(startEvents, Is.EqualTo(0), "not invoked synchronously while AudioLock is held");
                }
                UiEventQueue.For(core.dispatcher).Drain();
                Assert.That(startEvents, Is.EqualTo(1));
                Assert.That(sawAudioLockInCallback, Is.False, "delivered on UI thread without holding AudioLock");
            }
            finally
            {
                testClip.OnClipPlayStart -= onClipStart;
                testClip.PlayPosition = int.MinValue;
            }

            // 8. MidiMapping.Router concurrent multi-device sweep preserves exact initial `before` value upon UI drain & Undo.
            var mm = core.MidiMapping;
            mm.CancelListening();
            mm.Edit((c, s) => { c.Global.Clear(); c.Groups.Clear(); c.NoKeys.Clear(); s.Tracks.Clear(); s.Global = null; });
            Assert.That(mm.MapControl(
                new ReBuzz.Midi.Mapping.MapSource("", ReBuzz.Midi.Mapping.MapKind.ControlChange, 0, 74),
                ReBuzz.Midi.Mapping.KnobEncoding.Absolute,
                ReBuzz.Midi.Mapping.MapTarget.Parameter(lead.Name, wordParam.Name),
                MapScope.Global,
                new ReBuzz.Midi.Mapping.MapDrive { Takeover = ReBuzz.Midi.Mapping.Takeover.Jump }).Ok, Is.True);
            try
            {
                int initialVal = wordParam.MinValue + 12;
                wordParam.SetValue(0, initialVal);
                Dispatcher.UIThread.RunJobs();
                core.SongCore.ActionStack.Clear();

                var devA = new ReBuzz.Midi.MidiDevice(0, "DevA");
                var devB = new ReBuzz.Midi.MidiDevice(1, "DevB");
                var t1 = System.Threading.Tasks.Task.Run(() =>
                {
                    for (int cc = 10; cc <= 60; cc += 5)
                        core.SendMIDIInput(devA, 0xB0 | (74 << 8) | (cc << 16));
                });
                var t2 = System.Threading.Tasks.Task.Run(() =>
                {
                    for (int cc = 65; cc <= 127; cc += 7)
                        core.SendMIDIInput(devB, 0xB0 | (74 << 8) | (cc << 16));
                });
                System.Threading.Tasks.Task.WaitAll(t1, t2);
                UiEventQueue.For(core.dispatcher).Drain();
                Dispatcher.UIThread.RunJobs();

                Assert.That(wordParam.GetValue(0), Is.Not.EqualTo(initialVal));
                Assert.That(core.SongCore.ActionStack.CanUndo, Is.True);
                core.SongCore.ActionStack.Undo();
                Assert.That(wordParam.GetValue(0), Is.EqualTo(initialVal), "Undo restores exact initial `before` value prior to concurrent MIDI burst");
            }
            finally
            {
                mm.Edit((c, s) => { c.Global.Clear(); s.Global = null; });
            }
        }

        [AvaloniaTest]
        public void MasterBoostDualReleaseSafeMasterAndMultiPairOutputRoutingWorkEndToEnd()
        {
            using var rig = new SessionRig();
            var core = rig.Core;

            // 1. MasterFaderOf(1.0) aligns with track UnityFader, and MasterVolume supports +12 dB boost & .nbl persistence.
            Assert.That(ReBuzz.Core.Session.SessionMixer.MasterFaderOf(1.0),
                Is.EqualTo(ReBuzz.Core.Session.SessionMixer.UnityFader).Within(1e-6),
                "Master 0 dB unity sits at the exact same fader height as track faders");
            double topGain = ReBuzz.Core.Session.SessionMixer.MasterGainOf(1.0);
            Assert.That(topGain, Is.GreaterThan(3.9));
            core.MasterVolume = 2.0; // +6.02 dB
            Assert.That(core.MasterVolume, Is.EqualTo(2.0).Within(1e-6));

            string tempNbl = Path.Combine(Path.GetTempPath(), $"neobuzz-masterboost-{Guid.NewGuid():N}.nbl");
            try
            {
                core.SaveSongCopy(tempNbl);
                core.MasterVolume = 1.0;
                core.Modified = false;
                Assert.That(core.TryOpenSongFile(tempNbl), Is.True);
                Assert.That(core.MasterVolume, Is.EqualTo(2.0).Within(1e-4), "Master boost > 0 dB persists across .nbl save/open");
            }
            finally
            {
                core.MasterVolume = 1.0;
                core.Modified = false;
                if (File.Exists(tempNbl)) File.Delete(tempNbl);
            }

            // 2. SafeMaster dual-release catches a 1 ms +12 dBFS drum transient at <= 0 dBFS while preserving >85% of the note body within 12 ms.
            var safe = new SafeMaster { LimiterOn = true, CeilingDb = 0 };
            int sr = 48000;
            int transientFrames = 48;   // 1 ms transient at +12 dBFS (4.0)
            int bodyFrames = 1200;      // 25 ms body at -3.5 dBFS (0.67)
            var drum = new float[(transientFrames + bodyFrames) * 2];
            for (int f = 0; f < transientFrames; f++)
            {
                drum[f * 2] = 4.0f;
                drum[f * 2 + 1] = -4.0f;
            }
            for (int f = transientFrames; f < transientFrames + bodyFrames; f++)
            {
                float s = 0.67f * MathF.Sin(f * 0.1f);
                drum[f * 2] = s;
                drum[f * 2 + 1] = -s;
            }
            var rawBody = drum.Skip((transientFrames + 480) * 2).ToArray(); // after 10 ms
            safe.Process(drum, 2, sr);
            Assert.That(drum.Max(MathF.Abs), Is.LessThanOrEqualTo(1.0f), "hard 0 dBFS ceiling never exceeded");
            double rawRms = Math.Sqrt(rawBody.Average(x => (double)x * x));
            double limRms = Math.Sqrt(drum.Skip((transientFrames + 480) * 2).Average(x => (double)x * x));
            Assert.That(limRms, Is.GreaterThan(rawRms * 0.85), "fast transient recovery avoids ducking the note body");

            // 3. Multi-output stereo pair routing (Outputs 3-4 and Mirror to all stereo pairs).
            using var rig2 = new SessionRig();
            var core2 = rig2.Core;
            bool wasOverride = core2.OverrideAudioDriver;
            int wasRate = core2.SelectedAudioDriverSampleRate;
            core2.OverrideAudioDriver = false;
            var synth = rig2.Add("Neo Poly", "Lead", track: true);
            synth.SendMIDINote(0, 60, 110);
            try
            {
                var provider = new ReBuzz.Audio.Engine.CommonAudioProvider(core2, core2.EngineSettings, 48000, 4, 128, false, core2.SettingsRegistry);
                try
                {
                    var fourCh = new float[128 * 4];
                    provider.OutputPair = 1; // Outputs 3-4 only
                    float peak12 = 0, peak34 = 0;
                    for (int b = 0; b < 4; b++)
                    {
                        provider.Read(fourCh);
                        for (int f = 0; f < 128; f++)
                        {
                            peak12 = MathF.Max(peak12, MathF.Max(MathF.Abs(fourCh[f * 4]), MathF.Abs(fourCh[f * 4 + 1])));
                            peak34 = MathF.Max(peak34, MathF.Max(MathF.Abs(fourCh[f * 4 + 2]), MathF.Abs(fourCh[f * 4 + 3])));
                        }
                    }
                    Assert.That(peak12, Is.EqualTo(0f), "Outputs 1-2 stay silent when routed exclusively to Outputs 3-4");
                    Assert.That(peak34, Is.GreaterThan(0.01f), "Outputs 3-4 carry the main stereo mix");

                    provider.OutputPair = -1; // Mirror to all stereo pairs
                    provider.Read(fourCh);
                    peak12 = 0; peak34 = 0;
                    for (int f = 0; f < 128; f++)
                    {
                        peak12 = MathF.Max(peak12, MathF.Max(MathF.Abs(fourCh[f * 4]), MathF.Abs(fourCh[f * 4 + 1])));
                        peak34 = MathF.Max(peak34, MathF.Max(MathF.Abs(fourCh[f * 4 + 2]), MathF.Abs(fourCh[f * 4 + 3])));
                    }
                    Assert.That(peak12, Is.GreaterThan(0.01f));
                    Assert.That(peak34, Is.EqualTo(peak12).Within(1e-5f), "Mirror sends identical full-scale stereo to every output pair");
                }
                finally { provider.Stop(); }
            }
            finally
            {
                synth.SendMIDINote(0, 60, 0);
                core2.SelectedAudioDriverSampleRate = wasRate;
                core2.OverrideAudioDriver = wasOverride;
                core2.Modified = false;
            }
        }
    }
}
