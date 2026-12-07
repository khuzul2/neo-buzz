// AUD2 CR23 (UI-8, UI-9, UI-10, UI-17): where new machines go when the area fills, a machine deleted during a move drag,
// a resize during a drag, and a panned wire an effect is dropped into.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using BuzzGUI.Common;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Studio.Views.Machines;
using static ReBuzz.Studio.Tests.MachineViewTests;

namespace ReBuzz.Studio.Tests
{
    public class MachineViewDragTests
    {
        /// <summary>A machine that is nothing but its position: what <see cref="MachinePlacement"/> reads.</summary>
        public class PlacedMachine : DispatchProxy
        {
            public Tuple<float, float> At;

            protected override object Invoke(MethodInfo target, object[] args)
            {
                if (target.Name == "get_Position") return At;
                return target.ReturnType.IsValueType && target.ReturnType != typeof(void) ? Activator.CreateInstance(target.ReturnType) : null;
            }
        }

        static IMachine Placed(float x, float y)
        {
            var m = DispatchProxy.Create<IMachine, PlacedMachine>();
            ((PlacedMachine)(object)m).At = Tuple.Create(x, y);
            return m;
        }

        static bool Apart(IMachine a, IMachine b) =>
            Math.Abs(a.Position.Item1 - b.Position.Item1) >= MachinePlacement.MinDx - 1e-4 ||
            Math.Abs(a.Position.Item2 - b.Position.Item2) >= MachinePlacement.MinDy - 1e-4;

        /// <summary>UI-8: 150 machines placed from the DropRouter's anchors (its 32 spots, cycled): none within MinDx and MinDy of another.</summary>
        [AvaloniaTest]
        public void HundredAndFiftyMachinesPlacedFromTheDropAnchorsNeverOverlap()
        {
            var machines = new List<IMachine> { Placed(0, 0) };         // the Master
            int beyondView = 0;
            for (int n = 0; n < 150; n++)
            {
                var (x, y) = MachinePlacement.Free(machines, -0.8f + 0.2f * (n % 8), -0.5f + 0.25f * (n / 8 % 4));
                Assert.That(MachinePlacement.IsFree(machines, x, y), Is.True, $"machine {n} at ({x}, {y}) is on another");
                Assert.That(Math.Abs(x) <= 1.95f && Math.Abs(y) <= 1.95f, Is.True, $"machine {n} at ({x}, {y}) is off the canvas");
                if (Math.Abs(x) > 0.95f || Math.Abs(y) > 0.95f) beyondView++;
                machines.Add(Placed(x, y));
            }
            int overlapping = 0;
            for (int i = 0; i < machines.Count; i++)
                for (int j = i + 1; j < machines.Count; j++)
                    if (!Apart(machines[i], machines[j])) overlapping++;
            TestContext.Out.WriteLine($"151 machines, {overlapping} overlapping pairs, {beyondView} placed past 0.95");
            Assert.That(overlapping, Is.EqualTo(0));
            Assert.That(beyondView, Is.GreaterThan(0), "the area of the view held fewer than 150: the rest went on out across the canvas");
        }

        /// <summary>UI-8: a full canvas never gives back a spot that is exactly on another machine when one that overlaps less exists.</summary>
        [AvaloniaTest]
        public void AFullCanvasGivesTheLeastOverlappingSpotNotTheRequestedOne()
        {
            var machines = new List<IMachine>();
            const float sx = MachinePlacement.MinDx + 0.02f, sy = MachinePlacement.MinDy + 0.02f;
            for (int i = -9; i <= 9; i++)
                for (int j = -10; j <= 10; j++)
                    machines.Add(Placed(i * sx, j * sy));
            // Every cell of the grid is taken, so the answer is a taken one, and not the requested spot, which sits between cells.
            var (x, y) = MachinePlacement.Free(machines, 0.1f, 0.09f);
            Assert.That(MachinePlacement.IsFree(machines, x, y), Is.False, "nothing is free");
            Assert.That(Math.Abs(x) <= 1.95f && Math.Abs(y) <= 1.95f, Is.True);
            Assert.That((x, y), Is.Not.EqualTo((0.1f, 0.09f)), "not the requested spot, stacked");
        }

        static IMachine Add(string gear, float x, float y) =>
            MachineEdits.Create(Core, Core.Instruments.First(i => i.MachineDLL.Name == gear && i.Name.Length == 0), x, y);

        static ReBuzzCore Core => Studio.Host.Core;

        static int Steps => Core.SongCore.ActionStack.Steps.Count;

