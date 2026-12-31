using BuzzGUI.Common;
using BuzzGUI.Interfaces;
using libsndfile;
using ReBuzz.Audio;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;

namespace ReBuzz.Core
{
    internal class WavetableCore : IWavetable
    {
        public static readonly int NUM_WAVES = 200;
        public ISong Song { get => buzz.Song; }

        readonly List<WaveCore> waves = new List<WaveCore>();
        private readonly ReBuzzCore buzz;

        public List<WaveCore> WavesList { get => waves; }
        // Fork (audio hygiene): the copy is kept while the slots hold the same waves (200 of them were
        // copied on every call; the studio asked several times a second while playing).
        ReadOnlyCollection<IWave> wavesView;
        public ReadOnlyCollection<IWave> Waves { get => ParameterGroup.ViewOf(ref wavesView, waves); }

        private float volume = 1f;
        public float Volume { get => volume; set => volume = value; }

        public event Action<int> WaveChanged;
        public event PropertyChangedEventHandler PropertyChanged;

        // Fork (AUD2 CR2, ENG-4): a plain monitor, not a System.Threading.Lock, whose first wait on a thread allocates (56 bytes).
        internal readonly object PlayWaveLock = new object();

        PlayWaveInfo PlayWaveData { get; set; }
        internal class PlayWaveInfo
        {
            public WaveCore wave;
            public int postion;
            public int start;
            public int end;
            public LoopType looptype;
            internal int layer;
        }

        public WavetableCore(ReBuzzCore bc)
        {
            this.buzz = bc;

            for (int i = 0; i < NUM_WAVES; i++)
            {
                waves.Add(null);
                WaveChanged?.Invoke(i);
            }
        }

        private void W_WaveChanged(int waveIndex)
        {
            WaveChanged?.Invoke(waveIndex);
        }

        public void AllocateWave(int index, string path, string name, int size, WaveFormat format, bool stereo, int root, bool add, bool wavechangedevent)
        {
            if (index < 0 || index >= waves.Count)
                return;

            var w = WavesList[index];
            if (WavesList[index] == null)
            {
                w = new WaveCore(buzz);
                w.WaveChanged += W_WaveChanged;
                WavesList[index] = w;
            }

            w.Index = index;
            w.Name = name;
            w.FileName = path;
            w.Volume = volume;

            int size16Bit = Size16Bit(size, format);

            if (add)
            {
                bool ok = w.Flags.HasFlag(WaveFlags.Stereo) && stereo || !stereo && !w.Flags.HasFlag(WaveFlags.Stereo);
                // Fork (Neo Sampler, docs/specs/machines.md §5): a layer joins a slot of its own kind, 16-bit or
                // not (LoadWave has converted the slot to float or stereo to match it first); only 16-bit
                // layers could be added before, so a float, 24- or 32-bit file never became a second layer.
                ok &= w.Flags.HasFlag(WaveFlags.Not16Bit) == (format != WaveFormat.Int16);
                ok |= w.Layers.Count == 0;
                if (ok)
                {
                    WaveLayerCore layer = new WaveLayerCore(w, path, format, root, stereo, size16Bit);
                    w.LayersList.Add(layer);
                    layer.LayerIndex = w.LayersList.Count - 1;
                }
            }
            // Wave needs to be same format & type
            else
            {
                w.Flags = 0;
                if (stereo)
                    w.Flags |= WaveFlags.Stereo;
                if (format != WaveFormat.Int16)
                    w.Flags |= WaveFlags.Not16Bit;

                var layer = w.LayersList.FirstOrDefault();
                if (layer == null)
                {
                    layer = new WaveLayerCore(w, path, format, root, stereo, size16Bit);
                    w.LayersList.Add(layer);
                }
                else
                {
                    layer.Init(path, format, root, stereo, size16Bit);
                }
            }

            if (wavechangedevent)
            {
                WaveChanged?.Invoke(index);
            }

            PropertyChanged.Raise(this, "Waves");
        }

