using Buzz.MachineInterface;
using BuzzGUI.Common;
using BuzzGUI.Common.Settings;
using BuzzGUI.Interfaces;
using ReBuzz.Audio.Engine;
using ReBuzz.Common;
using ReBuzz.Core;
using ReBuzz.Core.Session;
using ReBuzz.MachineManagement;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace ReBuzz.Audio
{
    internal class WorkManager : IDisposable
    {
        /// <summary>
        /// Fork (AUD2 CR12, ENG-12): true only for the manager of the audio device, the one that plays what the user hears. It mixes
        /// the browser's preview and the wavetable's wave preview; every other manager (an offline render's, a test's) leaves them out,
        /// so a preview playing when a render starts is not in the file and a looping one does not hold the render's tail wait for 5 s.
        /// </summary>
        internal bool MixesPreviews;

        // Update this struct and array in the beginning of Thread read.
        // This is optimization. Avoids memory allocations and speeds up data copy.

        [StructLayout(LayoutKind.Sequential)]
        public struct BuzzMasterInfo
        {
            public int BeatsPerMin;
            public int TicksPerBeat;
            public int SamplesPerSec;
            public int SamplesPerTick;
            public int PosInTick;
            public float TicksPerSec;
        };

        [StructLayout(LayoutKind.Sequential)]
        public struct BuzzSubTickInfo
        {
            public int SubTicksPerTick;
            public int CurrentSubTick;
            public int SamplesPerSubTick;
            public int PosInSubTick;
        };

        internal static BuzzMasterInfo MasterInfoStruct;
        unsafe internal static byte[] MasterInfoData = new byte[sizeof(BuzzMasterInfo)];
        internal static BuzzSubTickInfo SubTickInfoStruct;
        unsafe internal static byte[] SubTickInfoData = new byte[sizeof(BuzzSubTickInfo)];

        bool multiThreadingEnabled = false;

        private readonly ReBuzzCore buzzCore;
        readonly WorkThreadEngine workEngine;

        readonly int algorithm;

        // Use HashSet to ensure do duplicate list items
        readonly HashSet<MachineCore> workSet = new HashSet<MachineCore>();
        private bool stopped;

        float[] playWaveBuffer = new float[256 * 2];
        // Audio-thread-owned reusable buffer for PlayClipColumnEvents (zero-alloc
        // GetEventsInto). Single audio thread, fully consumed each column iteration.
        // Fork (follow-ups): sized ahead, so the transport's first play doesn't grow them on the audio thread.
        readonly List<ClipEvent> playColumnEvents = new List<ClipEvent>(256);

        // Fork (Session View): clips given a play position by the last UpdateClipPositions
        // call, each once - session clips and arranged clips. Audio thread only.
        readonly List<ClipCore> activeClips = new List<ClipCore>(256);
        readonly HashSet<ClipCore> activeClipSet = new HashSet<ClipCore>(256);

        public WorkManager(ReBuzzCore buzzCore, WorkThreadEngine workEngine, int algorithm, EngineSettings settings)
        {
            this.buzzCore = buzzCore;
            this.workEngine = workEngine;
            this.algorithm = algorithm;
            engineSettings = settings;
            buzzCore.PrebuildWorkOrder += PrebuildOrder;       // every work manager the song has had builds its own order

            workOneList = WorkOneList;
            workOneGroups = WorkOneGroups;
            workOneRecursive = WorkOneRecursive;

            var master = buzzCore.SongCore.MachinesList.FirstOrDefault(m => m.DLL.Info.Type == MachineType.Master);
            var masterGlobalParameters = master.ParameterGroupsList[1].ParametersList;
        }

        internal void CopyMasterInfo() => CopyEngineMasterInfo();

        /// <summary>
        /// Fork: a tick has copied the master info (<see cref="MasterInfoData"/>) in this process. Until one has, it is all
        /// zeros (no audio device: the agent server, the UI gallery, a test host), and native machines set up meanwhile were
        /// told 0 Hz, 0 BPM and 0 samples a tick (see <see cref="CopyEngineMasterInfo"/>).
        /// </summary>
        internal static volatile bool MasterInfoCopied;

        /// <summary>
        /// The engine's master info (tempo, rate, tick length, position) into what machines are sent: each tick, and,
        /// Fork, for a machine's Init before the engine has ticked. Without it a machine set up
        /// before the first tick computed its state for 0 Hz (delay lines 0 samples long, whose first Work looped for ever).
        /// </summary>
        internal static void CopyEngineMasterInfo()
        {
            var masterInfo = ReBuzzCore.masterInfo;
            MasterInfoStruct.BeatsPerMin = masterInfo.BeatsPerMin;
            MasterInfoStruct.TicksPerBeat = masterInfo.TicksPerBeat;
            MasterInfoStruct.SamplesPerSec = masterInfo.SamplesPerSec;
            MasterInfoStruct.SamplesPerTick = masterInfo.SamplesPerTick;
            MasterInfoStruct.PosInTick = masterInfo.PosInTick;
            MasterInfoStruct.TicksPerSec = masterInfo.TicksPerSec;

            // Update array
            MasterInfoData = Utils.SerializeValueTypeChangePointer(MasterInfoStruct, ref MasterInfoData);
            MasterInfoCopied = true;
        }

        internal void CopySubTickInfo()
        {
            var subtickInfo = ReBuzzCore.subTickInfo;
            if (engineSettings.SubTickTiming)
            {   
                SubTickInfoStruct.CurrentSubTick = subtickInfo.CurrentSubTick;
                SubTickInfoStruct.PosInSubTick = subtickInfo.PosInSubTick;
                SubTickInfoStruct.SubTicksPerTick = subtickInfo.SubTicksPerTick;
                SubTickInfoStruct.SamplesPerSubTick = subtickInfo.SamplesPerSubTick;
            }
            else
            {
                SubTickInfoStruct.CurrentSubTick = 0;
                SubTickInfoStruct.PosInSubTick = 0;
                SubTickInfoStruct.SubTicksPerTick = 0;
                SubTickInfoStruct.SamplesPerSubTick = 0;
            }

            // Update array
            SubTickInfoData = Utils.SerializeValueTypeChangePointer(SubTickInfoStruct, ref SubTickInfoData);
        }

        internal int workBufferOffset;
        // Avoid new object creation to minimize GC.
        /// <summary>Diagnosis only (tests): told which stage of a block allocated on the audio thread, and how much. Null in normal use.</summary>
        internal static Action<string, long> StageProbe;
        long markBase;
        void Mark(string stage)
        {
            var p = StageProbe;
            if (p == null) return;
            long now = GC.GetAllocatedBytesForCurrentThread();
            if (now != markBase) p(stage, now - markBase);
            markBase = now;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public int MainAudioFillBuffer(float[] buffer, int offset, int count)
        {
            // Override audio driver and call workManager.ThreadRead outside of Read
            if (stopped)
            {
                // Array.Clear(buffer, offset, count) is wrongly casted when using ASIO
                for (int i = 0; i < count; i++)
                {
                    buffer[offset + i] = 0;
                }
                return count;
            }

            lock (ReBuzzCore.AudioLock)
            {
                long time = Stopwatch.GetTimestamp();

                buzzCore.AudioEngine.ClearChannels();

                multiThreadingEnabled = engineSettings.Multithreading;

                var subTickInfo = ReBuzzCore.subTickInfo;
                var masterInfo = ReBuzzCore.masterInfo;

                // Fork (0.8): the audio clock against host time, for following Link or MIDI clock.
                var sync = buzzCore.SyncClock;
                sync.OnCallback(global::ReBuzz.Core.Sync.HostClock.Micros(time), masterInfo.SamplesPerSec);
                double latencyMicros = masterInfo.SamplesPerSec > 0 ? buzzCore.OutputLatencySamples * 1e6 / masterInfo.SamplesPerSec : 0;

                int reminingBuffer = count;
                workBufferOffset = offset;

                while (reminingBuffer > 0)
                {   
                    int framesToProcess = Math.Min(reminingBuffer / 2, 256);

                    // More accurate samples per tick?
                    //if (engineSettings.AccurateBPM)
                    //{
                    //    UpdateMasterSamplesPerTick();
                    //}

                    if (masterInfo.PosInTick == 0)
                    {
                        tickCarryAtStart = tickRemainder;       // fork (FU2b): the fraction of a sample this tick starts after its whole sample (a fine note's place)
                        var grooveMul = GetGrooveMul();
                        // Fork (0.6): a held tempo nudge shortens or stretches the tick.
                        float nudge = buzzCore.TempoNudge;
                        // Fork (0.8 groundwork): ticks are whole samples, so the fraction left
                        // over is carried to the next tick: the tempo is exact on average (at
                        // 44.1 kHz and 120 BPM a tick is 5512.5 samples; dropping the half ran
                        // 163 ms ahead in 30 minutes). From the first tick of a start, the same.
                        double exact = masterInfo.AverageSamplesPerTick * grooveMul / nudge + tickRemainder;
                        int samples = Math.Max(1, (int)Math.Floor(exact));
                        tickRemainder = buzzCore.Playing ? Math.Clamp(exact - samples, 0, 0.999999) : 0;
                        // Fork (0.8): following Link or MIDI clock, the tick ends where the clock's
                        // phase says (groove and nudge give way); a start waits for its bar line.
                        var session = buzzCore.SessionCore;
                        int synced = sync.TickLength(samples, buzzCore.Playing, buzzCore.PlayRequested && !buzzCore.Playing,
                            session.Clock, session.GridOrigin, buzzCore.SongCore.PlayPosition, masterInfo.TicksPerBeat, session.BeatsPerBar, latencyMicros);
                        if (synced != samples)
                        {
                            samples = synced;
                            tickRemainder = 0;
                        }
                        masterInfo.SamplesPerTick = samples;
                    }

                    if (StageProbe != null) markBase = GC.GetAllocatedBytesForCurrentThread();
                    UpdateMasterParams();

                    // Initiate master info for Audio Messages
                    CopyMasterInfo();

                    // Update SubTick
                    UpdateSubTickLength();

                    // Initiate master info for Audio Messages
                    CopySubTickInfo();

                    // Ensure we don't go over tick
                    if (masterInfo.PosInTick + framesToProcess > masterInfo.SamplesPerTick)
                    {
                        // Make sure tick will be zero
                        framesToProcess = masterInfo.SamplesPerTick - masterInfo.PosInTick;
                        if (framesToProcess <= 0)
                        {
                            // Fork (AUD2 CR2, ENG-3): the tick is over where the position stands (a tempo change
                            // shortened it under the position). Upstream returned 0 here, on every call from then
                            // on, as nothing moved the position: the tick ends now, and the block goes on.
                            subTickInfo.PosInSubTick = 0;
                            EndTick(sync);
                            continue;
                        }
                    }

                    // Ensure we don't go over subtick
                    if (engineSettings.SubTickTiming && 
                        subTickInfo.PosInSubTick + framesToProcess > subTickInfo.SamplesPerSubTick)
                    {
                        // Make sure tick will be zero
                        framesToProcess = subTickInfo.SamplesPerSubTick - subTickInfo.PosInSubTick;
                        if (framesToProcess < 0)
                            return 0;
                    }

                    // Fork (FU2b): a block ends where a note on an exact sample starts, so the next one begins on it.
                    framesToProcess = EndAtFineNote(framesToProcess);

                    // Fork (history-snapshots.md HS3): a live restore's parameter glide moves where machines take values.
                    var restore = buzzCore.ActiveRestore;
                    if (restore != null)
                        restore.OnBlock(framesToProcess, masterInfo.PosInTick == 0 || (engineSettings.SubTickTiming && subTickInfo.PosInSubTick == 0));

                    Mark("tick setup");
                    // Call Clip Column Events
                    UpdateClipColumnEvents(framesToProcess);
                    Mark("clip column events");

                    // Update Managed Machine host info
                    buzzCore.MachineManager.UpdateMasterAndSubTickInfoToHost();

                    // Tick all machines first and then call tick again if sendcontrolchanges flag set?
                    Mark("master info to host");
                    CallTick();
                    Mark("CallTick");

                    // Fork (docs/specs/mastering-tools.md §4.1): a latency a machine reported at its tick reaches the
                    // delay compensation before this block's work (the same samples every run).
                    buzzCore.ApplyLatencyIfDirty();

                    // Fork (docs/specs/neo-audio.md "Inputs and arm"): the device's input for these frames, for the audio machines that read it.
                    buzzCore.EngineInput.BeginBlock(framesToProcess);

                    // Call work
                    ReadWork(buffer, workBufferOffset, framesToProcess);
                    Mark("ReadWork");

                    // Mix waves playing from wavetable (the device's manager only: a render has no previews)
                    if (MixesPreviews && buzzCore.SongCore.WavetableCore.IsPlayingWave())
                    {
                        buzzCore.SongCore.WavetableCore.GetPlayWaveSamples(playWaveBuffer, 0, framesToProcess);   // Fork (AUD2 CR12, ENG-25): the scratch buffer's own index, not the device buffer's offset
                        // Elementwise multiply-add in single precision with the
                        // same two per-element roundings as the scalar loop
                        // (separate * then +, matching operand order; RyuJIT
                        // performs no FP contraction, so neither form uses FMA;
                        // no reduction) => bit-exact. ("wvw" to avoid CS0136
                        // with the output-scale block's "vw" below.)
                        int n = framesToProcess * 2;
                        Vector<float> waveMulVec = new Vector<float>(32768.0f);
                        int wvw = Vector<float>.Count;
                        int i = 0;
                        for (; i <= n - wvw; i += wvw)
                        {
                            Vector<float> pv = new Vector<float>(playWaveBuffer, i);
                            Vector<float> bv = new Vector<float>(buffer, workBufferOffset + i);
                            (bv + pv * waveMulVec).CopyTo(buffer, workBufferOffset + i);
                        }
                        for (; i < n; i++)
                        {
                            buffer[workBufferOffset + i] += playWaveBuffer[i] * 32768.0f;
                        }
                    }

                    // Fork (docs/specs/browser.md, BR1): the browser's audio preview, mixed in beside the wave preview.
                    if (MixesPreviews) global::ReBuzz.Core.BrowserPreview.MixInto(buzzCore, buffer, workBufferOffset, framesToProcess);

                    // Master Tap
                    buzzCore.MasterTapSamples(buffer, workBufferOffset, framesToProcess * 2);
                    buzzCore.MasterTapSamplesMultiChannel(buffer, workBufferOffset, framesToProcess * 2);
                    // Session View (fork, 1.0): audio takes: resampling records what was just mixed.
                    global::ReBuzz.Core.Session.SessionClipEngine.AfterMix(buzzCore, buffer, workBufferOffset, framesToProcess);

                    // Session View (fork, 0.7): the metronome, after the tap (heard, not recorded).
                    Mark("wave, taps, clip engine");
                    buzzCore.SessionCore.MixMetronome(buffer, workBufferOffset, framesToProcess);
                    Mark("metronome");

                    workBufferOffset += framesToProcess * 2;
                    reminingBuffer -= framesToProcess * 2;

                    subTickInfo.PosInSubTick += framesToProcess;
                    masterInfo.PosInTick += framesToProcess;

                    if (subTickInfo.PosInSubTick >= subTickInfo.SamplesPerSubTick)
                    {
                        subTickInfo.PosInSubTick = 0;
                        subTickInfo.CurrentSubTick++;
                    }

                    if (masterInfo.PosInTick >= masterInfo.SamplesPerTick)
                        EndTick(sync);

                    Mark("tick end (position, session OnTick)");
                    // Update position info in clips
                    UpdateClipPositions(framesToProcess);
                    Mark("clip positions");

                    // Update frame count
                    unchecked { ReBuzzCore.GlobalState.AudioFrame += framesToProcess; }
                    sync.OnFrames(framesToProcess);
                }

                float audioOutMul = 1 / 32768.0f;
                // Vectorised scale to audio output range. Each lane computes the identical
                // single-precision (in[i] * audioOutMul); no reduction, no FMA => bit-exact
                // vs the scalar loop, which the tail below runs verbatim for the remainder.
                Vector<float> audioOutMulVec = new Vector<float>(audioOutMul);
                int vw = Vector<float>.Count;
                int vi = 0;
                for (; vi <= count - vw; vi += vw)
                {
                    Vector<float> v = new Vector<float>(buffer, offset + vi);
                    (v * audioOutMulVec).CopyTo(buffer, offset + vi);
                }
                for (; vi < count; vi++)
                {
                    buffer[offset + vi] = buffer[offset + vi] * audioOutMul; // From Buzz to audio output scale
                }

                // Update sample counters
                unchecked
                {
                    if (ReBuzzCore.GlobalState.ADPlayPos == ReBuzzCore.GlobalState.ADWritePos)
                    {
                        ReBuzzCore.GlobalState.ADWritePos += count / 2;
                    }
                    else
                    {
                        ReBuzzCore.GlobalState.ADPlayPos += count / 2;
                        ReBuzzCore.GlobalState.ADWritePos += count / 2;
                    }
                }

                buzzCore.PerformanceCurrent.EnginePerformanceCount += (Stopwatch.GetTimestamp() - time);

                // Session View (fork, 0.4.1): where the render is, for latency-compensated launches.
                buzzCore.SessionCore.PublishRenderedPosition();

                return count;
            }
        }

        /// <summary>
        /// Audio thread, AudioLock held: the tick ends. The position goes back to 0, the subtick counter too, the song
        /// position moves on and the session clock ticks (a start following a clock waits for the tick that ends on its bar line).
        /// </summary>
        void EndTick(global::ReBuzz.Core.Sync.SyncClock sync)
        {
            var masterInfo = ReBuzzCore.masterInfo;
            masterInfo.PosInTick = 0;

            // Reset subtick counter at tick boundary
            ReBuzzCore.subTickInfo.CurrentSubTick = 0;

            // Advance song position (Buzz behavior). Fork (0.8): a start following
            // a clock waits for the tick that ends on its bar line.
            if (!(sync.StartDue && buzzCore.StartPlaying()))
            {
                if (buzzCore.Playing && buzzCore.SoloClip == null)
                {
                    buzzCore.SongCore.UpdatePlayPosition(1);

                    // Session View (fork): advance the session clock, apply due launches/stops.
                    // UpdatePlayPosition may have stopped the transport at the song end.
                    if (buzzCore.Playing)
                        buzzCore.SessionCore.OnTick(transportJustStarted: false);
                }
            }
            else if (buzzCore.SoloClip == null)
            {
                // Session View (fork): the session clock starts with the transport.
                buzzCore.SessionCore.OnTick(transportJustStarted: true);
            }
        }

        internal float GetGrooveMul()
        {
            // ------------------------------------------------------------
            // GROOVE: Compute effective tick length
            // ------------------------------------------------------------
            float grooveMul = 1.0f;
            var masterInfo = ReBuzzCore.masterInfo;

            if (masterInfo.GrooveSize > 0 && masterInfo.GrooveData != IntPtr.Zero)
            {
                if (buzzCore.SoloClip == null)
                {
                    masterInfo.PosInGroove = buzzCore.SongCore.PlayPosition % masterInfo.GrooveSize;
                }
                else
                {
                    masterInfo.PosInGroove = (buzzCore.SoloClip.PlayPosition / ClipEvent.TimeBase) % masterInfo.GrooveSize;
                }
                int gi = masterInfo.PosInGroove;

                if (gi < 0) gi = 0;
                if (gi >= masterInfo.GrooveSize) gi = masterInfo.GrooveSize - 1;

                unsafe
                {
                    float* gptr = (float*)masterInfo.GrooveData.ToPointer();
                    grooveMul = gptr[gi];
                }
            }

            return grooveMul;
        }

        internal void UpdateMasterParams()
        {
            var masterInfo = ReBuzzCore.masterInfo;
            // Update master params on the next tick
            var master = buzzCore.SongCore.MachinesList[0];
            var masterGlobalParameters = master.ParameterGroupsList[1].ParametersList;
            var bpm = masterGlobalParameters[1].GetValue(0);
            var tpb = masterGlobalParameters[2].GetValue(0);

            if (tpb != masterInfo.TicksPerBeat ||
                bpm != masterInfo.BeatsPerMin)
            {
                buzzCore.BPM = bpm;
                buzzCore.TPB = tpb;
                buzzCore.UpdateMasterInfo();
            }
        }
        internal void UpdateSubTickLength()
        {
            var masterInfo = ReBuzzCore.masterInfo;
            var subTickInfo = ReBuzzCore.subTickInfo;

            if (subTickInfo.PosInSubTick == 0 && subTickInfo.SubTicksPerTick > 0)   // fork (0.6.3): never divide by 0
            {
                var subTickRemainder = masterInfo.SamplesPerTick % subTickInfo.SubTicksPerTick;

                subTickInfo.SamplesPerSubTick = (int)subTickInfo.AverageSamplesPerSubTick;
                subTickInfo.SubTickReminderCounter += subTickRemainder;

                if (subTickInfo.SubTickReminderCounter >= subTickInfo.SubTicksPerTick)
                {
                    subTickInfo.SubTickReminderCounter -= subTickInfo.SubTicksPerTick;
                    subTickInfo.SamplesPerSubTick++;
                }
                ReBuzzCore.masterInfoStructDirty = true;
            }
        }

        /// <summary>Fork: the fraction of a sample the last tick left over (see the tick length).</summary>
        double tickRemainder;

        private void UpdateMasterSamplesPerTick()
        {
            var masterInfo = ReBuzzCore.masterInfo;

            if (masterInfo.PosInTick == 0)
            {
                var ticksPerMin = masterInfo.BeatsPerMin * masterInfo.TicksPerBeat;
                var samplesPerTickRemainder = 60 * masterInfo.SamplesPerSec % ticksPerMin;

                masterInfo.SamplesPerTick = (int)masterInfo.AverageSamplesPerTick;
                masterInfo.SamplesPerTickReminderCounter += samplesPerTickRemainder;

                if (masterInfo.SamplesPerTickReminderCounter >= ticksPerMin)
                {
                    masterInfo.SamplesPerTickReminderCounter -= ticksPerMin;
                    masterInfo.SamplesPerTick++;
                }
            }
        }

        void AddActiveClip(ClipCore clip)
        {
            if (activeClipSet.Add(clip))
            {
                activeClips.Add(clip);
                buzzCore.SongCore.PositionedClips.Add(clip);
            }
        }

        internal void UpdateClipPositions(int sampleCount)
        {
            activeClips.Clear();
            activeClipSet.Clear();

            // Clear the play positions set last time. Fork (0.4.1): only those clips, not every
            // clip of every machine (that was O(song size) per 256-sample block; the result is
            // the same, since only this method and solo playback give clips a position, and
            // both add them to the list).
            var positioned = buzzCore.SongCore.PositionedClips;
            for (int i = 0; i < positioned.Count; i++)
            {
                positioned[i].PlayPosition = int.MinValue;
                positioned[i].SessionTrack = null;
                positioned[i].ArrangementSinceClipStart = int.MinValue;
                positioned[i].ArrangementUntilClipEnd = int.MinValue;
            }
            positioned.Clear();

            if (!buzzCore.Playing)
                return;

            var masterInfo = ReBuzzCore.masterInfo;

            if (buzzCore.SoloClip != null)
            {
                var clip = buzzCore.SoloClip;
                clip.UpdateSoloPlayPosition(sampleCount);
                AddActiveClip(clip);
            }
            else
            {
                var song = buzzCore.SongCore;
                var session = buzzCore.SessionCore;
                int songPlayPosition = song.PlayPosition;
                int posInTickOffset = masterInfo.PosInTick * ClipEvent.TimeBase / masterInfo.SamplesPerTick;
                var sequences = buzzCore.SongCore.SequencesList;

                // Session View (fork): a launched clip plays from where it was launched (not
                // songPosition % length). Session clips go first: a clip has one play position,
                // and when the arrangement of another track holds the same clip, the session
                // clip keeps it (0.4.1; before, whichever track came last won).
                for (int s = 0; s < sequences.Count; s++)
                {
                    var seq = sequences[s];
                    var clip = session.GetPlayingCore(seq);
                    if (clip == null) continue;
                    int clipTick = session.GetClipPosition(seq);
                    if (clipTick >= 0)
                    {
                        clip.PlayPosition = clipTick * ClipEvent.TimeBase + posInTickOffset;
                        clip.SessionTrack = seq;
                        AddActiveClip(clip);
                    }
                }

                for (int s = 0; s < sequences.Count; s++)
                {
                    var seq = sequences[s];
                    // An overridden track ignores its arrangement.
                    // Fork (daw-modes.md AR5): a take lane holds a loop recording's passes; it is never played.
                    if (seq.TakeLane || session.IsArrangementOverridden(seq))
                        continue;

                    // Fork (0.4.1): the event at the song position by binary search over a sorted
                    // snapshot, instead of walking (and allocating an enumerator over) every event
                    // of every sequence each block. Spans are cut at the next event, so only the
                    // last event at or before the position can cover it.
                    var arranged = seq.Arranged;
                    int index = arranged.IndexAtOrBefore(songPlayPosition);
                    if (index >= 0)
                    {
                        int eventTime = arranged.Times[index];
                        var seqEvent = arranged.Events[index];
                        var pc = (seqEvent.Clip as ClipCore);

                        if (songPlayPosition >= eventTime && songPlayPosition < eventTime + seqEvent.Span &&
                            (pc == null || pc.SessionTrack == null))
                        {
                            // Event is playing in sequece
                            if (seqEvent.Type == SequenceEventType.PlayClip &&
                                seqEvent.Clip != null)
                            {
                                int timeBase = ClipEvent.TimeBase;
                                int newClipPos = int.MinValue;
                                // Fork (0.5.1): an event can start partway into its clip.
                                int startTick = songPlayPosition - eventTime + seqEvent.PlayedOffset;

                                // Hack. Clip editor needs to get adjusted position if play position moved by user or control machine
                                if (song.AdjustPositionOnTick && masterInfo.PosInTick == 0)
                                {
                                    newClipPos = startTick * timeBase +
                                        (ReBuzzCore.masterInfo.PosInTick - 1) * timeBase / masterInfo.SamplesPerTick;

                                    if (newClipPos < 0)
                                        newClipPos = int.MinValue;
                                }
                                else
                                {
                                    newClipPos = startTick * timeBase +
                                        (masterInfo.PosInTick * timeBase / masterInfo.SamplesPerTick);
                                }
                                pc.PlayPosition = newClipPos;
                                if (newClipPos != int.MinValue)
                                {
                                    // Fork (neo-audio.md NA2): an audio clip with fades is told where it is in its clip.
                                    if (pc.SessionAudio?.Params is { } audio && audio.Fades.Active)
                                    {
                                        arranged.ClipBounds(index, out int clipStart, out int clipEnd);
                                        pc.ArrangementSinceClipStart = songPlayPosition - clipStart;
                                        pc.ArrangementUntilClipEnd = clipEnd - songPlayPosition;
                                    }
                                    AddActiveClip(pc);
                                }
                            }
                        }
                    }
                }
                if (masterInfo.PosInTick == 0)
                {
                    song.AdjustPositionOnTick = false;
                }
            }
        }

        internal void CallTick()
        {
            // First control, then other?
            foreach (var machine in buzzCore.SongCore.MachinesList)
            {
                // Tick should be inexpensive operation so no tasks?
                // Some old machines don't support subtick
                if (machine.IsControlMachine && (ReBuzzCore.masterInfo.PosInTick == 0 ||
                    (engineSettings.SubTickTiming && ReBuzzCore.subTickInfo.PosInSubTick == 0 && machine.DLL.Info.Version > MachineManager.BUZZ_MACHINE_INTERFACE_VERSION_42 &&
                    !buzzCore.Gear.IsSubTickDisabled(machine))))
                {
                    var workInstance = buzzCore.MachineManager.GetMachineWorkInstance(machine);
                    workInstance.Tick(false, false);
                }
            }

            foreach (var machine in buzzCore.SongCore.MachinesList)
            {
                // Tick should be inexpensive operation so no tasks?
                // Some old machines don't support subtick
                if (!machine.IsControlMachine && (ReBuzzCore.masterInfo.PosInTick == 0 ||
                    (engineSettings.SubTickTiming && ReBuzzCore.subTickInfo.PosInSubTick == 0 && machine.DLL.Info.Version > MachineManager.BUZZ_MACHINE_INTERFACE_VERSION_42 &&
                    !buzzCore.Gear.IsSubTickDisabled(machine))))
                {
                    var workInstance = buzzCore.MachineManager.GetMachineWorkInstance(machine);
                    workInstance.Tick(false, false);
                }
            }
        }

        struct PlayingEventsStruct
        {
            public MachineCore Machine { get; internal set; }
            public int Channel { get; internal set; }
            public int MidiNote { get; internal set; }
            internal ClipEvent Pe { get; set; }
            internal IClip Clip { get; set; }
        }

        readonly List<PlayingEventsStruct> playingEvents = new List<PlayingEventsStruct>(256);   // fork (follow-ups): sized ahead
        internal void UpdateClipColumnEvents(int sampleCount)
        {
            if (!buzzCore.Playing)
            {
                if (playingEvents.Count > 0)
                {
                    // Iterate in reverse so RemoveAt is safe during iteration (and O(1)
                    // at the tail); avoids the ToArray() snapshot allocation.
                    for (int i = playingEvents.Count - 1; i >= 0; i--)
                    {
                        var pes = playingEvents[i];
                        var machine = pes.Machine;
                        buzzCore.MachineManager.SendTrackNoteOff(machine, pes.Channel, pes.MidiNote);
                        playingEvents.RemoveAt(i);
                    }
                }
                return;
            }

            int windowTicks = BlockLength(ReBuzzCore.masterInfo, sampleCount);

            // Send note offs. Iterate in reverse: RemoveAt(i) in a forward loop
            // shifts the next element into slot i and skips it this pass, delaying
            // a due note-off by a chunk or more.
            // Fork (docs/specs/mcp-server.md A1): note-offs due in this block go out before its
            // note-ons, as note-ons go out at the block's start. Upstream sent them a block late
            // and after the note-ons, so a note ending where the next note of the same pitch
            // starts (repeated bass notes, a loop wrap) cut the new note off after ~6 ms.
            for (int i = playingEvents.Count - 1; i >= 0; i--)
            {
                var pes = playingEvents[i];
                var pe = pes.Pe;
                var machine = pes.Machine;

                // Fork: also release notes whose clip stopped (clip stopped or switched, span
                // ended) or jumped back before the note started (loop wrap, relaunch). Upstream
                // only released notes the play position had passed, so those hung.
                int pos = pes.Clip.PlayPosition;
                if (pos == int.MinValue || pe.Time > pos + windowTicks || pe.Time + pe.Duration < pos + windowTicks)
                {
                    buzzCore.MachineManager.SendTrackNoteOff(machine, pes.Channel, pes.MidiNote);
                    playingEvents.RemoveAt(i);
                }
            }

            if (buzzCore.SoloClip != null)
            {
                PlayClipColumnEvents(buzzCore.SoloClip, sampleCount);
            }
            else
            {
                // Fork: play each clip that has a position once - session clips included (G5).
                // Upstream called this for every arranged event, so a clip arranged N times
                // in one sequence sent its MIDI column events N times.
                for (int i = 0; i < activeClips.Count; i++)
                {
                    PlayClipColumnEvents(activeClips[i], sampleCount);
                }
            }
        }

        /// <summary>
        /// Fork (0.6.3): length of the block starting at PosInTick, in clip time (1/240 tick),
        /// as the difference of the positions UpdateClipPositions gives its start and end.
        /// </summary>
        static int BlockLength(MasterInfoExtended masterInfo, int sampleCount)
        {
            int spt = Math.Max(1, masterInfo.SamplesPerTick);
            return (masterInfo.PosInTick + sampleCount) * ClipEvent.TimeBase / spt
                 - masterInfo.PosInTick * ClipEvent.TimeBase / spt;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        void PlayClipColumnEvents(IClip clip, int sampleCount)
        {
            if (clip != null)
            {
                var masterInfo = ReBuzzCore.masterInfo;
                // Fork (0.6.3): the window is this block, [PlayPosition, PlayPosition + its length).
                // PlayPosition already includes the part of the tick before the block; adding
                // PosInTick again made windows overlap, so events late in a tick were sent up to
                // a dozen times. Ends are computed as UpdateClipPositions computes starts, so
                // one block's end is the next block's start: every position is sent exactly once.
                int from = clip.PlayPosition;
                int to = from + BlockLength(masterInfo, sampleCount);

                // Fork (docs/specs/daw-modes.md S3): ramps in engine automation columns move on each
                // tick and subtick, where machines take parameter values. Columns without ramps
                // (every song before them) skip this, so they play exactly as before.
                bool rampPoint = masterInfo.PosInTick == 0 || (engineSettings.SubTickTiming && ReBuzzCore.subTickInfo.PosInSubTick == 0);

                // Fork (0.4.1): the list itself; clip.Columns wraps it in a new read-only
                // collection on every call (per clip per block, on the audio thread).
                IList<IClipColumn> columns = clip is ClipCore core ? core.ColumnsList : clip.Columns;

                for (int i = 0; i < columns.Count; i++)
                {
                    var column = columns[i];
                    if (column.Machine == null)
                        continue;

                    // Fork (0.7): session automation, recorded into a parameter column the engine plays
                    // (clip editors play their own parameter data). Never recorded again.
                    if (column.Type == ClipColumnType.Parameter)
                    {
                        if (column is not ClipColumnCore automation || !automation.EnginePlays || column.Parameter == null)
                            continue;
                        // A ramp sets its value where it changed: a machine isn't told the same value again.
                        if (rampPoint && automation.HasRamps && automation.TryRampValue(from, out int ramped) && column.Parameter.GetValue(column.Track) != ramped)
                            column.Parameter.SetValue(column.Track | (1 << 16), ramped);
                        column.GetEventsInto(from, to, playColumnEvents);
                        for (int e = 0; e < playColumnEvents.Count; e++)
                            column.Parameter.SetValue(column.Track | (1 << 16), playColumnEvents[e].Value);
                        continue;
                    }

                    column.GetEventsInto(from, to, playColumnEvents);
                    bool fineColumn = column.Type == ClipColumnType.MIDI && column is ClipColumnCore { HasFineNotes: true };
                    foreach (var pe in playColumnEvents)
                    {
                        if (column.Type == ClipColumnType.MIDI)
                        {
                            var data = pe.Value;
                            // Fork (FU2b): a note on an exact sample is sent by the block that starts on it (below), not by the block that holds its time unit.
                            if (fineColumn && IsFineNote(data)) continue;
                            SendClipMidi(column.Machine, data);

                            int b = MIDI.DecodeStatus(data);
                            int data1 = MIDI.DecodeData1(data);
                            int data2 = MIDI.DecodeData2(data);
                            int channel = 0;
                            int commandCode = MIDI.ControlChange;

                            if ((b & 0xF0) == 0xF0)
                            {
                                // both bytes are used for command code in this case
                                commandCode = b;
                            }
                            else
                            {
                                commandCode = (b & 0xF0);
                                channel = (b & 0x0F);
                            }

                            if (commandCode == MIDI.NoteOn)
                            {
                                playingEvents.Add(new PlayingEventsStruct()
                                {
                                    Pe = pe,
                                    Clip = clip,
                                    Machine = column.Machine as MachineCore,
                                    Channel = channel,
                                    MidiNote = data1
                                });
                            }
                        }
                    }
                    if (fineColumn) PlayFineNotes(clip, column, from, sampleCount);
                }
            }
        }

        // ------------------------------------------------------------------ Fork (FU2b): notes on an exact sample

        /// <summary>The fraction of a sample the current tick starts after its whole sample (the carry the tick length keeps), 0 when the tick length was not the tempo's.</summary>
        double tickCarryAtStart;

        static bool IsFineNote(int value) => (value & 0xF0) == 0x90 && NoteBits.FineOf(value) != 0;

        /// <summary>
        /// A note of a clip's MIDI column to a machine: a note's Slide flag and fine start (<see cref="NoteBits"/>) are taken off the message, so a machine
        /// is sent the MIDI note it always was, and a machine that knows the flag (<see cref="INoteFlags"/>) is told of it first. Events without either bit
        /// go through unchanged.
        /// </summary>
        void SendClipMidi(IMachine machine, int data)
        {
            if ((data >> 23) != 0 && (data & 0xF0) == 0x90)
            {
                buzzCore.MachineManager.SendMidiInput(machine, NoteBits.Strip(data), false, NoteBits.IsSlide(data));
                return;
            }
            buzzCore.MachineManager.SendMidiInput(machine, data, false);
        }

        /// <summary>
        /// The sample of the current tick a note on an exact sample starts at: its time unit and fine part into the tick, at the tempo's tick length with
        /// the carry the engine's ticks keep (so a note at the beat of a clip sample S sounds at S, not up to a sample before it). A tick that was not the
        /// tempo's (a groove, a nudge, a clock) maps by its own length.
        /// </summary>
        int FineSampleOf(int time, int fine, int tickBase)
        {
            var masterInfo = ReBuzzCore.masterInfo;
            int spt = Math.Max(1, masterInfo.SamplesPerTick);
            double inTick = (time - tickBase) + NoteBits.FractionOf(fine);
            double average = masterInfo.AverageSamplesPerTick;
            double pos = Math.Abs(spt - average) <= 1.0 ? tickCarryAtStart + inTick * average / ClipEvent.TimeBase : inTick * spt / ClipEvent.TimeBase;
            return Math.Clamp((int)Math.Floor(pos + 0.5), 0, spt - 1);
        }

        readonly List<ClipEvent> fineEvents = new List<ClipEvent>(64);

        /// <summary>The block ends where the next note on an exact sample of a playing clip starts, when that is inside it. Audio thread: allocates nothing.</summary>
        int EndAtFineNote(int frames)
        {
            if (!buzzCore.Playing) return frames;
            if (buzzCore.SoloClip != null) return EndAtFineNote(buzzCore.SoloClip, frames);
            for (int i = 0; i < activeClips.Count; i++) frames = EndAtFineNote(activeClips[i], frames);
            return frames;
        }

        int EndAtFineNote(IClip clip, int frames)
        {
            int from = clip.PlayPosition;
            if (from == int.MinValue || frames <= 1) return frames;
            IList<IClipColumn> columns = clip is ClipCore core ? core.ColumnsList : clip.Columns;
            var masterInfo = ReBuzzCore.masterInfo;
            int pos = masterInfo.PosInTick;
            int tickBase = from - pos * ClipEvent.TimeBase / Math.Max(1, masterInfo.SamplesPerTick);
            for (int i = 0; i < columns.Count; i++)
            {
                if (columns[i] is not ClipColumnCore { HasFineNotes: true } column || column.Machine == null) continue;
                column.GetEventsInto(tickBase, tickBase + ClipEvent.TimeBase, fineEvents);
                for (int e = 0; e < fineEvents.Count; e++)
                {
                    var pe = fineEvents[e];
                    if (!IsFineNote(pe.Value)) continue;
                    int at = FineSampleOf(pe.Time, NoteBits.FineOf(pe.Value), tickBase);
                    if (at > pos && at < pos + frames) frames = at - pos;
                }
            }
            return frames;
        }

        /// <summary>Sends the notes on an exact sample that start in this block (on its first sample, as the block was ended there).</summary>
        void PlayFineNotes(IClip clip, IClipColumn column, int from, int sampleCount)
        {
            var masterInfo = ReBuzzCore.masterInfo;
            int pos = masterInfo.PosInTick;
            int tickBase = from - pos * ClipEvent.TimeBase / Math.Max(1, masterInfo.SamplesPerTick);
            ((ClipColumnCore)column).GetEventsInto(tickBase, tickBase + ClipEvent.TimeBase, fineEvents);
            for (int e = 0; e < fineEvents.Count; e++)
            {
                var pe = fineEvents[e];
                if (!IsFineNote(pe.Value)) continue;
                int at = FineSampleOf(pe.Time, NoteBits.FineOf(pe.Value), tickBase);
                if (at < pos || at >= pos + sampleCount) continue;
                SendClipMidi(column.Machine, pe.Value);
                // The note's end is kept by its Time as the player sees it: a block that starts a hair before the note's own unit must not read it as not started.
                var started = pe;
                if (pe.Time > from)
                {
                    started = new ClipEvent(from, pe.Value, pe.Duration + (pe.Time - from));
                }
                playingEvents.Add(new PlayingEventsStruct()
                {
                    Pe = started,
                    Clip = clip,
                    Machine = column.Machine as MachineCore,
                    Channel = MIDI.DecodeStatus(pe.Value) & 0x0F,
                    MidiNote = MIDI.DecodeData1(pe.Value)
                });
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public int ReadWork(float[] buffer, int offset, int workSamplesCount)
        {
            foreach (var m in buzzCore.SongCore.MachinesList)
                m.workDone = false;

            // Iterate machine connection graph staring from Master
            if (buzzCore.SongCore.MachinesList.Count == 0)
                return workSamplesCount;
            var master = buzzCore.SongCore.MachinesList[0];

            // Fork (audio hygiene): a job for every dispatch this buffer can make (each machine
            // once, each input once), made once and reused (RenderJobs).
            Mark("ReadWork: work flags");
            if (multiThreadingEnabled)
                renderJobs.BeginBuffer(RenderCapacity());
            Mark("ReadWork: render jobs");

            if (!multiThreadingEnabled)
            {
                if (engineSettings.UseCachedWorkOrder)
                    HandleWorkAlgorithmSingleThreadCached(master, workSamplesCount);
                else
                    HandleWorkAlgorithmSingleThread(master, workSamplesCount);
            }
            else if (algorithm == 0)
            {
                if (engineSettings.UseCachedWorkOrder)
                    HandleWorkAlgorithmGroupsCached(master, workSamplesCount);
                else
                    HandleWorkAlgorithmGroups(master, workSamplesCount);
            }
            else if (algorithm == 1)
            {
                // Recursive processing of audio paths
                HandleWorkAlgorithmRecursive(master, workSamplesCount);
            }
            else if (algorithm == 2)
            {
                if (engineSettings.UseCachedWorkOrder && b2Enabled)
                    HandleWorkAlgorithm2Dependency(master, workSamplesCount);
                else if (engineSettings.UseCachedWorkOrder)
                    HandleWorkAlgorithm2Cached(master, workSamplesCount);
                else
                    HandleWorkAlgorithm2(master, workSamplesCount);
            }

            Mark("ReadWork: algorithm");
            // Mix all to single L + R signal
            Sample[] samples = master.GetStereoSamples(workSamplesCount);
            for (int i = 0; i < workSamplesCount; i++)
            {
                buffer[offset + i * 2] = samples[i].L * (float)buzzCore.MasterVolume;
                buffer[offset + i * 2 + 1] = samples[i].R * (float)buzzCore.MasterVolume;
            }

            Mark("ReadWork: master mix");
            master.UpdateIsActive();

            return workSamplesCount;
        }

        /// <summary>
        /// Fork (0.6.3): the work set's first machine through its own struct enumerator. LINQ's
        /// First() boxed one (40 bytes per call, once or twice per block) unless the JIT's
        /// profile-guided optimisation happened to remove the box: that was the allocation test
        /// failing now and then since 0.4.1.
        /// </summary>
        MachineCore FirstOfWorkSet()
        {
            foreach (var m in workSet)
                return m;
            return null;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private void HandleWorkAlgorithmGroups(MachineCore master, int workSamplesCount)
        {
            while (true)
            {
                workSet.Clear();

                // 1. Get machines that can be processed
                CollectEditorMachinesThatCanWork();
                HandleWorkList(workSamplesCount);
                CollectControlMachinesThatCanWork();
                HandleWorkList(workSamplesCount);
                CollectMachinesThatCanWork(master);

                if (workSet.Count == 1 && FirstOfWorkSet().DLL.Info.Type == MachineType.Master) // Master
                {
                    break;
                }

                // If workList.Count == 1 then call work from this thread
                if (workSet.Count == 1)
                {
                    var machine = FirstOfWorkSet();

                    // Call work and update machine activity flag

                    var workInstance = buzzCore.MachineManager.GetMachineWorkInstance(machine);
                    workInstance.TickAndWork(workSamplesCount, true);

                    machine.workDone = true;
                }
                else
                {
                    dispatchSamples = workSamplesCount;
                    int n = FillAndSortDesc();
                    RunAll(workOneGroups, sortScratch, n);
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        internal void HandleWorkAlgorithmRecursive(MachineCore master, int numRead)
        {
            recursiveSamples = numRead;
            workSet.Clear();

            // 1. Get machines that can be processed
            CollectEditorMachinesThatCanWork();
            HandleWorkList(numRead);
            CollectControlMachinesThatCanWork();
            HandleWorkList(numRead);

            // Recursively go through the rest
            HandleWorkRecursive(master, numRead);
        }

        private readonly EngineSettings engineSettings;

        // Fork (audio hygiene): dispatch without allocating (RenderJobs): the jobs, the join the
        // lists and groups wait on, and the jobs a list or group queued (audio thread only).
        readonly RenderJobs renderJobs = new RenderJobs();
        readonly RenderJoin listJoin = new RenderJoin();
        RenderJobs.Job[] listJobs = new RenderJobs.Job[64];
        private readonly Action<object> workOneRecursive;
        private int recursiveSamples;

        /// <summary>Dispatches this buffer can make: each machine once (lists, groups) and each input once (recursive).</summary>
        int RenderCapacity()
        {
            var machines = buzzCore.SongCore.MachinesList;
            int n = machines.Count + 1;
            for (int i = 0; i < machines.Count; i++)
                n += machines[i].AllInputs.Count + (machines[i].NoteNode?.Sources.Length ?? 0);
            return n;
        }

        /// <summary>
        /// Runs <paramref name="body"/> for <paramref name="items"/>[0..<paramref name="n"/>) on the
        /// render threads and waits for them all, helping with those not yet started (Task.WaitAll's
        /// inlining). Audio thread.
        /// </summary>
        void RunAll(Action<object> body, MachineCore[] items, int n)
        {
            if (listJobs.Length < n)
                listJobs = new RenderJobs.Job[Math.Max(n, listJobs.Length * 2)];
            listJoin.Begin(n);
            for (int i = 0; i < n; i++)
                listJobs[i] = renderJobs.Queue(body, items[i], listJoin);
            for (int i = n - 1; i >= 0; i--)
            {
                listJobs[i]?.TryRun();
                listJobs[i] = null;
            }
            listJoin.Wait();
        }

        // Interim §5: reused scratch + cached non-capturing dispatch delegates
        // (kills per-chunk OrderByDescending alloc and per-task display-class capture).
        private MachineCore[] sortScratch = new MachineCore[64];
        private int dispatchSamples;
        private readonly Action<object> workOneList;
        private readonly Action<object> workOneGroups;

        // Copy workSet into sortScratch and stable-descending insertion-sort by
        // performanceLastCount. Only one algorithm path runs per ReadWork (single
        // audio thread), so a single shared scratch is safe.
        private int FillAndSortDesc()
        {
            int n = workSet.Count;
            if (sortScratch.Length < n)
                sortScratch = new MachineCore[Math.Max(n, sortScratch.Length * 2)];

            int i = 0;
            foreach (var m in workSet)
                sortScratch[i++] = m;

            for (int a = 1; a < n; a++)
            {
                var key = sortScratch[a];
                long kc = key.performanceLastCount;
                int b = a - 1;
                while (b >= 0 && sortScratch[b].performanceLastCount < kc)
                {
                    sortScratch[b + 1] = sortScratch[b];
                    b--;
                }
                sortScratch[b + 1] = key;
            }
            return n;
        }

        // HandleWorkList body: work only; caller sets workDone on the dispatch thread.
        private void WorkOneList(object state)
        {
            var machine = (MachineCore)state;
            var workInstance = buzzCore.MachineManager.GetMachineWorkInstance(machine);
            workInstance.TickAndWork(dispatchSamples, true);
        }

        // Groups body: guard + set workDone inside, matching the original lambda.
        private void WorkOneGroups(object state)
        {
            var machine = (MachineCore)state;
            if (machine.workDone)
                return;
            var workInstance = buzzCore.MachineManager.GetMachineWorkInstance(machine);
            workInstance.TickAndWork(dispatchSamples, true);
            machine.workDone = true;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        void HandleWorkList(int numRead)
        {
            dispatchSamples = numRead;
            int n = 0;
            if (sortScratch.Length < workSet.Count)
                sortScratch = new MachineCore[Math.Max(workSet.Count, sortScratch.Length * 2)];
            foreach (var machine in workSet)
            {
                sortScratch[n++] = machine;
                machine.workDone = true;
            }
            RunAll(workOneList, sortScratch, n);
            workSet.Clear();
        }

        // Recursive body: an input's branch, on a render thread or the waiting one.
        private void WorkOneRecursive(object state) => HandleWorkRecursive((MachineCore)state, recursiveSamples);

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        internal void HandleWorkRecursive(MachineCore machine, int numRead)
        {
            lock (machine.workLock)
            {
                // Was work called for this machine already?
                if (machine.workDone)
                    return;

                // Process most time consuming branches first (a stable sort, as OrderByDescending
                // was). Fork (audio hygiene): into the machine's own scratch, each input's branch
                // a job made once (RenderJobs), not a Task, a closure and LINQ's sorter per input.
                var inputs = machine.AllInputs;
                int audioCount = inputs.Count;
                var noteSources = machine.NoteNode?.Sources ?? ReBuzz.Core.NoteWires.NoteNode.None;     // fork (note-wires.md): a note source works before its targets
                int count = audioCount + noteSources.Length;
                if (machine.workInputs.Length < count)
                {
                    int size = Math.Max(count, machine.workInputs.Length * 2);
                    machine.workInputs = new MachineCore[size];
                    machine.workInputKeys = new long[size];
                    machine.workJobs = new RenderJobs.Job[size];
                }
                var order = machine.workInputs;
                var keys = machine.workInputKeys;
                for (int i = 0; i < count; i++)
                {
                    var source = i < audioCount ? inputs[i].Source as MachineCore : noteSources[i - audioCount];
                    long key = source.performanceBranchCount;
                    int b = i - 1;
                    while (b >= 0 && keys[b] < key)
                    {
                        order[b + 1] = order[b];
                        keys[b + 1] = keys[b];
                        b--;
                    }
                    order[b + 1] = source;
                    keys[b + 1] = key;
                }

                // Was work called for the input's machine already?
                int pending = 0;
                for (int i = 0; i < count; i++)
                    if (!order[i].workDone)
                        order[pending++] = order[i];

                if (pending > 0)
                {
                    // Handle inputs, then wait for them all (helping with those not yet started).
                    var join = machine.workJoin;
                    var jobs = machine.workJobs;
                    join.Begin(pending);
                    for (int i = 0; i < pending; i++)
                        jobs[i] = renderJobs.Queue(workOneRecursive, order[i], join);
                    for (int i = pending - 1; i >= 0; i--)
                    {
                        jobs[i]?.TryRun();
                        jobs[i] = null;
                    }
                    join.Wait();
                }
                for (int i = 0; i < count; i++)
                    order[i] = null;

                // All inputs handled (if any)

                // Call work and update machine activity flag
                var workInstance = buzzCore.MachineManager.GetMachineWorkInstance(machine);
                workInstance.TickAndWork(numRead, true);

                // Count overall branch process time
                machine.performanceBranchCount = machine.performanceLastCount;
                foreach (var input in machine.AllInputs)
                {
                    machine.performanceBranchCount += (input.Source as MachineCore).performanceBranchCount;
                }
                for (int i = 0; i < noteSources.Length; i++)
                    machine.performanceBranchCount += noteSources[i].performanceBranchCount;

                machine.workDone = true;
            }

            // Some machines report the active state wrong, double check
            machine.IsActive = machine.GetActivity(numRead);
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private void HandleWorkAlgorithm2(MachineCore master, int workSamplesCount)
        {
            workEngine.PrepareEngine(workSamplesCount);
            while (true)
            {
                workSet.Clear();

                // 1. Get machines that can be processed
                CollectEditorMachinesThatCanWork();
                HandleWorkList(workSamplesCount);
                CollectControlMachinesThatCanWork();
                HandleWorkList(workSamplesCount);
                CollectMachinesThatCanWork(master);

                if ((workSet.Count == 1) && (FirstOfWorkSet().DLL.Info.Type == MachineType.Master)) // Master
                {
                    break;
                }

                int n = FillAndSortDesc();
                for (int s = 0; s < n; s++)
                {
                    var machine = sortScratch[s];
                    // Add work instances to be processed
                    var workInstance = buzzCore.MachineManager.GetMachineWorkInstance(machine);
                    workEngine.AddWork(workInstance);
                    machine.workDone = true;
                }

                // Notify workEngine that all jobs are added and processing can start. This way we can be sure that
                // all threads are properly finished
                workEngine.AllJobsAdded();

                // Wait all tasks to complete
                if (workSet.Count > 0)
                {
                    var jobs = workEngine.AllDoneEvent();
                    jobs.WaitOne();
                }

                if (stopped)
                {
                    break;
                }
            }
        }

        // ===== #107 prototype: cached topological work order =====
        // Gated by engineSettings.UseCachedWorkOrder. Shares the cache build
        // (CachedWorkOrder) across dispatch styles; only consumption differs.
        // Algorithm 1 (Recursive) is intentionally untouched: it has no per-chunk
        // re-scan, so the cache does not apply to it.

        private readonly CachedWorkOrder cachedOrder = new CachedWorkOrder();

        // Runs on the audio thread under AudioLock (held for the whole buffer),
        // so the rebuild can never race a topology mutation. Rebuild is lazy:
        // at most one rebuild per buffer, and only when the topology changed.
        /// <summary>UI thread: builds the cached order after a topology change (under AudioLock), so the audio thread's next buffer doesn't allocate it.</summary>
        internal void PrebuildOrder()
        {
            if (!engineSettings.UseCachedWorkOrder) return;
            lock (ReBuzzCore.AudioLock)
            {
                var order = GetOrBuildOrder();
                // The work instances (a few dozen KB of buffers each, made on first use) and the
                // dependency graph the audio thread would otherwise build on its first buffer.
                var machines = buzzCore.SongCore.MachinesList;
                for (int i = 0; i < machines.Count; i++)
                    buzzCore.MachineManager.GetMachineWorkInstance(machines[i]);
                if (multiThreadingEnabled && algorithm == 2 && b2Enabled)
                    B2EnsureGraph(order);
            }
        }

        private CachedWorkOrder GetOrBuildOrder()
        {
            var song = buzzCore.SongCore;
            long gen = buzzCore.TopologyGeneration;
            if (cachedOrder.BuiltGeneration != gen ||
                cachedOrder.BuiltMachineCount != song.MachinesList.Count ||
                // Self-heal a stale EMPTY order: if the cache was built mid-load off a
                // not-yet-wired graph (empty audio cone), it would otherwise stick until
                // the machine count next changes. Rebuild while AudioWaves is empty but
                // audio machines exist (count beyond prefix + Master), so it recovers on
                // the next chunk once connections resolve.
                (cachedOrder.AudioWaves.Length == 0 &&
                 song.MachinesList.Count > cachedOrder.EditorPrefix.Length + cachedOrder.ControlPrefix.Length + 1))
            {
                cachedOrder.Rebuild(song);
                cachedOrder.BuiltGeneration = gen;
            }
            return cachedOrder;
        }

        // Copy a wave into sortScratch and stable-descending insertion-sort by
        // performanceLastCount (kept per-chunk/dynamic, like FillAndSortDesc).
        private int FillAndSortDescFrom(MachineCore[] wave)
        {
            int n = wave.Length;
            if (sortScratch.Length < n)
                sortScratch = new MachineCore[Math.Max(n, sortScratch.Length * 2)];

            for (int i = 0; i < n; i++)
                sortScratch[i] = wave[i];

            for (int a = 1; a < n; a++)
            {
                var key = sortScratch[a];
                long kc = key.performanceLastCount;
                int b = a - 1;
                while (b >= 0 && sortScratch[b].performanceLastCount < kc)
                {
                    sortScratch[b + 1] = sortScratch[b];
                    b--;
                }
                sortScratch[b + 1] = key;
            }
            return n;
        }

        // Dispatch a prefix partition (editors or controls) as one parallel
        // batch + barrier, mirroring CollectEditor/Control + HandleWorkList.
        // Ready is re-tested here (a native crash can clear it mid-buffer).
        private void DispatchPrefixCached(MachineCore[] prefix, int numRead)
        {
            workSet.Clear();
            foreach (var m in prefix)
                if (m.Ready && !m.workDone)
                    workSet.Add(m);

            if (workSet.Count > 0)
                HandleWorkList(numRead); // dispatches workSet, sets workDone, clears workSet
            else
                workSet.Clear();
        }

        // ==== Dependency-driven dispatch (#107) ==================================
        // Replaces the per-DAG-level barrier loop with ONE barrier per buffer. A machine
        // starts the instant its own inputs are done rather than when its whole level is,
        // so workers stay fed across what used to be wave boundaries.
        //
        // Used only when the cached order is valid AND its self-check passed; anything
        // unexpected falls back to the wave path, which is unchanged.
        private bool b2Installed;
        private long b2InstalledGeneration = long.MinValue;
        private int b2InstalledCount = -1;
        private bool b2Enabled = true;

        // The dispatcher's wait is bounded. A correct buffer completes in well under a
        // millisecond, so 2s is absurdly generous - the point is that a completion bug
        // degrades into a fallback plus a recorded diagnostic rather than freezing the
        // audio thread. (The completion invariant is enforced by construction in
        // WorkThreadEngine and the graph is validated by CachedWorkOrder.SelfCheck, so
        // this should be unreachable; it is cheap insurance, not a substitute.)
        private const int B2_WAIT_MS = 2000;
        internal static int B2StallCount;
        internal static string B2LastStall = "(none)";

        // Build the engine-side graph once per topology, not per buffer.
        private bool B2EnsureGraph(CachedWorkOrder order)
        {
            if (order.HasCycle || order.SelfCheckFailed || order.Cone.Length == 0)
                return false;

            if (b2Installed
                && b2InstalledGeneration == order.BuiltGeneration
                && b2InstalledCount == order.BuiltMachineCount)
                return true;

            var items = new MachineWorkInstance[order.Cone.Length];
            for (int i = 0; i < order.Cone.Length; i++)
                items[i] = buzzCore.MachineManager.GetMachineWorkInstance(order.Cone[i]);

            workEngine.B2SetGraph(items, order.Indeg, order.Succ);
            b2Installed = true;
            b2InstalledGeneration = order.BuiltGeneration;
            b2InstalledCount = order.BuiltMachineCount;
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private void HandleWorkAlgorithm2Dependency(MachineCore master, int workSamplesCount)
        {
            var order = GetOrBuildOrder();
            if (!B2EnsureGraph(order))
            {
                HandleWorkAlgorithm2Cached(master, workSamplesCount);
                return;
            }

            workEngine.PrepareEngine(workSamplesCount);

            // Prefix unchanged: editors, then controls, before the audio cone.
            DispatchPrefixCached(order.EditorPrefix, workSamplesCount);
            DispatchPrefixCached(order.ControlPrefix, workSamplesCount);

            // The wave path marks workDone as it dispatches and other code reads it, so we
            // mark the same set. Every cone machine runs this buffer, so marking up front
            // is equivalent.
            var cone = order.Cone;
            for (int i = 0; i < cone.Length; i++)
                cone[i].workDone = true;

            if (stopped)
                return;

            if (!workEngine.B2StartBuffer(order.Seed, workSamplesCount))
                return;

            workEngine.AllJobsAdded();

            // ONE barrier for the whole buffer (the wave path takes one per level).
            if (!workEngine.AllDoneEvent().WaitOne(B2_WAIT_MS))
            {
                System.Threading.Interlocked.Increment(ref B2StallCount);
                B2LastStall = workEngine.B2DescribePending();

                // Drop to the wave path for the rest of the session rather than risk
                // stalling again on the next buffer.
                workEngine.B2Disable();
                b2Installed = false;
                b2Enabled = false;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private void HandleWorkAlgorithm2Cached(MachineCore master, int workSamplesCount)
        {
            var order = GetOrBuildOrder();
            if (order.HasCycle)
            {
                // Deterministic fallback: legacy walk (its CanConnect gate keeps
                // valid songs acyclic; this only fires on a malformed graph).
                HandleWorkAlgorithm2(master, workSamplesCount);
                return;
            }

            workEngine.PrepareEngine(workSamplesCount);

            DispatchPrefixCached(order.EditorPrefix, workSamplesCount);
            DispatchPrefixCached(order.ControlPrefix, workSamplesCount);

            foreach (var wave in order.AudioWaves)
            {
                if (stopped)
                    break;

                int n = FillAndSortDescFrom(wave);

                // A one-machine wave has no intra-wave parallelism to gain, so the
                // AddWork/AllJobsAdded/WaitOne barrier round-trip is pure overhead.
                // Run it inline on the dispatch thread instead (bit-neutral: same
                // TickAndWork, same workDone). Mirrors HandleWorkAlgorithmGroupsCached.
                if (n == 1)
                {
                    var machine = sortScratch[0];
                    var workInstance = buzzCore.MachineManager.GetMachineWorkInstance(machine);
                    workInstance.TickAndWork(workSamplesCount, true);
                    machine.workDone = true;
                    continue;
                }

                for (int s = 0; s < n; s++)
                {
                    var machine = sortScratch[s];
                    var workInstance = buzzCore.MachineManager.GetMachineWorkInstance(machine);
                    workEngine.AddWork(workInstance);
                    machine.workDone = true;
                }

                workEngine.AllJobsAdded();
                if (n > 0)
                    workEngine.AllDoneEvent().WaitOne();
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private void HandleWorkAlgorithmGroupsCached(MachineCore master, int workSamplesCount)
        {
            var order = GetOrBuildOrder();
            if (order.HasCycle)
            {
                HandleWorkAlgorithmGroups(master, workSamplesCount);
                return;
            }

            // Groups uses no workEngine (it is null for algorithm 0); prefix and
            // waves dispatch on the render threads (RenderJobs) and wait for them all,
            // matching the legacy path. workOneGroups guards/sets workDone.
            DispatchPrefixCached(order.EditorPrefix, workSamplesCount);
            DispatchPrefixCached(order.ControlPrefix, workSamplesCount);

            foreach (var wave in order.AudioWaves)
            {
                int n = FillAndSortDescFrom(wave);
                if (n == 1)
                {
                    var machine = sortScratch[0];
                    var workInstance = buzzCore.MachineManager.GetMachineWorkInstance(machine);
                    workInstance.TickAndWork(workSamplesCount, true);
                    machine.workDone = true;
                }
                else if (n > 1)
                {
                    dispatchSamples = workSamplesCount;
                    RunAll(workOneGroups, sortScratch, n);
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private void HandleWorkAlgorithmSingleThreadCached(MachineCore master, int workSamplesCount)
        {
            var order = GetOrBuildOrder();
            if (order.HasCycle)
            {
                HandleWorkAlgorithmSingleThread(master, workSamplesCount);
                return;
            }

            // Controls-first prefix (Ready-gated), then audio waves in topo order.
            // This also tightens the legacy single-thread path, which works
            // editors/controls/audio together in HashSet order with no guaranteed
            // controls-before-generators ordering.
            WorkSerialCached(order.EditorPrefix, workSamplesCount, readyGated: true);
            WorkSerialCached(order.ControlPrefix, workSamplesCount, readyGated: true);
            foreach (var wave in order.AudioWaves)
                WorkSerialCached(wave, workSamplesCount, readyGated: false);
        }

        private void WorkSerialCached(MachineCore[] list, int numRead, bool readyGated)
        {
            foreach (var m in list)
            {
                if (m.workDone)
                    continue;
                if (readyGated && !m.Ready)
                    continue;
                var workInstance = buzzCore.MachineManager.GetMachineWorkInstance(m);
                workInstance.TickAndWork(numRead, true);
                m.workDone = true;
            }
        }
        // ===== end #107 prototype =====

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private void HandleWorkAlgorithmSingleThread(MachineCore master, int workSamplesCount)
        {
            while (true)
            {
                workSet.Clear();

                // 1. Get machines that can be processed
                CollectEditorMachinesThatCanWork();
                CollectControlMachinesThatCanWork();
                CollectMachinesThatCanWork(master);

                if (workSet.Count == 1 && FirstOfWorkSet().DLL.Info.Type == MachineType.Master) // Master
                {
                    break;
                }

                foreach (var machine in workSet)
                {
                    var workInstance = buzzCore.MachineManager.GetMachineWorkInstance(machine);
                    workInstance.TickAndWork(workSamplesCount, true);
                    machine.workDone = true;
                }
            }
        }

        private void CollectMachinesThatCanWork(MachineCore machine)
        {
            bool machineCanWork = true;
            foreach (var input in machine.AllInputs)
            {
                var sourceMachine = input.Source as MachineCore;

                // Was work called for this machine already?
                if (!sourceMachine.workDone)
                {
                    machineCanWork = false;
                    CollectMachinesThatCanWork(sourceMachine);
                }
            }

            // Fork (note-wires.md): the machines that send it notes work first, whatever the audio graph alone says.
            var noteSources = machine.NoteNode?.Sources;
            if (noteSources != null)
                for (int i = 0; i < noteSources.Length; i++)
                {
                    var src = noteSources[i];
                    if (!src.workDone)
                    {
                        machineCanWork = false;
                        CollectMachinesThatCanWork(src);
                    }
                }

            if (machineCanWork)
            {
                workSet.Add(machine);
            }
        }
        private void CollectEditorMachinesThatCanWork()
        {
            foreach (var mac in (buzzCore.Song as SongCore).MachinesList)
            {
                var machine = mac;
                // Was work called for this editor machine already?
                // Fork (audio hygiene): a bit test; HasFlag boxes in unoptimized (tier-0, Debug) code.
                if ((machine.DLL.Info.Flags & MachineInfoFlags.CONTROL_MACHINE) != 0 && machine.Hidden && !machine.workDone && machine.Ready)
                {
                    workSet.Add(machine);
                }
            }
        }

        private void CollectControlMachinesThatCanWork()
        {
            // Iterate the backing list directly instead of the Machines facade,
            // which allocates via Where(...).Cast<IMachine>().ToReadOnlyCollection()
            // on every access. The facade filters !Hidden && Ready; that predicate
            // is inlined here (Ready was already re-tested below) so the visible
            // set is identical to the previous facade-based loop.
            foreach (var machine in (buzzCore.Song as SongCore).MachinesList)
            {
                // Was work called for this control machine already?
                if (!machine.Hidden && (machine.DLL.Info.Flags & MachineInfoFlags.CONTROL_MACHINE) != 0 && !machine.workDone && machine.Ready)
                {
                    workSet.Add(machine);
                }
            }
        }

        private void CollectInputMachines(MachineCore machine)
        {
            foreach (var input in machine.AllInputs)
            {
                var sourceMachine = input.Source as MachineCore;
                workSet.Add(machine);
            }
        }

        /// <summary>Fork (AUD2 CR12, ENG-14): the same as <see cref="Stop"/>, so a manager is let go with <c>using</c>: it no longer listens for topology changes.</summary>
        public void Dispose() => Stop();

        /// <summary>Stopped (or disposed): it outputs silence and no longer listens. A test that kept one asks, to make a new one.</summary>
        internal bool IsStopped => stopped;

        internal void Stop()
        {
            stopped = true;
            // Fork (AUD2 CR2, ENG-7): the notes this manager has sounding get their note-off. The list is the manager's own, and a
            // device reopened (F12, a driver change) makes a new manager: those notes would otherwise sound for ever. Under
            // AudioLock, which waits for a callback in progress (the stopped flag keeps the next one from touching the list).
            lock (ReBuzzCore.AudioLock)
            {
                for (int i = playingEvents.Count - 1; i >= 0; i--)
                {
                    var pes = playingEvents[i];
                    buzzCore.MachineManager.SendTrackNoteOff(pes.Machine, pes.Channel, pes.MidiNote);
                    playingEvents.RemoveAt(i);
                }
            }
            // Fork (fix/long-session-slowdown): the manager no longer builds orders. A render makes one of its own, and left
            // subscribed each one stayed alive with its cached order (and every machine in it, deleted ones too), and every
            // topology change rebuilt the order of all of them: a long session slowed down and grew with each render.
            buzzCore.PrebuildWorkOrder -= PrebuildOrder;
            workSet.Clear();
        }

        internal static void SpeedDown(float[] buffer, int offset, int count, float[] sBuffer, int sCount, bool SpeedAdjustLinear)
        {
            float step = sCount / (float)count;
            float pos = 0;

            // Linear interpolation. FIXME
            for (int i = 0; i < count; i += 2)
            {
                if (SpeedAdjustLinear)
                {
                    int index = (int)pos * 2; // Stereo
                    float t = pos - (int)pos; // pos between x1 & x2

                    float x0 = sBuffer[index];
                    float x1 = index < sBuffer.Length - 2 ? sBuffer[index + 2] : x0;
                    float k = x1 - x0;

                    buffer[offset + i] = x0 + t * k;

                    index++;
                    x0 = sBuffer[index];
                    x1 = index < sBuffer.Length - 2 ? sBuffer[index + 2] : x0;
                    k = x1 - x0;

                    buffer[offset + i + 1] = x0 + t * k;

                    pos += step;
                }
                else
                {
                    int index = (int)pos * 2; // Stereo
                    float t = pos - (int)pos; // pos between x1 & x2

                    // Left
                    float x0 = index < 2 ? 0 : sBuffer[index - 2];
                    float x1 = sBuffer[index];
                    float x2 = index < sBuffer.Length - 2 ? sBuffer[index + 2] : x1;
                    float x3 = index < sBuffer.Length - 4 ? sBuffer[index + 4] : x2;

                    buffer[offset + i] = InterpolateHermite(x0, x1, x2, x3, t);

                    // Right
                    index++;
                    x0 = index < 2 ? 0 : sBuffer[index - 2];
                    x1 = sBuffer[index];
                    x2 = index < sBuffer.Length - 2 ? sBuffer[index + 2] : x1;
                    x3 = index < sBuffer.Length - 4 ? sBuffer[index + 4] : x2;

                    buffer[offset + i + 1] = InterpolateHermite(x0, x1, x2, x3, t);

                    pos += step;
                }
            }
        }

        internal static float InterpolateHermite(float x0, float x1, float x2, float x3, float t)
        {
            float diff = x1 - x2;
            float c1 = x2 - x0;
            float c3 = x3 - x0 + 3 * diff;
            float c2 = -(2 * diff + c1 + c3);
            return 0.5f * ((c3 * t + c2) * t + c1) * t + x1;
        }
    }
}
