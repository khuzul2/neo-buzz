#nullable disable
// The one queue the Neo note machines take notes through (docs/specs/notes.md G5): many producers (ReBuzz's MIDI thread, its tick, the UI), one consumer
// (the audio thread). It takes no lock, so a thread that holds anything, or is stopped half way through a push, can never make the audio thread wait.

using System;
using System.Threading;

namespace NeoBuzz.Machine
{
    /// <summary>
    /// A bounded multi-producer, single-consumer ring of plain values (the sequence-number design of a bounded MPMC queue, with one consumer).
    /// A producer claims a slot with one compare-and-swap and publishes it with one write; the consumer reads in the order the slots were claimed.
    /// The last <c>reserve</c> slots are for releases only (note-offs, all-notes-off), so a flood of note-ons can never leave a note stuck.
    /// No allocation after construction.
    /// </summary>
    internal sealed class NoteRing<T> where T : struct
    {
        readonly T[] items;
        readonly long[] seq;
        readonly int mask, reserve;
        long tail;      // the next slot a producer claims
        long head;      // the next slot the consumer reads (written by the consumer only)
        long dropped;

        /// <param name="capacity">A power of two.</param>
        /// <param name="reserve">The slots only a release may take (fewer than <paramref name="capacity"/>).</param>
        public NoteRing(int capacity, int reserve)
        {
            if (capacity < 2 || (capacity & (capacity - 1)) != 0) throw new ArgumentException("The capacity is a power of two.", nameof(capacity));
            if (reserve < 0 || reserve >= capacity) throw new ArgumentOutOfRangeException(nameof(reserve));
            items = new T[capacity];
            seq = new long[capacity];
            for (int i = 0; i < capacity; i++) seq[i] = i;
            mask = capacity - 1;
            this.reserve = reserve;
        }

        public int Capacity => items.Length;

        /// <summary>Events refused because the ring was full (a release only when it was completely full).</summary>
        public long Dropped => Interlocked.Read(ref dropped);

        /// <summary>Whether nothing is waiting for the consumer (an event a producer is still writing counts as not there yet).</summary>
        public bool IsEmpty => Volatile.Read(ref seq[(int)(Volatile.Read(ref head) & mask)]) != Volatile.Read(ref head) + 1;

        /// <summary>Any thread: queues <paramref name="item"/> and returns true, or counts it as dropped and returns false. Never waits.</summary>
        public bool TryPush(in T item, bool isRelease)
        {
            long pos = Volatile.Read(ref tail);
            for (;;)
            {
                long used = pos - Volatile.Read(ref head);
                if (used >= items.Length - (isRelease ? 0 : reserve)) { Interlocked.Increment(ref dropped); return false; }
                int slot = (int)(pos & mask);
                long diff = Volatile.Read(ref seq[slot]) - pos;
                if (diff == 0)
                {
                    long seen = Interlocked.CompareExchange(ref tail, pos + 1, pos);
                    if (seen == pos)
                    {
                        items[slot] = item;
                        Volatile.Write(ref seq[slot], pos + 1);
                        return true;
                    }
                    pos = seen;
                }
                else if (diff < 0) { Interlocked.Increment(ref dropped); return false; }   // the slot is still the consumer's, from a lap ago: full
                else pos = Volatile.Read(ref tail);                                        // another producer took it: look at the next
            }
        }

        /// <summary>The consumer only (the audio thread): takes the oldest event, or returns false when there is none.</summary>
        public bool TryPop(out T item)
        {
            long pos = Volatile.Read(ref head);
            int slot = (int)(pos & mask);
            if (Volatile.Read(ref seq[slot]) != pos + 1) { item = default; return false; }
            item = items[slot];
            Volatile.Write(ref seq[slot], pos + items.Length);
            Volatile.Write(ref head, pos + 1);
            return true;
        }

        /// <summary>The consumer only, or while it is not running: forgets everything queued.</summary>
        public void Clear()
        {
            while (TryPop(out _)) { }
        }
    }
}
