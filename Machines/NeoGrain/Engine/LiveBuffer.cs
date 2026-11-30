#nullable disable
// Neo Grain's live input (docs/specs/neo-grain.md section 9, AI1b #229): the audio wired into the machine, recorded into a ring of fixed length that the
// grains read from. The ring is one GrainSource (looping, mono, with its margins kept by the writer so the interpolator can read across the seam), made
// once when the engine is made (4 MiB, whatever the sample rate: the readable span is 4 seconds at the rate in use) so the audio thread never
// allocates. The engine writes a block's input before it starts that block's grains.
//
//   Position 100 % is exactly <see cref="Frames"/> frames back from the newest sample (four seconds, to the sample).
//   A grain's start is at least its interpolator's reach behind the newest sample (see GrainEngine.Spawn), so the audio it reads is always recorded.

using System;

namespace NeoBuzz.Grain
{
    internal sealed class LiveBuffer
    {
        /// <summary>The length of the history Position spans, in seconds.</summary>
        public const double Seconds = 4.0;
        /// <summary>The ring's size in frames (about 22 s at 48 kHz, 5.5 s at 192 kHz): room for the span and for the reads that drift behind it.</summary>
        public const int Capacity = 1 << 20;
        public const int OverviewColumns = 256;

        public readonly GrainSource Source = GrainSource.MakeLive(Capacity, 48000);
        /// <summary>The side of the input, (left - right) / 2, in a ring of its own with the same indices and margins as <see cref="Source"/> (the mid): read by grains in the stereo modes only.</summary>
        public readonly GrainSource Side = GrainSource.MakeLive(Capacity, 48000);

        readonly float[] data, sideData;
        long written;                    // frames recorded: the index of the next frame to write
        int writeIndex;                  // written mod Capacity
        int columnLength = 1, columnIndex, columnCount;
        readonly float[] overview = new float[OverviewColumns];
        double rate = 48000;
        int fadeLength, fadeDone;         // the first frames recorded after a freeze fade in over this many

        public LiveBuffer()
        {
            data = Source.Data;
            sideData = Side.Data;
            Frames = (int)Math.Round(Seconds * rate);
            columnLength = Math.Max(1, Frames / OverviewColumns);
        }

        /// <summary>The history Position spans: <see cref="Seconds"/> at the engine's rate, in frames (fewer only at rates above 300 kHz).</summary>
        public int Frames { get; private set; }

        /// <summary>The frames recorded since the engine's start or the last change of rate: the index the next frame is written at.</summary>
        public long Edge => written;

        /// <summary>The ring coordinate of the newest recorded frame.</summary>
        public double NewestRing => written == 0 ? 0 : (written - 1) % Capacity;

        public void SetSampleRate(double sr)
        {
            Frames = (int)Math.Min(Math.Round(Seconds * sr), Capacity - Math.Round(0.55 * sr) - 64);
            columnLength = Math.Max(1, Frames / OverviewColumns);
            Source.SetRate(sr);
            Side.SetRate(sr);
            if (sr != rate && written > 0) Clear();
            rate = sr;
        }

        /// <summary>Empties the ring (the sound that was in it is gone; the readable span stays).</summary>
        public void Clear()
        {
            Array.Clear(data, 0, data.Length);
            Array.Clear(sideData, 0, sideData.Length);
            Array.Clear(overview, 0, overview.Length);
            written = 0; writeIndex = 0; columnIndex = 0; columnCount = 0; fadeLength = 0; fadeDone = 0;
        }

        /// <summary>
        /// Recording starts again after a freeze, from where it stopped: what comes in now has nothing to do with the last frames held. So that the join is no
        /// step, the last <paramref name="frames"/> held fade out to nothing and the input fades in over as many: a grain that reads across the join hears a
        /// short dip, not a click.
        /// </summary>
        public void JoinAfterFreeze(int frames)
        {
            const int pad = GrainSource.Pad;
            frames = (int)Math.Min(frames, Math.Min(written, Capacity / 2));
            if (frames < 2) { fadeLength = 0; return; }
            for (int k = 1; k <= frames; k++)
            {
                int idx = (int)((written - k) % Capacity);
                float f = (k - 1) / (float)frames;                                // the newest frame goes to 0
                float x = data[pad + idx] * f;
                data[pad + idx] = x;
                if (idx < pad) data[pad + Capacity + idx] = x;
                if (idx >= Capacity - pad) data[idx - (Capacity - pad)] = x;
                float y = sideData[pad + idx] * f;
                sideData[pad + idx] = y;
                if (idx < pad) sideData[pad + Capacity + idx] = y;
                if (idx >= Capacity - pad) sideData[idx - (Capacity - pad)] = y;
            }
            fadeLength = frames; fadeDone = 0;
        }

        /// <summary>Records <paramref name="n"/> frames, the mean of the two channels (a non-finite sample is recorded as silence).</summary>
        public void Record(float[] left, float[] right, int n)
        {
            const int pad = GrainSource.Pad;
            int w = writeIndex;
            int colCount = columnCount, colIndex = columnIndex, colLength = columnLength;
            for (int i = 0; i < n; i++)
            {
                float x = 0.5f * (left[i] + right[i]);
                float y = 0.5f * (left[i] - right[i]);
                if (!float.IsFinite(x)) x = 0f;
                if (!float.IsFinite(y)) y = 0f;
                if (fadeDone < fadeLength) { float f = fadeDone / (float)fadeLength; x *= f; y *= f; fadeDone++; }
                data[pad + w] = x;
                sideData[pad + w] = y;
                if (w < pad) sideData[pad + Capacity + w] = y;
                if (w >= Capacity - pad) sideData[w - (Capacity - pad)] = y;
                // The margins hold a wrapped copy of the other end, so a grain reading past an end of the ring reads the other end's audio.
                if (w < pad) data[pad + Capacity + w] = x;
                if (w >= Capacity - pad) data[w - (Capacity - pad)] = x;
                if (++w == Capacity) w = 0;
                // The overview: the largest absolute value of each of 256 stretches of the span.
                if (colCount == 0) overview[colIndex] = 0f;
                float a = x < 0f ? -x : x;
                if (a > overview[colIndex]) overview[colIndex] = a;
                if (++colCount >= colLength) { colCount = 0; colIndex = (colIndex + 1) & (OverviewColumns - 1); }
            }
            writeIndex = w;
            columnCount = colCount; columnIndex = colIndex;
            written += n;
        }

        /// <summary>The overview, oldest column first (the last is the stretch being recorded), for the editor (UI thread; a torn read only moves a pixel).</summary>
        public void CopyOverview(float[] into)
        {
            int c = columnIndex;
            for (int i = 0; i < OverviewColumns && i < into.Length; i++) into[i] = overview[(c + 1 + i) & (OverviewColumns - 1)];
        }
    }
}
