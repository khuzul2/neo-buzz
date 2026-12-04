// Fork (docs/specs/studio-mvp.md S3): the machine view, headless: a chain built from an empty song
// with the mouse alone (gear menu, Shift-drag, the amp control, the LED, the context menus, the
// Delete key), each step checked against the engine's graph and undone with Ctrl+Z; an opened
// song's layout; zoom and scroll; an effect dropped into a wire. Screenshots of each stage.

using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Studio.Platform;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Views.Machines;
using NeoBuzz.TestSupport;

namespace ReBuzz.Studio.Tests
{
    public class MachineViewTests
    {
        static ReBuzzCore Core => Studio.Host.Core;

        /// <summary>Command on macOS (the Mac CI job runs these too), Control elsewhere.</summary>
        internal static RawInputModifiers Cmd => System.OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

        /// <summary>The main window on a new, empty song, with the machine view showing.</summary>
        internal static (MainWindow Window, MachineView View) OpenEmpty()
        {
            Dialogs.Responder = (m, c, b) => UserAnswer.No;     // never keep unsaved changes here
            SongFiles.New().Wait();
            var window = new MainWindow(Studio.Host) { Width = 1280, Height = 800 };
            window.Show();
            window.ShowView("Machines");
            Settle();
            var view = window.Tabs.Items.Cast<TabItem>().Select(t => t.Content).OfType<MachineView>().First();
            Assert.That(Graph(), Is.EqualTo("Master"), "a new song has Master alone");
            return (window, view);
        }

        internal static void Close(MainWindow window)
        {
            window.Close();         // the song has changes: the responder drops them, so no dialog stays behind
            Settle();
            Dialogs.Responder = null;
            Dialogs.TextResponder = null;
        }

        internal static void Settle()
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }

        /// <summary>The song's machines and wires, as text: "Master; A→B 100% C; …".</summary>
        internal static string Graph()
        {
            var machines = Core.SongCore.Machines.Select(m => m.Name).OrderBy(n => n);
            var wires = Core.SongCore.Machines.SelectMany(m => m.Inputs).Select(c => $"{c.Source.Name}→{c.Destination.Name}").OrderBy(n => n);
            return string.Join("; ", machines.Concat(wires));
        }

        internal static IMachine Machine(string name) => Core.SongCore.Machines.FirstOrDefault(m => m.Name == name);

        internal static IMachine MachineOf(string gear) => Core.SongCore.Machines.FirstOrDefault(m => m.DLL.Name == gear);

        internal static IMachineConnection Wire(string from, string to) => Machine(from)?.Outputs.FirstOrDefault(c => c.Destination.Name == to);

        internal static void Click(TopLevel top, Point p, MouseButton button = MouseButton.Left, RawInputModifiers mods = RawInputModifiers.None)
        {
            top.MouseMove(p, mods);
            top.MouseDown(p, button, mods);
            top.MouseUp(p, button, mods);
            Settle();
        }

        /// <summary>
        /// A double click, as the platform's mouse takes one: a press and release, then a press that counts as
        /// the double click's second (ClickCount 2) and its release, at <paramref name="p"/>. Avalonia counts a
        /// second press by the clock (within 500 ms of the first); here HeadlessInputSettings counts it as the
        /// test says, so a slow press on a loaded runner can't split a double click, and the first press is a
        /// first click however soon after an earlier one it comes. Every test's double click comes here.
        /// </summary>
        internal static void DoubleClick(TopLevel top, Point p, MouseButton button = MouseButton.Left, RawInputModifiers mods = RawInputModifiers.None)
        {
            int clicks = 0;
            EventHandler<PointerPressedEventArgs> pressed = (_, e) => clicks = e.ClickCount;
            top.AddHandler(InputElement.PointerPressedEvent, pressed, RoutingStrategies.Tunnel, handledEventsToo: true);
            try
            {
                top.MouseMove(p, mods);
                top.MouseDown(p, button, mods);
                top.MouseUp(p, button, mods);
                Assert.That(clicks, Is.EqualTo(1), "the first press is a first click");
                HeadlessInputSettings.SecondPress = true;
                try
                {
                    top.MouseDown(p, button, mods);
                }
                finally
                {
                    HeadlessInputSettings.SecondPress = false;
                }
                top.MouseUp(p, button, mods);
            }
            finally
            {
                top.RemoveHandler(InputElement.PointerPressedEvent, pressed);
            }
            Assert.That(clicks, Is.EqualTo(2), $"a press counted as a double click's second (click count {clicks})");
            Settle();
        }

        internal static void Drag(TopLevel top, Point from, Point to, MouseButton button = MouseButton.Left, RawInputModifiers mods = RawInputModifiers.None, string screenshotOnTheWay = null)
        {
            top.MouseMove(from, mods);
            top.MouseDown(from, button, mods);
            for (int i = 1; i <= 4; i++)
                top.MouseMove(from + (to - from) * (i / 4.0), mods | Held(button));
            if (screenshotOnTheWay != null)
            {
                Settle();
                Studio.Screenshot(top, screenshotOnTheWay);
            }
            top.MouseUp(to, button, mods);
            Settle();
        }

        static RawInputModifiers Held(MouseButton b) => b switch
        {
            MouseButton.Left => RawInputModifiers.LeftMouseButton,
            MouseButton.Right => RawInputModifiers.RightMouseButton,
            MouseButton.Middle => RawInputModifiers.MiddleMouseButton,
            _ => RawInputModifiers.None,
        };

        /// <summary>Ctrl+Z (Command+Z on a Mac).</summary>
        static void Undo(MainWindow window)
        {
            window.KeyPressQwerty(PhysicalKey.Z, Cmd);
            Settle();
        }

