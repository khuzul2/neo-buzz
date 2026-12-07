#nullable disable
// Neo Amp (docs/specs/neo-amp.md §5): the song's wave as the cabinet (as Neo Space reads its wave: the same reader, NeoBuzz.Machine's SongWaveSource). The song
// saves its waves, so Neo Amp saves only the slot (the Wave parameter): the reference is the wave's id, never a copy of its samples. Two slots (AMP2a):
// the one the engine says it wants (Cabinet = Wave) and the second wave's; each is read the same way, on its own channel. The first layer of a wave with
// layers, at most 250 ms of it. The clip, with a version, goes to the engine, which builds the response in the background.

using System;
using System.Threading;
using BuzzGUI.Interfaces;
using NeoBuzz.Machine;

namespace NeoBuzz.Amp
{
    internal sealed class AmpWaves : IAmpWaves, IDisposable
    {
        public const int FramesPerBlock = SongWaveSource.FramesPerBlock;

        readonly SongWaveSource source;
        int version;

        /// <param name="wavetable">The song's wavetable (null while there is none).</param>
        public AmpWaves(Func<IWavetable> wavetable)
        {
            // At most 250 ms of it, as the response will be (resampled to the host's rate later: a little more for the margin).
            source = new SongWaveSource(wavetable, 2,
                load => new AmpClip(load.Sig.Name, load.Left[0], load.Right[0], load.Sig.Rate[0], Interlocked.Increment(ref version)),
                limit: (sig, layer) => (int)Math.Min(sig.Frames[layer], (long)(AmpCabs.MaxWaveSeconds * sig.Rate[layer]) + 64));
        }

        /// <summary>Copies are waiting for Work (or <see cref="Synchronise"/>).</summary>
        public bool Pending => source.Pending;

        /// <summary>The slot (1 to 200, 0 = none) of the first wave.</summary>
        public void Want(int slot) => source.Want(0, slot);

        /// <summary>The slot (1 to 200, 0 = none) of the second wave.</summary>
        public void WantSecond(int slot) => source.Want(1, slot);

        public AmpWaveState State(int slot)
        {
            int state = source.Probe(slot, out _);
            return state == SongWaveSource.Ready ? AmpWaveState.Ready : state == SongWaveSource.Missing ? AmpWaveState.Missing : AmpWaveState.Loading;
        }

        public AmpClip Get(int slot) => source.Probe(slot, out var clip) == SongWaveSource.Ready ? (AmpClip)clip : null;

        /// <summary>The name of a slot's wave, or null (the song's own thread: the editor).</summary>
        public string NameOf(int slot) => source.WaveName(slot);

        /// <summary>Copies waiting samples, up to <paramref name="budget"/> frames: in Work (under the audio lock) or on the song's thread. Allocates nothing.</summary>
        public void Pump(int budget) => source.Pump(budget);

        /// <summary>The song's own thread (a render asks first): reads the wanted slots, copies and publishes them, now. Whether anything is still waiting.</summary>
        public bool Synchronise() => source.Synchronise();

        public void Dispose() => source.Dispose();
    }
}