        /// <summary>A layer's size in the buffer's 16-bit units (what <see cref="WaveLayerCore"/> takes): 24-bit is 1.5 units a sample, 32-bit and float 2, plus a 4-unit header.</summary>
        internal static int Size16Bit(int size, WaveFormat format)
        {
            if (size <= 0) return format == WaveFormat.Int16 ? 0 : 4;
            switch (format)
            {
                case WaveFormat.Int24:
                    return checked((int)(((long)size * 3L + 1L) / 2L + 4L));
                case WaveFormat.Int32:
                case WaveFormat.Float32:
                    return checked((int)((long)size * 2L + 4L));
                default:
                    return size;
            }
        }

        // ------------------------------------------------------------------ loading without the audio lock (AUD2 CR38)
        // A file is decoded into a layer of its own, off the audio lock and off the UI thread (Decode: nothing else can reach that layer yet).
        // Only when it is complete is it published: under the audio lock, the slot's fields take the new layer list by reference (Publish),
        // a few assignments whatever the file's length. The audio thread, which holds the same lock for a whole buffer, sees the slot as it was
        // or as it is now, never a wave still being filled; the layers a replaced wave had stay untouched (an undo step keeps them).

        /// <summary>A wave read from a file into a layer nothing else holds yet.</summary>
        internal sealed class DecodedWave
        {
            internal WaveLayerCore Layer;
            internal WaveFormat Format;
            internal bool Stereo, Loops;
            internal string Path;
        }

        /// <summary>What a slot holds: its fields and its layers (the layer list is the content's own copy). Null stands for an empty slot.</summary>
        internal sealed class WaveContent
        {
            internal string Name, FileName;
            internal WaveFlags Flags;
            internal float Volume;
            internal List<WaveLayerCore> Layers;

            /// <summary>The memory its layers hold, for the history's cap.</summary>
            internal long Bytes => Layers.Sum(l => (long)l.SampleCount16Bit * 2 * Math.Max(1, l.ChannelCount));
        }

        /// <summary>Reads a file into a new layer: any thread, no lock. Throws what the file's reader throws; a cancelled read frees its buffer.</summary>
        internal static DecodedWave Decode(string path, CancellationToken cancel = default)
        {
            using var sf = SoundFile.OpenRead(path);
            if (sf.ChannelCount != 1 && sf.ChannelCount != 2) throw new Exception("Unsupported channel count.");
            var subformat = sf.Format & Format.SF_FORMAT_SUBMASK;
            WaveFormat wf;
            if (subformat == Format.SF_FORMAT_FLOAT || subformat == Format.SF_FORMAT_DOUBLE) wf = WaveFormat.Float32;
            else if (subformat == Format.SF_FORMAT_PCM_32) wf = WaveFormat.Int32;
            else if (subformat == Format.SF_FORMAT_PCM_24) wf = WaveFormat.Int24;
            else wf = WaveFormat.Int16;

            var inst = sf.Instrument;
            var rootnote = BuzzNote.FromMIDINote(Math.Max(0, inst.basenote - 12));  // -12 for backwards compatibility
            bool stereo = sf.ChannelCount == 2;
            var layer = new WaveLayerCore(new WaveCore(null), path, wf, rootnote, stereo, Size16Bit((int)sf.FrameCount, wf));
            try
            {
                layer.SampleRate = sf.SampleRate;
                bool loops = inst.loop_count > 0;
                if (loops)
                {
                    layer.LoopStart = (int)inst.loops[0].start;
                    layer.LoopEnd = (int)inst.loops[0].end + 1;                        // buzz loop is right-open, sndfile loop is right-closed
                }
                else
                {
                    layer.LoopStart = 0;
                    layer.LoopEnd = layer.SampleCount;
                }

                const int ReadBufferSize = 4096;
                var buffer = new float[ReadBufferSize * sf.ChannelCount];
                long framesread = 0;
                while (framesread < sf.FrameCount)
                {
                    cancel.ThrowIfCancellationRequested();
                    var n = sf.ReadFloat(buffer, ReadBufferSize);
                    if (n <= 0) break;
                    for (int ch = 0; ch < sf.ChannelCount; ch++)
                        layer.SetDataAsFloat(buffer, ch, sf.ChannelCount, ch, (int)framesread, (int)n);
                    framesread += n;
                }
                return new DecodedWave { Layer = layer, Format = wf, Stereo = stereo, Loops = loops, Path = path };
            }
            catch
            {
                layer.Release();
                throw;
            }
        }

