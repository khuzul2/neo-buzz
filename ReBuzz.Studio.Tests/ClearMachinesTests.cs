// Fork (#373): tests for clear boxes, always-visible ports, curved track-colored wires with send pills,
// bottom-right corner panel, canvas background menu, View menu commands, and Tidy Up layout.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using BuzzGUI.Interfaces;
using NUnit.Framework;
using ReBuzz.Core;
using ReBuzz.Studio.Platform;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Commands;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Views.Machines;
using static ReBuzz.Studio.Tests.MachineViewTests;
using static ReBuzz.Studio.Tests.UxMt1Tests;

namespace ReBuzz.Studio.Tests
{
    public class ClearMachinesTests
    {
        static ReBuzzCore Core => Studio.Host.Core;

        static void ResetPrefs()
        {
            Studio.Host.Registry.Write(MachineTracksPreference.Key, false, MachineTracksPreference.Section);
            Studio.Host.Registry.Write(NoteWiresPreference.Key, true, NoteWiresPreference.Section);
            StudioTheme.Kind = AppearanceTheme.Dark;
        }

        // ------------------------------------------------------------------ ports, box controls, icons & subtitles

        [AvaloniaTest]
        public void ClearBoxesKeepEveryClickableItemAndAlwaysShowDraggablePorts()
        {
            var (window, view) = OpenEmpty();
            try
            {
                var poly = Put("Neo Poly", "Lead", -0.5, -0.2);
                var eq = Put("Neo EQ", "Tone", 0.2, -0.2);
                var master = Machine("Master")!;
                Settle();

                // Box size is 144 × 56 and icon kinds/subtitles match machine types.
                var polyBox = view.Canvas.BoxOf(poly);
                Assert.That((polyBox.Width, polyBox.Height), Is.EqualTo((144.0, 56.0)));
                Assert.That(MachineIcons.KindOf(poly, Core), Is.EqualTo(MachineIconKind.Waveform));
                Assert.That(MachineIcons.KindOf(eq, Core), Is.EqualTo(MachineIconKind.Dial));
                Assert.That(MachineIcons.KindOf(master, Core), Is.EqualTo(MachineIconKind.Output));
                Assert.That(MachineIcons.SubtitleOf(poly), Is.EqualTo("Neo Poly"));
                Assert.That(MachineIcons.SubtitleOf(master), Is.EqualTo("Output"));

                // Sub-elements inside the box do not collide with one another.
                var led = MachineGeometry.Led(polyBox);
                var arm = MachineGeometry.ArmDot(polyBox);
                var del = MachineGeometry.DeleteButton(polyBox);
                var icon = MachineGeometry.IconTile(polyBox);
                var meter = MachineGeometry.LevelMeter(polyBox);
                var nameRoom = MachineCanvas.NameRoom(polyBox, armable: true, hasMode: true, hasCaption: false);
                var subRoom = MachineCanvas.SubtitleRoom(polyBox);
                var parts = new[] { led, arm, del, icon, meter, nameRoom, subRoom };
                for (int i = 0; i < parts.Length; i++)
                    for (int j = i + 1; j < parts.Length; j++)
                        Assert.That(parts[i].Intersects(parts[j]), Is.False, $"box part {i} collides with {j}");

                // Ports are always visible (even with nothing hovered or selected) and draggable with real pointer events.
                view.Canvas.ClearSelection();
                Settle();
                var outPt = view.FromCanvas(view.Canvas.OutPortOf(poly), window);
                var inPt = view.FromCanvas(view.Canvas.InPortOf(eq), window);
                Drag(window, outPt, inPt);
                Assert.That(Wire("Lead", "Tone"), Is.Not.Null, "dragging from output port to input port creates a wire");

                // Click LED -> mutes machine.
                Click(window, view.FromCanvas(MachineGeometry.Led(view.Canvas.BoxOf(poly)).Center, window));
                Assert.That(poly.IsMuted, Is.True, "clicking LED mutes");
                Click(window, view.FromCanvas(MachineGeometry.Led(view.Canvas.BoxOf(poly)).Center, window));
                Assert.That(poly.IsMuted, Is.False, "clicking LED again unmutes");

                // Click arm dot -> toggles arm on armable machine.
                Assert.That(Core.SessionLayout.IsMachineArmed(poly), Is.False);
                Click(window, view.FromCanvas(MachineGeometry.ArmDot(view.Canvas.BoxOf(poly)).Center, window));
                Assert.That(Core.SessionLayout.IsMachineArmed(poly), Is.True, "clicking arm dot arms");
                Click(window, view.FromCanvas(MachineGeometry.ArmDot(view.Canvas.BoxOf(poly)).Center, window));
                Assert.That(Core.SessionLayout.IsMachineArmed(poly), Is.False, "clicking arm dot again disarms");

                // Double-click box -> opens device/GUI window.
                DoubleClick(window, view.PointOf(poly, window));
                var gui = StudioMachineUiHost.GuiWindowOf(poly) ?? StudioMachineUiHost.ParameterWindowOf(poly);
                Assert.That(gui?.IsVisible, Is.True, "double-click opens device window");
                Core.UiHost.ReleaseMachine(poly);

                // Hover machine and click delete button -> deletes machine.
                var eqCenter = view.PointOf(eq, window);
                window.MouseMove(eqCenter);
                Settle();
                Click(window, view.FromCanvas(MachineGeometry.DeleteButton(view.Canvas.BoxOf(eq)).Center, window));
                Assert.That(Machine("Tone"), Is.Null, "clicking hover delete button removes the machine");
            }
            finally
            {
                Close(window);
            }
        }

