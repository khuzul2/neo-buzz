// AUD2 CR13 (#317): engine fixes found by reading. One test for each gate of the task:
//  - live MIDI hammered from a thread while machines are added and deleted raises no exception (the "MIDI input:" warning) and loses no note (ENG-15);
//  - a machine whose ImportFinished throws doesn't abort a clone or an import (ENG-22);
//  - a blob that names a machine that isn't in the song is skipped, and a blob cut short loads what it holds (UI-5);
//  - 1000 connects and undos leave the handler count of the engine's events as it was (ENG-23);
//  - a captured clip is named for its track, "Lead take 1" (UI-15);
//  - the engine's own New leaves the song as it was when the save it asked for fails (CR1 carry);
// (ENG-29, the Link helper's 16 BPM, is in ReBuzz.SessionTests/LinkHelperTests.cs; the MIDI engine's and the work pool's locks, in EngineAudioThreadTests.cs;
// Neo Groove's lock, in NeoBuzz.MachineTests.)

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Avalonia.Headless.NUnit;
using BuzzGUI.Common;
using BuzzGUI.Interfaces;
using NUnit.Framework;
using ReBuzz.Core;
using ReBuzz.Core.Session;
using ReBuzz.Studio.Shell;
using static ReBuzz.Studio.Tests.AudioHygieneTests;

namespace ReBuzz.Studio.Tests
{
    public class EngineMiscTests
    {
        static ReBuzzCore Core => AudioHygieneTests.Core;

        static IDisposable Restore() => Studio.AfterTest(() =>
        {
            Core.Modified = false;
            NewSong();
        });