        /// <summary>
        /// Adds a machine as choosing it in the machine browser does (the browser's own command, at a song position; UX43): the machine is
        /// selected. With a screenshot name, the browser is shot open on the search for it first.
        /// </summary>
        internal static BuzzGUI.Interfaces.IMachine AddFromBrowser(MainWindow window, MachineView view, double x, double y, string name, string screenshot = null)
        {
            var entry = view.Model.Find(name);
            Assert.That(entry, Is.Not.Null, "the browser lists " + name);
            if (screenshot != null)
            {
                view.Popup.Open(new Point(x, y), name);
                Settle();
                Studio.Screenshot(window, screenshot);
                view.Popup.Hide();
            }
            var made = view.Model.Add(entry!, (float)x, (float)y);
            if (made != null) view.Canvas.Select(new[] { made });
            Settle();
            return made!;
        }

        /// <summary>A right click on the canvas, then a path through the menu it opened, clicked with the mouse.</summary>
        internal static void Menu(MainWindow window, MachineView view, Point at, string screenshot, params string[] path)
        {
            Click(window, at, MouseButton.Right);
            var menu = view.Canvas.OpenMenu;
            Assert.That(menu, Is.Not.Null, "a right click opens a menu");
            Assert.That(menu!.IsOpen, Is.True);
            ItemsControl level = menu;
            for (int i = 0; i < path.Length; i++)
            {
                var item = level.Items.OfType<MenuItem>().FirstOrDefault(x => x.Header as string == path[i]);
                Assert.That(item, Is.Not.Null, $"the menu has {path[i]} (it has {string.Join(", ", level.Items.OfType<MenuItem>().Select(x => x.Header))})");
                ClickItem(item!);
                if (i < path.Length - 1)
                {
                    Assert.That(item!.IsSubMenuOpen, Is.True, $"{path[i]} opens its submenu");
                    if (i == path.Length - 2 && screenshot != null)
                        Studio.Screenshot(TopLevel.GetTopLevel(item)!, screenshot);
                }
                level = item!;
            }
            Assert.That(menu.IsOpen, Is.False, "the menu closes once an item is chosen");
        }

