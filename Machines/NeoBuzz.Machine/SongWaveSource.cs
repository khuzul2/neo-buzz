#nullable disable
// The song's waves into a machine, once for every machine that reads them (Neo Sampler, Neo Grain, Neo Amp, Neo Space, Neo Groove).
// ReBuzz changes waves on the thread that owns the song (its UI thread, which also runs the agent server's tools), loads take the audio lock, and a wave's
// memory is freed when it is replaced. So a wave's samples are read only where that cannot happen meanwhile: in Work (under the audio lock) or on the
// song's own thread (Synchronise, which renders ask first, through the machine's Busy). A background timer (every 200 ms, and at once when ReBuzz says a
// wave changed or the machine wants another slot) compares what each wanted slot holds with what was read (by buffer, length, format, rate, root and
// loop) and makes room for a copy; Pump, called from Work, copies up to FramesPerBlock frames a block into it (no allocation); the timer then asks the
// machine to build its product from the copy (make) and hands it over (apply). A product is built from a copy the audio thread never sees again.
// A copy that throws, or whose wave was replaced meanwhile, is marked Failed once and left alone until the next scan makes a new one: a wave that keeps
// throwing costs one exception per scan, never one per audio block.

using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using BuzzGUI.Interfaces;

namespace NeoBuzz.Machine
{
    internal sealed class SongWaveSource : IDisposable
    {
        public const int FramesPerBlock = 16384;
        /// <summary>The song's wavetable has this many slots.</summary>
        public const int MaxSlots = 200;
        /// <summary>What a channel's slot is: not wanted, ready (its product is published), missing (no wave there), or being copied.</summary>
        public const int NotWanted = 0, Ready = 1, Missing = 2, Loading = 3;

        /// <summary>What a slot held when it was read: its wave and each layer's state (one layer, or all of them).</summary>
        internal sealed class Signature
        {
            public int Slot, Generation;
            public IWave Wave;
            public string Name;
            public WaveFlags Flags;
            public float Volume;
            public IWaveLayer[] Layers;
            public IntPtr[] Raw;
            public int[] Frames, Channels, Rate, Root, LoopStart, LoopEnd;
            public WaveFormat[] Format;

            public static Signature Of(int slot, IWave w, int generation, bool allLayers)
            {
                if (w == null) return null;
                var all = w.Layers?.Where(l => l != null && l.SampleCount > 0);
                var layers = (allLayers ? all?.ToArray() : all?.Take(1).ToArray()) ?? Array.Empty<IWaveLayer>();
                if (layers.Length == 0) return null;
                int n = layers.Length;
                var s = new Signature
                {
                    Slot = slot, Wave = w, Name = w.Name ?? "", Flags = w.Flags, Volume = w.Volume, Generation = generation, Layers = layers,
                    Raw = new IntPtr[n], Frames = new int[n], Channels = new int[n], Rate = new int[n], Root = new int[n],
                    LoopStart = new int[n], LoopEnd = new int[n], Format = new WaveFormat[n],
                };
                for (int i = 0; i < n; i++)
                {
                    var l = layers[i];
                    s.Raw[i] = l.RawSamples;
                    s.Frames[i] = l.SampleCount;
                    s.Channels[i] = Math.Clamp(l.ChannelCount, 1, 2);
                    s.Rate[i] = l.SampleRate > 0 ? l.SampleRate : 44100;
                    s.Root[i] = l.RootNote;
                    s.LoopStart[i] = l.LoopStart;
                    s.LoopEnd[i] = l.LoopEnd;
                    s.Format[i] = l.Format;
                }
                return s;
            }

            public bool Same(Signature o)
            {
                if (o == null || o.Slot != Slot || o.Wave != Wave || o.Name != Name || o.Flags != Flags || o.Volume != Volume || o.Generation != Generation ||
                    o.Layers.Length != Layers.Length) return false;
                for (int i = 0; i < Layers.Length; i++)
                    if (o.Layers[i] != Layers[i] || o.Raw[i] != Raw[i] || o.Frames[i] != Frames[i] || o.Channels[i] != Channels[i] || o.Rate[i] != Rate[i] ||
                        o.Root[i] != Root[i] || o.LoopStart[i] != LoopStart[i] || o.LoopEnd[i] != LoopEnd[i] || o.Format[i] != Format[i]) return false;
                return true;
            }