        static FieldInfo Field(Type type, string name)
        {
            for (var t = type; t != null; t = t.BaseType)
            {
                var f = t.GetField(name, BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (f != null) return f;
            }
            throw new AssertionException($"{type.Name}.{name} is not there");
        }

        static object HostOf(MachineCore machine) => Core.MachineManager.ManagedMachines[machine];

        /// <summary>Puts <paramref name="target"/>'s method in the machine host's private delegate field.</summary>
        static void Hook(MachineCore machine, string field, object target, string method)
        {
            object host = HostOf(machine);
            var f = Field(host.GetType(), field);
            f.SetValue(host, Delegate.CreateDelegate(f.FieldType, target, method));
        }

        // ------------------------------------------------------------------ ENG-15

        sealed class NoteCounter
        {
            public int Ons, Offs;
            public void Note(int channel, int value, int velocity)
            {
                if (velocity > 0) Interlocked.Increment(ref Ons);
                else Interlocked.Increment(ref Offs);
            }
        }

        [AvaloniaTest]
        public void MidiHammeredWhileMachinesAreAddedAndDeletedRaisesNoWarningAndLosesNoNoteOff()
        {
            using var restore = Restore();
            NewSong();
            var target = AddPoly("CR13 Target");
            var counter = new NoteCounter();
            Hook(target, "MidiNoteFunction", counter, nameof(NoteCounter.Note));

            MachineCore transient = null;
            int sentOns = 0, sentOffs = 0, failures = 0, rounds = 0;
            string firstFailure = null;
            using var stop = new ManualResetEventSlim();
            var thread = new Thread(() =>
            {
                int note = 40;
                while (!stop.IsSet)
                {
                    note = 40 + (note + 1) % 40;
                    try
                    {
                        // What SendMIDIInput does for the machine, whose exception it logs as the warning "MIDI input: ...".
                        Core.MachineManager.SendMidiInput(target, 0x90 | (note << 8) | (100 << 16), false);
                        sentOns++;
                        Core.MachineManager.SendMidiInput(target, 0x80 | (note << 8), false);
                        sentOffs++;
                        var t = Volatile.Read(ref transient);
                        if (t != null)
                        {
                            Core.MachineManager.SendMidiInput(t, 0x90 | (note << 8) | (100 << 16), false);
                            Core.MachineManager.SendMidiInput(t, 0x80 | (note << 8), false);
                        }
                    }
                    catch (Exception e)
                    {
                        Interlocked.Increment(ref failures);
                        firstFailure ??= e.GetType().Name + ": " + e.Message;
                    }
                    rounds++;
                }
            }) { IsBackground = true, Name = "CR13 MIDI" };
            thread.Start();
            try
            {
                var song = Core.SongCore;
                for (int i = 0; i < 40; i++)
                {
                    song.CreateMachine("Neo Poly", null, "CR13 Transient " + i, null, null, null, -1, 0.3f, 0.5f);
                    var m = song.MachinesList.Last(x => x.Name == "CR13 Transient " + i);
                    Volatile.Write(ref transient, m);
                    Thread.Sleep(5);
                    Core.RemoveMachine(m);
                    Thread.Sleep(2);
                }
            }
            finally
            {
                stop.Set();
                thread.Join();
            }
            TestContext.Out.WriteLine($"[notice] {rounds} rounds while 40 machines were added and deleted: {sentOns} note-ons and {sentOffs} note-offs sent to the one that stayed, {counter.Ons} and {counter.Offs} reached it, {failures} exceptions (the warnings)");
            Assert.That(failures, Is.EqualTo(0), "no exception, so no \"MIDI input:\" warning: " + firstFailure);
            Assert.That(sentOffs, Is.GreaterThan(100), "the hammer ran");
            Assert.That(counter.Offs, Is.EqualTo(sentOffs), "every note-off reached the machine that stayed");
            Assert.That(counter.Ons, Is.EqualTo(sentOns), "and every note-on");
        }

        // ------------------------------------------------------------------ ENG-22

        sealed class ThrowingImport
        {
            public int Calls;
            public void ImportFinished(IDictionary<string, string> d)
            {
                Calls++;
                throw new NullReferenceException("a machine whose ImportFinished throws");
            }
        }

        [AvaloniaTest]
        public void ACloneOfAMachineWhoseImportFinishedThrowsIsStillMadeAndUndone()
        {
            using var restore = Restore();
            NewSong();
            var source = AddPoly("CR13 Source");
            var song = Core.SongCore;
            var thrower = new ThrowingImport();
            Action<IMachine> hook = m =>
            {
                if (m.Name != "CR13 Source" && m is MachineCore mc && Core.MachineManager.ManagedMachines.ContainsKey(mc))
                    Hook(mc, "ImportFinishedFunction", thrower, nameof(ThrowingImport.ImportFinished));
            };
            int before = song.MachinesList.Count;
            song.MachineAdded += hook;
            try
            {
                Assert.DoesNotThrow(() => song.CloneMachine(source, 0.6f, 0.6f), "the clone is not aborted");
            }
            finally
            {
                song.MachineAdded -= hook;
            }
            TestContext.Out.WriteLine($"[notice] the clone's ImportFinished was called {thrower.Calls} time(s) and threw; machines {before} -> {song.MachinesList.Count}");
            Assert.That(thrower.Calls, Is.EqualTo(1), "the throwing ImportFinished ran");
            Assert.That(song.MachinesList.Count, Is.EqualTo(before + 1), "and the clone is in the song");
            Assert.That(song.CanUndo, Is.True, "as one undo step");
            song.Undo();
            Assert.That(song.MachinesList.Count, Is.EqualTo(before), "which undoes");
        }

        [AvaloniaTest]
        public void AnImportThatEndsOnAMachineWhoseImportFinishedThrowsGoesOnToTheNextOne()
        {
            using var restore = Restore();
            NewSong();
            var first = AddPoly("CR13 Import A");
            var second = AddPoly("CR13 Import B");
            var thrower = new ThrowingImport();
            Hook(first, "ImportFinishedFunction", thrower, nameof(ThrowingImport.ImportFinished));
            var later = new LateImport();
            Hook(second, "ImportFinishedFunction", later, nameof(LateImport.ImportFinished));
            var song = Core.SongCore;

            song.BeginImport(new Dictionary<string, string> { ["a"] = "CR13 Import A", ["b"] = "CR13 Import B" });
            Assert.DoesNotThrow(() => song.EndImport(), "the import is not aborted");
            Assert.That(thrower.Calls, Is.EqualTo(1));
            Assert.That(later.Calls, Is.EqualTo(1), "the machine after the one that threw is told too");
        }

        sealed class LateImport
        {
            public int Calls;
            public void ImportFinished(IDictionary<string, string> d) => Calls++;
        }

        // ------------------------------------------------------------------ UI-5

        static Type EditorUtils()
        {
            var type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("WDE.ModernPatternEditor.ClipEditorUtils", false)).FirstOrDefault(t => t != null);
            if (type == null)
            {
                // The editor's assembly loads with the first clip editor.
                var m = AddPoly("CR13 Editor");
                m.CreateClip("00", 16);
                Pump();
                type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("WDE.ModernPatternEditor.ClipEditorUtils", false)).FirstOrDefault(t => t != null);
            }
            Assert.That(type, Is.Not.Null, "the Modern Pattern Editor is loaded");
            return type!;
        }