        internal static void ClickItem(MenuItem item)
        {
            var top = TopLevel.GetTopLevel(item)!;
            top.UpdateLayout();
            Assert.That(item.IsEffectivelyVisible && item.Bounds.Width > 0, Is.True, $"{item.Header} is showing");
            var centre = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), top)!.Value;
            // A long submenu (the gear's Generators) scrolls, with a scroll button over its last row: if something else is
            // over the item's centre, scroll the item up a few rows first so the click lands on it.
            bool OnItem(Point p) => top.InputHitTest(p) is Visual v && (v == item || v.GetVisualAncestors().Contains(item));
            var scroller = item.FindAncestorOfType<ScrollViewer>();
            for (int tries = 0; !OnItem(centre) && scroller != null && tries < 4; tries++)
            {
                scroller.Offset = new Vector(scroller.Offset.X, scroller.Offset.Y + 3 * item.Bounds.Height);
                Settle();
                top.UpdateLayout();
                centre = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), top)!.Value;
            }
            Click(top, centre);
        }

        [AvaloniaTest]
        public void AChainFromAnEmptySongWithTheMouseAloneAndEachStepUndoes()
        {
            var (window, view) = OpenEmpty();
            try
            {
                Studio.Screenshot(window, "machines-1-empty");
                var master = Machine("Master");
                Near(view.Canvas.BoxOf(master).Center, view.Canvas.Map.PointAt(master.Position.Item1, master.Position.Item2), "Master's box is at its position");

                // Add Neo Poly from the gear menu: as in WPF, a generator in a song with no effects is wired to Master.
                AddFromBrowser(window, view, -0.5, -0.4, "Neo Poly", "machines-2-gear-menu");
                var poly = MachineOf("Neo Poly");
                Assert.That(poly, Is.Not.Null, "Neo Poly was added: " + Graph());
                Assert.That(poly!.Position.Item1, Is.EqualTo(-0.5).Within(0.01));
                Assert.That(poly.Position.Item2, Is.EqualTo(-0.4).Within(0.01));
                Assert.That(Graph(), Is.EqualTo("Master; Poly; Poly→Master"));
                Assert.That(view.Canvas.Selection, Is.EquivalentTo(new[] { poly }), "the new machine is selected");

                // Add Neo Verb.
                AddFromBrowser(window, view, 0.3, -0.4, "Neo Verb");
                var verb = MachineOf("Neo Verb");
                Assert.That(verb, Is.Not.Null, "Neo Verb was added");
                Assert.That(Graph(), Is.EqualTo("Master; Poly; Verb; Poly→Master"));
                Studio.Screenshot(window, "machines-3-added");

                // Shift-drag from Poly to Verb, and from Verb to Master, connects them.
                Drag(window, view.PointOf(poly, window), view.PointOf(verb!, window), mods: RawInputModifiers.Shift, screenshotOnTheWay: "machines-4-connecting");
                Assert.That(Graph(), Is.EqualTo("Master; Poly; Verb; Poly→Master; Poly→Verb"));
                Drag(window, view.PointOf(verb!, window), view.PointOf(master, window), mods: RawInputModifiers.Shift);
                Assert.That(Graph(), Is.EqualTo("Master; Poly; Verb; Poly→Master; Poly→Verb; Verb→Master"));

                // The amp control's disconnect button takes the direct wire away.
                Click(window, view.ArrowOf(Wire("Poly", "Master")!, window), MouseButton.Right);
                Assert.That(view.Amp.IsVisible, Is.True, "a right click on an arrow opens the amp control");
                Click(window, AmpPart(view, window, "disconnect"));
                Assert.That(view.Amp.IsVisible, Is.False);
                Assert.That(Graph(), Is.EqualTo("Master; Poly; Verb; Poly→Verb; Verb→Master"));
                Studio.Screenshot(window, "machines-5-chain");

                // Move Verb down and right.
                var verbBefore = verb!.Position;
                var verbPoint = view.PointOf(verb, window);
                Drag(window, verbPoint, verbPoint + new Vector(60, 120));
                var moved = view.Canvas.Map.PositionDelta(new Vector(60, 120) / view.Canvas.Zoom);
                Assert.That(verb.Position.Item1, Is.EqualTo(verbBefore.Item1 + moved.X).Within(0.001));
                Assert.That(verb.Position.Item2, Is.EqualTo(verbBefore.Item2 + moved.Y).Within(0.001));
                Assert.That(Graph(), Is.EqualTo("Master; Poly; Verb; Poly→Verb; Verb→Master"), "a move keeps the wires");

                // Amp and pan on Verb→Master: press the arrow and drag down (the amp knob turns), then the pan knob up.
                var out1 = Wire("Verb", "Master")!;
                Assert.That((out1.Amp, out1.Pan, out1.HasPan), Is.EqualTo((0x4000, 0x4000, true)));
                var arrow = view.ArrowOf(out1, window);
                Drag(window, arrow, arrow + new Vector(0, 20));
                Assert.That(view.Amp.IsVisible, Is.True, "the amp control stays while the pointer is on it");
                Assert.That(view.Amp.VolumeText, Is.EqualTo("−12.2 dB"));
                var pan = AmpPart(view, window, "pan");
                Drag(window, pan, pan + new Vector(0, -30));
                Assert.That(view.Amp.PanText, Is.EqualTo("R 44%"));
                Studio.Screenshot(window, "machines-6-amp-control");
                window.MouseMove(arrow + new Vector(300, 200));     // leaving it makes the change one undo step
                Settle();
                Assert.That(view.Amp.IsVisible, Is.False);
                var out2 = Wire("Verb", "Master")!;
                Assert.That(out2.Amp, Is.EqualTo(4025), "-12.2 dB: 20 px down of the knob's 128");
                Assert.That(out2.Pan, Is.EqualTo(0x4000 + 7209), "30 px up, less the 8 px the centre holds");

                // Mute Poly with its LED; solo it from its menu.
                var polyBox = view.Canvas.BoxOf(poly);
                Click(window, view.FromCanvas(MachineGeometry.Led(polyBox).Center, window));
                Assert.That(poly.IsMuted, Is.True, "the LED mutes");
                Menu(window, view, view.PointOf(poly, window), null, "Solo");
                Assert.That(poly.IsSoloed, Is.True, "Solo from the machine's menu");
                Studio.Screenshot(window, "machines-7-muted-soloed");

                // Rename Verb from its menu (IMachineUiHost.AskName → the studio's dialog).
                Dialogs.TextResponder = (title, current) => current == "Verb" ? "Hall" : null;
                Menu(window, view, view.PointOf(verb, window), null, "Rename…");
                Assert.That(Graph(), Is.EqualTo("Hall; Master; Poly; Hall→Master; Poly→Hall"));

                // Delete Verb with the Delete key: as in WPF, its source is wired on to its destination.
                Click(window, view.PointOf(verb, window) + Aside);
                Assert.That(view.Canvas.Selection, Is.EquivalentTo(new[] { verb }));
                window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
                Settle();
                Assert.That(Graph(), Is.EqualTo("Master; Poly; Poly→Master"));
                Studio.Screenshot(window, "machines-8-deleted");

                // Undo each step (Ctrl+Z), checking the graph each time.
                Undo(window);
                Assert.That(Graph(), Is.EqualTo("Hall; Master; Poly; Hall→Master; Poly→Hall"), "undo delete");
                var hallOut = Wire("Hall", "Master")!;
                Assert.That((hallOut.Amp, hallOut.Pan), Is.EqualTo((out2.Amp, out2.Pan)), "the deleted wire comes back as it was");
                Undo(window);
                Assert.That(Graph(), Is.EqualTo("Master; Poly; Verb; Poly→Verb; Verb→Master"), "undo rename");
                Undo(window);
                Assert.That(Machine("Poly")!.IsSoloed, Is.False, "undo solo");
                Undo(window);
                Assert.That(Machine("Poly")!.IsMuted, Is.False, "undo mute");
                Undo(window);
                var back = Wire("Verb", "Master")!;
                Assert.That((back.Amp, back.Pan), Is.EqualTo((0x4000, 0x4000)), "undo amp and pan");
                Undo(window);
                Assert.That(Machine("Verb")!.Position, Is.EqualTo(verbBefore), "undo move");
                Undo(window);
                Assert.That(Graph(), Is.EqualTo("Master; Poly; Verb; Poly→Master; Poly→Verb; Verb→Master"), "undo disconnect");
                Undo(window);
                Assert.That(Graph(), Is.EqualTo("Master; Poly; Verb; Poly→Master; Poly→Verb"), "undo connect");
                Undo(window);
                Assert.That(Graph(), Is.EqualTo("Master; Poly; Verb; Poly→Master"), "undo connect");
                Undo(window);
                Assert.That(Graph(), Is.EqualTo("Master; Poly; Poly→Master"), "undo add");
                Undo(window);
                Assert.That(Graph(), Is.EqualTo("Master"), "undo add");
                Studio.Screenshot(window, "machines-9-undone");
            }
            finally
            {
                Close(window);
            }
        }

        /// <summary>A part of the open amp control, in the window's pixels.</summary>
        internal static Point AmpPart(MachineView view, TopLevel window, string part)
        {
            var amp = view.Amp;
            var local = part switch
            {
                "amp" => new Point(17, 17),
                "pan" => new Point(17, 45),
                "insert" => new Point(24, amp.Height - 24),
                _ => new Point(62, amp.Height - 24),
            };
            return amp.TranslatePoint(local, window)!.Value;
        }

        /// <summary>Off a machine's centre (where tests last pressed), so a click there isn't taken for a double click.</summary>
        static readonly Vector Aside = new Vector(14, 9);

        static void Near(Point actual, Point expected, string what) =>
            Assert.That(System.Math.Abs(actual.X - expected.X) <= 1 && System.Math.Abs(actual.Y - expected.Y) <= 1, Is.True, $"{what}: {actual} for {expected}");

        static IMachine Add(string gear, float x, float y) =>
            MachineEdits.Create(Core, Core.Instruments.First(i => i.MachineDLL.Name == gear && i.Name.Length == 0), x, y);

        [AvaloniaTest]
        public void NewMachinesGoWhereThereIsRoom()
        {
            // Gallery mac-510: a new machine on top of the Master.
            var (window, view) = OpenEmpty();
            try
            {
                var song = Core.SongCore;
                var master = Machine("Master");
                bool Apart(IMachine a, IMachine b) =>
                    System.Math.Abs(a.Position.Item1 - b.Position.Item1) >= BuzzGUI.Common.MachinePlacement.MinDx - 1e-4 ||
                    System.Math.Abs(a.Position.Item2 - b.Position.Item2) >= BuzzGUI.Common.MachinePlacement.MinDy - 1e-4;
                var poly = Core.Instruments.First(i => i.MachineDLL?.Name == "Neo Poly");
                var eq = Core.Instruments.First(i => i.MachineDLL?.Name == "Neo EQ");

                // The menu's New at the Master's own spot (as the gallery's harness did): beside it.
                var a = MachineEdits.Create(Core, poly, master.Position.Item1, master.Position.Item2);
                var b = MachineEdits.Create(Core, eq, master.Position.Item1, master.Position.Item2);
                Assert.That(Apart(a, master) && Apart(b, master) && Apart(a, b), Is.True,
                    $"Master {master.Position}, {a.Name} {a.Position}, {b.Name} {b.Position}");
                Settle();
                Assert.That(view.Canvas.BoxOf(a).Intersects(view.Canvas.BoxOf(master)), Is.False, "the boxes don't overlap on the canvas");
                Assert.That(view.Canvas.BoxOf(b).Intersects(view.Canvas.BoxOf(master)), Is.False);
                Assert.That(view.Canvas.BoxOf(b).Intersects(view.Canvas.BoxOf(a)), Is.False);

                // The agent's machine_add places in columns: forty effects, none on another or the Master.
                for (int i = 0; i < 40; i++)
                {
                    var (x, y) = ReBuzz.Agent.SongModel.NewPosition(Core, generator: false);
                    song.CreateMachine("Neo EQ", null, $"EQ {i}", null, null, null, -1, x, y);
                }
                var all = song.Machines.ToList();
                var clashes = all.SelectMany((m, i) => all.Skip(i + 1).Where(n => !Apart(m, n)).Select(n => $"{m.Name}/{n.Name}")).ToList();
                Assert.That(clashes, Is.Empty);
                Studio.Screenshot(window, "machines-new-in-free-space");
            }
            finally
            {
                Close(window);
            }
        }

        /// <summary>The main window of this size on the demo song, the machine view showing.</summary>
        static (MainWindow Window, MachineView View) OpenDemo(double width, double height)
        {
            Dialogs.Responder = (m, c, b) => UserAnswer.No;
            SongFiles.New().Wait();
            ReBuzz.Gallery.GallerySong.Build(Core);
            var window = new MainWindow(Studio.Host) { Width = width, Height = height };
            window.Show();
            window.ShowView("Machines");
            Settle();
            window.UpdateLayout();
            Settle();
            return (window, window.Tabs.Items.Cast<TabItem>().Select(t => t.Content).OfType<MachineView>().First());
        }

        /// <summary>UX22 (A-016): every box of the demo song is whole in the view, a margin clear of its edges, and none is on another.</summary>
        static void AssertAllBoxesShown(MachineView view, string what)
        {
            var canvas = view.Canvas;
            var size = canvas.Bounds.Size;
            Assert.That(size.Width, Is.GreaterThan(300), what + ": the canvas has a size");
            var machines = Core.SongCore.Machines.ToList();
            Assert.That(machines.Count, Is.GreaterThanOrEqualTo(11), what + ": the demo song's machines");
            var inside = new Rect(0, 0, size.Width, size.Height).Deflate(MachineCanvas.FitMargin - 1);
            foreach (var m in machines)
            {
                var box = canvas.BoxOf(m);
                var shown = new Rect(canvas.ToView(box.TopLeft), canvas.ToView(box.BottomRight));
                Assert.That(inside.Contains(shown.TopLeft) && inside.Contains(shown.BottomRight), Is.True,
                    $"{what}: {m.Name} at {shown} is inside the {size.Width}×{size.Height} view");
            }
            foreach (var a in machines)
                foreach (var b in machines)
                    if (a != b && string.CompareOrdinal(a.Name, b.Name) < 0)
                        Assert.That(canvas.BoxOf(a).Intersects(canvas.BoxOf(b)), Is.False, $"{what}: {a.Name} and {b.Name} don't overlap");
        }

        [AvaloniaTest]
        public void TheDemoSongFitsTheViewAt1440x900AndAt1024x768WithNoBoxOnAnother()
        {
            foreach (var (w, h) in new[] { (1440.0, 900.0), (1024.0, 768.0) })
            {
                var (window, view) = OpenDemo(w, h);
                try
                {
                    AssertAllBoxesShown(view, $"{w}×{h}");
                    Assert.That(view.Canvas.ZoomLevel, Is.LessThanOrEqualTo(0), "fitting never zooms in");
                    Studio.Screenshot(window, $"machines-ux22-fit-{w}x{h}");

                    // A resize shows the whole song again (until the person zooms or scrolls).
                    window.Width = w + 160;
                    window.Height = h - 60;
                    Settle();
                    window.UpdateLayout();
                    Settle();
                    AssertAllBoxesShown(view, $"{w}×{h} resized");
                }
                finally
                {
                    Close(window);
                }
            }
        }

        /// <summary>The points of a box that a hull must not hold when the machine is not in the group: its corners, edge middles and centre.</summary>
        static IEnumerable<Point> Samples(Rect r) => new[]
        {
            r.TopLeft, r.TopRight, r.BottomLeft, r.BottomRight, r.Center,
            new Point(r.Center.X, r.Y), new Point(r.Center.X, r.Bottom), new Point(r.X, r.Center.Y), new Point(r.Right, r.Center.Y),
        };

        [AvaloniaTest]
        public void AnOpenGroupIsAHullAroundItsMembersOnlyAndItsFillIsTheAccentAtAboutAnEighth()
        {
            foreach (var (w, h) in new[] { (1440.0, 900.0), (1024.0, 768.0) })
            {
                var (window, view) = OpenDemo(w, h);
                try
                {
                    var canvas = view.Canvas;
                    // Bass and Delay sit on a diagonal with Drive and Lead in the corners of their bounding box (A-015).
                    var members = new[] { Machine("Bass"), Machine("Delay") };
                    var group = MachineEdits.NewGroup(Core, members);
                    Assert.That(group, Is.Not.Null);
                    canvas.Redraw();
                    Settle();
                    var hull = canvas.HullOf(group);
                    Assert.That(hull.Count, Is.GreaterThanOrEqualTo(3));
                    var others = Core.SongCore.Machines.Where(m => !members.Contains(m)).ToList();
                    var box = canvas.FrameOf(group)!.Value;
                    Assert.That(others.Any(m => box.Intersects(canvas.BoxOf(m))), Is.True, "the bounding box of the two would hold others, as it did");
                    foreach (var m in members)
                        foreach (var p in Samples(canvas.BoxOf(m)))
                            Assert.That(canvas.HullContains(group, p), Is.True, $"{w}×{h}: the hull holds {m.Name} at {p}");
                    foreach (var m in others)
                        foreach (var p in Samples(canvas.BoxOf(m)))
                            Assert.That(canvas.HullContains(group, p), Is.False, $"{w}×{h}: the hull holds {m.Name} at {p}, and it is not a member");

                    // The tab sits on the hull's top edge and takes the pointer; the body of the hull doesn't.
                    var tab = canvas.TabOf(group)!.Value;
                    Assert.That(canvas.GroupAt(tab.Center), Is.SameAs(group));
                    Assert.That(canvas.HullContains(group, tab.Center) || tab.Y <= box.Y + 0.5, Is.True);

                    // A hull is drawn at the accent's 11 % in both themes (A-104): not the 35 % of a block selection.
                    foreach (var dark in new[] { true, false })
                    {
                        ReBuzz.Studio.Shell.Design.StudioTheme.Kind = dark ? ReBuzz.Studio.Shell.Design.AppearanceTheme.Dark : ReBuzz.Studio.Shell.Design.AppearanceTheme.Light;
                        ReBuzz.Studio.Shell.Design.StudioTheme.Refresh();
                        Settle();
                        var fill = (Avalonia.Media.SolidColorBrush)MachineCanvas.GroupFillBrush;
                        Assert.That(fill.Color.A / 255.0, Is.InRange(0.10, 0.12), "the accent at 10 to 12 %");
                        var accent = ReBuzz.Studio.Shell.Design.StudioTokens.Accent;
                        Assert.That((fill.Color.R, fill.Color.G, fill.Color.B), Is.EqualTo((accent.R, accent.G, accent.B)), "in the accent's colour");
                    }
                    Studio.Screenshot(window, $"machines-ux22-group-{w}x{h}");
                }
                finally
                {
                    ReBuzz.Studio.Shell.Design.StudioTheme.Kind = ReBuzz.Studio.Shell.Design.AppearanceTheme.Dark;
                    ReBuzz.Studio.Shell.Design.StudioTheme.Refresh();
                    Close(window);
                }
            }
        }

        [AvaloniaTest]
        public void LongNamesWrapToTwoLinesAt11PointAndEndInAnEllipsisInsteadOfShrinking()
        {
            var box = new Rect(100, 100, CanvasMap.BoxWidth, CanvasMap.BoxHeight);
            var brush = Avalonia.Media.Brushes.White;
            Assert.That(MachineCanvas.NameSize, Is.EqualTo(11), "the name is 11 pt");
            var one = MachineCanvas.LayoutName("Drums", box, armable: false, hasMode: false, hasCaption: false, brush);
            Assert.That(one.Lines, Is.EqualTo(2), "there is room for two lines");
            double line = one.Text.Height;
            Assert.That(line, Is.InRange(10, 16), "one line of 11 pt");
            foreach (var (name, armable, mode) in new[]
            {
                ("Learn Phase Distortion Machine Extra", false, false), ("Learn Phase Distortion Machine Extra", true, false),
                ("Learn Phase Distortion Machine Extra", true, true), ("Supercalifragilisticexpialidocious", true, true),
                ("Neo Poly Synth Voice Number Twelve", false, true),
            })
            {
                var layout = MachineCanvas.LayoutName(name, box, armable, mode, false, brush);
                Assert.That(layout.Text.Height, Is.LessThanOrEqualTo(layout.Room.Height + 0.5), $"{name}: inside the box's room, not shrunk past it");
                Assert.That(layout.Text.Width, Is.LessThanOrEqualTo(layout.Room.Width + 0.5), $"{name}: no wider than the room");
                Assert.That(layout.Text.Height, Is.LessThanOrEqualTo(2 * line + 1), $"{name}: at most two lines");
                Assert.That(box.Contains(layout.Origin) && box.Contains(layout.Origin + new Vector(layout.Text.Width, layout.Text.Height)), Is.True, $"{name}: drawn in its box");
                Assert.That(layout.Room.X, Is.GreaterThanOrEqualTo(box.X + (armable ? 18 : 4)), $"{name}: clear of the arm dot");
            }
            Assert.That(MachineCanvas.LayoutName("Learn Phase Distortion Machine Extra", box, false, false, false, brush).Text.Height, Is.GreaterThan(1.6 * line), "a long name takes two lines");
            Assert.That(MachineCanvas.LayoutName("Muted", box, false, false, true, brush).Lines, Is.EqualTo(1), "above a caption there is room for one line");
        }

        [AvaloniaTest]
        public void TheTrackCardsArmKeepsTheRecordColourWithASelectionOutlineAndItsMeterIsNotATrackWithoutAThumb()
        {
            var (window, view) = OpenDemo(1280, 800);
            try
            {
                MachineTracksPreference.On = true;
                var lead = Machine("Lead");
                view.Canvas.Pin(TrackTarget.Entry(lead));
                Settle();
                var card = view.Card;
                Assert.That(card.IsVisible, Is.True);
                Assert.That(card.ArmButton.IsEnabled, Is.True, "a generator can be armed");
                Assert.That(card.ArmButton.Background, Is.Not.SameAs(StudioTokens.RecordBrush), "not armed: the plain button");
                Assert.That(card.ArmButton.BorderThickness.Left, Is.EqualTo(1));

                Core.SessionLayout.SetMachineArmed(lead, true);
                card.Refresh();
                Settle();
                Assert.That(card.ArmButton.Background, Is.SameAs(StudioTokens.RecordBrush), "armed: the record colour, not the selection's blue fill");
                Assert.That(card.ArmButton.BorderBrush, Is.SameAs(StudioTokens.AccentBrush), "with the selection's outline");
                Assert.That(card.ArmButton.BorderThickness.Left, Is.EqualTo(2));
                Assert.That(card.ArmButton.Foreground, Is.SameAs(StudioTokens.White));

                // Silent: the meter says so in words (it read "−∞ dB" beside a track with no thumb), and it has an outline of its own.
                Assert.That(card.Meter.Height, Is.EqualTo(8));
                Assert.That(card.Meter.Level, Is.EqualTo(0));
                var db = card.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "silent");
                Assert.That(db.IsVisible, Is.True);
                Studio.Screenshot(window, "machines-ux22-track-card");
            }
            finally
            {
                Core.SessionLayout.SetMachineArmed(Machine("Lead"), false);
                MachineTracksPreference.On = false;
                Close(window);
            }
        }

        [AvaloniaTest]
        public void NoBoxIsPastTheEdgeOfTheCanvasAndAZoomedViewIsKeptOnAResize()
        {
            var (window, view) = OpenEmpty();
            try
            {
                var canvas = view.Canvas;
                // A position at the far end of the song's area: the box is whole and inside the extent.
                Core.SongCore.CreateMachine("Neo Poly", null, "Far", null, null, null, -1, 2f, 2f);
                Core.SongCore.CreateMachine("Neo Verb", null, "Near", null, null, null, -1, -2f, -2f);
                Settle();
                foreach (var m in Core.SongCore.Machines)
                {
                    var box = canvas.BoxOf(m);
                    Assert.That(box.X >= 0 && box.Y >= 0 && box.Right <= canvas.Map.Width && box.Bottom <= canvas.Map.Height, Is.True, $"{m.Name} {box} is on the canvas {canvas.Map.Width}×{canvas.Map.Height}");
                }

                // The person's own zoom is kept when the window changes size; a middle double click shows the song again.
                canvas.SetZoom(3);
                window.Width = 1100;
                Settle();
                window.UpdateLayout();
                Settle();
                Assert.That(canvas.ZoomLevel, Is.EqualTo(3), "a resize keeps the person's zoom");
                // Boxes far out (two corners of the song's area) can't all be shown in a view: the fit zooms out as far as it goes.
                canvas.FitToView();
                Assert.That(canvas.ZoomLevel, Is.EqualTo(-MachineCanvas.ZoomLevels), "the fit zooms out at most to the slider's end");
                MachineEdits.Delete(Core, new[] { Machine("Far"), Machine("Near") });
                Settle();
                Assert.That(canvas.ZoomLevel, Is.EqualTo(0), "with them gone the view shows the song at zoom 0 again");
                var inside = new Rect(canvas.Bounds.Size).Deflate(MachineCanvas.FitMargin - 1);
                foreach (var m in Core.SongCore.Machines)
                {
                    var box = canvas.BoxOf(m);
                    Assert.That(inside.Contains(canvas.ToView(box.TopLeft)) && inside.Contains(canvas.ToView(box.BottomRight)), Is.True, $"{m.Name} is shown after the fit");
                }
            }
            finally
            {
                Close(window);
            }
        }

        [AvaloniaTest]
        public void ADoubleClickOpensTheGuiAndTheMenuOpensTheParameters()
        {
            var (window, view) = OpenEmpty();
            try
            {
                var poly = Add("Neo Poly", -0.5f, 0);
                var verb = Add("Neo Verb", 0.5f, 0);
                Settle();
                DoubleClick(window, view.PointOf(poly, window));
                // Until S1 gives Neo Poly its editor here, its GUI is its parameter window (StudioMachineUiHost).
                var gui = StudioMachineUiHost.GuiWindowOf(poly) ?? StudioMachineUiHost.ParameterWindowOf(poly);
                Assert.That(gui?.IsVisible, Is.True, "a double click opens the machine's GUI");
                Assert.That(Core.MIDIFocusMachine, Is.EqualTo(poly), "a click gives a generator MIDI focus");

                Menu(window, view, view.PointOf(verb, window), null, "Parameters…");
                Assert.That(StudioMachineUiHost.ParameterWindowOf(verb)?.IsVisible, Is.True, "Parameters... opens the parameter window");

                // Bypass, from the effect's menu.
                Menu(window, view, view.PointOf(verb, window), null, "Bypass");
                Assert.That(verb.IsBypassed, Is.True);
                Settle();
                Studio.Screenshot(window, "machines-10-bypassed");
                Core.UiHost.ReleaseMachine(poly);
                Core.UiHost.ReleaseMachine(verb);
            }
            finally
            {
                Close(window);
            }
        }

        [AvaloniaTest]
        public void AnOpenedSongIsLaidOutAtItsStoredPositions()
        {
            var (window, view) = OpenEmpty();
            string dir = TestTemp.Path("rebuzz-studio-machines-" + System.Environment.ProcessId);
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "layout.nbl");
            try
            {
                // A song made by the engine alone, saved and opened again.
                var stored = new (string Gear, float X, float Y)[] { ("Neo Poly", -0.9f, -0.8f), ("Neo FM6", -0.9f, 0.7f), ("Neo Drive", 0.25f, -0.5f), ("Neo Verb", 0.8f, 0.6f) };
                foreach (var m in stored)
                    Core.SongCore.CreateMachine(m.Gear, null, null, null, null, null, -1, m.X, m.Y);
                var byGear = stored.ToDictionary(m => m.Gear);
                Core.SongCore.ConnectMachines(MachineOf("Neo Poly"), MachineOf("Neo Drive"), new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                Core.SongCore.ConnectMachines(MachineOf("Neo Drive"), Machine("Master"), new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                Core.SongCore.ConnectMachines(MachineOf("Neo FM6"), MachineOf("Neo Verb"), new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                Core.SongCore.ConnectMachines(MachineOf("Neo Verb"), Machine("Master"), new[] { 0 }, new[] { 0 }, 0x4000, 0x4000);
                SongFiles.Picker = save => path;
                Assert.That(SongFiles.SaveAs().Result, Is.True);
                SongFiles.New().Wait();
                Assert.That(Graph(), Is.EqualTo("Master"));
                Assert.That(SongFiles.Open(path).Result, Is.True);
                Settle();
                Assert.That(Graph(), Is.EqualTo("Drive; FM6; Master; Poly; Verb; Drive→Master; FM6→Verb; Poly→Drive; Verb→Master"));

                // The view shows the whole song (UX22), laid out as MachineCanvas does: the canvas is twice the view (at least
                // MinViewWidth by MinViewHeight), a position -1..1 spans that view, and the box's centre is where the map puts it.
                var map = view.Canvas.Map;
                foreach (var m in Core.SongCore.Machines)
                {
                    var (x, y) = byGear.TryGetValue(m.DLL.Name, out var s) ? (s.X, s.Y) : (0f, 0f);
                    Assert.That(m.Position, Is.EqualTo(System.Tuple.Create(x, y)), $"{m.Name} kept its position");
                    var expected = view.Canvas.ToView(map.PointAt(x, y));
                    Near(view.Canvas.ToView(view.Canvas.BoxOf(m).Center), expected, m.Name);
                    Assert.That(new Rect(view.Canvas.Bounds.Size).Contains(expected), Is.True, $"{m.Name} is in the view at {expected}");
                    // And it is there to click.
                    Click(window, view.Canvas.TranslatePoint(expected, window)!.Value);
                    Assert.That(view.Canvas.Selection, Is.EquivalentTo(new[] { m }), $"a click at {m.Name}'s stored position selects it");
                }
                Studio.Screenshot(window, "machines-11-opened-song");
            }
            finally
            {
                SongFiles.Picker = null;
                Close(window);
            }
        }

        [AvaloniaTest]
        public void ZoomAndScroll()
        {
            var (window, view) = OpenEmpty();
            try
            {
                var poly = Add("Neo Poly", 0.6f, 0.5f);
                Settle();
                var canvas = view.Canvas;
                var start = canvas.Offset;
                Assert.That(canvas.ZoomLevel, Is.EqualTo(0));

                // Ctrl + wheel zooms around the pointer: the machine under it stays under it.
                var at = view.PointOf(poly, window);
                window.MouseWheel(at, new Vector(0, 1), Cmd);
                Settle();
                Assert.That(canvas.ZoomLevel, Is.EqualTo(1));
                Assert.That(view.ZoomSlider.Value, Is.EqualTo(1), "the slider follows");
                Near(view.PointOf(poly, window), at, "the machine under the pointer");
                for (int i = 0; i < 7; i++)
                {
                    // Scroll offsets are whole pixels (as WPF's sv_ScrollChanged makes them): each step may move it by one.
                    var before = view.PointOf(poly, window);
                    window.MouseWheel(before, new Vector(0, 1), Cmd);
                    Settle();
                    Near(view.PointOf(poly, window), before, $"the machine under the pointer at level {canvas.ZoomLevel}");
                }
                Assert.That(canvas.ZoomLevel, Is.EqualTo(8));
                Assert.That(canvas.Zoom, Is.EqualTo(2.0));
                at = view.PointOf(poly, window);
                Assert.That(canvas.BoxOf(poly).Width * canvas.Zoom, Is.EqualTo(200), "boxes scale too");
                Studio.Screenshot(window, "machines-13-zoomed-in");

                // The wheel scrolls; a middle drag and a Shift drag on empty space pan.
                var o = canvas.Offset;
                window.MouseWheel(at, new Vector(0, -1));
                Settle();
                Assert.That(canvas.Offset, Is.EqualTo(o + new Vector(0, 50)));
                // A spot with no machine under it (the canvas is laid out at least 1200×700, so the corner may hold one).
                var emptyAt = new[] { new Point(60, 60), new Point(canvas.Bounds.Width - 90, 60), new Point(60, canvas.Bounds.Height - 90), new Point(canvas.Bounds.Width - 90, canvas.Bounds.Height - 90) }
                    .First(v => new[] { v, v + new Vector(30, 20), v + new Vector(-30, -20) }.All(q => canvas.MachineAt(canvas.ToLogical(q)) == null && canvas.WireAt(canvas.ToLogical(q)) == null));
                var empty = view.Canvas.TranslatePoint(emptyAt, window)!.Value;
                o = canvas.Offset;
                Drag(window, empty, empty + new Vector(30, 20), MouseButton.Middle);
                Assert.That(canvas.Offset, Is.EqualTo(o - new Vector(30, 20)));
                o = canvas.Offset;
                Drag(window, empty + new Vector(30, 20), empty, mods: RawInputModifiers.Shift);
                Assert.That(canvas.Offset, Is.EqualTo(o + new Vector(30, 20)));

                // The slider zooms out; a middle double click goes back to zoom 0, centred.
                view.ZoomSlider.Value = -8;
                Settle();
                Assert.That(canvas.ZoomLevel, Is.EqualTo(-8));
                Studio.Screenshot(window, "machines-14-zoomed-out");
                DoubleClick(window, empty, MouseButton.Middle);
                Assert.That(canvas.ZoomLevel, Is.EqualTo(0));
                Assert.That(canvas.Offset, Is.EqualTo(start));
            }
            finally
            {
                Close(window);
            }
        }

        [AvaloniaTest]
        public void AnEffectDroppedOnAWireGoesIntoItAndSelectionWorksAsInBuzz()
        {
            var (window, view) = OpenEmpty();
            try
            {
                var poly = Add("Neo Poly", -0.6f, 0);
                var verb = Add("Neo Verb", 0, -0.6f);
                Settle();
                Assert.That(Graph(), Is.EqualTo("Master; Poly; Verb; Poly→Master"));

                // Drag the unwired effect onto the middle of Poly→Master (MachineControl: within 15 px).
                var middle = view.PointOf(-0.3, 0, window);
                Drag(window, view.PointOf(verb, window), middle);
                Assert.That(Graph(), Is.EqualTo("Master; Poly; Verb; Poly→Verb; Verb→Master"));
                Assert.That(verb.Position.Item1, Is.EqualTo(-0.3).Within(0.01));
                Studio.Screenshot(window, "machines-15-dropped-into-wire");
                Undo(window);
                Assert.That(Graph(), Is.EqualTo("Master; Poly; Verb; Poly→Master"), "one undo step");
                Assert.That(verb.Position, Is.EqualTo(System.Tuple.Create(0f, -0.6f)));

                // A rubber band selects what it touches; dragging one selected machine moves them all, in one undo step.
                var master = Machine("Master");
                var corner = view.PointOf(-0.7, -0.7, window);
                Drag(window, corner, view.PointOf(0.1, 0.1, window), screenshotOnTheWay: "machines-16-rubber-band");
                Assert.That(view.Canvas.Selection, Is.EquivalentTo(new[] { poly, verb, master }));
                var polyAt = poly.Position;
                var verbAt = verb.Position;
                var masterAt = master.Position;
                Drag(window, view.PointOf(poly, window), view.PointOf(poly, window) + new Vector(0, 100));
                Assert.That(poly.Position.Item2, Is.GreaterThan(polyAt.Item2));
                Assert.That(verb.Position.Item2 - verbAt.Item2, Is.EqualTo(poly.Position.Item2 - polyAt.Item2).Within(1e-5));
                Assert.That(master.Position.Item2 - masterAt.Item2, Is.EqualTo(poly.Position.Item2 - polyAt.Item2).Within(1e-5));
                Undo(window);
                Assert.That((poly.Position, verb.Position, master.Position), Is.EqualTo((polyAt, verbAt, masterAt)));

                // Ctrl+A, Shift+Ctrl+A (Command on a Mac; ux-overhaul.md §4: ⌘D duplicates now), Esc; a click on empty space clears.
                window.KeyPressQwerty(PhysicalKey.A, Cmd);
                Assert.That(view.Canvas.Selection.Count, Is.EqualTo(3));
                window.KeyPressQwerty(PhysicalKey.A, Cmd | RawInputModifiers.Shift);
                Assert.That(view.Canvas.Selection, Is.Empty);
                window.KeyPressQwerty(PhysicalKey.A, Cmd);
                window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                Assert.That(view.Canvas.Selection, Is.Empty, "Esc deselects too");
                // (Off the centre: a press where the last one was, this soon, would be a double click.)
                Click(window, view.PointOf(poly, window) + Aside);
                Click(window, view.PointOf(verb, window) + Aside, mods: Cmd);
                Assert.That(view.Canvas.Selection, Is.EquivalentTo(new[] { poly, verb }), "Ctrl-click (Command-click) adds");
                Click(window, corner);
                Assert.That(view.Canvas.Selection, Is.Empty);

                // Delete from the menu deletes the selection; one undo brings both back.
                window.KeyPressQwerty(PhysicalKey.A, Cmd);
                Menu(window, view, view.PointOf(poly, window), null, "Delete");
                Assert.That(Graph(), Is.EqualTo("Master"), "Master stays");
                Undo(window);
                Assert.That(Graph(), Is.EqualTo("Master; Poly; Verb; Poly→Master"));
            }
            finally
            {
                Close(window);
            }
        }
    }
}
