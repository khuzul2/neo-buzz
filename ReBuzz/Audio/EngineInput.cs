#nullable disable
// Fork (docs/specs/neo-audio.md "Inputs and arm"): the audio device's input, owned by the engine. Each driver pushes what the device
// captured, interleaved, into a fixed-size single-producer single-consumer ring (a full-duplex driver from the callback that is about
// to render, WASAPI from its capture thread); the engine takes the frames of each block it renders out of the ring into a per-block
// frame of planar channels (BeginBlock) that audio machines read. Lock-free, no allocation after Configure. An underrun (the device
// hasn't delivered what a block needs) is silence and a counted dropout; an overrun (the ring is full) drops the newest frames.
// No dependency on the rest of ReBuzz, so ReBuzz.SessionTests links this file.

using System;
using System.Threading;

namespace ReBuzz.Audio
{
    internal sealed class EngineInput
    {
        /// <summary>The most input channels (a big interface has 32 or 64).</summary>
        public const int MaxChannels = 64;
        /// <summary>The longest block taken at once (the engine's blocks are at most 256 frames; offline renders may ask more).</summary>
        public const int MaxBlock = 4096;
        /// <summary>The ring's length, in frames (a power of two): about 0.7 s at 48 kHz.</summary>
        public const int RingFrames = 1 << 15;
        /// <summary>The most the ring may hold ahead of the engine before the oldest frames are skipped (the engine ran behind), in frames.</summary>
        const int MaxBacklog = RingFrames / 2;
        /// <summary>What a skip leaves in the ring, in frames.</summary>
        const int KeepAfterSkip = RingFrames / 8;

        /// <summary>What <see cref="Configure"/> locks while it swaps the ring and the block: the engine sets it to the audio lock, so a render inside BeginBlock never sees a half-swapped input.</summary>
        public object ConfigureGate { get; set; } = new object();

        sealed class Epoch
        {
            public static readonly Epoch Initial = new Epoch(0, Array.Empty<string>(), 0, 0);

            public readonly int Channels;
            public readonly float[] Ring;
            public readonly float[][] Block;
            public readonly float[] Peaks;
            public readonly string[] Names;
            public readonly int SampleRate;
            public readonly int LatencyFrames;
            public long Write;          // frames pushed into this epoch's Ring
            public long Read;           // frames taken from this epoch's Ring
            public int Started;         // the device has delivered something in this epoch
            public long Underruns;
            public long Overruns;
            public long Pushed;

            public Epoch(int n, string[] names, int rate, int latency)
            {
                Channels = n;
                Ring = n == 0 ? Array.Empty<float>() : new float[RingFrames * n];
                Block = new float[n][];
                for (int i = 0; i < n; i++) Block[i] = new float[MaxBlock];
                Peaks = new float[n];
                Names = names;
                SampleRate = rate;
                LatencyFrames = Math.Max(0, latency);
            }
        }

        Epoch state = Epoch.Initial;
        readonly float[] silence = new float[MaxBlock];
        int blockFrames;

        /// <summary>Input channels the open device has (0: no input).</summary>
        public int Channels => Volatile.Read(ref state).Channels;

        public bool IsOpen => Channels > 0;

        public int SampleRate => Volatile.Read(ref state).SampleRate;

        /// <summary>The device's input latency (frames from a sound reaching the converter to the engine seeing it), as the driver reports it.</summary>
        public int LatencyFrames => Volatile.Read(ref state).LatencyFrames;

        /// <summary>The names of the input channels (the driver's when it has them, else "In 1", "In 2"...).</summary>
        public string[] ChannelNames => Volatile.Read(ref state).Names;

        /// <summary>Frames of silence given for want of input (the device late), since the device opened.</summary>
        public long UnderrunFrames => Interlocked.Read(ref Volatile.Read(ref state).Underruns);

        /// <summary>Frames dropped because the ring was full, and frames skipped because the engine ran behind.</summary>
        public long OverrunFrames => Interlocked.Read(ref Volatile.Read(ref state).Overruns);

        public long PushedFrames => Interlocked.Read(ref Volatile.Read(ref state).Pushed);

        /// <summary>Frames of the block <see cref="BeginBlock"/> took.</summary>
        public int BlockFrames => Volatile.Read(ref blockFrames);

        /// <summary>A device opened (or none: <paramref name="inputChannels"/> 0): the ring and the block's channels are made. Not while the device runs.</summary>
        public void Configure(int inputChannels, string[] channelNames, int rate, int latency)
        {
            int n = Math.Clamp(inputChannels, 0, MaxChannels);
            var shown = new string[n];
            for (int i = 0; i < n; i++)
                shown[i] = channelNames != null && i < channelNames.Length && !string.IsNullOrWhiteSpace(channelNames[i]) ? channelNames[i].Trim() : "In " + (i + 1);
            // Fork (AUD2 CR11, ENG-19): offline renders call BeginBlock under AudioLock while the device is reopened from another thread;
            // swapping the ring and the block's channels under it keeps a render from indexing an array that just got shorter.
            lock (ConfigureGate)
                Rebuild(n, shown, rate, latency);
        }

