using System.Text;
using static NeoBuzz.MachineTests.AmpRig;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// The sources of the AMP2d listening pack: GuitarSet excerpts (CC BY 4.0, read from the folder NEO_AMP_SOURCES, never copied into the repository) and our own bass
    /// line. The same mapping is used by the pack, by the loudness calibration of the mixes (NeoAmpLabD) and by the loudness gate (NeoAmpSectionTests).
    /// </summary>
    internal static class NeoAmpPackSources
    {
        public static readonly string[] Presets =
        {
            "Clean — Warm Jazz", "Clean — Glassy", "Crunch — Edge of Breakup", "Crunch — Classic Rock", "Lead — Singing Sustain", "High Gain — Tight Rhythm", "Bass — Round Clean", "Bass — Growl",
        };

        /// <summary>The excerpt each preset is heard on in the pack (and the bass line for the two bass presets).</summary>
        public static string FileFor(string preset) => preset switch
        {
            "Clean — Warm Jazz" or "Clean — Glassy" => "05-strummed-chords.wav",
            "Crunch — Edge of Breakup" => "03-funk-rhythm.wav",
            "Crunch — Classic Rock" => "01-rock-chords.wav",
            "Lead — Singing Sustain" => "04-funk-lead.wav",
            "High Gain — Tight Rhythm" => "02-rock-lead.wav",
            _ => "bass",
        };

        public static string Folder => Environment.GetEnvironmentVariable("NEO_AMP_SOURCES");

        public static bool Available => !string.IsNullOrEmpty(Folder) && Directory.Exists(Folder);

        public static float[] Load(string file)
        {
            if (file == "bass") return AmpSources.Bass(12.0, 0.25);
            return ReadWav(Path.Combine(Folder, file));
        }

        public static float[] For(string preset) => Load(FileFor(preset));

        /// <summary>A 16-bit mono PCM WAV at 48 kHz.</summary>
        public static float[] ReadWav(string path)
        {
            var b = File.ReadAllBytes(path);
            int pos = 12, bits = 0, channels = 0, rate = 0;
            while (pos + 8 <= b.Length)
            {
                string id = Encoding.ASCII.GetString(b, pos, 4);
                int size = BitConverter.ToInt32(b, pos + 4);
                if (id == "fmt ") { channels = BitConverter.ToInt16(b, pos + 10); rate = BitConverter.ToInt32(b, pos + 12); bits = BitConverter.ToInt16(b, pos + 22); }
                else if (id == "data")
                {
                    Assert.That(bits, Is.EqualTo(16)); Assert.That(channels, Is.EqualTo(1)); Assert.That(rate, Is.EqualTo(Rate));
                    int n = Math.Min(size, b.Length - pos - 8) / 2;
                    var x = new float[n];
                    for (int i = 0; i < n; i++) x[i] = BitConverter.ToInt16(b, pos + 8 + 2 * i) / 32768f;
                    return x;
                }
                pos += 8 + size + (size & 1);
            }
            throw new InvalidDataException(path);
        }
    }
}
