using System.Collections.ObjectModel;
using System.ComponentModel;
using BuzzGUI.Interfaces;

namespace NeoBuzz.MachineTests
{
    /// <summary>A wave layer of the tests' own: samples in arrays, a buffer address the test can change (ReBuzz frees and reallocates a replaced wave's), and reads it can make throw.</summary>
    internal sealed class FakeLayer : IWaveLayer
    {
        public float[] Left, Right;
        public IntPtr Raw = new IntPtr(1);
        public int Rate = 48000, Root, Start, End;
        public bool ThrowOnRead;
        public int Reads;

        public FakeLayer(float[] left, float[] right = null) { Left = left; Right = right; End = left.Length; }

        /// <summary>A ramp: sample i of a layer is (i + offset) / 1000, the right channel's its negative.</summary>
        public static FakeLayer Ramp(int frames, bool stereo = false, float offset = 0)
        {
            var l = new float[frames];
            for (int i = 0; i < frames; i++) l[i] = (i + offset) / 1000f;
            return new FakeLayer(l, stereo ? Array.ConvertAll(l, x => -x) : null);
        }

        public string Path => "";
        public IntPtr RawSamples => Raw;
        public WaveFormat Format => WaveFormat.Float32;
        public int SampleCount => Left.Length;
        public int RootNote { get => Root; set => Root = value; }
        public int SampleRate { get => Rate; set => Rate = value; }
        public int LoopStart { get => Start; set => Start = value; }
        public int LoopEnd { get => End; set => End = value; }
        public int ChannelCount => Right == null ? 1 : 2;

        public void GetDataAsFloat(float[] output, int outoffset, int outstride, int channel, int offset, int count)
        {
            Reads++;
            if (ThrowOnRead) throw new InvalidOperationException("the wave is gone");
            var src = channel == 1 && Right != null ? Right : Left;
            for (int i = 0; i < count; i++) output[outoffset + i * outstride] = src[offset + i];
        }

        public void SetDataAsFloat(float[] input, int inoffset, int instride, int channel, int offset, int count) { }
        public void InvalidateData() { }
        public event PropertyChangedEventHandler PropertyChanged { add { } remove { } }
    }

    internal sealed class FakeWave : IWave
    {
        readonly List<IWaveLayer> layers;
        public FakeWave(string name, params IWaveLayer[] layers) { Name = name; this.layers = new List<IWaveLayer>(layers); Layers = new ReadOnlyCollection<IWaveLayer>(this.layers); }
        public int Index => 0;
        public string Name { get; set; }
        public WaveFlags Flags { get; set; }
        public float Volume { get; set; } = 1f;
        public ReadOnlyCollection<IWaveLayer> Layers { get; }
        public IEnvelope GetEnvelope(int index, IMachine m) => null;
        public void Play(IMachine m, int start = 0, int end = -1, LoopType looptype = LoopType.None, int layer = -1) { }
        public void Stop(IMachine m) { }
        public event PropertyChangedEventHandler PropertyChanged { add { } remove { } }
    }

    /// <summary>The song's wavetable: 200 slots (1-based in Put), a WaveChanged the test raises.</summary>
    internal sealed class FakeTable : IWavetable
    {
        readonly List<IWave> waves = new List<IWave>(new IWave[200]);
        public FakeTable() { Waves = new ReadOnlyCollection<IWave>(waves); }
        public ISong Song => null;
        public ReadOnlyCollection<IWave> Waves { get; }
        public float Volume { get; set; }
        public void AllocateWave(int index, string path, string name, int size, WaveFormat format, bool stereo, int root, bool add, bool wavechangedevent) { }
        public void LoadWave(int index, string path, string name, bool add) { }
        public void PlayWave(string path) { }
        public event Action<int> WaveChanged;
        public event PropertyChangedEventHandler PropertyChanged { add { } remove { } }

        public FakeWave Put(int slot, string name, params IWaveLayer[] layers)
        {
            var w = new FakeWave(name, layers);
            waves[slot - 1] = w;
            return w;
        }

        public void Remove(int slot) => waves[slot - 1] = null;
        public void Raise(int index) => WaveChanged?.Invoke(index);
    }
}
