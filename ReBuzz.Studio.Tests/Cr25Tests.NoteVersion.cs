// Fork (CR25, #329, UI-25): the piano roll's 80 ms poll reads no notes while nothing wrote to the clip.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Threading;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Core.Notes;
using ReBuzz.Core.Session;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Views.Detail;
using ReBuzz.Studio.Views.Device;
using ReBuzz.Studio.Views.Session;
using static ReBuzz.Studio.Tests.SessionRig;
using Mode = ReBuzz.Studio.Views.Device.DeviceView.DeviceMode;

namespace ReBuzz.Studio.Tests
{
    using Control = Avalonia.Controls.Control;

    public partial class Cr25Tests
    {
        // ------------------------------------------------------------------ UI-25: the roll's poll reads no notes while nothing changed

        /// <summary>A note source that counts the reads of the notes and passes everything on.</summary>
        sealed class CountingSource : INoteSource
        {
            readonly INoteSource inner;
            public int NotesCalls, VersionCalls;
            public CountingSource(INoteSource inner) => this.inner = inner;
            public IClip Clip => inner.Clip;
            public bool IsLive => inner.IsLive;
            public List<ClipNote> Notes() { NotesCalls++; return inner.Notes(); }
            public long Version { get { VersionCalls++; return inner.Version; } }
            public int Length => inner.Length;
            public int RowTime => inner.RowTime;
            public string WhyNotEditable => inner.WhyNotEditable;
            public string Edit(IReadOnlyList<ClipNote> removed, IReadOnlyList<ClipNote> added) => inner.Edit(removed, added);
            public void Preview(int note, int velocity, bool on) => inner.Preview(note, velocity, on);
            public void Undo() => inner.Undo();
            public void Redo() => inner.Redo();
            public event Action Changed { add => inner.Changed += value; remove => inner.Changed -= value; }
        }

        [AvaloniaTest]
        public void FiftyUnchangedPollsOverTwentyThousandNotesReadNoNotes()
        {
            const int count = 20000;
            using var rig = new SessionRig();
            var machine = rig.Add("Neo Poly", "Big");
            machine.CreateClip("Big", 4000);
            var clip = machine.ClipsList.Single(c => c.Name == "Big");
            var real = SongNotes.For(Core, clip);
            var notes = Enumerable.Range(0, count).Select(i => new ClipNote(i * 48, 24, 24 + i % 72, 100)).ToList();
            Assert.That(real.Edit(null, notes), Is.Null);
            Assert.That(real.Notes().Count, Is.EqualTo(count));

            var roll = new TrackerRoll(Core);
            var window = new Window { Width = 1100, Height = 600, Content = roll };
            window.Show();
            Pump(window);
            try
            {
                roll.Show(clip);
                Pump(window);
                Assert.That(roll.Roll?.Notes.Count, Is.EqualTo(count), "the roll shows them all");
                var counting = new CountingSource(SongNotes.For(Core, clip));
                typeof(TrackerRoll).GetField("source", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(roll, counting);
                roll.Poll();                                         // the first poll may settle the roll's own record
                counting.NotesCalls = 0;

                for (int i = 0; i < 50; i++) roll.Poll();
                Console.WriteLine($"CR25 gate: 50 unchanged polls over {count} notes made {counting.NotesCalls} Notes() calls ({counting.VersionCalls} version reads)");
                Assert.That(counting.NotesCalls, Is.EqualTo(0), "no read of the clip's notes while nothing wrote to it");

                // A write is still seen at the next poll: the roll follows the clip.
                long before = real.Version;
                Assert.That(real.Edit(null, new[] { new ClipNote(3999 * 240, 24, 60, 100) }), Is.Null);
                Assert.That(real.Version, Is.Not.EqualTo(before), "a write changes the version");
                roll.Poll();
                Assert.That(roll.Roll.Notes.Count, Is.EqualTo(count + 1), "the next poll reloads the roll");
                Core.SongCore.ActionStack.Undo();
                roll.Poll();
                Assert.That(roll.Roll.Notes.Count, Is.EqualTo(count), "an undo is seen too");
            }
            finally { window.Close(); }
        }

        [AvaloniaTest]
        public void ANoteSourcesVersionMovesWithEveryWriteToItsLanes()
        {
            using var rig = new SessionRig();
            foreach (var (gear, name) in new[] { ("Neo Poly", "VMidi"), ("Keys Test", "VTracks") })
            {
                var machine = rig.Add(gear, name);
                machine.CreateClip("A", 16);
                var clip = machine.ClipsList.Single(c => c.Name == "A");
                var source = SongNotes.For(Core, clip);
                Assert.That(source.Version, Is.GreaterThanOrEqualTo(0), $"{gear}: a source that can tell");
                long v0 = source.Version;
                Assert.That(SongNotes.For(Core, clip).Version, Is.EqualTo(v0), "the same clip, the same version, from another source object");
                Assert.That(source.Edit(null, new[] { new ClipNote(0, 240, 60, 100) }), Is.Null);
                long v1 = source.Version;
                Assert.That(v1, Is.Not.EqualTo(v0), $"{gear}: an edit");
                Assert.That(source.Version, Is.EqualTo(v1), "and it stands until the next write");
                source.Undo();
                long v2 = source.Version;
                Assert.That(v2, Is.Not.EqualTo(v1), $"{gear}: an undo");
                Assert.That(source.Notes(), Is.Empty);
                source.Redo();
                Assert.That(source.Version, Is.Not.EqualTo(v2), $"{gear}: a redo");
                Assert.That(source.Notes().Count, Is.EqualTo(1));
            }
        }
    }
}
