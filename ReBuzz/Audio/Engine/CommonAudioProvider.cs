using Buzz.MachineInterface;
using BuzzGUI.Common;
using BuzzGUI.Common.Settings;
using BuzzGUI.Interfaces;
using ReBuzz.Audio.BurstProtection;
using ReBuzz.Common;
using ReBuzz.Core;
using System;
using System.Threading;

namespace ReBuzz.Audio.Engine
{
    internal class CommonAudioProvider
    {
        readonly WorkManager workManager;
        private readonly ReBuzzCore buzz;

        WorkThreadEngine workEngine;
        
        bool stopped;
        private readonly float[] threadBuffer;
        private readonly float[][] threadBufferChannel;
        private readonly float[] fillBuffer;
        internal readonly float[][] fillBufferChannel;
        int threadBufferWriteOffset = 0;
        int threadBufferFillLevel = 0;
        int threadBufferReadOffset = 0;
        private int fillBufferNeed;
        private readonly int outputChannels;
        private readonly int threadBufferSize;
        readonly EAudioThreadType threadType;

        // Deadline-miss instrument (read by PP2 via ReBuzzCore accessors).
        readonly System.Diagnostics.Stopwatch deadlineSw = System.Diagnostics.Stopwatch.StartNew();
        readonly double deadlineTicksToMs = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        readonly int deadlineSampleRate;
        const double DeadlineWarmupMs = 1000.0;   // ignore startup priming misses

        BurstProtectionEngine audioBurstProtection;
        readonly BurstProtectionEngine[] audioBurstProtectionChannel;
        readonly int maxStereoChannelCount = 32;
        public int MaxStereoChannelCount => maxStereoChannelCount;
        internal int BufferSizeSamples => fillBuffer.Length;
        internal volatile int OutputPair;

        public CommonAudioProvider(
          ReBuzzCore buzzCore,
          EngineSettings engineSettings,
          int sampleRate,
          int channels,
          int bufferSize,
          bool doubleBuffer, IRegistryEx registryEx)
        {
            this.buzz = buzzCore;
            buzzCore.SelectedAudioDriverSampleRate = sampleRate;
            this.outputChannels = channels;
            deadlineSampleRate = sampleRate;

            threadBufferSize = bufferSize < 16 ? 16 : bufferSize * 2; // Stereo
            int size = doubleBuffer ? threadBufferSize * 2 : threadBufferSize; // Double buffer

            threadBuffer = new float[size];
            fillBuffer = new float[size];

            fillBufferChannel = new float[maxStereoChannelCount][];
            for (int i = 0; i < maxStereoChannelCount; i++)
                fillBufferChannel[i] = new float[size];

            threadBufferChannel = new float[maxStereoChannelCount][];
            for (int i = 0; i < maxStereoChannelCount; i++)
                threadBufferChannel[i] = new float[size];

            long processorAffinityMask = registryEx.Read("ProcessorAffinity", 0xFFFFFFFF, "Settings");

            int processorCount = Environment.ProcessorCount;
            int numAudioThreads = 0;
            for (int i = 0; i < processorCount; i++)
            {
                if ((processorAffinityMask & (1L << i)) != 0)
                {
                    numAudioThreads++;
                }
            }

            int algorithm = registryEx.Read("WorkAlgorithm", 1, "Settings");
            int threadCount = registryEx.Read("AudioThreads", 4, "Settings");

            if (!(algorithm == 0 || algorithm == 1))
            {
                workEngine = new WorkThreadEngine(threadCount);
                workEngine.Start();
            }

            audioBurstProtection = new BurstProtectionEngine(buzz, true);
            audioBurstProtectionChannel = new BurstProtectionEngine[maxStereoChannelCount];
            audioBurstProtectionChannel[0] = audioBurstProtection;
            for (int i = 1; i < maxStereoChannelCount; i++)
                audioBurstProtectionChannel[i] = new BurstProtectionEngine(buzz, true);

            workManager = new WorkManager(buzzCore, workEngine, algorithm, engineSettings) { MixesPreviews = true };   // Fork (AUD2 CR12, ENG-12): the device's manager plays the previews

            threadType = (EAudioThreadType)registryEx.Read("AudioThreadType", 0, "Settings");

            multimediaTimer = new MultimediaTimer() { Interval = 1 };
            multimediaTimer.Elapsed += (o, e) =>
            {
                lock (bufferLock)
                {
                    int readSize = threadBuffer.Length - threadBufferFillLevel;
                    if (readSize > 0)
                    {
                        FillTheBuffer(readSize);
                    }
                }
            };

            // The fill thread runs on the Windows multimedia timer (winmm): Windows only.
            if (Global.EngineSettings.AudioBufferFillThread && OperatingSystem.IsWindows())
            {
                multimediaTimer.Start();
            }
        }

