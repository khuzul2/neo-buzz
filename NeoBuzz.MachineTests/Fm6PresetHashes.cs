using System.Security.Cryptography;
using NeoBuzz.Fm6;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// The fingerprint of every Neo FM6 factory preset's sound (chords, a melody and releases), to compare two builds: a change that must not touch the
    /// sound leaves the file as it was (issue #360).
    ///
    ///   FM6_HASHES=/tmp/before.txt dotnet test NeoBuzz.MachineTests --filter FullyQualifiedName~Fm6PresetHashes
    /// </summary>
    [TestFixture]
    [Explicit("Writes the presets' fingerprints to the file FM6_HASHES names, to compare two builds.")]
    public class Fm6PresetHashes
    {
        [Test]
        public void Write()
        {
            string file = Environment.GetEnvironmentVariable("FM6_HASHES") ?? throw new InvalidOperationException("FM6_HASHES names the file to write");
            var lines = Fm6WavesPack.Presets().AsParallel().AsOrdered().Select(p => $"{p.Name}\t{Hash(p.Values)}").ToArray();
            File.WriteAllLines(file, lines);
            Assert.That(lines.Length, Is.GreaterThanOrEqualTo(39));
        }

        static string Hash(NeoBuzz.Dsp.ParamValues values)
        {
            var e = new FmEngine(values);
            e.SetSampleRate(48000);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            float[] l = new float[FmEngine.MaxBlock], r = new float[FmEngine.MaxBlock];
            var bytes = new byte[8 * FmEngine.MaxBlock];
            int[] notes = { 36, 48, 60, 64, 67, 72, 84, 55 };
            for (int block = 0; block < 1500; block++)   // 8 s
            {
                if (block % 90 == 0 && block < 1080) e.NoteOn(block, notes[block / 90 % 8], block / 90 % 3 == 0 ? 1f : 0.55f);
                if (block % 90 == 70 && block < 1080) e.NoteOff(block - 70);
                Array.Clear(l); Array.Clear(r);
                e.Process(l, r, FmEngine.MaxBlock);
                Buffer.BlockCopy(l, 0, bytes, 0, 4 * l.Length);
                Buffer.BlockCopy(r, 0, bytes, 4 * l.Length, 4 * r.Length);
                sha.AppendData(bytes);
            }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
    }
}
