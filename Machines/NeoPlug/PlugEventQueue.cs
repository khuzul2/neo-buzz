// The events a hosted plug-in is given between two blocks (docs/specs/notes.md G9): kept in order, a note-on is the only event that
// may be dropped when the queue is full, and it stops being taken Reserve events before the end so a note-off, a controller or an
// all-notes-off always finds room: a flood of notes can never leave a note stuck in the plug-in.
// Lock-free bounded ring (0 audio-thread locks, 0 allocations after construction; safe across MIDI/UI producers and the audio consumer).
using System;
using System.Threading;

namespace NeoBuzz.Plug
{
    internal sealed class PlugEventQueue<T> where T : struct
    {
        readonly T[] ring;
        readonly bool[] droppable;
        readonly int[] seq;
        readonly int capacity;
        readonly int mask;
        readonly int reserve;
        int head;
        int tail;

        public PlugEventQueue(int size, int reserve)
        {
            int cap = 2;
            while (cap < Math.Max(2, size)) cap <<= 1;
            capacity = cap;
            mask = cap - 1;
            this.reserve = Math.Clamp(reserve, 0, cap - 1);
            ring = new T[cap];
            droppable = new bool[cap];
            seq = new int[cap];
            for (int i = 0; i < cap; i++) seq[i] = i;
        }

        public int Count => Math.Max(0, Volatile.Read(ref head) - Volatile.Read(ref tail));

        /// <summary>Note-ons that did not fit (a counter, for tests and diagnostics).</summary>
        public long Dropped;

        /// <summary>Any thread (lock-free). A note-on (<paramref name="isNoteOn"/>) is refused once only the reserve is left.</summary>
        public void Push(in T e, bool isNoteOn)
        {
            int maxFill = capacity - (isNoteOn ? reserve : 0);
            var sw = new SpinWait();
            while (true)
            {
                int pos = Volatile.Read(ref head);
                int t = Volatile.Read(ref tail);
                if (pos - t >= maxFill)
                {
                    if (isNoteOn) Interlocked.Increment(ref Dropped);
                    return;
                }
                int slot = pos & mask;
                int s = Volatile.Read(ref seq[slot]);
                int diff = s - pos;
                if (diff == 0)
                {
                    if (Interlocked.CompareExchange(ref head, pos + 1, pos) == pos)
                    {
                        ring[slot] = e;
                        droppable[slot] = isNoteOn;
                        Volatile.Write(ref seq[slot], pos + 1);
                        return;
                    }
                }
                else if (diff < 0)
                {
                    if (isNoteOn) Interlocked.Increment(ref Dropped);
                    return;
                }
                sw.SpinOnce();
            }
        }

        /// <summary>Consumer/render reset: drains any published events without taking a lock.</summary>
        public void Clear()
        {
            while (true)
            {
                int pos = Volatile.Read(ref tail);
                int slot = pos & mask;
                int s = Volatile.Read(ref seq[slot]);
                if (s - (pos + 1) < 0) break;
                ring[slot] = default;
                droppable[slot] = false;
                Volatile.Write(ref seq[slot], pos + capacity);
                Volatile.Write(ref tail, pos + 1);
            }
        }

        /// <summary>Audio thread (wait-free, 0 locks): appends queued events to <paramref name="dst"/> from <paramref name="n"/> up to <paramref name="limit"/>. Note-ons stop <c>reserve</c> short of the limit.</summary>
        public void DrainTo(T[] dst, ref int n, int limit)
        {
            while (true)
            {
                int pos = Volatile.Read(ref tail);
                int slot = pos & mask;
                int s = Volatile.Read(ref seq[slot]);
                if (s - (pos + 1) < 0) break;
                T item = ring[slot];
                bool isNoteOn = droppable[slot];
                Volatile.Write(ref seq[slot], pos + capacity);
                Volatile.Write(ref tail, pos + 1);
                if (n >= limit - (isNoteOn ? reserve : 0))
                {
                    if (isNoteOn) Interlocked.Increment(ref Dropped);
                    continue;
                }
                dst[n++] = item;
            }
        }
    }
}
