// Fork (docs/specs/native-format.md): the .nbl container. One file: a JSON manifest and a table of content-addressed blobs
// (SHA-256 of the raw bytes, deflated when that is smaller), then a SHA-256 of everything before it. Chunks are cut by
// the history store's chunker (ChunkStore.Split), so a sample or a machine's state cut here has the same hash as the
// same bytes in the song's embedded history: the file holds them once.
//
//   8 bytes   89 'N' 'B' 'L' 0D 0A 1A 0A
//   u32       container version (1)        u32  flags (0)
//   u64       manifest length              u64  blob count
//   manifest  UTF-8 JSON
//   index     per blob, sorted by hash: 32 bytes hash, 1 byte codec (0 raw, 1 deflate), u64 stored length
//   blobs     in index order
//   32 bytes  SHA-256 of all of the above
//
// Integers are little-endian. The bytes depend only on the content: no time stamps, no ordering that a hash table picks.

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using ReBuzz.Core.SongHistory;

namespace ReBuzz.FileOps.Nbl
{
    /// <summary>A reference to a blob, as the manifest writes it.</summary>
    internal readonly record struct BlobRef(string Hash, long Size);

    /// <summary>The blobs of a file being written. Add returns the hash; the same bytes are held once.</summary>
    internal sealed class NblBlobSet
    {
        readonly SortedDictionary<string, (byte Codec, byte[] Stored)> blobs = new(StringComparer.Ordinal);

        public int Count => blobs.Count;

        public IEnumerable<KeyValuePair<string, (byte Codec, byte[] Stored)>> All => blobs;

        /// <summary>One blob.</summary>
        public BlobRef Add(byte[] data) => Add(data, 0, data.Length);

        public BlobRef Add(byte[] data, int offset, int length)
        {
            string hash = ChunkStore.HashOf(new ReadOnlySpan<byte>(data, offset, length));
            if (!blobs.ContainsKey(hash))
                blobs[hash] = Compress(data, offset, length);
            return new BlobRef(hash, length);
        }

        /// <summary>Data in pieces cut where the content says (the history store's chunker): one reference per piece.</summary>
        public List<BlobRef> AddChunked(byte[] data)
        {
            var list = new List<BlobRef>();
            if (data.Length == 0) return list;
            foreach (var (off, len) in ChunkStore.Split(data))
                list.Add(Add(data, off, len));
            return list;
        }

        /// <summary>A chunk the history store holds (deflated, named by the hash of what it inflates to): taken as it is.</summary>
        public void AddStoredDeflate(string hash, byte[] stored) => AddStored(hash, 1, stored);

        /// <summary>A blob as an opened file held it (carried over from another file): codec and stored bytes.</summary>
        public void AddStored(string hash, byte codec, byte[] stored)
        {
            if (!blobs.ContainsKey(hash))
                blobs[hash] = (codec, stored);
        }

        static (byte, byte[]) Compress(byte[] data, int offset, int length)
        {
            var ms = new MemoryStream();
            using (var z = new DeflateStream(ms, CompressionLevel.Fastest, true))
                z.Write(data, offset, length);
            if (ms.Length < length) return (1, ms.ToArray());
            var raw = new byte[length];
            Buffer.BlockCopy(data, offset, raw, 0, length);
            return (0, raw);
        }
    }

    internal static class NblContainer
    {
        public static readonly byte[] Magic = { 0x89, (byte)'N', (byte)'B', (byte)'L', 0x0D, 0x0A, 0x1A, 0x0A };
        public const int Version = 1;
        const int HeaderSize = 8 + 4 + 4 + 8 + 8;

        public static bool LooksLikeOne(string path)
        {
            try
            {
                using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                var head = new byte[Magic.Length];
                return f.Read(head, 0, head.Length) == head.Length && head.AsSpan().SequenceEqual(Magic);
            }
            catch (IOException) { return false; }
        }

        /// <summary>The file's bytes (for tests and small files; a save streams through <see cref="Write"/>).</summary>
        public static byte[] Build(byte[] manifest, NblBlobSet blobs)
        {
            var ms = new MemoryStream();
            Write(ms, manifest, blobs);
            return ms.ToArray();
        }

        /// <summary>
        /// Writes the file to <paramref name="output"/> piece by piece: header, manifest, index, then each blob, with the
        /// SHA-256 of what was written so far kept as it goes and put last. Nothing is copied into a second buffer, so a song of
        /// any size saves in the memory of its blobs alone (and past 2 GB). The bytes are those the whole-file writer made.
        /// </summary>
        public static void Write(Stream output, byte[] manifest, NblBlobSet blobs)
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            void Put(ReadOnlySpan<byte> bytes)
            {
                sha.AppendData(bytes);
                output.Write(bytes);
            }