        /// <summary>UI-9: a machine deleted by the engine in the middle of a move drag is not put back by the next move nor moved on release.</summary>
        [AvaloniaTest]
        public void AMachineDeletedMidDragLeavesNoMoveStep()
        {
            var (window, view) = OpenEmpty();
            try
            {
                var verb = Add("Neo Verb", 0, -0.6f);
                Settle();
                var from = view.PointOf(verb, window);
                window.MouseMove(from);
                window.MouseDown(from, MouseButton.Left);
                window.MouseMove(from + new Vector(20, 10), RawInputModifiers.LeftMouseButton);
                Settle();
                MachineEdits.Delete(Core, new[] { verb });
                Settle();
                int steps = Steps;
                Assert.That(Core.SongCore.Machines.Contains(verb), Is.False, "the machine is gone");
                Assert.DoesNotThrow(() =>
                {
                    window.MouseMove(from + new Vector(60, 30), RawInputModifiers.LeftMouseButton);
                    window.MouseUp(from + new Vector(60, 30), MouseButton.Left);
                    Settle();
                });
                Assert.That(Steps, Is.EqualTo(steps), "no move step for a machine that is gone");
                Assert.That(Core.SongCore.Machines.Contains(verb), Is.False);
                Assert.That(view.Canvas.Selection, Is.Empty);
            }
            finally { Close(window); }
        }

        /// <summary>UI-10: the view resizing under a held pointer does not move the machine: the same view point is the same place.</summary>
        [AvaloniaTest]
        public void AResizeMidDragLeavesThePositionUnchanged()
        {
            var (window, view) = OpenEmpty();
            try
            {
                var verb = Add("Neo Verb", 0.3f, -0.4f);
                Settle();
                var was = verb.Position;
                var canvas = view.Canvas;
                var from = view.PointOf(verb, window);
                window.MouseMove(from);
                window.MouseDown(from, MouseButton.Left);
                window.MouseMove(from + new Vector(30, 0), RawInputModifiers.LeftMouseButton);
                var offset = canvas.Offset;
                int steps = Steps;
                window.Height -= 60;
                Settle();
                TestContext.Out.WriteLine($"offset {offset} -> {canvas.Offset} after the 60 pt resize");
                window.MouseMove(from, RawInputModifiers.LeftMouseButton);
                window.MouseUp(from, MouseButton.Left);
                Settle();
                Assert.That(verb.Position.Item1, Is.EqualTo(was.Item1).Within(1e-4));
                Assert.That(verb.Position.Item2, Is.EqualTo(was.Item2).Within(1e-4));
                Assert.That(Steps, Is.EqualTo(steps), "no move step");
            }
            finally { Close(window); }
        }

        /// <summary>UI-10: a machine arriving during a drag leaves the view where it is.</summary>
        [AvaloniaTest]
        public void AMachineAddedMidDragLeavesOffsetAndZoomAlone()
        {
            var (window, view) = OpenEmpty();
            try
            {
                var verb = Add("Neo Verb", 0, -0.6f);
                Settle();
                var canvas = view.Canvas;
                var from = view.PointOf(verb, window);
                window.MouseMove(from);
                window.MouseDown(from, MouseButton.Left);
                window.MouseMove(from + new Vector(30, 10), RawInputModifiers.LeftMouseButton);
                var (offset, zoom) = (canvas.Offset, canvas.Zoom);
                Add("Neo Poly", 1.8f, 1.8f);          // far out: a view that was following would re-fit
                Settle();
                Assert.That(canvas.Offset, Is.EqualTo(offset));
                Assert.That(canvas.Zoom, Is.EqualTo(zoom));
                window.MouseUp(from + new Vector(30, 10), MouseButton.Left);
                Settle();
            }
            finally { Close(window); }
        }

        /// <summary>UI-17: an effect dropped into a panned wire keeps the pan (on the wire to the destination); one undo puts the old wire back.</summary>
        [AvaloniaTest]
        public void AnEffectDroppedIntoAPannedWireKeepsThePan()
        {
            var (window, view) = OpenEmpty();
            try
            {
                var poly = Add("Neo Poly", -0.6f, 0);
                var verb = Add("Neo Verb", 0, -0.6f);
                Settle();
                var wire = Wire("Poly", "Master");
                Assert.That(wire.HasPan, Is.True, "the Master takes stereo");
                Core.SongCore.SetConnectionParameter(wire, 1, wire.Pan, 0x2000);
                Assert.That(Wire("Poly", "Master").Pan, Is.EqualTo(0x2000));
                int amp = wire.Amp;

                MachineEdits.MoveIntoWire(Core, verb, -0.3f, 0, wire);
                Settle();
                Assert.That(Graph(), Is.EqualTo("Master; Poly; Verb; Poly→Verb; Verb→Master"));
                Assert.That(Wire("Verb", "Master").Pan, Is.EqualTo(0x2000), "the pan went on to the wire that reaches the Master");
                Assert.That(Wire("Poly", "Verb").Pan, Is.EqualTo(0x4000), "the first wire is centred");
                Assert.That(Wire("Poly", "Verb").Amp, Is.EqualTo(amp), "the amp stays where it was");

                Core.SongCore.ActionStack.Undo();
                Settle();
                Assert.That(Graph(), Is.EqualTo("Master; Poly; Verb; Poly→Master"));
                Assert.That(Wire("Poly", "Master").Pan, Is.EqualTo(0x2000), "undo restores the original wire with its pan");
                Assert.That(Wire("Poly", "Master").Amp, Is.EqualTo(amp));
            }
            finally { Close(window); }
        }
    }
}
