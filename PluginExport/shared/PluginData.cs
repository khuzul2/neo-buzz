// What a machine keeps besides its parameters (a patch, a wavetable, samples, a loop, a groove, training examples), as named blocks of bytes. The
// editor library makes them from the machine's own MachineState, the DSP library gives them to the engine, and the plug-in's state carries them:
// one format for all three. The two libraries have their own runtimes, so it crosses between them as one block of native memory, on the main thread.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace NeoExport
{
    internal sealed class PluginData
    {
        const int MaxBlocks = 1024;
        public readonly SortedDictionary<string, byte[]> Blocks = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);

        public byte[] this[string key]
        {
            get => Blocks.TryGetValue(key, out var b) ? b : null;
            set { if (value == null) Blocks.Remove(key); else Blocks[key] = value; }
        }

        public string Text(string key) => this[key] is { } b ? Encoding.UTF8.GetString(b) : "";
        public void SetText(string key, string text) => this[key] = string.IsNullOrEmpty(text) ? null : Encoding.UTF8.GetBytes(text);

        public byte[] ToBytes()
        {
            var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, Encoding.UTF8, true))
            {
                w.Write(Blocks.Count);
                foreach (var (k, v) in Blocks) { w.Write(k); w.Write(v.Length); w.Write(v); }
            }
            return ms.ToArray();
        }

        /// <summary>The blocks of a saved state, or null when the bytes are damaged (a length past the end, too many blocks).</summary>
        public static PluginData FromBytes(ReadOnlySpan<byte> bytes)
        {
            try
            {
                var d = new PluginData();
                using var r = new BinaryReader(new MemoryStream(bytes.ToArray()), Encoding.UTF8);
                int n = r.ReadInt32();
                if (n < 0 || n > MaxBlocks) return null;
                for (int i = 0; i < n; i++)
                {
                    string k = r.ReadString();
                    int len = r.ReadInt32();
                    if (len < 0 || len > r.BaseStream.Length - r.BaseStream.Position) return null;
                    d.Blocks[k] = r.ReadBytes(len);
                }
                return d;
            }
            catch (Exception) { return null; }
        }
    }

    /// <summary>A sample the user loaded into a plug-in: what a slot of the song's wavetable is in NeoBuzz. Block "wave:N", N = slot 1 to 200.</summary>
    internal sealed class PluginWave
    {
        public const int Slots = 200;
        public const int MaxFrames = 48000 * 600;
        public string Name = "";
        public int Rate = 44100;
        /// <summary>MIDI note the sample plays at its own speed.</summary>
        public int Root = 60;
        public float[] Left, Right;     // Right null: mono

        public static string Key(int slot) => "wave:" + slot.ToString("000", System.Globalization.CultureInfo.InvariantCulture);

        public byte[] ToBytes()
        {
            var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, Encoding.UTF8, true))
            {
                w.Write(Name ?? ""); w.Write(Rate); w.Write(Root); w.Write(Left.Length); w.Write(Right != null);
                w.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes<float>(Left));
                if (Right != null) w.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes<float>(Right));
            }
            return ms.ToArray();
        }

        public static PluginWave FromBytes(byte[] bytes)
        {
            if (bytes == null) return null;
            try
            {
                using var r = new BinaryReader(new MemoryStream(bytes), Encoding.UTF8);
                var p = new PluginWave { Name = r.ReadString(), Rate = r.ReadInt32(), Root = r.ReadInt32() };
                int n = r.ReadInt32(); bool stereo = r.ReadBoolean();
                if (n < 1 || n > MaxFrames || p.Rate < 1000 || p.Rate > 768000 || (long)n * (stereo ? 8 : 4) > r.BaseStream.Length - r.BaseStream.Position) return null;
                p.Left = Read(r, n);
                if (stereo) p.Right = Read(r, n);
                return p;
            }
            catch (Exception) { return null; }
        }

        static float[] Read(BinaryReader r, int n)
        {
            var x = new float[n];
            r.BaseStream.ReadExactly(System.Runtime.InteropServices.MemoryMarshal.AsBytes(x.AsSpan()));
            for (int i = 0; i < n; i++) if (!float.IsFinite(x[i])) x[i] = 0;
            return x;
        }
    }
}