        static System.Collections.IList Process(byte[] data)
        {
            var method = EditorUtils().GetMethod("ProcessEditorData", BindingFlags.Public | BindingFlags.Static)!;
            try
            {
                return (System.Collections.IList)method.Invoke(null, new object[] { null, data })!;
            }
            catch (TargetInvocationException e)
            {
                throw new AssertionException("ProcessEditorData threw " + e.InnerException, e.InnerException);
            }
        }

        static BlobColumn Column(string machine, int index) => new BlobColumn { Machine = machine, ParamIndex = index, Track = 0 };

        static int Columns(System.Collections.IList clips, int clip = 0) => ((dynamic)clips[clip]!).MPEClipColumns.Count;

        [AvaloniaTest]
        public void ABlobNamingAMachineThatIsNotInTheSongIsSkippedColumnByColumn()
        {
            using var restore = Restore();
            NewSong();
            AddPoly("CR13 Here");
            var clip = new BlobClip { Name = "Phrase", Beats = 4, RowsPerBeat = 4 };
            clip.Columns.Add(Column("CR13 Gone", 0));
            clip.Columns.Add(Column("CR13 Here", 0));
            clip.Columns.Add(Column("CR13 Gone", -130));          // one of the editor's own lanes, on a machine that isn't there
            clip.Columns.Add(Column("CR13 Gone", 3));

            var mpe = Process(ClipBlobWriter.WriteMpe(new[] { clip }));
            Assert.That(mpe.Count, Is.EqualTo(1), "the clip loads");
            Assert.That(Columns(mpe), Is.EqualTo(1), "only the column of the machine that is there is kept");

            var pxp = Process(ClipBlobWriter.WritePxp(new[] { clip }));
            Assert.That(pxp.Count, Is.EqualTo(1), "as does a PatternXP blob");
            Assert.That(Columns(pxp), Is.EqualTo(1));
            TestContext.Out.WriteLine($"[notice] four columns, three of them on a missing machine: {Columns(mpe)} kept (Modern Pattern Editor blob), {Columns(pxp)} kept (PatternXP blob)");
        }

        [AvaloniaTest]
        public void ABlobCutShortLoadsWhatItHoldsAndDoesNotThrow()
        {
            using var restore = Restore();
            NewSong();
            AddPoly("CR13 Here");
            var clip = new BlobClip { Name = "Phrase", Beats = 4, RowsPerBeat = 4 };
            for (int i = 0; i < 3; i++) clip.Columns.Add(Column("CR13 Here", i));
            byte[] whole = ClipBlobWriter.WriteMpe(new[] { clip });
            Assert.That(Columns(Process(whole)), Is.EqualTo(3), "the whole blob has its three columns");

            int threw = 0;
            for (int cut = 0; cut < whole.Length; cut++)
            {
                try { Process(whole.Take(cut).ToArray()); }
                catch (AssertionException) { threw++; }
            }
            TestContext.Out.WriteLine($"[notice] the blob of {whole.Length} bytes cut at every length: {threw} cuts threw");
            Assert.That(threw, Is.EqualTo(0), "no cut of the blob throws (a boolean, an integer or a name read past the end)");
        }