        // ------------------------------------------------------------------ curved wires, send pill, curve hit test

        [AvaloniaTest]
        public void SendWireShowsLevelPillAndCurveMiddleOpensWireControl()
        {
            var (window, view) = OpenEmpty();
            try
            {
                var pad = Put("Neo Poly", "Pad", -0.6, -0.3);
                var lead = Put("Neo Poly", "Lead", -0.6, 0.3);
                var verb = Put("Neo Verb", "Verb", 0.0, 0.3);
                Wire("Pad>Master");
                Wire("Lead>Master");
                Wire("Pad>Verb", amp: 9213); // ≈ -5.0 dB
                Wire("Lead>Verb", amp: 9213);
                Wire("Verb>Master");
                Settle();

                var send = Wire("Pad", "Verb")!;
                Assert.That(view.Canvas.IsSendWire(send), Is.True, "Pad→Verb is detected as a send wire even with Tracks mode off");
                Assert.That(MachineCanvas.SendLevelText(send), Is.EqualTo("−5.0\u00A0dB"), "send pill formats dB with minus sign and no-break space");

                // Curved Bézier wire: middle is on the curve, hit tests follow the curve, and right-click on curve middle opens AmpControl.
                var shape = view.Canvas.WireOf(send);
                Assert.That(shape.Visible, Is.True);
                Assert.That(shape.Start, Is.EqualTo(view.Canvas.OutPortOf(pad)));
                Assert.That(shape.End, Is.EqualTo(view.Canvas.InPortOf(verb)));
                Assert.That(MachineGeometry.HitsArrow(shape, shape.Mid), Is.True);
                var quarter = MachineGeometry.BezierPoint(shape.Start, shape.Control1, shape.Control2, shape.End, 0.25);
                Assert.That(MachineGeometry.HitsCurve(shape, quarter), Is.True, "hit test follows the curve");
                Assert.That(view.Canvas.WireAt(quarter), Is.SameAs(send), "WireAt finds the wire along its curve");

                // Backwards wire still produces a readable, visible curve with valid control points.
                var backShape = MachineGeometry.Wire(new Rect(400, 100, 144, 56), new Rect(100, 100, 144, 56));
                Assert.That(backShape.Visible, Is.True);
                Assert.That(backShape.Control1.X, Is.GreaterThan(backShape.Start.X), "backward wire still exits right");
                Assert.That(backShape.Control2.X, Is.LessThan(backShape.End.X), "backward wire still enters left");

                // Right-click on curve middle opens AmpControl; changing wire amp updates the send pill text.
                Click(window, view.ArrowOf(send, window), MouseButton.Right);
                Assert.That(view.Amp.IsVisible, Is.True, "right-click on curve middle opens wire control");
                Assert.That(view.Amp.Connection, Is.SameAs(send));
                send.Amp = 0x2000; // -6.0 dB
                Assert.That(MachineCanvas.SendLevelText(send), Is.EqualTo("−6.0\u00A0dB"), "send pill level follows the wire");
                view.Amp.Hide(commit: false);
            }
            finally
            {
                Close(window);
            }
        }