            /// <summary>Whether a layer still has the buffer it was read with (cheap property reads: no allocation).</summary>
            public bool Holds(int i)
            {
                var l = Layers[i];
                return l.RawSamples == Raw[i] && l.SampleCount == Frames[i] && l.ChannelCount == Channels[i];
            }
        }

        /// <summary>A slot being copied in: room for its layers' samples (Count frames of each), filled block by block.</summary>
        internal sealed class Load
        {
            public Signature Sig;
            public int Slot;
            public int[] Count;
            public float[][] Left, Right;
            public int Layer, Frame;
            public volatile bool Copied, Failed;
        }

        /// <summary>One slot wanted, what was read of it and what the machine made of it.</summary>
        internal sealed class Channel
        {
            /// <summary>The slot to read (1 to 200); below 1, none.</summary>
            public volatile int Wanted;
            internal Load Pending;
            internal Signature Published;
            internal object Product;
            internal int ProductSlot, MissingSlot;
            internal volatile int State;
            internal string Name;
            /// <summary>0-based; a machine that gives every slot a channel reads slot Index + 1.</summary>
            public int Index;
        }

        readonly Func<IWavetable> wavetable;
        readonly bool allLayers;
        readonly Func<Signature, int, int> limit;
        readonly Func<Load, object> make;
        readonly Action<Channel, object> apply;
        readonly Action beforeScan;
        readonly object gate = new object(), scan = new object();
        readonly Channel[] channels;
        readonly int[] generation = new int[MaxSlots];
        int generationAll, pumping, pendingCount;
        IWavetable subscribed;
        Timer timer;
        volatile bool disposed;

        /// <param name="wavetable">The song's wavetable (null while there is none).</param>
        /// <param name="channelCount">How many slots are read at once.</param>
        /// <param name="make">Builds the machine's product from a copied slot (on the timer thread; the copy is ours now). Null: no product.</param>
        /// <param name="apply">Hands a product to the machine, or null to let the last one go; under the gate, so with the channel's state.</param>
        /// <param name="allLayers">Every layer of the wave (else the first one).</param>
        /// <param name="limit">How many frames of a layer to copy (default all of them).</param>
        /// <param name="beforeScan">Where a machine sets its channels' Wanted slots when it works them out at each scan.</param>
        /// <param name="timerMs">The scan period; Timeout.Infinite for none (tests scan through Synchronise).</param>
        public SongWaveSource(Func<IWavetable> wavetable, int channelCount, Func<Load, object> make, Action<Channel, object> apply = null, bool allLayers = false,
                              Func<Signature, int, int> limit = null, Action beforeScan = null, int timerMs = 200)
        {
            this.wavetable = wavetable;
            this.make = make;
            this.apply = apply;
            this.allLayers = allLayers;
            this.limit = limit;
            this.beforeScan = beforeScan;
            channels = new Channel[channelCount];
            for (int i = 0; i < channelCount; i++) channels[i] = new Channel { Index = i };
            if (timerMs != Timeout.Infinite) timer = new Timer(_ => Tick(), null, 50, timerMs);
        }

        internal Channel this[int index] => channels[index];

        /// <summary>Copies are waiting for Work (or for <see cref="Synchronise"/>).</summary>
        public bool Pending => Volatile.Read(ref pendingCount) > 0;

        /// <summary>The slot (1 to 200, 0 = none) a channel reads; a change is scanned at once.</summary>
        public void Want(int channel, int slot, bool readAgain = false)
        {
            var c = channels[channel];
            if (slot == c.Wanted) return;
            if (readAgain && slot >= 1) lock (gate) { c.Published = null; c.MissingSlot = 0; }
            c.Wanted = slot;
            Poke();
        }

        /// <summary>The state of a channel's slot (one of <see cref="NotWanted"/> … <see cref="Loading"/>).</summary>
        public int StateOf(int channel) => channels[channel].State;

        /// <summary>The name of the wave a channel reads (UI thread reads it; may be a moment old).</summary>
        public string Name(int channel) => Volatile.Read(ref channels[channel].Name);