        MultimediaTimer multimediaTimer;

        public void ClearBuffer()
        {
            Array.Clear(threadBuffer, 0, threadBuffer.Length);
            for (int i = 1; i < maxStereoChannelCount; i++)
                Array.Clear(threadBufferChannel[i], 0, threadBufferChannel[i].Length);
            fillBufferNeed = 0;
            threadBufferReadOffset = 0;
            threadBufferFillLevel = 0;
            threadBufferWriteOffset = 0;
        }

        internal void ClearChannels()
        {
            int activePairs = Math.Min(maxStereoChannelCount, (Math.Max(outputChannels, buzz.MasterTapChannelCount) + 1) / 2);
            for (int i = 1; i < activePairs; i++)
            {
                Array.Clear(fillBufferChannel[i], 0, fillBufferChannel[i].Length);
            }
        }

        // Fork (AUD2 CR2, ENG-4): a plain monitor, not a System.Threading.Lock, whose first wait on a thread allocates (56 bytes).
        private readonly object bufferLock = new object();

        public int OutputChannels => outputChannels;

        private int FillTheBuffer(int readSize)
        {
            lock (bufferLock)
            {
                // Override audio driver and call workManager.ThreadRead outside of Read
                if (buzz.OverrideAudioDriver || stopped)
                {
                    Array.Clear(fillBuffer, 0, readSize);
                    return readSize;
                }

                const float audioOutMul = 1.0f / 32768.0f;
                int totalWritten = 0;
                int numRead = workManager.MainAudioFillBuffer(fillBuffer, 0, readSize);

                int offset = 0;
                while (numRead > 0)
                {
                    int count = numRead;

                    // Stay within threadBuffer bounds
                    int spaceLeft = threadBuffer.Length - threadBufferWriteOffset;
                    if (count > spaceLeft)
                        count = spaceLeft;

                    // Copy main stereo buffer (already scaled by 1/32768f inside MainAudioFillBuffer)
                    Buffer.BlockCopy(fillBuffer, offset << 2, threadBuffer, threadBufferWriteOffset << 2, count << 2);

                    // Scale secondary output channels from Buzz scale (±32768) to unity (±1) here,
                    // after MasterTapSamplesMultiChannel inside MainAudioFillBuffer has already read Buzz-scale samples.
                    int stereoOutChannels = Math.Min(maxStereoChannelCount, (OutputChannels + 1) / 2);
                    for (int j = 1; j < stereoOutChannels; j++)
                    {
                        var fromBuffer = fillBufferChannel[j];
                        var toBuffer = threadBufferChannel[j];

                        for (int k = 0; k < count; k++)
                        {
                            toBuffer[threadBufferWriteOffset + k] = fromBuffer[offset + k] * audioOutMul;
                            fromBuffer[offset + k] = 0f;
                        }
                    }

                    offset += count;
                    threadBufferWriteOffset += count;
                    if (threadBufferWriteOffset == threadBuffer.Length)
                        threadBufferWriteOffset = 0;

                    threadBufferFillLevel += count;
                    totalWritten += count;
                    numRead -= count;
                }

                return totalWritten;
            }
        }