        /// <summary>
        /// What slot <paramref name="index"/> holds once <paramref name="d"/> is loaded into it: a new wave (replacing what is there), or, with
        /// <paramref name="add"/>, the slot's layers and the new one. Null where the old way has to do it (a layer added to an empty slot, or one that
        /// asks the slot's layers to be converted to float or stereo first). Changes nothing.
        /// </summary>
        internal WaveContent Compose(int index, DecodedWave d, string name, bool add)
        {
            if (index < 0 || index >= waves.Count) return null;
            var old = WavesList[index];
            var content = new WaveContent { Name = name, FileName = d.Path, Volume = volume, Layers = new List<WaveLayerCore>() };
            var flags = d.Loops ? WaveFlags.Loop : 0;
            if (add)
            {
                if (old == null || old.LayersList.Count == 0) return null;
                int channels = d.Stereo ? 2 : 1;
                bool allFloat = true, allStereo = true;
                foreach (var l in old.LayersList)
                {
                    if (l.Format != WaveFormat.Float32) allFloat = false;
                    if (l.Format != d.Format && l.Format != WaveFormat.Float32) return null;       // the slot would be converted to float
                    if (l.ChannelCount == 1) allStereo = false;
                    if (l.ChannelCount != channels && l.ChannelCount != 2) return null;           // the slot would be converted to stereo
                }
                if (allFloat && d.Format != WaveFormat.Float32 || allStereo && !d.Stereo) return null;
                if (old.Flags.HasFlag(WaveFlags.Stereo) != d.Stereo || old.Flags.HasFlag(WaveFlags.Not16Bit) != (d.Format != WaveFormat.Int16)) return null;   // it would not join
                content.Layers.AddRange(old.LayersList);
                flags |= old.Flags;
            }
            else
            {
                if (d.Stereo) flags |= WaveFlags.Stereo;
                if (d.Format != WaveFormat.Int16) flags |= WaveFlags.Not16Bit;
            }
            content.Layers.Add(d.Layer);
            content.Flags = flags;
            return content;
        }

        /// <summary>The slot's content as it is now (null: empty). Nothing is copied but the list of layers.</summary>
        internal WaveContent Capture(int index)
        {
            var w = index >= 0 && index < waves.Count ? WavesList[index] : null;
            return w == null ? null : new WaveContent { Name = w.Name, FileName = w.FileName, Flags = w.Flags, Volume = w.Volume, Layers = new List<WaveLayerCore>(w.LayersList) };
        }

        /// <summary>
        /// Puts <paramref name="content"/> into the slot (null: empties it) and returns what was there, with the audio lock held for a handful
        /// of assignments: no sample is read or written. The replaced layers are not released, so the returned content can be put back.
        /// </summary>
        internal WaveContent Publish(int index, WaveContent content)
        {
            if (index < 0 || index >= waves.Count) return null;
            WaveContent previous;
            lock (ReBuzzCore.AudioLock)
            {
                previous = Capture(index);
                var w = WavesList[index];
                if (content == null)
                {
                    if (w != null)
                    {
                        w.WaveChanged -= W_WaveChanged;
                        WavesList[index] = null;
                    }
                }
                else
                {
                    if (w == null)
                    {
                        w = new WaveCore(buzz);
                        w.WaveChanged += W_WaveChanged;
                        WavesList[index] = w;
                    }
                    w.Index = index;
                    w.Name = content.Name;
                    w.FileName = content.FileName;
                    w.Volume = content.Volume;
                    w.Flags = content.Flags;
                    for (int i = 0; i < content.Layers.Count; i++)
                    {
                        content.Layers[i].Wave = w;
                        content.Layers[i].LayerIndex = i;
                    }
                    w.LayersList = new List<WaveLayerCore>(content.Layers);
                }
            }
            if (content == null) WaveChanged?.Invoke(index);
            PropertyChanged.Raise(this, "Waves");
            return previous;
        }