        // ------------------------------------------------------------------ corner panel, background menu, View menu

        [AvaloniaTest]
        public void CornerPanelButtonsAndBackgroundAndViewMenusWork()
        {
            using var restore = Studio.AfterTest(ResetPrefs);
            ResetPrefs();
            var (window, view) = OpenEmpty();
            try
            {
                var poly = Put("Neo Poly", "Lead", 0.4, 0.3);
                var eq = Put("Neo EQ", "Eq", -0.4, -0.3);
                Wire("Lead>Eq>Master");
                Settle();

                // Corner panel buttons exist with automation names and tooltips.
                Assert.That(Avalonia.Automation.AutomationProperties.GetName(view.TidyUpButton), Is.EqualTo("Tidy Up"));
                Assert.That(Avalonia.Automation.AutomationProperties.GetName(view.ZoomOutButton), Is.EqualTo("Zoom Out"));
                Assert.That(Avalonia.Automation.AutomationProperties.GetName(view.ZoomPercentButton), Is.EqualTo("Zoom"));
                Assert.That(Avalonia.Automation.AutomationProperties.GetName(view.FitButton), Is.EqualTo("Fit to View"));
                Assert.That(Avalonia.Automation.AutomationProperties.GetName(view.ZoomInButton), Is.EqualTo("Zoom In"));
                Assert.That(ToolTip.GetTip(view.TidyUpButton), Is.Not.Null);
                Assert.That(ToolTip.GetTip(view.ZoomOutButton), Is.Not.Null);
                Assert.That(ToolTip.GetTip(view.ZoomPercentButton), Is.Not.Null);
                Assert.That(ToolTip.GetTip(view.FitButton), Is.Not.Null);
                Assert.That(ToolTip.GetTip(view.ZoomInButton), Is.Not.Null);

                // Zoom in, zoom percent click resets to 100%, zoom out, Fit.
                Point CenterOf(Avalonia.Controls.Control c) => c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), window)!.Value;
                Click(window, CenterOf(view.ZoomInButton));
                Assert.That(view.Canvas.ZoomLevel, Is.GreaterThan(0));
                Assert.That((string)view.ZoomPercentButton.Content!, Does.EndWith("%"));
                Click(window, CenterOf(view.ZoomPercentButton));
                Assert.That(view.Canvas.ZoomLevel, Is.EqualTo(0));
                Assert.That(view.ZoomPercentButton.Content, Is.EqualTo("100%"));
                Click(window, CenterOf(view.ZoomOutButton));
                Assert.That(view.Canvas.ZoomLevel, Is.LessThan(0));
                Click(window, CenterOf(view.FitButton));
                Assert.That(view.Canvas.ZoomLevel, Is.LessThanOrEqualTo(0));

                // Clicking Tidy Up button arranges Lead -> Eq -> Master left to right.
                Click(window, CenterOf(view.TidyUpButton));
                Assert.That(poly.Position.Item1, Is.LessThan(eq.Position.Item1));
                Assert.That(eq.Position.Item1, Is.LessThan(Master.Position.Item1));

                // Canvas background menu has Tidy Up, Tracks (check), Note Wires (check).
                var empty = view.Canvas.TranslatePoint(new Point(40, 40), window)!.Value;
                Click(window, empty, MouseButton.Right);
                var menu = view.Canvas.OpenMenu!;
                Assert.That(menu.IsOpen, Is.True);
                var items = menu.Items.OfType<MenuItem>().ToList();
                var tracksItem = items.FirstOrDefault(i => i.Header as string == "Tracks");
                var noteItem = items.FirstOrDefault(i => i.Header as string == "Note Wires");
                var tidyItem = items.FirstOrDefault(i => i.Header as string == "Tidy Up");
                Assert.That(tidyItem, Is.Not.Null, "background menu has Tidy Up");
                Assert.That(tracksItem, Is.Not.Null, "background menu has Tracks");
                Assert.That(tracksItem!.ToggleType, Is.EqualTo(MenuItemToggleType.CheckBox));
                Assert.That(tracksItem.IsChecked, Is.False);
                Assert.That(noteItem, Is.Not.Null, "background menu has Note Wires");
                Assert.That(noteItem!.ToggleType, Is.EqualTo(MenuItemToggleType.CheckBox));
                Assert.That(noteItem.IsChecked, Is.True);