        // ------------------------------------------------------------------ ENG-23

        static int Handlers(object owner, string name)
        {
            var d = Field(owner.GetType(), name).GetValue(owner) as Delegate;
            return d?.GetInvocationList().Length ?? 0;
        }

        [AvaloniaTest]
        public void ConnectingAndUndoingAThousandTimesLeavesTheHandlerCountAsItWas()
        {
            using var restore = Restore();
            NewSong();
            var song = Core.SongCore;
            song.CreateMachine("Neo Poly", null, "CR13 From", null, null, null, -1, 0.3f, 0.3f);
            song.CreateMachine("Neo EQ", null, "CR13 To", null, null, null, -1, 0.6f, 0.3f);
            var from = song.MachinesList.Last(m => m.Name == "CR13 From");
            var to = song.MachinesList.Last(m => m.Name == "CR13 To");
            int Count() => Handlers(Core, "PropertyChanged") + Handlers(Global.EngineSettings, "PropertyChanged");
            // The first cycle settles what the engine makes the first time (its lazy parts).
            song.ConnectMachines(from, to, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
            song.Undo();
            int baseline = Count();
            for (int i = 0; i < 1000; i++)
            {
                song.ConnectMachines(from, to, new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                song.Undo();
            }
            int after = Count();
            TestContext.Out.WriteLine($"[notice] handlers on the engine's and the settings' PropertyChanged: {baseline} before, {after} after 1000 connect-and-undo cycles");
            Assert.That(from.Outputs.Count(c => c.Destination == to), Is.EqualTo(0), "every connection was undone");
            Assert.That(after, Is.EqualTo(baseline), "an undone connection lets go of its handlers (it left two each)");
        }

        // ------------------------------------------------------------------ UI-15

        [AvaloniaTest]
        public void ACapturedClipIsNamedForItsTrackAsARecordedTakeIs()
        {
            using var restore = Restore();
            NewSong();
            var lead = AddPoly("Lead");
            var layout = Core.SessionLayout;
            layout.Ensure();
            layout.AddTrackFor(lead);
            int track = -1;
            for (int t = 0; t < layout.TrackCount; t++)
                if (layout.SequenceOf(t)?.Machine == lead) track = t;
            Assert.That(track, Is.GreaterThanOrEqualTo(0), "the machine has a track");
            layout.SetArmed(track, true);
            try
            {
                for (int round = 1; round <= 2; round++)
                {
                    Core.SendMIDIInput(0x90 | (60 << 8) | (100 << 16));
                    Thread.Sleep(20);
                    Core.SendMIDIInput(0x80 | (60 << 8));
                    Thread.Sleep(20);
                    var made = layout.CaptureMidi(0);
                    Assert.That(made.Count, Is.EqualTo(1), "the notes were captured as a clip");
                    TestContext.Out.WriteLine($"[notice] capture {round}: \"{made[0].Name}\"");
                    Assert.That(made[0].Name, Is.EqualTo($"Lead take {round}"), "named as a recorded take is, the next number free");
                }
            }
            finally
            {
                layout.SetArmed(track, false);
            }
        }

        // ------------------------------------------------------------------ CR1 carry

        [AvaloniaTest]
        public void AFailedSaveInsideTheEnginesNewLeavesTheSongTheFlagAndTheAutosave()
        {
            string folder = Path.Combine(Path.GetTempPath(), "cr13-new-" + Environment.ProcessId);
            Directory.CreateDirectory(folder);
            string old = SongAutosave.Folder;
            SongAutosave.Folder = Path.Combine(folder, "autosave");
            using var restore = Studio.AfterTest(() =>
            {
                Dialogs.Responder = null;
                SongAutosave.Folder = old;
                Core.Modified = false;
                Core.SongCore.SongName = null;
                NewSong();
                try { Directory.Delete(folder, true); } catch (IOException) { }
            });
            Dialogs.Responder = (m, c, b) => b == UserButtons.Ok ? UserAnswer.Ok : UserAnswer.No;
            Core.Modified = false;
            Core.ExecuteCommand(BuzzCommand.NewFile);
            Pump();
            Core.SongCore.CreateMachine("Neo Poly", null, "CR13 Keep", null, null, null, -1, 0.3f, 0.1f);
            Core.Modified = true;
            string blocked = Path.Combine(folder, "blocked.nbl");
            Directory.CreateDirectory(blocked);                       // a directory where the file should be: the save fails
            Core.SongCore.SongName = blocked;
            Assert.That(Core.Autosave.SaveNow(DateTime.UtcNow), Is.True);
            string autosave = Core.Autosave.Current;

            Dialogs.Responder = (m, c, b) => b == UserButtons.Ok ? UserAnswer.Ok : UserAnswer.Yes;     // "Save changes?" Yes; the error says OK
            Core.ExecuteCommand(BuzzCommand.NewFile);
            Pump();

            Assert.That(Core.SongCore.MachinesList.Any(m => m.Name == "CR13 Keep"), Is.True, "the song is still there");
            Assert.That(Core.Modified, Is.True, "still unsaved");
            Assert.That(File.Exists(autosave), Is.True, "its autosave is still there");
            Assert.That(Core.SongCore.SongName, Is.EqualTo(blocked), "and its name");
        }

        // ------------------------------------------------------------------ CR20 carry

        [AvaloniaTest]
        public void NeoGrooveWorkReturnsAtOnceWhileTheMidiThreadHoldsItsLockAndTheEventsWaitForTheNextBlock()
        {
            using var restore = Restore();
            NewSong();
            var song = Core.SongCore;
            song.CreateMachine("Neo Groove", null, "CR13 Groove", null, null, null, -1, 0.5f, 0.5f);
            var machine = song.MachinesList.Last(m => m.Name == "CR13 Groove");
            object groove = machine.ManagedMachine;
            Assert.That(groove, Is.Not.Null, "Neo Groove is loaded");
            var type = groove.GetType();
            var work = type.GetMethod("Work")!;
            var parameters = work.GetParameters();
            object Block() => work.Invoke(groove, new object[] { Array.CreateInstance(parameters[0].ParameterType.GetElementType()!, 256), 256, Enum.ToObject(parameters[2].ParameterType, 3) })!;
            int Waiting() => (int)Field(type, "legacyCount").GetValue(groove)!;
            object gate = Field(type, "gate").GetValue(groove)!;
            Block();                                                  // the first block settles what the machine makes on its first

            type.GetMethod("MidiNote")!.Invoke(groove, new object[] { 0, 60, 100 });
            Assert.That(Waiting(), Is.EqualTo(1), "the live note waits for the next block");

            using var held = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var holder = new Thread(() => { lock (gate) { held.Set(); release.Wait(); } }) { IsBackground = true, Name = "CR13 MIDI thread" };
            holder.Start();
            held.Wait();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Block();
            sw.Stop();
            int kept = Waiting();
            release.Set();
            holder.Join();
            TestContext.Out.WriteLine($"[notice] Work with the lock held on the MIDI thread returned in {sw.Elapsed.TotalMilliseconds:F2} ms, {kept} event(s) kept for the next block");
            Assert.That(sw.ElapsedMilliseconds, Is.LessThan(50), "Work doesn't wait for the lock");
            Assert.That(kept, Is.EqualTo(1), "the event was kept, not dropped");
            Block();
            Assert.That(Waiting(), Is.EqualTo(0), "and the next block took it");
        }
    }
}