        /// <summary>Loads a file into a slot, or (null path) empties it. The file is decoded before the audio lock is taken (see above).</summary>
        public void LoadWave(int index, string path, string name, bool add)
        {
            if (path != null && index >= 0 && index < waves.Count)
            {
                var decoded = Decode(path);
                var content = Compose(index, decoded, name, add);
                if (content != null)
                {
                    var previous = Publish(index, content);
                    // Nothing keeps the layers the load replaced: free them (outside the lock; a reader in flight finishes first).
                    if (previous != null)
                        foreach (var l in previous.Layers)
                            if (!content.Layers.Contains(l)) l.Release();
                    return;
                }
                decoded.Layer.Release();
            }
            LoadWaveInLock(index, path, name, add);
        }

        // The old way: decodes with the audio lock held. Empties a slot, and loads what Compose can't (a slot converted to float or stereo).
        void LoadWaveInLock(int index, string path, string name, bool add)
        {
            lock (ReBuzzCore.AudioLock)
            {
                if (index < 0 || index >= waves.Count)
                    return;

                if (path == null) // Clear
                {
                    var w = WavesList[index];
                    if (w != null)
                    {
                        w.WaveChanged -= W_WaveChanged;
                        w.Clear();
                    }
                    WavesList[index] = null;

                    WaveChanged?.Invoke(index);
                }
                else
                {
                    using (var sf = SoundFile.OpenRead(path))
                    {
                        int ReadBufferSize = 4096;
                        var wavetable = buzz.SongCore.Wavetable;

                        // To support waves with more channels, update the read logic below
                        if (sf.ChannelCount != 1 && sf.ChannelCount != 2) throw new Exception("Unsupported channel count.");
                        var subformat = sf.Format & Format.SF_FORMAT_SUBMASK;

                        WaveFormat wf;

                        if (subformat == Format.SF_FORMAT_FLOAT || subformat == Format.SF_FORMAT_DOUBLE) wf = WaveFormat.Float32;
                        else if (subformat == Format.SF_FORMAT_PCM_32) wf = WaveFormat.Int32;
                        else if (subformat == Format.SF_FORMAT_PCM_24) wf = WaveFormat.Int24;
                        else wf = WaveFormat.Int16;

                        var inst = sf.Instrument;
                        var rootnote = BuzzNote.FromMIDINote(Math.Max(0, inst.basenote - 12));  // -12 for backwards compatibility

                        //when adding a new layer to a slot we need to make sure they are all in the same format, convert the old layers in the slot to float / stereo if needed.
                        int ChannelCount = sf.ChannelCount;
                        if (add == true)
                        {
                            WaveCommandHelpers.ConvertSlotIfNeeded(wavetable, index, ref wf, ref ChannelCount);
                        }

                        wavetable.AllocateWave(index, path, name, (int)sf.FrameCount, wf, ChannelCount == 2, rootnote, add, false);

                        var wave = wavetable.Waves[index];
                        var layerFirst = wave.Layers.Where(l => l.RootNote == rootnote).Last();      // multiple layers may have the same root, so use Last() to get the new one

                        layerFirst.SampleRate = sf.SampleRate;

                        if (inst.loop_count > 0)
                        {
                            wave.Flags |= WaveFlags.Loop;
                            layerFirst.LoopStart = (int)inst.loops[0].start;
                            layerFirst.LoopEnd = (int)inst.loops[0].end + 1;                         // buzz loop is right-open, sndfile loop is right-closed
                        }
                        else //no loop, we should set reasonable values
                        {
                            layerFirst.LoopStart = 0;
                            layerFirst.LoopEnd = layerFirst.SampleCount;
                        }

                        var buffer = new float[ReadBufferSize * sf.ChannelCount];

                        long framesread = 0;
                        while (framesread < sf.FrameCount)
                        {
                            var n = sf.ReadFloat(buffer, ReadBufferSize);
                            if (n <= 0) break;

                            for (int ch = 0; ch < sf.ChannelCount; ch++)
                            {
                                layerFirst.SetDataAsFloat(buffer, ch, sf.ChannelCount, ch, (int)framesread, (int)n);

                                //write the same data to the right channel too in case the new layer is mono but we converted the slot to stereo already
                                //if ((ConvertSlotToStereo == true && sf.ChannelCount == 1) || (AllLayersAreStereo == true && sf.ChannelCount == 1))
                                if ((ChannelCount == 2 && sf.ChannelCount == 1))
                                {
                                    //BuzzGUI.Common.Global.Buzz.DCWriteLine("COPY LEFT TO RIGHT ON NEW LAYER");
                                    layerFirst.SetDataAsFloat(buffer, 0, 1, 1, (int)framesread, (int)n);
                                }
                            }

                            framesread += n;
                        }
                    }
                }
            }
        }