        void Rebuild(int n, string[] shown, int rate, int latency)
        {
            var next = new Epoch(n, shown, Math.Max(1, rate), Math.Max(0, latency));
            Volatile.Write(ref blockFrames, 0);
            Volatile.Write(ref state, next);
        }

        /// <summary>
        /// The engine is about to start rendering: what the device captured so far (a capture thread starts before the output does) is dropped, so
        /// the input starts near the render. Not while it renders.
        /// </summary>
        public void Flush()
        {
            var s = Volatile.Read(ref state);
            Interlocked.Exchange(ref s.Read, Interlocked.Read(ref s.Write));
        }

        /// <summary>The device closed.</summary>
        public void Close() => Configure(0, null, SampleRate, 0);

        /// <summary>
        /// The producer (the driver's thread): <paramref name="frames"/> interleaved frames of <paramref name="sourceChannels"/> channels from
        /// <paramref name="samples"/> (floats of ±1). Channels the device has beyond the source's are silent.
        /// </summary>
        public void Push(float[] samples, int frames, int sourceChannels)
        {
            var s = Volatile.Read(ref state);
            int n = s.Channels;
            if (n == 0 || frames <= 0 || sourceChannels <= 0 || samples == null) return;
            frames = Math.Min(frames, samples.Length / sourceChannels);
            if (frames <= 0) return;
            long w = Interlocked.Read(ref s.Write);
            long r = Interlocked.Read(ref s.Read);
            long used = Math.Clamp(w - r, 0, RingFrames);
            long free = RingFrames - used;
            int take = (int)Math.Min(frames, free);
            if (take < frames) Interlocked.Add(ref s.Overruns, frames - take);
            var buffer = s.Ring;
            int shared = Math.Min(n, sourceChannels);
            for (int i = 0; i < take; i++)
            {
                int at = (int)((w + i) & (RingFrames - 1)) * n;
                int from = i * sourceChannels;
                for (int c = 0; c < shared; c++) buffer[at + c] = samples[from + c];
                for (int c = shared; c < n; c++) buffer[at + c] = 0f;
            }
            Interlocked.Exchange(ref s.Write, w + take);
            Interlocked.Add(ref s.Pushed, take);
            Volatile.Write(ref s.Started, 1);
        }

        /// <summary>
        /// The consumer (the engine's render, once per block): takes <paramref name="frames"/> frames out of the ring into the block's
        /// channels. What isn't there is silence, counted as an underrun once the device has delivered anything.
        /// </summary>
        public void BeginBlock(int frames)
        {
            frames = Math.Clamp(frames, 0, MaxBlock);
            Volatile.Write(ref blockFrames, frames);
            var s = Volatile.Read(ref state);
            int n = s.Channels;
            if (n == 0) return;
            long w = Interlocked.Read(ref s.Write);
            long r = Interlocked.Read(ref s.Read);
            long have = Math.Max(0, w - r);
            if (have > MaxBacklog)
            {
                // The engine fell behind the device (it rendered nothing for a while): the oldest frames go, so the input stays near the render.
                long skip = have - KeepAfterSkip;
                r += skip;
                have -= skip;
                Interlocked.Add(ref s.Overruns, skip);
            }
            int take = (int)Math.Min(frames, have);
            var buffer = s.Ring;
            var block = s.Block;
            var peaks = s.Peaks;
            for (int c = 0; c < n; c++)
            {
                var channel = block[c];
                float peak = 0;
                for (int i = 0; i < take; i++)
                {
                    float v = buffer[(int)((r + i) & (RingFrames - 1)) * n + c];
                    channel[i] = v;
                    float a = v < 0 ? -v : v;
                    if (a > peak) peak = a;
                }
                if (take < frames) Array.Clear(channel, take, frames - take);
                if (peak > 0) AtomicMax(ref peaks[c], peak);
            }
            Interlocked.Exchange(ref s.Read, r + take);
            if (take < frames && Volatile.Read(ref s.Started) != 0)
                Interlocked.Add(ref s.Underruns, frames - take);
        }

        /// <summary>Channel <paramref name="c"/> of the current block (±1); silence for a channel the device doesn't have.</summary>
        public float[] Channel(int c)
        {
            var block = Volatile.Read(ref state).Block;
            return c >= 0 && c < block.Length ? block[c] : silence;
        }

        /// <summary>The loudest sample of input channel <paramref name="c"/> since the last call (±1 full scale), and forgets it.</summary>
        public float TakePeak(int c)
        {
            var peaks = Volatile.Read(ref state).Peaks;
            return c >= 0 && c < peaks.Length ? Interlocked.Exchange(ref peaks[c], 0f) : 0f;
        }

        static void AtomicMax(ref float target, float value)
        {
            float seen = Volatile.Read(ref target);
            while (value > seen)
            {
                float was = Interlocked.CompareExchange(ref target, value, seen);
                if (was == seen) return;
                seen = was;
            }
        }
    }
}