        /// <summary>Whether a slot's wave is read in (and its product, null unless Ready), is missing from the song, or is being read; any channel.</summary>
        public int Probe(int slot, out object product)
        {
            lock (gate)
            {
                foreach (var c in channels)
                {
                    if (c.Product != null && c.ProductSlot == slot) { product = c.Product; return Ready; }
                    if (c.MissingSlot == slot) { product = null; return Missing; }
                }
            }
            product = null;
            return Loading;
        }

        /// <summary>Whether a slot's wave is missing from the song, as the last scan saw it (any channel).</summary>
        public bool IsMissing(int slot)
        {
            lock (gate) return channels.Any(c => c.MissingSlot == slot);
        }

        /// <summary>The name of a song slot's wave, or null (the song's own thread).</summary>
        public string WaveName(int slot)
        {
            try
            {
                var waves = wavetable()?.Waves;
                return waves != null && slot >= 1 && slot <= waves.Count ? waves[slot - 1]?.Name : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        void Poke()
        {
            try { timer?.Change(0, 200); } catch (ObjectDisposedException) { }
        }

        /// <summary>One timer scan: reads the wanted slots, makes room for what changed, builds what was copied.</summary>
        internal void Tick()
        {
            if (disposed || !Monitor.TryEnter(scan)) return;
            try
            {
                Scan();
                BuildCopied();
            }
            catch (Exception)
            {
                // A wavetable changing under the read (a list being edited): the next tick reads it again.
            }
            finally
            {
                Monitor.Exit(scan);
            }
        }

        void OnWaveChanged(int index)
        {
            if (index >= 0 && index < MaxSlots) Interlocked.Increment(ref generation[index]);
            else Interlocked.Increment(ref generationAll);
            Poke();
        }

        /// <summary>Compares the wanted slots with what was read and makes room for what changed.</summary>
        void Scan()
        {
            var wt = wavetable();
            if (wt != subscribed)
            {
                if (subscribed != null) subscribed.WaveChanged -= OnWaveChanged;
                subscribed = wt;
                if (wt != null) wt.WaveChanged += OnWaveChanged;
            }
            beforeScan?.Invoke();
            var waves = wt?.Waves;
            foreach (var c in channels) ScanChannel(c, waves);
        }

        void ScanChannel(Channel c, ReadOnlyCollection<IWave> waves)
        {
            int slot = c.Wanted;
            if (slot < 1)
            {
                // Not wanted: let the samples go (a machine that wants the slot again reads them again).
                Release(c, NotWanted, 0, null);
                return;
            }
            var w = waves != null && slot <= waves.Count ? waves[slot - 1] : null;
            var sig = Signature.Of(slot, w, Volatile.Read(ref generationAll) + (slot <= MaxSlots ? Volatile.Read(ref generation[slot - 1]) : 0), allLayers);
            if (sig == null)
            {
                Release(c, Missing, slot, WaveName(slot));
                return;
            }
            Volatile.Write(ref c.Name, sig.Name);
            lock (gate)
            {
                c.MissingSlot = 0;
                var p = c.Pending;
                if (p != null && p.Sig.Same(sig) && !p.Failed) return;
                if (p == null && sig.Same(c.Published)) { c.State = Ready; return; }
            }
            int n = sig.Layers.Length;
            var load = new Load { Sig = sig, Slot = slot, Count = new int[n], Left = new float[n][], Right = new float[n][] };
            for (int l = 0; l < n; l++)
            {
                int frames = limit == null ? sig.Frames[l] : Math.Clamp(limit(sig, l), 0, sig.Frames[l]);
                load.Count[l] = frames;
                load.Left[l] = new float[frames];
                load.Right[l] = sig.Channels[l] > 1 ? new float[frames] : null;
            }
            lock (gate)
            {
                SetPending(c, load);
                c.State = Loading;
            }
        }

        /// <summary>The slot is not wanted or holds nothing: nothing is copied for it, and the product of the last read is let go.</summary>
        void Release(Channel c, int state, int missingSlot, string name)
        {
            lock (gate)
            {
                SetPending(c, null);
                c.Published = null;
                c.MissingSlot = missingSlot;
                c.State = state;
                if (c.Product != null)
                {
                    c.Product = null;
                    c.ProductSlot = 0;
                    apply?.Invoke(c, null);
                }
            }
            Volatile.Write(ref c.Name, name);
        }

        void SetPending(Channel c, Load load)
        {
            if (c.Pending == null && load != null) Interlocked.Increment(ref pendingCount);
            else if (c.Pending != null && load == null) Interlocked.Decrement(ref pendingCount);
            Volatile.Write(ref c.Pending, load);
        }

        /// <summary>Copies waiting samples, up to <paramref name="budget"/> frames: in Work (under the audio lock), or on the song's thread. Allocates nothing.</summary>
        public void Pump(int budget)
        {
            if (Volatile.Read(ref pendingCount) == 0) return;
            if (Interlocked.CompareExchange(ref pumping, 1, 0) != 0) return;
            try
            {
                foreach (var c in channels)
                {
                    if (budget <= 0) break;
                    var load = Volatile.Read(ref c.Pending);
                    if (load == null || load.Copied || load.Failed) continue;
                    budget -= Copy(load, budget);
                }
            }
            finally
            {
                Volatile.Write(ref pumping, 0);
            }
        }

        /// <summary>Copies up to <paramref name="budget"/> frames of a load; the frames copied. A wave gone from under the copy marks the load Failed, once: the scan reads it again.</summary>
        static int Copy(Load load, int budget)
        {
            int used = 0;
            try
            {
                var sig = load.Sig;
                while (used < budget && load.Layer < sig.Layers.Length)
                {
                    int l = load.Layer;
                    if (!sig.Holds(l))
                    {
                        load.Failed = true;   // replaced meanwhile
                        return used;
                    }
                    int n = Math.Min(budget - used, load.Count[l] - load.Frame);
                    if (n > 0)
                    {
                        var layer = sig.Layers[l];
                        layer.GetDataAsFloat(load.Left[l], load.Frame, 1, 0, load.Frame, n);
                        if (load.Right[l] != null) layer.GetDataAsFloat(load.Right[l], load.Frame, 1, 1, load.Frame, n);
                        load.Frame += n;
                        used += n;
                    }
                    if (load.Frame >= load.Count[l])
                    {
                        load.Layer++;
                        load.Frame = 0;
                    }
                }
                if (load.Layer >= sig.Layers.Length) load.Copied = true;
            }
            catch (Exception)
            {
                load.Failed = true;           // a wave that throws is not asked again until the next scan
            }
            return used;
        }

        /// <summary>Builds the products of copied slots and hands them to the machine.</summary>
        void BuildCopied()
        {
            foreach (var c in channels)
            {
                var load = Volatile.Read(ref c.Pending);
                if (load == null || !load.Copied || load.Failed) continue;
                object product;
                try { product = make?.Invoke(load); }
                catch (Exception)
                {
                    load.Failed = true;       // the next scan copies it again, once
                    continue;
                }
                lock (gate)
                {
                    if (c.Pending != load) continue;
                    c.Product = product;
                    c.ProductSlot = load.Slot;
                    c.Published = load.Sig;
                    c.MissingSlot = 0;
                    SetPending(c, null);
                    c.State = Ready;
                    if (product != null) apply?.Invoke(c, product);
                }
            }
        }

        /// <summary>
        /// The song's own thread (a render asks first): reads the wanted slots, copies and builds everything waiting, now. Whether anything is still
        /// waiting afterwards.
        /// </summary>
        public bool Synchronise()
        {
            if (disposed) return false;
            lock (scan)
            {
                try
                {
                    Scan();
                    while (true)
                    {
                        Pump(int.MaxValue);
                        if (!AnyToCopy() || Volatile.Read(ref pumping) == 0) break;
                        Thread.Yield();           // Work is copying: wait for it
                    }
                    BuildCopied();
                    // A copy that failed (the wave replaced meanwhile) is read once more.
                    Scan();
                    Pump(int.MaxValue);
                    BuildCopied();
                }
                catch (Exception)
                {
                }
            }
            return Pending;
        }

        bool AnyToCopy()
        {
            foreach (var c in channels)
            {
                var load = Volatile.Read(ref c.Pending);
                if (load != null && !load.Copied) return true;
            }
            return false;
        }

        public void Dispose()
        {
            disposed = true;
            try { timer?.Dispose(); } catch (Exception) { }
            timer = null;
            try { if (subscribed != null) subscribed.WaveChanged -= OnWaveChanged; } catch (Exception) { }
            subscribed = null;
        }
    }
}
