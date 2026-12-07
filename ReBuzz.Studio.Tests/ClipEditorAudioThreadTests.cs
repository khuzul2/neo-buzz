// Fork (neo-buzz CR3): the clip editor machine's Work runs on the audio thread, and neither waits
// for the UI nor allocates. It took the editor's syncLock, which the UI holds for whole edits, and
// after a cell edit it told the sequence editor which clips changed (a dispatcher post, a list):
// that is the clip grid's timer's job now (ClipEditor.DrainChangedClips).
//  - a cell edited between blocks, the grid's timer ticking: 0 bytes on the audio thread, and the
//    sequence editor is told the clip changed (the drain happens, on the UI thread);
//  - syncLock held for 50 ms on another thread: Work returns in under 1 ms.

using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using BuzzGUI.Interfaces;
using NUnit.Framework;
using ReBuzz.Core;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Views;
using static ReBuzz.Studio.Tests.AudioHygieneTests;

namespace ReBuzz.Studio.Tests
{
    public class ClipEditorAudioThreadTests
    {
        static ReBuzzCore Core => AudioHygieneTests.Core;

        static (MachineCore Machine, IClip Clip, MainWindow Window, dynamic View) Open(string name)
        {
            NewSong();
            var m = AddPoly(name);
            m.CreateClip("00", 16);
            var clip = m.Clips.First(p => p.Name == "00");
            var window = new MainWindow(Studio.Host) { Width = 1280, Height = 800 };
            window.Show();
            Pump();
            ClipView.Edit(clip);
            Pump();
            dynamic view = ClipView.Page.EditorControl;
            ((Avalonia.Controls.Control)view.TrackerGrid.Body).Focus();
            Pump();
            return (m, clip, window, view);
        }

        static void Key(MainWindow w, PhysicalKey key)
        {
            w.KeyPressQwerty(key, RawInputModifiers.None);
            w.KeyReleaseQwerty(key, RawInputModifiers.None);
            Pump();
        }

        static void Close(MainWindow window)
        {
            lock (ReBuzzCore.AudioLock) Core.Playing = false;
            Core.Modified = false;
            window.Close();
            Pump();
            NewSong();
        }

        [AvaloniaTest]
        public void ACellEditedBetweenBlocksAllocatesNothingOnTheAudioThreadAndTheDrainHappensOnTheUi()
        {
            var (m, clip, window, view) = Open("CR3 Edit");
            try
            {
                var keys = new[] { PhysicalKey.Z, PhysicalKey.C, PhysicalKey.B, PhysicalKey.N };
                for (int i = 0; i < 16; i++) Key(window, keys[i % 4]);
                Arrange(m, clip);
                int notified = 0;
                ((ClipCore)clip).ClipChanged += _ => notified++;

                // ClipChanged is how an edit tells the editor a clip changed (the editor's action does, with
                // the notification left for the grid's timer): called here as it does, internal as it is.
                dynamic editor = view.Editor;
                var changed = (Action<IClip>)Delegate.CreateDelegate(typeof(Action<IClip>), (object)editor,
                    ((object)editor).GetType().GetMethod("ClipChanged", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic));
                Pump();
                int before = notified;
                changed(clip); changed(clip);
                Pump();
                Assert.That(notified, Is.EqualTo(before), "nothing tells the sequence editor before the grid's timer ticks");
                view.TrackerGrid.TimerUpdate();
                Pump();
                Assert.That(notified, Is.EqualTo(before + 1), "the grid's timer tells it once, however many edits came before");

                long bytes = 0;
                using var audio = new AudioThread(1);
                lock (ReBuzzCore.AudioLock) Core.Playing = true;
                audio.Read(800);            // past the one-time costs
                for (int edit = 0; edit < 32; edit++)
                {
                    Key(window, keys[edit % 4]);          // a cell edit, on the UI thread, between blocks
                    changed(clip);
                    view.TrackerGrid.TimerUpdate();      // the grid's 20 ms timer
                    Pump();
                    bytes += Measured(() => audio.Read(40)).Bytes;
                }
                TestContext.Out.WriteLine($"[notice] 32 cell edits between blocks: {bytes} bytes on the audio thread, {notified - before} clip-changed messages");
                Assert.That(bytes, Is.EqualTo(0), "a cell edited between blocks allocates nothing on the audio thread");
                Assert.That(notified, Is.GreaterThan(0), "the sequence editor is still told the clip changed (from the UI timer)");
            }
            finally { Close(window); }
        }

        [AvaloniaTest]
        public void WorkReturnsAtOnceWhileTheUiHoldsTheEditorsLock()
        {
            var (m, clip, window, view) = Open("CR3 Lock");
            try
            {
                dynamic editor = view.Editor;
                var song = new SongTime();
                editor.Work(song);          // warm up
                var held = new ManualResetEventSlim();
                var release = new ManualResetEventSlim();
                var syncLock = (System.Threading.Lock)editor.syncLock;
                var holder = new Thread(() =>
                {
                    using (syncLock.EnterScope()) { held.Set(); release.Wait(); }
                }) { IsBackground = true };
                holder.Start();
                Assert.That(held.Wait(5000), Is.True, "the UI thread's stand-in holds the lock");
                var timer = new Thread(() => { Thread.Sleep(50); release.Set(); });
                timer.Start();
                var watch = Stopwatch.StartNew();
                editor.Work(song);
                double ms = watch.Elapsed.TotalMilliseconds;
                bool stillHeld = !release.IsSet;
                release.Set();
                holder.Join();
                timer.Join();
                TestContext.Out.WriteLine($"[notice] Work with syncLock held: {ms:F3} ms (lock still held after it: {stillHeld})");
                Assert.That(stillHeld, Is.True, "the lock was still held when Work returned");
                Assert.That(ms, Is.LessThan(1.0), "Work does not wait for the lock");
            }
            finally { Close(window); }
        }
    }
}
