using ReBuzz.Core;
using ReBuzz.Core.NoteWires;

namespace ReBuzz.SessionTests
{
    /// <summary>
    /// A note machine that holds its notes back (Neo Groove's lookahead, GRV1) is compensated like any latent path (docs/specs/note-wires.md section 12): the pure plan that gives each
    /// machine the latency of the notes reaching it, and its use with the audio latency plan.
    /// </summary>
    [TestFixture]
    public class NoteLatencyTests
    {
        [Test]
        public void ANoteChainsLatenciesAdd_AndTheLatestSourceWins()
        {
            // 0 = insert A (20), 1 = insert B (10), 2 = instrument, 3 = a second source (5) wired to the instrument too.
            var plan = NoteLatencyPlan.Build(4, new List<(int, int)> { (0, 1), (1, 2), (3, 2) });
            var own = new[] { 20, 10, 0, 5 };
            var arrival = new int[4];
            plan.Apply(own, arrival);
            Assert.That(arrival, Is.EqualTo(new[] { 0, 20, 30, 0 }));
        }

        [Test]
        public void EdgesInAnyOrderGiveTheSameAnswer()
        {
            var edges = new List<(int, int)> { (4, 5), (1, 2), (0, 1), (2, 4), (3, 2) };
            var own = new[] { 7, 11, 13, 17, 19, 0 };
            var want = new[] { 0, 7, 18 + 0, 0, 0, 0 };
            var rnd = new Random(2);
            int[] first = null;
            for (int round = 0; round < 20; round++)
            {
                var e = edges.OrderBy(_ => rnd.Next()).ToList();
                var arrival = new int[6];
                NoteLatencyPlan.Build(6, e).Apply(own, arrival);
                first ??= arrival;
                Assert.That(arrival, Is.EqualTo(first));
            }
            // by hand: 1 gets 7, 2 gets max(7 + 11, 17 + 0) = 18, 4 gets 18 + 13 = 31, 5 gets 31 + 19 = 50
            Assert.That(first, Is.EqualTo(new[] { 0, 7, 18, 0, 31, 50 }));
            Assert.That(want.Length, Is.EqualTo(6));
        }

        [Test]
        public void NoNoteMachineWithLatencyChangesNothing()
        {
            var plan = NoteLatencyPlan.Build(3, new List<(int, int)> { (0, 1), (1, 2) });
            var arrival = new[] { 9, 9, 9 };
            plan.Apply(new[] { 0, 0, 0 }, arrival);
            Assert.That(arrival, Is.EqualTo(new[] { 0, 0, 0 }), "a song whose note machines all report 0 has today's latency plan");
            Assert.That(NoteLatencyPlan.Build(3, new List<(int, int)>()).IsEmpty, Is.True);
        }

        [Test]
        public void ACycleIsCutAndDoesNotHang()
        {
            var plan = NoteLatencyPlan.Build(3, new List<(int, int)> { (0, 1), (1, 2), (2, 0) });
            var arrival = new int[3];
            plan.Apply(new[] { 5, 5, 5 }, arrival);
            Assert.That(arrival.All(a => a >= 0));
        }

        [Test]
        public void ApplyingAllocatesNothing()
        {
            var plan = NoteLatencyPlan.Build(6, new List<(int, int)> { (0, 1), (1, 2), (3, 2), (2, 4), (4, 5) });
            var own = new[] { 20, 10, 1, 5, 2, 0 };
            var arrival = new int[6];
            for (int i = 0; i < 100; i++) plan.Apply(own, arrival);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 5000; i++) plan.Apply(own, arrival);
            Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.EqualTo(0));
        }

        [Test]
        public void ATrackWithANoteInsertLinesUpWithOneWithout()
        {
            // Audio: 0 = Master; 1 and 2 = two instruments, each straight to Master. Notes: 3 = Neo Groove (960 samples, lookahead 20 ms) before instrument 1.
            var inputs = new List<(int, int)>[3];
            inputs[0] = new() { (0, 1), (1, 2) };
            inputs[1] = new();
            inputs[2] = new();
            var audio = LatencyPlan.Build(0, n => inputs[n]);
            var note = NoteLatencyPlan.Build(4, new List<(int, int)> { (3, 1) });
            var noteOwn = new[] { 0, 0, 0, 960 };
            var noteArrival = new int[4];
            note.Apply(noteOwn, noteArrival);
            var own = audio.Nodes.Select(n => n < 3 ? noteArrival[n] : 0).ToArray();
            var delays = new int[audio.Connections.Length];
            audio.Apply(own, delays);
            var byConnection = audio.Connections.Zip(delays).ToDictionary(p => p.First, p => p.Second);
            Assert.That(byConnection[0], Is.EqualTo(0), "the track with the insert: its notes come 960 samples late, so its sound does");
            Assert.That(byConnection[1], Is.EqualTo(960), "the track without it waits the same 960 samples");
            // A note at t sounds at t + 960 on the first track and at t + 960 on the second: sample-exact.
            long t = 12345;
            Assert.That(t + noteArrival[1] + byConnection[0], Is.EqualTo(t + 0 + byConnection[1]));
        }
    }
}