        public unsafe int Read(Span<float> buffer)
        {
            int count = buffer.Length;
            if (OutputChannels <= 0 || count <= 0)
                return 0;

            int framesRequested = count / OutputChannels; // frames per all channels
            if (framesRequested <= 0)
                return 0;

            // Fork: the device's clock (studio_status: played_seconds), whatever it gets.
            Interlocked.Add(ref ReBuzzCore.PlayedFrames, framesRequested);

            int samplesOut = framesRequested * OutputChannels;
            // Override audio driver and call workManager.ThreadRead outside of Read
            if (buzz.OverrideAudioDriver || stopped)
            {
                buffer.Slice(0, samplesOut).Clear();
                ClearBuffer();
                return samplesOut;
            }

            int offset = 0;
            // count is in floats; convert to stereo frames (L,R) per output channel pair
            int stereoChannels = Math.Min(OutputChannels / 2, maxStereoChannelCount);
            bool monoOut = OutputChannels == 1;
            bool trailingMono = OutputChannels > 1 && (OutputChannels & 1) != 0;
            int samplesRequested = framesRequested * 2; // L,R per frame in threadBuffer

            int countRemaining = samplesRequested;

            long deadlineStartTicks = deadlineSw.ElapsedTicks;

            while (countRemaining >= 2 && !stopped)
            {
                lock (bufferLock)
                {
                    int readCount = Math.Min(countRemaining, threadBufferFillLevel);

                    if (threadBufferReadOffset + readCount > threadBuffer.Length)
                        readCount = threadBuffer.Length - threadBufferReadOffset;

                    readCount &= ~1;

                    if (readCount > 0)
                    {
                        audioBurstProtection.Process(threadBuffer, threadBufferReadOffset, readCount, true, false);

                        for (int j = 1; j < stereoChannels; j++)
                        {
                            audioBurstProtectionChannel[j].Process(threadBufferChannel[j], threadBufferReadOffset, readCount, true, false);
                        }
                        if (trailingMono && stereoChannels < maxStereoChannelCount)
                        {
                            audioBurstProtectionChannel[stereoChannels].Process(threadBufferChannel[stereoChannels], threadBufferReadOffset, readCount, true, false);
                        }

                        int framesToCopy = readCount / 2;

                        if (monoOut)
                        {
                            for (int f = 0; f < framesToCopy; f++)
                            {
                                buffer[offset++] = 0.5f * (threadBuffer[threadBufferReadOffset] + threadBuffer[threadBufferReadOffset + 1]);
                                threadBufferReadOffset += 2;
                                if (threadBufferReadOffset == threadBuffer.Length)
                                    threadBufferReadOffset = 0;
                            }
                        }
                        else
                        {
                            int routePair = OutputPair;
                            bool mirrorAll = routePair < 0;
                            int targetPair = routePair > 0 && stereoChannels > 0 ? Math.Min(routePair, stereoChannels - 1) : 0;
                            for (int f = 0; f < framesToCopy; f++)
                            {
                                float mainL = threadBuffer[threadBufferReadOffset];
                                float mainR = threadBuffer[threadBufferReadOffset + 1];

                                // main stereo pair (Outputs 1–2)
                                if (mirrorAll || targetPair == 0)
                                {
                                    buffer[offset++] = mainL;
                                    buffer[offset++] = mainR;
                                }
                                else
                                {
                                    buffer[offset++] = 0f;
                                    buffer[offset++] = 0f;
                                }

                                // other output channels (already scaled to unity in FillTheBuffer)
                                for (int j = 1; j < stereoChannels; j++)
                                {
                                    var chBuf = threadBufferChannel[j];
                                    float auxL = chBuf[threadBufferReadOffset];
                                    float auxR = chBuf[threadBufferReadOffset + 1];
                                    if (mirrorAll || targetPair == j)
                                    {
                                        buffer[offset++] = mainL + auxL;
                                        buffer[offset++] = mainR + auxR;
                                    }
                                    else
                                    {
                                        buffer[offset++] = auxL;
                                        buffer[offset++] = auxR;
                                    }
                                }

                                if (trailingMono)
                                {
                                    if (stereoChannels < maxStereoChannelCount)
                                    {
                                        var chBuf = threadBufferChannel[stereoChannels];
                                        buffer[offset++] = 0.5f * (chBuf[threadBufferReadOffset] + chBuf[threadBufferReadOffset + 1]);
                                    }
                                    else
                                    {
                                        buffer[offset++] = 0f;
                                    }
                                }

                                threadBufferReadOffset += 2;
                                if (threadBufferReadOffset == threadBuffer.Length)
                                    threadBufferReadOffset = 0;
                            }
                        }

                        threadBufferFillLevel -= readCount;
                        countRemaining -= readCount;
                    }
                    else
                    {
                        int readSize = Math.Min(countRemaining, threadBuffer.Length) & ~1;
                        if (readSize <= 0)
                            break;
                        int filled = FillTheBuffer(readSize);

                        // If nothing was filled, avoid tight spin
                        if (filled == 0)
                            break;
                    }

                    fillBufferNeed = threadBuffer.Length - threadBufferFillLevel;
                }
            }

            // Fork (machine-safety.md §3.3): the safe master, on what goes to the device only (renders
            // and exports call WorkManager.MainAudioFillBuffer and never come here): NaN and infinity
            // scrubbed, then the safety limiter; the clip indicator measures before it.
            if (offset > 0)
                buzz.SafeMaster.Process(buffer.Slice(0, offset), OutputChannels, deadlineSampleRate);

            // Did this callback overrun its OWN block period? Deadline is derived
            // per-call from frames/sampleRate (the driver hands blocks far larger
            // than the nominal buffer size, so the nominal size is the wrong number).
            if (deadlineSampleRate > 0 && OutputChannels > 0)
            {
                long nowTicks = deadlineSw.ElapsedTicks;
                double elapsedMs = (nowTicks - deadlineStartTicks) * deadlineTicksToMs;
                double deadlineMs = framesRequested / (double)deadlineSampleRate * 1000.0;
                if (nowTicks * deadlineTicksToMs > DeadlineWarmupMs && elapsedMs > deadlineMs)
                    ReBuzzCore.RecordDeadlineMiss((long)((elapsedMs - deadlineMs) * 1000.0));
            }

            return offset;
        }

