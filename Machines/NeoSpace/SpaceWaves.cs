#nullable disable
// Neo Space (docs/specs/neo-space.md): the song's wave as the room. The song saves its waves, so Neo Space saves only the slot (the Wave parameter): the
// reference is the wave's id, never a copy of its samples. The wave is read by NeoBuzz.Machine's SongWaveSource (the host's rules for reading a wave, the
// timer, the copy in Work); this class asks it for the slot the engine wants and publishes the clip, with a version, to the engine, which builds the
// response in the background. One slot at a time (Room = Wave); the first layer of a wave with layers, at most 10 s of it.

using System;
using System.Threading;
using BuzzGUI.Interfaces;
using NeoBuzz.Machine;

namespace NeoBuzz.Space
{
    internal sealed class SpaceWaves : ISpaceWaves, IDisposable
    {
        public const int FramesPerBlock = SongWaveSource.FramesPerBlock;

        readonly SongWaveSource source;
        int version;

        /// <param name="wavetable">The song's wavetable (null while there is none).</param>
        public SpaceWaves(Func<IWavetable> wavetable)
        {
            // At most 10 s of it, as the response will be (resampled to the host's rate later: a little more for the margin).
            source = new SongWaveSource(wavetable, 1,
                load => new SpaceClip(load.Sig.Name, load.Left[0], load.Right[0], load.Sig.Rate[0], Interlocked.Increment(ref version)),
                limit: (sig, layer) => (int)Math.Min(sig.Frames[layer], (long)(SpaceRooms.MaxSeconds * sig.Rate[layer]) + 64));
        }

        /// <summary>A copy is waiting for Work (or <see cref="Synchronise"/>).</summary>
        public bool Pending => source.Pending;

        /// <summary>The slot (1 to 200, 0 = none) the engine wants.</summary>
        public void Want(int slot) => source.Want(0, slot);

        public SpaceWaveState State(int slot) => Map(source.Probe(slot, out _));

        public SpaceClip Get(int slot) => source.Probe(slot, out var clip) == SongWaveSource.Ready ? (SpaceClip)clip : null;

        static SpaceWaveState Map(int state) => state == SongWaveSource.Ready ? SpaceWaveState.Ready : state == SongWaveSource.Missing ? SpaceWaveState.Missing : SpaceWaveState.Loading;

        /// <summary>The name of a slot's wave, or null (the song's own thread: the editor).</summary>
        public string NameOf(int slot) => source.WaveName(slot);

        /// <summary>Copies waiting samples, up to <paramref name="budget"/> frames: in Work (under the audio lock) or on the song's thread. Allocates nothing.</summary>
        public void Pump(int budget) => source.Pump(budget);

        /// <summary>The song's own thread (a render asks first): reads the wanted slot, copies and publishes it, now. Whether anything is still waiting.</summary>
        public bool Synchronise() => source.Synchronise();

        public void Dispose() => source.Dispose();
    }
}