        internal WaveCore CreateWave(ushort index)
        {
            var w = new WaveCore(buzz);
            w.WaveChanged += W_WaveChanged;
            WavesList[index] = w;

            return w;
        }

        internal bool IsPlayingWave()
        {
            return PlayWaveData != null || filePreview?.IsPlaying == true;
        }

        internal void PlayWave(WaveCore wave, int start, int end, LoopType looptype, int layer)
        {
            lock (ReBuzzCore.AudioLock)
            {
                StopPlayingWave();
                try
                {
                    if (layer < 0 || layer >= wave.Layers.Count)
                        layer = 0;

                    if (wave.Layers.Count == 0)
                        return;

                    PlayWaveData = new PlayWaveInfo()
                    {
                        wave = wave,
                        postion = start,
                        start = start,
                        end = end,
                        looptype = looptype,
                        layer = layer
                    };
                    realTimeResampler.Reset(Global.Buzz.SelectedAudioDriverSampleRate, wave.Layers[layer].SampleRate <= 0 ? 44100 : wave.Layers[layer].SampleRate, wave.Layers[layer].ChannelCount);
                }
                catch (Exception e)
                {
                }
            }
        }

        // Fork (AUD2 CR38, ENG-25): a file previews through BrowserPreview's voice: decoded ahead here, off the audio thread (up to two
        // minutes), and mixed by BrowserPreview.MixInto, which only reads the decoded samples. The audio thread opens and reads no file.
        // The browser strip's preview is the same voice: one file at a time.
        BrowserPreview filePreview;

        public void PlayWave(string file)
        {
            StopPlayingWave();
            try
            {
                var preview = new BrowserPreview();
                if (!preview.Load(file, 0)) return;
                filePreview = preview;
                preview.Play(buzz, false, false);
            }
            catch (Exception)
            {
            }
        }

        internal void StopPlayingWave()
        {
            lock (PlayWaveLock)
            {
                PlayWaveData = null;
            }
            var preview = filePreview;
            filePreview = null;
            preview?.Stop();
        }

        RealTimeResampler realTimeResampler = new();

        static int ReadBufferSize = 2 * 256;
        float[] wavetableAudiobuffer = new float[ReadBufferSize];

        // Read sampleCount stereo samples to buffer
        internal bool GetPlayWaveSamples(float[] buffer, int offset, int sampleCount)
        {
            lock (PlayWaveLock)
            {
                if (PlayWaveData != null)
                {
                    var vol = (float)Decibel.ToAmplitude(Volume);
                    if (PlayWaveData.wave != null && PlayWaveData.wave.Layers.Count > 0)
                    {
                        var layer = PlayWaveData.wave.Layers[PlayWaveData.layer];
                        while (realTimeResampler.AvailableFrames() < sampleCount)
                        {
                            layer.GetDataAsFloat(wavetableAudiobuffer, 0, 2, 0, PlayWaveData.postion, sampleCount);
                            layer.GetDataAsFloat(wavetableAudiobuffer, 0 + 1, 2, 1, PlayWaveData.postion, sampleCount);

                            realTimeResampler.FillBuffer(wavetableAudiobuffer, sampleCount);
                            PlayWaveData.postion += sampleCount;
                        }
                        realTimeResampler.GetSamples(buffer, offset, sampleCount);

                        for (int i = 0; i < sampleCount * 2; i++)
                        {
                            buffer[offset + i] *= vol;
                        }

                        if (PlayWaveData.end != -1 && PlayWaveData.postion >= PlayWaveData.end)
                            StopPlayingWave();
                        return true;
                    }
                }
                return false;
            }
        }
    }
}
