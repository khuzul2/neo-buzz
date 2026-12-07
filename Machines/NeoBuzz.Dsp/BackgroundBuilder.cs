#nullable disable
// One background thread that does the allocating work the audio thread must not do (Neo Amp's cabinets, Neo Space's responses, Dye Essence's effect
// engines): the engines register themselves where they are made, off the audio thread; the audio thread only wakes the thread (allocation-free);
// the thread asks each live engine to do its work. Engines are held weakly, so a deleted machine's engine is freed.

using System;
using System.Collections.Generic;
using System.Threading;

namespace NeoBuzz.Dsp
{
    internal sealed class BackgroundBuilder<T> where T : class
    {
        readonly object gate = new object();
        readonly List<WeakReference<T>> targets = new List<WeakReference<T>>();
        readonly ManualResetEventSlim signal = new ManualResetEventSlim(false);
        readonly Action<T> work;
        readonly string name;
        Thread worker;

        /// <param name="name">The thread's name.</param>
        /// <param name="work">Runs for every live engine each time the thread is woken (an engine with nothing to do returns at once).</param>
        public BackgroundBuilder(string name, Action<T> work)
        {
            this.name = name;
            this.work = work;
        }

        /// <summary>Makes an engine known to the builder (when it is made, off the audio thread: a request later allocates nothing). Starts the thread.</summary>
        public void Register(T target)
        {
            lock (gate)
            {
                targets.RemoveAll(w => !w.TryGetTarget(out _));
                targets.Add(new WeakReference<T>(target));
                StartLocked();
            }
        }

        /// <summary>Wakes the builder (any thread, allocation-free once the thread runs).</summary>
        public void Kick()
        {
            if (Volatile.Read(ref worker) == null) lock (gate) StartLocked();
            signal.Set();
        }

        void StartLocked()
        {
            if (worker != null) return;
            var t = new Thread(Run) { IsBackground = true, Name = name, Priority = ThreadPriority.BelowNormal };
            Volatile.Write(ref worker, t);
            t.Start();
        }

        void Run()
        {
            var live = new List<T>();
            while (true)
            {
                signal.Wait();
                signal.Reset();
                live.Clear();
                lock (gate)
                    foreach (var w in targets)
                        if (w.TryGetTarget(out var target)) live.Add(target);
                foreach (var target in live)
                {
                    // One engine's failure leaves the others' work, and the thread, alone.
                    try { work(target); }
                    catch (Exception) { }
                }
            }
        }
    }
}
