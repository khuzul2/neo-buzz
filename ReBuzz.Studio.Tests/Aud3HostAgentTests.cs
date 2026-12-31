// AUD3-02 gate tests for AgentHost UI-gesture deferral & wheel flush (AGENT-01), RenderTools WaitForBuilds outside AudioLock
// (MEDIUM-02), WinMmMidiBackend separate input/output hot-plug tracking + non-reentrant poll + Output.Send/Dispose locking,
// and EngineHost.PreInit idempotence.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using Buzz.MachineInterface;
using BuzzGUI.Common;
using BuzzGUI.Interfaces;
using NUnit.Framework;
using ReBuzz.Agent;
using ReBuzz.Agent.Mcp;
using ReBuzz.Core;
using ReBuzz.Host;
using ReBuzz.Midi;
using ReBuzz.Studio.Shell;

namespace ReBuzz.Studio.Tests
{
    public class Aud3HostAgentTests
    {
        sealed class BoxEdit : IAction
        {
            readonly List<string> log;
            readonly string tag;

            public BoxEdit(List<string> log, string tag)
            {
                this.log = log;
                this.tag = tag;
            }

            public void Do() => log.Add("do:" + tag);
            public void Undo() => log.Add("undo:" + tag);
        }

        static T PumpUi<T>(Task<T> task, int timeoutMs = 15000)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!task.IsCompleted)
            {
                Dispatcher.UIThread.RunJobs();
                if (sw.ElapsedMilliseconds > timeoutMs)
                    Assert.Fail("Task did not complete within UI pump timeout.");
                Thread.Sleep(2);
            }
            return task.GetAwaiter().GetResult();
        }

        [AvaloniaTest]
        public void AgentHostFlushesWheelEditsAndDefersDuringUserDragWithoutMergingUndoGroups()
        {
            var studioHost = Studio.Host;
            var agentHost = studioHost.Agent.Host;
            var core = studioHost.Core;
            Dialogs.Responder = (m, c, b) => UserAnswer.No;
            SongFiles.New().Wait();

            var origTimeout = agentHost.UiGestureDeferTimeout;
            var origPoll = agentHost.UiGesturePollInterval;
            try
            {
                var stack = (ManagedActionStack)core.SongCore.ActionStack;
                int baselineSteps = stack.Steps.Count;
                var editLog = new List<string>();
                bool wheelPending = true;
                bool dragActive = true;

                agentHost.UiGestureDeferTimeout = TimeSpan.FromSeconds(3);
                agentHost.UiGesturePollInterval = TimeSpan.FromMilliseconds(10);
                agentHost.IsUiGestureActive = () => dragActive;
                agentHost.FlushPendingUiEdits = () =>
                {
                    if (!wheelPending) return;
                    wheelPending = false;
                    using (stack.BeginSource(HistorySource.Manual, "Wheel gain"))
                    {
                        stack.BeginActionGroup();
                        stack.Do(new BoxEdit(editLog, "wheel"));
                        stack.EndActionGroup();
                    }
                };

                // Simulate an in-flight user pointer drag that already opened a Manual ActionGroup on the UI thread.
                IDisposable dragSource = stack.BeginSource(HistorySource.Manual, "User drag");
                stack.BeginActionGroup();
                stack.Do(new BoxEdit(editLog, "drag-start"));

                // Start an agent mutation while the user drag is active; it must defer rather than nesting into "User drag".
                var agentTask = agentHost.Engine("test_mutation", changes: true, _ =>
                {
                    stack.Do(new BoxEdit(editLog, "agent"));
                    return 42;
                }, CancellationToken.None);

                // Pump UI jobs while dragActive is true: neither wheel flush nor agent edit may run inside the open user drag.
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 50)
                {
                    Dispatcher.UIThread.RunJobs();
                    Thread.Sleep(5);
                }
                Assert.That(agentTask.IsCompleted, Is.False, "agent mutation deferred while pointer drag is active");
                Assert.That(editLog, Is.EqualTo(new[] { "do:drag-start" }), "neither wheel flush nor agent edit ran inside open user drag");

                // Finish the user drag on the UI thread.
                stack.Do(new BoxEdit(editLog, "drag-end"));
                stack.EndActionGroup();
                dragSource.Dispose();
                dragActive = false;

                int answer = PumpUi(agentTask);
                Assert.That(answer, Is.EqualTo(42));
                Assert.That(editLog, Is.EqualTo(new[] { "do:drag-start", "do:drag-end", "do:wheel", "do:agent" }));

                // Verify three distinct, unmerged undo steps in exact order and sources.
                var newSteps = stack.Steps.Skip(baselineSteps).ToList();
                Assert.That(newSteps.Select(s => (s.Name, s.Source, s.Actions)), Is.EqualTo(new[]
                {
                    ("User drag", HistorySource.Manual, 2),
                    ("Wheel gain", HistorySource.Manual, 1),
                    ("Agent: test_mutation", HistorySource.Agent, 1),
                }));

                // Undoing once undoes ONLY the agent's step, leaving the user's wheel and drag steps intact.
                stack.Undo();
                Assert.That(editLog[^1], Is.EqualTo("undo:agent"));
                Assert.That(stack.Steps.Skip(baselineSteps).Select(s => s.Done), Is.EqualTo(new[] { true, true, false }));
            }
            finally
            {
                agentHost.IsUiGestureActive = null;
                agentHost.FlushPendingUiEdits = null;
                agentHost.UiGestureDeferTimeout = origTimeout;
                agentHost.UiGesturePollInterval = origPoll;
                SongFiles.New().Wait();
                Dialogs.Responder = null;
            }
        }

        [AvaloniaTest]
        public void AgentHostRefusesMutationCleanlyWhenUiGestureExceedsDeferTimeout()
        {
            var studioHost = Studio.Host;
            var agentHost = studioHost.Agent.Host;
            var core = studioHost.Core;
            Dialogs.Responder = (m, c, b) => UserAnswer.No;
            SongFiles.New().Wait();

            var origTimeout = agentHost.UiGestureDeferTimeout;
            var origPoll = agentHost.UiGesturePollInterval;
            try
            {
                var stack = (ManagedActionStack)core.SongCore.ActionStack;
                var editLog = new List<string>();
                agentHost.UiGestureDeferTimeout = TimeSpan.FromMilliseconds(80);
                agentHost.UiGesturePollInterval = TimeSpan.FromMilliseconds(10);
                agentHost.IsUiGestureActive = () => true;

                using (stack.BeginSource(HistorySource.Manual, "Held drag"))
                {
                    stack.BeginActionGroup();
                    stack.Do(new BoxEdit(editLog, "held"));
                    try
                    {
                        var agentTask = agentHost.Engine("blocked_mutation", changes: true, _ =>
                        {
                            stack.Do(new BoxEdit(editLog, "should-not-run"));
                            return 1;
                        }, CancellationToken.None);

                        var err = Assert.Throws<ToolError>(() => PumpUi(agentTask, timeoutMs: 3000));
                        Assert.That(err.Message, Does.Contain("blocked_mutation"));
                        Assert.That(editLog, Is.EqualTo(new[] { "do:held" }), "agent mutation never ran inside the held user drag");
                    }
                    finally
                    {
                        stack.EndActionGroup();
                    }
                }
            }
            finally
            {
                agentHost.IsUiGestureActive = null;
                agentHost.FlushPendingUiEdits = null;
                agentHost.UiGestureDeferTimeout = origTimeout;
                agentHost.UiGesturePollInterval = origPoll;
                SongFiles.New().Wait();
                Dialogs.Responder = null;
            }
        }

        sealed class BusyLockProbe : IBuzzMachine
        {
            readonly MachineCore machine;
            readonly IBuzzMachine inner;
            readonly ManualResetEventSlim enteredBusy = new();
            volatile bool cleared;
            public bool AudioLockWasHeldOnRenderThread;
            public bool BackgroundThreadAcquiredAudioLock;

            public BusyLockProbe(MachineCore machine, IBuzzMachine inner)
            {
                this.machine = machine;
                this.inner = inner;
            }

            public ManualResetEventSlim EnteredBusy => enteredBusy;

            public void Clear() => cleared = true;

            public bool Busy
            {
                get
                {
                    if (Monitor.IsEntered(ReBuzzCore.AudioLock))
                        AudioLockWasHeldOnRenderThread = true;
                    enteredBusy.Set();
                    if (!cleared) return true;
                    machine.ManagedMachine = inner;
                    return false;
                }
            }
        }

        [AvaloniaTest]
        public void RenderToolsWaitsForMachineBuildsOutsideAudioLock()
        {
            var studioHost = Studio.Host;
            var core = studioHost.Core;
            Dialogs.Responder = (m, c, b) => UserAnswer.No;
            SongFiles.New().Wait();

            MachineCore machine = null;
            IBuzzMachine originalManaged = null;
            try
            {
                core.SongCore.CreateMachine("Neo Poly", null, "BusyProbeSynth", null, null, null, -1, 0, 0);
                machine = core.SongCore.MachinesList.Single(m => m.Name == "BusyProbeSynth");
                originalManaged = machine.ManagedMachine;
                var probe = new BusyLockProbe(machine, originalManaged);
                machine.ManagedMachine = probe;

                // Simulate a real-time audio thread acquiring ReBuzzCore.AudioLock WHILE RenderTools is waiting on Busy.
                // If WaitForBuilds held AudioLock, this background thread could never enter AudioLock and the render would deadlock.
                var rtThread = Task.Run(() =>
                {
                    if (!probe.EnteredBusy.Wait(TimeSpan.FromSeconds(5))) return;
                    bool taken = false;
                    try
                    {
                        Monitor.TryEnter(ReBuzzCore.AudioLock, TimeSpan.FromSeconds(2), ref taken);
                        probe.BackgroundThreadAcquiredAudioLock = taken;
                    }
                    finally
                    {
                        if (taken) Monitor.Exit(ReBuzzCore.AudioLock);
                        probe.Clear();
                    }
                });

                var warnings = new List<string>();
                var (master, _) = RenderTools.Render(
                    core,
                    studioHost.Agent.Host.Dispatcher,
                    from: 0,
                    to: 4,
                    tailSeconds: 0.05,
                    solo: null,
                    mute: null,
                    probes: Array.Empty<MachineCore>(),
                    cancellation: CancellationToken.None,
                    progress: null,
                    warnings: warnings);

                rtThread.Wait(TimeSpan.FromSeconds(5));
                Assert.That(probe.AudioLockWasHeldOnRenderThread, Is.False, "WaitForBuilds must not hold ReBuzzCore.AudioLock");
                Assert.That(probe.BackgroundThreadAcquiredAudioLock, Is.True, "real-time audio thread acquired AudioLock immediately during WaitForBuilds");
                Assert.That(master.Frames, Is.GreaterThan(0));
            }
            finally
            {
                if (machine != null && originalManaged != null)
                    machine.ManagedMachine = originalManaged;
                SongFiles.New().Wait();
                Dialogs.Responder = null;
            }
        }

        [Test]
        public void WinMmMidiBackendTracksInputsAndOutputsSeparatelyIncludingDuplicatesAndPreventsOverlappingScans()
        {
            var inputs = new List<string> { "Pad Controller" };
            var outputs = new List<string> { "Hardware Synth" };
            var changes = new List<MidiDeviceChange>();

            var backend = new WinMmMidiBackend(
                _ => { },
                _ => { },
                () => inputs.Count,
                i => inputs[i],
                () => outputs.Count,
                i => outputs[i],
                pollMs: 0);

            backend.StartWatching(changes.Add);
            try
            {
                // 1. Single-direction connect: "Hardware Synth" already had an Output, now its Input comes online too.
                inputs.Add("Hardware Synth");
                backend.Rescan();
                Assert.That(changes, Is.EqualTo(new[] { new MidiDeviceChange("Hardware Synth", true, 2, 1) }));
                changes.Clear();

                // 2. Duplicate identical controller plugged in ("Pad Controller" #2).
                inputs.Add("Pad Controller");
                backend.Rescan();
                Assert.That(changes, Is.EqualTo(new[] { new MidiDeviceChange("Pad Controller", true, 3, 1) }));
                changes.Clear();

                // 3. One of the two identical "Pad Controller" units is unplugged.
                inputs.RemoveAt(inputs.LastIndexOf("Pad Controller"));
                backend.Rescan();
                Assert.That(changes, Is.EqualTo(new[] { new MidiDeviceChange("Pad Controller", false, 2, 1) }));
                changes.Clear();

                // 4. Single-direction disconnect: "Hardware Synth" Input goes away while its Output stays connected.
                inputs.Remove("Hardware Synth");
                backend.Rescan();
                Assert.That(changes, Is.EqualTo(new[] { new MidiDeviceChange("Hardware Synth", false, 1, 1) }));
                changes.Clear();
            }
            finally
            {
                backend.StopWatching();
            }

            // 5. Overlapping Rescan() guard: a slow scan blocks concurrent timer ticks from re-entering.
            int activeScans = 0, maxConcurrentScans = 0;
            using var insideScan = new ManualResetEventSlim();
            using var releaseScan = new ManualResetEventSlim();
            var slowBackend = new WinMmMidiBackend(
                _ => { },
                _ => { },
                () =>
                {
                    int now = Interlocked.Increment(ref activeScans);
                    int prev;
                    while ((prev = maxConcurrentScans) < now && Interlocked.CompareExchange(ref maxConcurrentScans, now, prev) != prev) { }
                    insideScan.Set();
                    releaseScan.Wait(TimeSpan.FromSeconds(3));
                    Interlocked.Decrement(ref activeScans);
                    return 1;
                },
                _ => "Controller",
                () => 0,
                _ => null,
                pollMs: 0);

            var slowChanges = new ConcurrentBag<MidiDeviceChange>();
            releaseScan.Set(); // let StartWatching's initial snapshot finish immediately
            slowBackend.StartWatching(slowChanges.Add);
            releaseScan.Reset();
            insideScan.Reset();

            var firstScan = Task.Run(() => slowBackend.Rescan());
            Assert.That(insideScan.Wait(TimeSpan.FromSeconds(2)), Is.True);

            // Fire 8 concurrent Rescan() calls while firstScan is mid-flight: all 8 must skip cleanly without overlapping.
            var overlapping = Enumerable.Range(0, 8).Select(_ => Task.Run(() => slowBackend.Rescan())).ToArray();
            Task.WaitAll(overlapping);
            releaseScan.Set();
            firstScan.Wait(TimeSpan.FromSeconds(2));
            slowBackend.StopWatching();

            Assert.That(maxConcurrentScans, Is.EqualTo(1), "Rescan never overlapped across concurrent timer ticks");
        }

        [Test]
        public void WinMmMidiBackendOutputSerializesConcurrentSendsAndBlocksPostDisposeSends()
        {
            int inFlight = 0, maxInFlight = 0, disposed = 0, sendsAfterDispose = 0;
            var output = new WinMmMidiBackend.Output(
                "Synth Out",
                sendShort: _ =>
                {
                    int now = Interlocked.Increment(ref inFlight);
                    int prev;
                    while ((prev = maxInFlight) < now && Interlocked.CompareExchange(ref maxInFlight, now, prev) != prev) { }
                    if (Volatile.Read(ref disposed) != 0) Interlocked.Increment(ref sendsAfterDispose);
                    Thread.SpinWait(32);
                    Interlocked.Decrement(ref inFlight);
                },
                sendBuffer: _ =>
                {
                    int now = Interlocked.Increment(ref inFlight);
                    int prev;
                    while ((prev = maxInFlight) < now && Interlocked.CompareExchange(ref maxInFlight, now, prev) != prev) { }
                    if (Volatile.Read(ref disposed) != 0) Interlocked.Increment(ref sendsAfterDispose);
                    Thread.SpinWait(32);
                    Interlocked.Decrement(ref inFlight);
                },
                dispose: () =>
                {
                    int now = Interlocked.Increment(ref inFlight);
                    int prev;
                    while ((prev = maxInFlight) < now && Interlocked.CompareExchange(ref maxInFlight, now, prev) != prev) { }
                    Volatile.Write(ref disposed, 1);
                    Interlocked.Decrement(ref inFlight);
                });

            byte[] sysex = { 0xF0, 0x7E, 0x7F, 0x09, 0x01, 0xF7 };
            using var barrier = new Barrier(5);
            var senders = Enumerable.Range(0, 4).Select(id => Task.Run(() =>
            {
                barrier.SignalAndWait();
                for (int i = 0; i < 250; i++)
                {
                    if ((i & 1) == 0) output.Send(0x007F3C90);
                    else output.Send(sysex);
                }
            })).ToArray();

            var closer = Task.Run(() =>
            {
                barrier.SignalAndWait();
                Thread.SpinWait(256);
                output.Dispose();
                output.Dispose();
            });

            Task.WaitAll(senders.Append(closer).ToArray());
            output.Send(0x00003C80);
            output.Send(sysex);

            Assert.That(maxInFlight, Is.EqualTo(1), "Output.Send and Dispose were strictly serialized");
            Assert.That(sendsAfterDispose, Is.EqualTo(0), "no Send reached the handle after Dispose");
        }

        [Test]
        public void EngineHostPreInitIsIdempotentAcrossRepeatedCalls()
        {
            var logs = new ConcurrentQueue<string>();
            for (int i = 0; i < 10; i++)
                EngineHost.PreInit("/nonexistent-gear-dir", logs.Enqueue);

            string marker = "aud3-preinit-probe-" + Guid.NewGuid().ToString("N");
            static void FireFaultedTask(string msg)
            {
                _ = Task.Run(() => throw new InvalidOperationException(msg));
            }
            FireFaultedTask(marker);
            Thread.Sleep(50);
            for (int i = 0; i < 3; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            int matchingLogs = logs.Count(l => l.Contains(marker, StringComparison.Ordinal));
            Assert.That(matchingLogs, Is.EqualTo(1), "repeated EngineHost.PreInit calls subscribed global unobserved task handler only once");
        }
    }
}
