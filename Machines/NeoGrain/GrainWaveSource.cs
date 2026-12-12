#nullable disable
// Neo Grain (docs/specs/neo-grain.md): the song's wave into the engine, for the one slot the cloud reads, through NeoBuzz.Machine's SongWaveSource (the
// reading rules, the timer and the copy in Work are there). The source is built from the copy and handed to the engine, which lets the grains that
// started on the old one finish on it. A slot that holds no wave (or none that can be read) gives the engine no source: the cloud is silent and Status
// says why.

using System;
using BuzzGUI.Interfaces;
using NeoBuzz.Machine;

namespace NeoBuzz.Grain
{
    internal sealed class GrainWaveSource : IDisposable
    {
        public const int FramesPerBlock = SongWaveSource.FramesPerBlock;
        /// <summary>The longest wave read, in seconds (10 minutes); a longer one is cut.</summary>
        public const int MaxSeconds = 600;

        /// <summary>What the slot is: not asked for (a built-in source), ready, empty, or being copied.</summary>
        public const int NotUsed = SongWaveSource.NotWanted, Ready = SongWaveSource.Ready, Empty = SongWaveSource.Missing, Loading = SongWaveSource.Loading;

        /// <summary>The slot the cloud reads: the Wave parameter's raw value plus one when Source is Song wave (3), else 0 (not asked for).</summary>
        public static int SlotFor(int source, int waveRaw) => source == 3 ? waveRaw + 1 : 0;

        readonly SongWaveSource source;

        /// <param name="wavetable">The song's wavetable (null while there is none).</param>
        /// <param name="slotOf">The wave slot to read, 1 to 200, or 0 when the source is not a song wave.</param>
        /// <param name="publish">Where a built source goes (null: none).</param>
        public GrainWaveSource(Func<IWavetable> wavetable, Func<int> slotOf, Action<GrainSource> publish)
        {
            source = new SongWaveSource(wavetable, 1,
                load => GrainSource.FromWave(load.Sig.Name, load.Left[0], load.Right[0], load.Count[0], load.Sig.Rate[0]),
                (c, product) => publish((GrainSource)product),
                limit: (sig, layer) => (int)Math.Min(sig.Frames[layer], (long)MaxSeconds * sig.Rate[layer]),
                beforeScan: () => source[0].Wanted = slotOf());
        }

        /// <summary>One of <see cref="NotUsed"/>, <see cref="Ready"/>, <see cref="Empty"/>, <see cref="Loading"/>.</summary>
        public int Status => source.StateOf(0);

        /// <summary>The name of the wave being read (UI thread reads it; may be a moment old).</summary>
        public string Name => source.Name(0);

        /// <summary>A copy is waiting for Work (or for <see cref="Synchronise"/>).</summary>
        public bool Pending => source.Pending;

        /// <summary>The name of a song slot's wave, or null (the song's own thread).</summary>
        public string NameOf(int slot) => source.WaveName(slot);

        /// <summary>Copies the waiting wave, up to <paramref name="budget"/> frames: in Work (under the audio lock), or on the song's thread. Allocates nothing.</summary>
        public void Pump(int budget) => source.Pump(budget);

        /// <summary>The song's own thread (a render asks first): reads the slot, copies and builds what is waiting, now. Whether anything is still waiting.</summary>
        public bool Synchronise() => source.Synchronise();

        public void Dispose() => source.Dispose();
    }
}
