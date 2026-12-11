#nullable disable
// Neo Groove (docs/specs/neo-groove.md §5): reads one wave of the song for the analysis, by the rules of NeoBuzz.Machine's SongWaveSource (Work copies a
// block at a time under the audio lock; the song's own thread, which renders and the agent ask first, copies it all at once).
// Unlike Neo Space it reads only when asked (the slot picked, or Analyse): a wave that changes later changes nothing, because the song keeps the template.
// What it hands on is a mono mixdown at the wave's own rate (at most 30 s), with the wave's fingerprint, to the analysis on its own thread.

using System;
using BuzzGUI.Interfaces;
using NeoBuzz.Dsp;
using NeoBuzz.Machine;

namespace NeoBuzz.Groove
{
    internal sealed class GrooveWaves : IDisposable
    {
        public const int FramesPerBlock = SongWaveSource.FramesPerBlock;

        readonly SongWaveSource source;

        /// <param name="wavetable">The song's wavetable (null while there is none).</param>
        /// <param name="ready">Gets the clip when the wave is read.</param>
        public GrooveWaves(Func<IWavetable> wavetable, Action<GrooveClip> ready)
        {
            source = new SongWaveSource(wavetable, 1, Build,
                (c, clip) =>
                {
                    if (clip == null) return;
                    c.Wanted = 0;                   // read once: a wave that changes later changes nothing
                    try { ready?.Invoke((GrooveClip)clip); } catch (Exception) { }
                },
                limit: (sig, layer) => (int)Math.Min(sig.Frames[layer], (long)(GrooveAnalysis.MaxSeconds * sig.Rate[layer])));
        }

        /// <summary>Copies are waiting for Work (or <see cref="Synchronise"/>).</summary>
        public bool Pending => source.Pending;

        /// <summary>Reads this slot (1 to 200; 0: none); asking for the slot again reads it again.</summary>
        public void Want(int slot) => source.Want(0, slot, readAgain: true);

        /// <summary>Whether the wanted slot holds no wave (the editor says so).</summary>
        public bool Missing(int slot) => source.IsMissing(slot);

        /// <summary>The name of a slot's wave, or null (the song's own thread: the editor).</summary>
        public string NameOf(int slot) => source.WaveName(slot);

        /// <summary>Copies waiting samples, up to <paramref name="budget"/> frames: in Work (under the audio lock) or on the song's thread. Allocates nothing.</summary>
        public void Pump(int budget) => source.Pump(budget);

        /// <summary>The song's own thread (a render asks first): reads the wanted slot, copies and publishes it, now. Whether anything is still waiting.</summary>
        public bool Synchronise() => source.Synchronise();

        public void Dispose() => source.Dispose();

        /// <summary>The mono mixdown, here on the timer thread (the samples are ours now).</summary>
        static object Build(SongWaveSource.Load load)
        {
            var mono = load.Left[0];
            var right = load.Right[0];
            if (right != null)
                for (int i = 0; i < mono.Length; i++) mono[i] = 0.5f * (mono[i] + right[i]);
            return new GrooveClip(load.Sig.Name, mono, load.Sig.Rate[0], load.Slot, GrooveClip.FingerprintOf(mono, load.Sig.Rate[0]));
        }
    }
}