                ClickItem(tracksItem);
                Assert.That(view.Canvas.TracksOn, Is.True, "Tracks check item turns Tracks mode on");
                Assert.That(view.Tracks.IsVisible, Is.True, "TrackBar appears in Tracks mode");

                // Toggle Note Wires off via background menu (recompute empty point now that TrackBar is visible above Canvas).
                empty = view.Canvas.TranslatePoint(new Point(40, 40), window)!.Value;
                Click(window, empty, MouseButton.Right);
                ClickItem(view.Canvas.OpenMenu!.Items.OfType<MenuItem>().First(i => i.Header as string == "Note Wires"));
                Assert.That(view.Canvas.NoteWiresShown, Is.False);

                // App's View menu & keymap have Tidy Up, Tracks, Note Wires.
                Assert.That(StudioKeymap.Get("view.tidyup").Text, Is.EqualTo("Tidy Up"));
                var viewMenu = window.MenuModel(false).ToList();
                Assert.That(AppMenu.Find(viewMenu, "View/Tidy Up"), Is.Not.Null);
                var viewTracks = AppMenu.Find(viewMenu, "View/Tracks");
                Assert.That(viewTracks, Is.Not.Null);
                Assert.That(viewTracks!.IsChecked!(), Is.True);
                var viewNotes = AppMenu.Find(viewMenu, "View/Note Wires");
                Assert.That(viewNotes, Is.Not.Null);
                Assert.That(viewNotes!.IsChecked!(), Is.False);
            }
            finally
            {
                Close(window);
            }
        }

        // ------------------------------------------------------------------ placed machines do not overlap

        [AvaloniaTest]
        public void MachinesPlacedByAppDoNotOverlapWithNewBoxSize()
        {
            var (window, view) = OpenEmpty();
            try
            {
                var poly = Core.Instruments.First(i => i.MachineDLL?.Name == "Neo Poly");
                var eq = Core.Instruments.First(i => i.MachineDLL?.Name == "Neo EQ");
                for (int i = 0; i < 8; i++)
                    MachineEdits.Create(Core, i % 2 == 0 ? poly : eq, 0f, 0f);
                Settle();
                var all = Core.SongCore.Machines.ToList();
                for (int i = 0; i < all.Count; i++)
                    for (int j = i + 1; j < all.Count; j++)
                        Assert.That(view.Canvas.BoxOf(all[i]).Intersects(view.Canvas.BoxOf(all[j])), Is.False,
                            $"{all[i].Name} and {all[j].Name} must not overlap");
            }
            finally
            {
                Close(window);
            }
        }

        // ------------------------------------------------------------------ Tidy Up: pure topologies + undo + selection

        static void AssertNoOverlaps(Dictionary<string, Point> positions, CanvasMap map, string what)
        {
            var list = positions.ToList();
            for (int i = 0; i < list.Count; i++)
            {
                var p = list[i].Value;
                Assert.That(p.X, Is.InRange(-CanvasMap.CanvasSize, CanvasMap.CanvasSize), $"{what}: {list[i].Key} X clamped");
                Assert.That(p.Y, Is.InRange(-CanvasMap.CanvasSize, CanvasMap.CanvasSize), $"{what}: {list[i].Key} Y clamped");
                var bi = map.BoxAt(p.X, p.Y);
                for (int j = i + 1; j < list.Count; j++)
                {
                    var bj = map.BoxAt(list[j].Value.X, list[j].Value.Y);
                    Assert.That(bi.Intersects(bj), Is.False, $"{what}: {list[i].Key} {bi} overlaps {list[j].Key} {bj}");
                }
            }
        }

        [Test]
        public void TidyPureTopologiesAreLeftToRightWithNoOverlap()
        {
            var map = CanvasMap.ForView(new Size(CanvasMap.MinViewWidth, CanvasMap.MinViewHeight));

            // 1. A chain: A -> B -> C -> Master, plus a note tool left of A and a modulator under B.
            {
                var g = new TidyGraph();
                g.Nodes.Add(new TidyGraph.Node("Arp", new Point(0.5, 0.5), false, false, true));
                g.Nodes.Add(new TidyGraph.Node("A", new Point(0.2, -0.4), false, false, false));
                g.Nodes.Add(new TidyGraph.Node("B", new Point(-0.6, 0.3), false, false, false));
                g.Nodes.Add(new TidyGraph.Node("C", new Point(0.8, -0.2), false, false, false));
                g.Nodes.Add(new TidyGraph.Node("LFO", new Point(-0.8, -0.8), false, true, false));
                g.Nodes.Add(new TidyGraph.Node("Master", new Point(0, 0), true, false, false));
                g.NoteEdges.Add(("Arp", "A"));
                g.AudioEdges.Add(("A", "B"));
                g.AudioEdges.Add(("B", "C"));
                g.AudioEdges.Add(("C", "Master"));
                g.ModEdges.Add(("LFO", "B"));

                var pos = MachineTidy.Compute(g, map);
                AssertNoOverlaps(pos, map, "chain");
                Assert.That(pos["Arp"].X, Is.LessThan(pos["A"].X), "note tool left of instrument");
                Assert.That(pos["A"].X, Is.LessThan(pos["B"].X));
                Assert.That(pos["B"].X, Is.LessThan(pos["C"].X));
                Assert.That(pos["C"].X, Is.LessThan(pos["Master"].X), "Master last at right");
                Assert.That(pos["LFO"].Y, Is.GreaterThan(pos["B"].Y), "modulator under what it drives");
                Assert.That(pos["LFO"].X, Is.EqualTo(pos["B"].X).Within(1e-4));
            }

            // 2. Several tracks into a group + standalone track.
            {
                var g = new TidyGraph();
                foreach (var n in new[] { "Kick", "Snare", "Hat", "Bus", "Bass" })
                    g.Nodes.Add(new TidyGraph.Node(n, new Point(0, 0), false, false, false));
                g.Nodes.Add(new TidyGraph.Node("Master", new Point(0, 0), true, false, false));
                g.AudioEdges.Add(("Kick", "Bus"));
                g.AudioEdges.Add(("Snare", "Bus"));
                g.AudioEdges.Add(("Hat", "Bus"));
                g.AudioEdges.Add(("Bus", "Master"));
                g.AudioEdges.Add(("Bass", "Master"));

                var pos = MachineTidy.Compute(g, map);
                AssertNoOverlaps(pos, map, "group");
                Assert.That(pos["Kick"].X, Is.LessThan(pos["Bus"].X));
                Assert.That(pos["Snare"].X, Is.LessThan(pos["Bus"].X));
                Assert.That(pos["Bus"].X, Is.LessThan(pos["Master"].X));
                Assert.That(pos["Bass"].X, Is.LessThan(pos["Master"].X));
            }

            // 3. Sends and a return.
            {
                var g = new TidyGraph();
                foreach (var n in new[] { "Pad", "Filter", "Lead", "Verb" })
                    g.Nodes.Add(new TidyGraph.Node(n, new Point(0, 0), false, false, false));
                g.Nodes.Add(new TidyGraph.Node("Master", new Point(0, 0), true, false, false));
                g.AudioEdges.Add(("Pad", "Filter"));
                g.AudioEdges.Add(("Filter", "Master"));
                g.AudioEdges.Add(("Lead", "Master"));
                g.AudioEdges.Add(("Pad", "Verb"));
                g.AudioEdges.Add(("Lead", "Verb"));
                g.AudioEdges.Add(("Verb", "Master"));

                var pos = MachineTidy.Compute(g, map);
                AssertNoOverlaps(pos, map, "sends");
                Assert.That(pos["Pad"].X, Is.LessThan(pos["Filter"].X));
                Assert.That(pos["Pad"].X, Is.LessThan(pos["Verb"].X));
                Assert.That(pos["Lead"].X, Is.LessThan(pos["Verb"].X));
                Assert.That(pos["Verb"].X, Is.LessThan(pos["Master"].X));
            }

            // 4. Feedback loop (A -> B -> C -> A, C -> Master).
            {
                var g = new TidyGraph();
                foreach (var n in new[] { "A", "B", "C" })
                    g.Nodes.Add(new TidyGraph.Node(n, new Point(0, 0), false, false, false));
                g.Nodes.Add(new TidyGraph.Node("Master", new Point(0, 0), true, false, false));
                g.AudioEdges.Add(("A", "B"));
                g.AudioEdges.Add(("B", "C"));
                g.AudioEdges.Add(("C", "A"));
                g.AudioEdges.Add(("C", "Master"));

                var pos = MachineTidy.Compute(g, map);
                AssertNoOverlaps(pos, map, "feedback");
                Assert.That(pos["C"].X, Is.LessThan(pos["Master"].X));
            }

            // 5. 40 machines (40 tracks into Master) fit inside [-2, 2] with zero overlaps.
            {
                var g = new TidyGraph();
                g.Nodes.Add(new TidyGraph.Node("Master", new Point(0, 0), true, false, false));
                for (int i = 0; i < 40; i++)
                {
                    string name = "T" + i;
                    g.Nodes.Add(new TidyGraph.Node(name, new Point(0, 0), false, false, false));
                    g.AudioEdges.Add((name, "Master"));
                }
                var pos = MachineTidy.Compute(g, map);
                AssertNoOverlaps(pos, map, "40 machines");
                for (int i = 0; i < 40; i++)
                    Assert.That(pos["T" + i].X, Is.LessThan(pos["Master"].X));
            }
        }

        [AvaloniaTest]
        public void TidyUpIsOneUndoStepNamedTidyUpAndSelectionTidiesOnlySelection()
        {
            var (window, view) = OpenEmpty();
            try
            {
                var a = Put("Neo Poly", "A", 0.6, 0.5);
                var b = Put("Neo EQ", "B", -0.5, 0.4);
                var c = Put("Neo Verb", "C", -0.2, -0.6);
                var stay = Put("Neo Poly", "Stay", -0.8, 0.8);
                Wire("A>B>C>Master");
                Settle();

                // Record original positions.
                var before = Core.SongCore.Machines.ToDictionary(m => m, m => m.Position);
                int stepsBefore = Core.SongCore.ActionStack.Steps.Count;

                // Selection of 3 machines (A, B, C): only those move, Stay and Master stay put.
                view.Canvas.Select(new[] { a, b, c });
                Assert.That(view.Canvas.TidyUp(), Is.True);
                Assert.That(stay.Position, Is.EqualTo(before[stay]), "unselected machine did not move");
                Assert.That(Master.Position, Is.EqualTo(before[Master]), "unselected Master did not move");
                Assert.That(a.Position.Item1, Is.LessThan(b.Position.Item1), "selected chain is left to right");
                Assert.That(b.Position.Item1, Is.LessThan(c.Position.Item1));
                Assert.That(Core.SongCore.ActionStack.Steps.Count, Is.EqualTo(stepsBefore + 1), "one undo step");
                Assert.That(Core.SongCore.ActionStack.Steps[^1].Name, Is.EqualTo("Tidy Up"), "undo step is named Tidy Up");

                // One undo restores every position.
                Core.SongCore.ActionStack.Undo();
                foreach (var (m, p) in before)
                    Assert.That(m.Position, Is.EqualTo(p), $"undo restored {m.Name}");

                // Whole-song Tidy Up (with nothing selected): Master last at right, no overlaps, one undo restores all.
                view.Canvas.ClearSelection();
                Assert.That(view.Canvas.TidyUp(), Is.True);
                Assert.That(a.Position.Item1, Is.LessThan(b.Position.Item1));
                Assert.That(b.Position.Item1, Is.LessThan(c.Position.Item1));
                Assert.That(c.Position.Item1, Is.LessThan(Master.Position.Item1));
                var all = Core.SongCore.Machines.ToList();
                for (int i = 0; i < all.Count; i++)
                    for (int j = i + 1; j < all.Count; j++)
                        Assert.That(view.Canvas.BoxOf(all[i]).Intersects(view.Canvas.BoxOf(all[j])), Is.False);

                Core.SongCore.ActionStack.Undo();
                foreach (var (m, p) in before)
                    Assert.That(m.Position, Is.EqualTo(p), $"whole-song undo restored {m.Name}");
            }
            finally
            {
                Close(window);
            }
        }
    }
}