        internal static TimeSpan WorkStopWait = TimeSpan.FromSeconds(5);

        public void Stop()
        {
            stopped = true;             // Stop audio thread

            workManager.Stop();
            if (workEngine != null)
            {
                workEngine.Log = buzz.DCWriteLine;
                workEngine.Stop();
                // Fork (AUD2 CR11, ENG-8): bounded; the workers are background threads, so a stuck one does not keep the process or the reopen.
                if (!workEngine.AllDoneEvent().WaitOne(WorkStopWait))
                    buzz.DCWriteLine($"Audio: the work threads did not finish in {WorkStopWait.TotalSeconds:0.#} s; going on without them.");
                workEngine = null;
            }

            if (multimediaTimer != null)
            {
                if (multimediaTimer.IsRunning)
                {
                    multimediaTimer.Stop();
                }
                multimediaTimer.Dispose();
                multimediaTimer = null;
            }

            for (int i = 0; i < maxStereoChannelCount; i++)
                audioBurstProtectionChannel[i]?.Release();
        }

        public int FillBufferForMultiChannelMasterTap(
            float[] buffer,
            float[] samples,
            int offset,
            int count)
        {
            int stereoChannels = Math.Min(maxStereoChannelCount, buzz.MasterTapChannelCount / 2);    // number of stereo pairs
            int frames = count / 2;                                 // number of frames to write

            int writeOffset = 0;
            int frameOffset = offset / 2;                           // convert float offset → frame offset

            for (int f = 0; f < frames; f++)
            {
                int sampleIndex = (frameOffset + f) * 2;            // L,R index in samples[]

                // main stereo pair
                buffer[writeOffset++] = samples[sampleIndex];
                buffer[writeOffset++] = samples[sampleIndex + 1];

                // additional stereo pairs
                for (int j = 1; j < stereoChannels; j++)
                {
                    var chBuf = fillBufferChannel[j];
                    if ((uint)(sampleIndex + 1) < (uint)chBuf.Length)
                    {
                        buffer[writeOffset++] = chBuf[sampleIndex];
                        buffer[writeOffset++] = chBuf[sampleIndex + 1];
                    }
                    else
                    {
                        buffer[writeOffset++] = 0f;
                        buffer[writeOffset++] = 0f;
                    }
                }
            }

            return count; // number of floats written
        }

