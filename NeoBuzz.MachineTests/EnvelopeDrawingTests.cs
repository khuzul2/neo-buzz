// The kit's envelope surface (Core/EnvelopeDrawing.cs, issue #360): what the pointer and the keys do to an envelope, without a toolkit.

using System;
using System.Collections.Generic;
using System.Linq;
using NeoBuzz.Editor;
using NeoBuzz.Fm6;
using NUnit.Framework;

namespace NeoBuzz.MachineTests
{
    [TestFixture]
    public class EnvelopeDrawingTests
    {
        /// <summary>An operator's envelope (dB) that keeps itself.</summary>
        sealed class Shape : IEnvelopeShape
        {
            public DrawnEnvelope E = DrawnEnvelope.Parse("0,-96 0.1,0 0.5,-24 1,-96 hold:2", false);
            public int Begun, Ended;
            public bool Playing = true;
            public int Count => E.Count;
            public double Time(int i) => E.Time(i);
            public double Level(int i) => E.Level(i);
            public double Curve(int i) => E.Curve(i);
            public int Hold => E.Hold;
            public int Loop => E.Loop;
            public double Value(double seconds) => E.Value(seconds);
            public int MaxPoints => DrawnEnvelope.MaxPoints;
            public double MaxSeconds => DrawnEnvelope.MaxSeconds;
            public bool Live => Playing;
            public void MakeLive() => Playing = true;
            public void Set(IReadOnlyList<(double Time, double Level, double Curve)> points, int hold, int loop)
            {
                Assert.That(points.Select(p => p.Time), Is.Ordered, "in order of time");
                E = DrawnEnvelope.From(points, hold, loop, false);
            }
            public void BeginEdit() => Begun++;
            public void EndEdit() => Ended++;
            public double ToHeight(double level) => 1 + level / 96;
            public double FromHeight(double height) => (Math.Clamp(height, 0, 1) - 1) * 96;
            public double LevelStep => 1;
            public string LevelText(double level) => level + " dB";
            public IReadOnlyList<double> Lines { get; } = new double[] { -96, -48, 0 };
        }

        Shape shape;
        EnvelopeInput input;

        [SetUp]
        public void Open()
        {
            shape = new Shape();
            input = new EnvelopeInput(shape);
            Lay();
        }

        void Lay() => input.Lay(new NeoRect(10, 20, 940, 192), new NeoRect(0, 0, 960, 14), new NeoRect(0, 220, 960, 14));

        void Drag(double x0, double y0, double x1, double y1, bool fine = false)
        {
            Assert.That(input.Down(x0, y0, 1, fine), Is.True);
            input.Move(x1, y1, fine);
            Assert.That(input.Up(), Is.True);
            Lay();
        }

        NeoPoint P(int i) => input.PointAt(i);

        [Test]
        public void APressOnEmptySpaceAddsAPointAndDragsIt()
        {
            Assert.That(P(1).Y, Is.EqualTo(20).Within(1e-6));
            Assert.That(P(3).X, Is.InRange(850, 950), "fitted");
            double x = P(1).X + 100;
            Drag(x, 180, x + 50, 100);
            Assert.That((shape.Count, shape.Hold), Is.EqualTo((5, 3)), "the hold stays on its point");
            Assert.That(shape.Time(2), Is.EqualTo(0.1 + 150 * input.Span / 940).Within(1e-3));
            Assert.That(shape.Level(2), Is.EqualTo(-40).Within(0.01));
            Assert.That((shape.Begun, shape.Ended), Is.EqualTo((1, 1)), "one undo step");
        }

        [Test]
        public void ADoubleClickOnEmptySpaceLeavesThePointItAdded()
        {
            input.Down(300, 180, 1, false); input.Up(); Lay();
            input.Down(300, 180, 2, false); input.Up(); Lay();
            Assert.That(shape.Count, Is.EqualTo(5));
            input.Down(300, 180, 1, false); input.Up(); Lay();
            input.Down(300, 180, 2, false); input.Up(); Lay();
            Assert.That(shape.Count, Is.EqualTo(4), "a later double-click takes it away");
        }

        [Test]
        public void APointStaysBetweenItsNeighborsAndCtrlTakesTheLaterOnesAlong()
        {
            var p = P(1);
            Drag(p.X, p.Y, p.X + 800, p.Y);
            Assert.That(shape.Time(1), Is.EqualTo(shape.Time(2)), "up to the next point");
            Open();
            p = P(1);
            input.Modifiers(false, true);
            Drag(p.X, p.Y, p.X + 94, p.Y);
            double by = shape.Time(1) - 0.1;
            Assert.That(by, Is.GreaterThan(0.05));
            Assert.That(shape.Time(2), Is.EqualTo(0.5 + by).Within(3e-5));
            Assert.That(shape.Time(3) - shape.Time(1), Is.EqualTo(0.9).Within(3e-5));
            // The first point stays at the key press.
            input.Modifiers(false, false);
            p = P(0);
            Drag(p.X, p.Y, p.X + 60, p.Y - 96);
            Assert.That((shape.Time(0), shape.Level(0)), Is.EqualTo((0.0, -48.0)));
        }

