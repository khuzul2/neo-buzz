#nullable disable
// Neo Sampler (docs/specs/machines.md §5): the song's wavetable into the engine's bank, so songs carry their samples (ReBuzz saves the waves; the zones
// name their slots). The reading (the timer, the copy in Work, the song's thread) is NeoBuzz.Machine's SongWaveSource, one channel to each of the 200
// slots: a slot is wanted while a zone plays it, and the slot's layers (levels, loop copy) are built into a SampleSlot and swapped into the bank. A voice
// keeps the layer it started with, so a wave replaced or removed while it plays never pulls the samples from under it. The machine is Busy while copies
// are waiting, and its Busy does them all at once, so a render starts with every wave.

using System;
using BuzzGUI.Interfaces;
using NeoBuzz.Machine;

namespace NeoBuzz.Sampler
{
    internal sealed class WaveSource : IDisposable
    {
        public const int FramesPerBlock = SongWaveSource.FramesPerBlock;

        readonly SongWaveSource source;

        /// <param name="wavetable">The song's wavetable (null while there is none).</param>
        /// <param name="zoneWave">Zone z's Wave (raw).</param>
        public WaveSource(Func<IWavetable> wavetable, SampleBank bank, Func<int, int> zoneWave)
        {
            var wanted = new bool[SampleBank.SongSlots];
            source = new SongWaveSource(wavetable, SampleBank.SongSlots, Build, (c, slot) => bank.Set(c.Index + 1, (SampleSlot)slot), allLayers: true,
                beforeScan: () =>
                {
                    // A slot no zone plays is let go (a zone that comes back to it copies it again).
                    Array.Clear(wanted, 0, wanted.Length);
                    for (int z = 0; z < SamplerEngine.ZoneCount; z++)
                    {
                        int w = zoneWave(z);
                        if (w >= 1 && w <= SampleBank.SongSlots) wanted[w - 1] = true;
                    }
                    for (int i = 0; i < wanted.Length; i++) source[i].Wanted = wanted[i] ? i + 1 : 0;
                });
        }

        /// <summary>Copies waiting for Work (or for <see cref="Synchronise"/>).</summary>
        public bool Pending => source.Pending;

        /// <summary>The name of a song slot's wave, or null (the song's own thread).</summary>
        public string NameOf(int slot) => source.WaveName(slot);

        /// <summary>Copies waiting samples, up to <paramref name="budget"/> frames: in Work (under the audio lock), or on the song's thread. Allocates nothing.</summary>
        public void Pump(int budget) => source.Pump(budget);

        /// <summary>The song's own thread (a render asks first): reads the zones' slots, copies and builds everything waiting, now. Whether anything is still waiting.</summary>
        public bool Synchronise() => source.Synchronise();

        public void Dispose() => source.Dispose();

        /// <summary>Builds the layers of a copied slot.</summary>
        static object Build(SongWaveSource.Load load)
        {
            var sig = load.Sig;
            var layers = new SampleLayer[sig.Layers.Length];
            bool loop = (sig.Flags & WaveFlags.Loop) != 0, bidi = (sig.Flags & WaveFlags.BidirectionalLoop) != 0;
            for (int l = 0; l < layers.Length; l++)
            {
                int ls = sig.LoopStart[l], le = sig.LoopEnd[l];
                bool looped = loop && le > ls + 1 && ls >= 0 && le <= sig.Frames[l];
                layers[l] = SampleLayer.Build(sig.Name, load.Left[l], load.Right[l], sig.Rate[l], Midi(sig.Root[l]),
                    ls, le, looped ? (bidi ? WaveLoop.PingPong : WaveLoop.Forward) : WaveLoop.None, sig.Volume);
            }
            return new SampleSlot(sig.Name, layers);
        }

        /// <summary>A Buzz note byte (octave &lt;&lt; 4 | semitone + 1) as MIDI (Buzz C-5 = 60, as the agent server reads roots); 60 when it isn't one.</summary>
        internal static int Midi(int buzz)
        {
            int octave = buzz >> 4, semi = (buzz & 15) - 1;
            if (semi < 0 || semi > 11 || buzz <= 0 || buzz == 255) return 60;
            return Math.Clamp(octave * 12 + semi, 0, 127);
        }
    }
}