        internal int ReadOverride(float[] buffer, int offset, int count, bool multiChannel = false)
        {
            if (buffer == null || count <= 0 || offset < 0 || offset >= buffer.Length)
                return 0;
            count = Math.Min(count, buffer.Length - offset);

            const float audioOutMul = 1.0f / 32768.0f;
            int maxStereoSamples = fillBuffer.Length & ~1;
            if (maxStereoSamples <= 0)
                return 0;

            if (multiChannel)
            {
                int tapChannels = Math.Max(2, buzz.MasterTapChannelCount);
                int stereoPairs = Math.Min(tapChannels / 2, maxStereoChannelCount);
                bool trailingMono = (tapChannels & 1) != 0;
                int framesRemaining = count / tapChannels;
                int maxFramesPerChunk = maxStereoSamples / 2;
                int outPos = offset;

                while (framesRemaining > 0)
                {
                    int framesChunk = Math.Min(framesRemaining, maxFramesPerChunk);
                    int stereoSamples = framesChunk * 2;
                    int got = workManager.MainAudioFillBuffer(fillBuffer, 0, stereoSamples);
                    if (got <= 0)
                        break;
                    int gotFrames = got / 2;
                    for (int f = 0; f < gotFrames; f++)
                    {
                        int sIdx = f * 2;
                        buffer[outPos++] = fillBuffer[sIdx];
                        buffer[outPos++] = fillBuffer[sIdx + 1];
                        for (int k = 1; k < stereoPairs; k++)
                        {
                            var ch = fillBufferChannel[k];
                            buffer[outPos++] = ch[sIdx] * audioOutMul;
                            buffer[outPos++] = ch[sIdx + 1] * audioOutMul;
                            ch[sIdx] = 0f;
                            ch[sIdx + 1] = 0f;
                        }
                        if (trailingMono)
                        {
                            if (stereoPairs < maxStereoChannelCount)
                            {
                                var ch = fillBufferChannel[stereoPairs];
                                buffer[outPos++] = 0.5f * (ch[sIdx] + ch[sIdx + 1]) * audioOutMul;
                                ch[sIdx] = 0f;
                                ch[sIdx + 1] = 0f;
                            }
                            else
                            {
                                buffer[outPos++] = 0f;
                            }
                        }
                    }
                    framesRemaining -= gotFrames;
                    if (gotFrames < framesChunk)
                        break;
                }

                return outPos - offset;
            }
            else
            {
                int remaining = count & ~1;
                int totalRead = 0;
                while (remaining >= 2)
                {
                    int chunk = Math.Min(remaining, maxStereoSamples);
                    int got = workManager.MainAudioFillBuffer(fillBuffer, 0, chunk);
                    if (got <= 0)
                        break;
                    Array.Copy(fillBuffer, 0, buffer, offset + totalRead, got);
                    totalRead += got;
                    remaining -= got;
                    if (got < chunk)
                        break;
                }
                return totalRead;
            }
        }

        internal void FillChannel(int channel, Sample[] samples, int n)
        {
            // First channel (0) is the main stereo out
            if (channel < 1 || channel >= maxStereoChannelCount || samples == null || n <= 0)
                return;

            n = Math.Min(n, samples.Length);
            var fillChannel = fillBufferChannel[channel];
            var workBufferOffset = workManager.workBufferOffset;    // Ugly, but we need to know where to write
            int j = 0;

            for (int i = 0; i < n; i++)
            {
                int idx = workBufferOffset + j;
                if ((uint)(idx + 1) >= (uint)fillChannel.Length)
                    break;
                fillChannel[idx] += samples[i].L;
                fillChannel[idx + 1] += samples[i].R;

                j += 2;
            }
        }
    }
}