        [Test]
        public void ShiftIsATenthAsFar()
        {
            var p = P(2);
            Drag(p.X, p.Y, p.X, p.Y + 20, fine: true);
            Assert.That(shape.Level(2), Is.EqualTo(-25).Within(0.01));
        }

        [TestCase(0.05, 40, -1, TestName = "AltBendsARisingSegmentUp")]
        [TestCase(0.75, 40, 1, TestName = "AltBendsAFallingSegmentUp")]
        public void AltBends(double at, double up, int sign)
        {
            double before = shape.Value(at);
            input.Modifiers(true, false);
            Drag(input.PX(at), 120, input.PX(at), 120 - up);
            Assert.That(shape.Count, Is.EqualTo(4), "no point is added");
            int segment = at < 0.1 ? 0 : 2;
            Assert.That(shape.Curve(segment) * sign, Is.EqualTo(up / 60).Within(0.01));
            Assert.That(shape.Value(at), Is.GreaterThan(before), "the line follows the pointer up");
            // Its diamond moves with it; a double-click there straightens it.
            input.Modifiers(false, false);
            var h = input.Handle(segment);
            input.Down(h.X, h.Y, 2, false); input.Up();
            Assert.That(shape.Curve(segment), Is.Zero);
        }

        [Test]
        public void APointAddedOnTheLineLeavesTheEnvelopeAsItIs()
        {
            shape.E = DrawnEnvelope.Parse("0,-96,-0.6 0.1,0,0.5 0.5,-24,-0.8 1,-96 hold:2 loop:1", false);
            var was = shape.E;
            foreach (double at in new[] { 0.03, 0.2, 0.45, 0.8 }) input.AddPoint(at);
            Assert.That((shape.Count, shape.Hold, shape.Loop), Is.EqualTo((8, 5, 2)));
            for (double t = 0; t <= 1; t += 0.01) Assert.That(shape.Value(t), Is.EqualTo(was.Value(t)).Within(0.05), $"at {t}");
        }

        [Test]
        public void PointsAreRemovedButNotTheEnds()
        {
            shape.E = DrawnEnvelope.Parse("0,-96 0.1,0 0.5,-24 1,-96 hold:2 loop:1", false);
            input.Remove(0);
            input.Remove(3);
            Assert.That(shape.Count, Is.EqualTo(4));
            input.Remove(1);
            Assert.That((shape.Count, shape.Hold, shape.Loop), Is.EqualTo((3, 1, 0)));
            input.Remove(1);
            Assert.That((shape.Count, shape.Hold), Is.EqualTo((2, 0)));
            input.Remove(1);
            Assert.That(shape.Count, Is.EqualTo(2));
        }

        [Test]
        public void TheFlagsAreDraggedToPointsAndTheLoopStaysBeforeTheHold()
        {
            input.ToggleLoop();
            Assert.That((shape.Loop, shape.Hold), Is.EqualTo((0, 2)));
            Drag(P(0).X, 7, P(1).X + 5, 7);
            Assert.That(shape.Loop, Is.EqualTo(1));
            Drag(P(1).X, 7, 900, 7);
            Assert.That(shape.Loop, Is.EqualTo(1), "not on the hold point or after it");
            Drag(P(2).X, 7, P(1).X, 7);
            Assert.That((shape.Hold, shape.Loop), Is.EqualTo((1, -1)), "a hold on the loop's point ends the loop");
            input.ToggleLoop();
            Assert.That(shape.Loop, Is.EqualTo(0));
            input.ToggleLoop();
            Assert.That(shape.Loop, Is.EqualTo(-1));
        }

        [Test]
        public void TimesSnapToTheGridButNotWithShift()
        {
            input.Grid = () => 0.125;
            var p = P(2);
            Drag(p.X, p.Y, p.X + 60, p.Y);
            Assert.That(shape.Time(2) / 0.125, Is.EqualTo(Math.Round(shape.Time(2) / 0.125)).Within(1e-3));
            p = P(2);
            Drag(p.X, p.Y, p.X + 100, p.Y, fine: true);
            Assert.That(Math.Abs(shape.Time(2) / 0.125 - Math.Round(shape.Time(2) / 0.125)), Is.GreaterThan(0.05));
        }

        [Test]
        public void TheWheelZoomsAroundThePointerAndOutToTheWholeEnvelope()
        {
            double x = 400, at = input.From + (x - 10) / 940 * input.Span;
            for (int i = 0; i < 5; i++) input.Wheel(x, 100, 120, false);
            Lay();
            Assert.That(input.Zoomed, Is.True);
            Assert.That(input.PX(at), Is.EqualTo(x).Within(1e-6), "what was under the pointer still is");
            double from = input.From;
            input.Wheel(x, 100, -120, true);
            Assert.That(input.From, Is.GreaterThan(from), "Shift scrolls");
            for (int i = 0; i < 9; i++) input.Wheel(x, 100, -120, false);
            Assert.That((input.Zoomed, input.From), Is.EqualTo((false, 0.0)));
        }