            var head = new byte[HeaderSize];
            Magic.CopyTo(head, 0);
            BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(8), (uint)Version);
            BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(12), (uint)0);
            BinaryPrimitives.WriteUInt64LittleEndian(head.AsSpan(16), (ulong)manifest.Length);
            BinaryPrimitives.WriteUInt64LittleEndian(head.AsSpan(24), (ulong)blobs.Count);
            Put(head);
            Put(manifest);
            var entry = new byte[41];
            foreach (var b in blobs.All)
            {
                Convert.FromHexString(b.Key).CopyTo(entry, 0);
                entry[32] = b.Value.Codec;
                BinaryPrimitives.WriteUInt64LittleEndian(entry.AsSpan(33), (ulong)b.Value.Stored.Length);
                Put(entry);
            }
            foreach (var b in blobs.All)
                Put(b.Value.Stored);
            output.Write(sha.GetHashAndReset());
        }

        /// <summary>
        /// Writes the file so that a crash or a full disk leaves the old file whole: a temporary file in the same folder,
        /// flushed to the disk, then renamed over the target.
        /// </summary>
        public static void WriteAtomic(string path, byte[] manifest, NblBlobSet blobs)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            string temp = Path.Combine(dir, "." + Path.GetFileName(path) + ".tmp-" + Guid.NewGuid().ToString("N"));
            try
            {
                using (var f = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
                {
                    Write(f, manifest, blobs);
                    f.Flush(true);
                }
                File.Move(temp, path, overwrite: true);
            }
            catch
            {
                try { File.Delete(temp); } catch (IOException) { }
                throw;
            }
        }

        /// <summary>An opened file: the manifest and the blobs, read on demand.</summary>
        public sealed class Reader : IDisposable
        {
            readonly FileStream file;
            readonly Dictionary<string, (byte Codec, long Offset, long Length)> index = new();

            public byte[] Manifest { get; }
            public int ContainerVersion { get; }

            public Reader(string path)
            {
                file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                try
                {
                    if (file.Length < HeaderSize + 32) throw new InvalidDataException("Not a NeoBuzz Live song (too short).");
                    var head = new byte[HeaderSize];
                    file.ReadExactly(head);
                    if (!head.AsSpan(0, Magic.Length).SequenceEqual(Magic)) throw new InvalidDataException("Not a NeoBuzz Live song.");
                    ContainerVersion = (int)BitConverter.ToUInt32(head, 8);
                    if (ContainerVersion > Version) throw new InvalidDataException($"This song needs a newer NeoBuzz Live (container version {ContainerVersion}).");
                    ulong manifestLength = BitConverter.ToUInt64(head, 16), count = BitConverter.ToUInt64(head, 24);
                    if (manifestLength > ChunkStore.MaxInflatedBytes || count > 1_000_000UL)
                        throw new InvalidDataException("The song file is damaged (sizes).");
                    long indexBytes = checked((long)count * 41);
                    if (manifestLength > (ulong)file.Length || indexBytes > file.Length) throw new InvalidDataException("The song file is damaged (sizes).");
                    Manifest = new byte[manifestLength];
                    file.ReadExactly(Manifest);
                    var idx = new byte[indexBytes];
                    file.ReadExactly(idx);
                    long offset = HeaderSize + (long)manifestLength + indexBytes;
                    for (int i = 0; i < (long)count; i++)
                    {
                        string hash = Convert.ToHexString(idx.AsSpan(i * 41, 32)).ToLowerInvariant();
                        long len = checked((long)BitConverter.ToUInt64(idx, i * 41 + 33));
                        if (len < 0 || len > file.Length - offset)
                            throw new InvalidDataException("The song file is damaged (blob size).");
                        index[hash] = (idx[i * 41 + 32], offset, len);
                        offset = checked(offset + len);
                    }
                    if (offset + 32 != file.Length) throw new InvalidDataException("The song file is damaged (it is cut short or has extra bytes).");
                    VerifyTrailer();
                }
                catch
                {
                    file.Dispose();
                    throw;
                }
            }

            void VerifyTrailer()
            {
                file.Position = 0;
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[1 << 16];
                long left = file.Length - 32;
                while (left > 0)
                {
                    int n = file.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
                    if (n <= 0) throw new EndOfStreamException();
                    sha.AppendData(buffer, 0, n);
                    left -= n;
                }
                var expected = new byte[32];
                file.ReadExactly(expected);
                if (!sha.GetHashAndReset().AsSpan().SequenceEqual(expected))
                    throw new InvalidDataException("The song file is damaged (its checksum doesn't match).");
            }

            public bool Has(string hash) => index.ContainsKey(hash);

            public IEnumerable<string> Hashes => index.Keys;

            /// <summary>The blob's bytes as stored (what the history store keeps for a chunk).</summary>
            public (byte Codec, byte[] Stored) GetStored(string hash)
            {
                if (!index.TryGetValue(hash, out var e)) throw new InvalidDataException("The song file is missing a part: " + hash);
                file.Position = e.Offset;
                var stored = new byte[checked((int)e.Length)];
                file.ReadExactly(stored);
                return (e.Codec, stored);
            }

            /// <summary>The blob's bytes, checked against its name.</summary>
            public byte[] Get(string hash)
            {
                var (codec, stored) = GetStored(hash);
                byte[] raw;
                if (codec == 1)
                {
                    raw = ChunkStore.Inflate(stored);
                }
                else if (codec == 0)
                {
                    if (stored.Length > ChunkStore.MaxInflatedBytes)
                        throw new InvalidDataException("A part of the song file exceeds the maximum allowed blob size.");
                    raw = stored;
                }
                else throw new InvalidDataException("The song file uses a storage method this version doesn't know.");
                if (ChunkStore.HashOf(raw) != hash) throw new InvalidDataException("A part of the song file doesn't match its name: " + hash);
                return raw;
            }

            public void Dispose() => file.Dispose();
        }
    }
}