        [Test]
        public void AFreehandLineBecomesAFewBentSegmentsThatFollowIt()
        {
            input.Freehand = true;
            double Line(double x) => 116 - 80 * Math.Sin((x - 10) / 110) * Math.Exp(-(x - 10) / 700);
            input.Down(10, Line(10), 1, false);
            for (double x = 12; x <= 900; x += 7) input.Move(x, Line(x), false);
            double span = input.Span;
            input.Up();
            Assert.That(shape.Count, Is.InRange(6, 16));
            Assert.That((shape.Begun, shape.Ended), Is.EqualTo((1, 1)));
            double worst = 0;
            for (double x = 10; x < 895; x += 5) worst = Math.Max(worst, Math.Abs((212 - Line(x)) / 192 - shape.ToHeight(shape.Value((x - 10) / 940 * span))) * 192);
            Assert.That(worst, Is.LessThan(6), "pixels off the line");
            Assert.That(shape.Hold, Is.InRange(1, shape.Count - 2), "there is a release");
        }

        [Test]
        public void ADrawnLineOverAPartKeepsTheRest()
        {
            shape.E = DrawnEnvelope.Parse("0,-96 0.1,0 0.3,-10 0.5,-24 0.9,-30 1,-96 hold:4", false);
            Lay();
            input.Freehand = true;
            input.Down(input.PX(0.2), 100, 1, false);
            input.Move(input.PX(0.6), 100, false);
            input.Up();
            Assert.That(shape.Level(1), Is.Zero, "the attack is kept");
            Assert.That((shape.Level(shape.Count - 2), shape.Hold), Is.EqualTo((-30.0, shape.Count - 2)), "and the hold");
            Assert.That(shape.Value(0.4), Is.EqualTo(shape.FromHeight(112 / 192.0)).Within(0.1));
        }

        [Test]
        public void TheKeysMoveSetAndRemove()
        {
            input.Key("Right", false, false);
            input.Key("Right", true, false);
            Assert.That(input.Selected, Is.EqualTo(1));
            input.Key("Down", false, false);
            Assert.That(shape.Level(1), Is.EqualTo(-1).Within(1e-6));
            double t = shape.Time(1);
            input.Key("Right", false, false);
            Assert.That(shape.Time(1), Is.GreaterThan(t));
            input.Key("H", false, false);
            Assert.That(shape.Hold, Is.EqualTo(1));
            input.Key("Delete", false, false);
            Assert.That((shape.Count, shape.Hold), Is.EqualTo((3, 0)));
            Assert.That(shape.Begun, Is.EqualTo(shape.Ended));
        }

        [Test]
        public void SixteenPointsAreTheMost()
        {
            for (int i = 0; i < 30; i++) { input.Down(20 + 30 * i, 200, 1, false); input.Up(); Lay(); }
            Assert.That(shape.Count, Is.EqualTo(16));
        }

        [Test]
        public void AnythingAtAllLeavesAnEnvelope()
        {
            var rng = new Random(360);
            string[] keys = { "Left", "Right", "Up", "Down", "Home", "End", "Delete", "H", "L", "F", "Escape" };
            for (int k = 0; k < 20000; k++)
            {
                double x = rng.NextDouble() * 1100 - 70, y = rng.NextDouble() * 320 - 40;
                input.Modifiers(rng.Next(4) == 0, rng.Next(4) == 0);
                switch (rng.Next(8))
                {
                    case 0 or 1: input.Down(x, y, rng.Next(6) == 0 ? 2 : 1, rng.Next(5) == 0); break;
                    case 2 or 3 or 4: input.Move(x, y, rng.Next(5) == 0); break;
                    case 5: input.Up(); break;
                    case 6: input.Wheel(x, y, rng.Next(-3, 4) * 120, rng.Next(2) == 0); break;
                    default: input.Key(keys[rng.Next(keys.Length)], rng.Next(3) == 0, rng.Next(3) == 0); if (rng.Next(20) == 0) input.Freehand = !input.Freehand; if (rng.Next(9) == 0 && !input.Capturing) input.ToggleLoop(); break;
                }
                Lay();
                Assert.That(shape.Count, Is.InRange(2, 16));
                Assert.That(shape.Loop, Is.LessThan(shape.Hold));
                Assert.That(input.Span, Is.GreaterThan(0));
            }
            input.Up();
            Assert.That(shape.Begun, Is.EqualTo(shape.Ended), "every step that began ended");
        }

        [Test]
        public void TheTimeAxisHasRoundSteps()
        {
            Assert.That(DrawnEnvelopePainter.Tick(0.03), Is.EqualTo(0.05).Within(1e-9));
            Assert.That(DrawnEnvelopePainter.Tick(0.2), Is.EqualTo(0.2).Within(1e-9));
            Assert.That(DrawnEnvelopePainter.TimeText(1.234), Is.EqualTo("1.23 s"));
        }
    }
}
