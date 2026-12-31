// Fork (docs/specs/ux-overhaul.md, the parameter panel): what tests need to reach a parameter in a machine's floating Device window.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using ReBuzz.Core;
using ReBuzz.Studio.Platform;
using ReBuzz.Studio.Views.Device;
using static ReBuzz.Studio.Tests.AudioHygieneTests;
using Mode = ReBuzz.Studio.Views.Device.DeviceView.DeviceMode;

namespace ReBuzz.Studio.Tests
{
    internal static class DeviceTestKit
    {
        /// <summary>The Device page inside a machine's floating window.</summary>
        public static DevicePage PageOf(Window window) => (DevicePage)StudioMachineUiHost.ContentOf(window)!;

        public static DeviceParam Param(DeviceView view, string name) =>
            view.Layout.All.FirstOrDefault(p => p.FullName == name) ?? view.Layout.All.First(p => p.Name == name);

        /// <summary>A parameter's cell in Knobs mode, scrolled into view and laid out.</summary>
        public static DeviceCell Cell(Window window, DeviceView view, DeviceParam p)
        {
            view.SetMode(DeviceView.DeviceMode.Knobs, remember: false);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var cell = view.Cards.Cell(p) ?? throw new InvalidOperationException(p.FullName + " is not a card");
            cell.BringIntoView();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            return cell;
        }

        /// <summary>The knob (or the choice) of a parameter's cell.</summary>
        public static DeviceKnob Knob(Window window, DeviceView view, string name) => (DeviceKnob)Cell(window, view, Param(view, name)).Face;

        public static Point Centre(Window window, Avalonia.Controls.Control c) =>
            c.TranslatePoint(new Point(c.Bounds.Width / 2, Math.Min(c.Bounds.Height / 2, DeviceKnob.Diameter / 2)), window)!.Value;
    }

    /// <summary>The cards of the Device panel (UX39): the order of the sections, titles with no counter, one grid of knob cells, one value baseline, cards at the band's height.</summary>
    public class DeviceCardsUx39Tests
    {
        static ReBuzzCore Core => Studio.Host.Core;

        static MachineCore Add(string gear, string name)
        {
            Core.SongCore.CreateMachine(gear, null, name, null, null, null, -1, 0.3f, 0.3f);
            var machine = Core.SongCore.MachinesList.FirstOrDefault(m => m.Name == name);
            Assert.That(machine, Is.Not.Null, $"{gear} loads");
            return machine!;
        }

        static void Remove(MachineCore machine)
        {
            Core.UiHost.ReleaseMachine(machine);
            Core.SongCore.DeleteMachines(new[] { machine });
            Dispatcher.UIThread.RunJobs();
        }

        static (Window Window, DeviceView View) Stage(MachineCore machine, bool floating, double width, double height)
        {
            var page = new DevicePage(machine, floating);
            page.SetEditor(false, remember: false);
            page.Parameters.SetMode(Mode.Knobs, remember: false);
            var window = new Window { Width = width, Height = height, Content = page };
            window.Show();
            MachineViewTests.Settle();
            Settle(window);
            return (window, page.Parameters);
        }

        static void Settle(Window w)
        {
            for (int i = 0; i < 3; i++)
            {
                Pump();
                w.UpdateLayout();
            }
        }

        static Point At(Avalonia.Controls.Control c, Avalonia.Controls.Control inside) => c.TranslatePoint(new Point(0, 0), inside)!.Value;

        [AvaloniaTest]
        public void FloatingCardsFillColumnByColumnInTheOrderOfTheSections()
        {
            var m = Add("Dye Essence", "UX39 Order");
            var (window, view) = Stage(m, floating: true, width: 1440, height: 900);
            try
            {
                var sections = view.Layout.Sections.Where(s => !s.IsTable).ToList();
                foreach (double width in new[] { 1440.0, 1000.0, 640.0, 1440.0 })
                {
                    window.Width = width;
                    Settle(window);
                    var host = (CardFlow)view.Cards.Scroller.Content!;
                    var shown = view.Cards.Shown;
                    string where = $"width {width}";
                    // the cards in reading order are the sections' parts in the sections' order
                    var order = shown.Select(s => sections.IndexOf(s.Card.Section)).ToList();
                    Assert.That(order, Is.EqualTo(order.OrderBy(i => i).ToList()), where + ": sections in order");
                    Assert.That(order.Distinct().Count(), Is.EqualTo(sections.Count(s => shown.Any(c => c.Card.Section == s))), where);
                    // down the first column, then down the next: the child indexes of the columns, joined, count up
                    var flat = host.Columns.SelectMany(c => c).Where(i => i < shown.Count).ToList();
                    Assert.That(flat, Is.EqualTo(Enumerable.Range(0, shown.Count).ToList()), where + ": column by column");
                    // and each column is a stack: its cards share an x and run down without overlap
                    foreach (var column in host.Columns)
                    {
                        var cards = column.Where(i => i < shown.Count).Select(i => shown[i].Control).ToList();
                        for (int i = 1; i < cards.Count; i++)
                        {
                            Assert.That(Math.Round(At(cards[i], host).X), Is.EqualTo(Math.Round(At(cards[0], host).X)), where + ": one x per column");
                            Assert.That(At(cards[i], host).Y, Is.GreaterThanOrEqualTo(At(cards[i - 1], host).Y + cards[i - 1].Bounds.Height - 0.5), where + ": no overlap");
                        }
                    }
                    for (int c = 1; c < host.Columns.Count; c++)
                        Assert.That(At(shown[host.Columns[c].First(i => i < shown.Count)].Control, host).X, Is.GreaterThan(At(shown[host.Columns[c - 1].First(i => i < shown.Count)].Control, host).X), where + ": columns left to right");
                }
            }
            finally { window.Close(); Remove(m); }
        }

        [Test]
        public void CutsBalanceTheColumnsAndPreferTheBreaksBetweenSections()
        {
            var heights = new double[] { 100, 100, 100, 100, 100, 100 };
            var cuts = CardFlow.Cuts(heights, _ => true, 3, out double tallest);
            Assert.That(cuts, Is.EqualTo(new[] { 2, 4 }));
            Assert.That(tallest, Is.EqualTo(200));
            cuts = CardFlow.Cuts(heights, i => i == 3, 2, out tallest);
            Assert.That(cuts, Is.EqualTo(new[] { 3 }), "only between the sections");
            Assert.That(tallest, Is.EqualTo(300));
            cuts = CardFlow.Cuts(new double[] { 50 }, _ => true, 3, out tallest);
            Assert.That(tallest, Is.EqualTo(50));
            Assert.That(cuts.All(c => c >= 1), "the first column is not empty");
        }

        [AvaloniaTest]
        public void FirstCardTitleIsTheSectionAndSplitCardsNumberTheirParts()
        {
            Assert.That(DeviceCard.TitleOf("Osc A", 0, 4), Is.EqualTo("Osc A"));
            Assert.That(DeviceCard.TitleOf("Osc A", 1, 4), Is.EqualTo("Osc A (2/4)"));
            Assert.That(DeviceCard.TitleOf("Osc A", 3, 4), Is.EqualTo("Osc A (4/4)"));
            var m = Add("Dye Essence", "UX39 Titles");
            try
            {
                var layout = DeviceLayout.Build(m);
                var cards = layout.Cards("");
                Assert.That(cards.Any(c => c.Count > 1), "Dye Essence has sections that split");
                foreach (var c in cards)
                {
                    Assert.That(c.Title, Is.EqualTo(c.Index == 0 ? c.Section.Name : $"{c.Section.Name} ({c.Index + 1}/{c.Count})"));
                }
            }
            finally { Remove(m); }
            m = Add("Dye Essence", "UX39 Titles Docked");
            var (window, view) = Stage(m, floating: false, width: 1100, height: 280);
            try
            {
                Assert.That(view.Cards.Shown.Any(s => s.Card.Index > 0), "docked at 280 a section splits");
                foreach (var (card, _) in view.Cards.Shown)
                    Assert.That(card.Title, Is.EqualTo(card.Index == 0 ? card.Section.Name : $"{card.Section.Name} ({card.Index + 1}/{card.Count})"));
            }
            finally { window.Close(); Remove(m); }
        }

        [AvaloniaTest]
        public void EveryKnobAndChoiceSitsOnOneGridOfKnobCellsInEveryCard()
        {
            foreach (var gear in new[] { "Dye Essence", "Neo Drums", "Neo EQ", "Neo Poly" })
            {
                var m = Add(gear, "UX39 Grid " + gear);
                var (window, view) = Stage(m, floating: true, width: 1200, height: 900);
                try
                {
                    int knobs = 0;
                    foreach (var (card, control) in view.Cards.Shown)
                    {
                        double origin = control.Padding.Left + control.BorderThickness.Left;
                        foreach (var p in card.Params)
                        {
                            var cell = view.Cards.Cell(p)!;
                            double x = At(cell, control).X - origin;
                            double steps = x / DeviceCell.CellWidth;
                            Assert.That(steps, Is.EqualTo(Math.Round(steps)).Within(0.01), $"{gear} {card.Title} {p.Name}: a cell starts on the grid (x {x})");
                            Assert.That(cell.Width / DeviceCell.CellWidth, Is.EqualTo(Math.Round(cell.Width / DeviceCell.CellWidth)).Within(0.01), $"{p.Name}: a whole number of knob cells wide");
                            if (cell.Face is DeviceKnob knob)
                            {
                                knobs++;
                                Assert.That(cell.Width, Is.EqualTo(DeviceCell.CellWidth), "one knob-cell width");
                                Assert.That(At(knob, cell).X, Is.EqualTo(2).Within(0.5), $"{p.Name}: the knob is at the cell's left");
                                Assert.That(knob.Height, Is.EqualTo(DeviceKnob.FaceHeight), $"{p.Name}: a fixed two-line label box, so one value baseline");
                            }
                        }
                    }
                    Assert.That(knobs, Is.GreaterThan(4), gear);
                }
                finally { window.Close(); Remove(m); }
            }
        }

        [Test]
        public void ACardsOwnTitleIsCutFromItsLabels()
        {
            Assert.That(DeviceLayout.StripTitle("Closed hat", new List<string> { "Closed hat tune", "Closed hat decay", "Level" }), Is.EqualTo(new[] { "tune", "decay", "Level" }));
            Assert.That(DeviceLayout.StripTitle("Filter 1", new List<string> { "F1 cutoff", "F1 res", "Filter 1 drive", "Drive" }), Is.EqualTo(new[] { "cutoff", "res", "drive", "Drive" }));
            Assert.That(DeviceLayout.StripTitle("Level", new List<string> { "Level" }), Is.EqualTo(new[] { "Level" }), "a name keeps a word");
        }

        [AvaloniaTest]
        public void TheDrumKitsHatCardsDoNotRepeatTheHatInTheirLabels()
        {
            var m = Add("Neo Drums", "UX39 Hats");
            try
            {
                var layout = DeviceLayout.Build(m);
                var hat = layout.Sections.First(s => s.Name.Equals("Closed hat", StringComparison.OrdinalIgnoreCase));
                Assert.That(hat.Params.Select(p => p.Name).Any(n => n.StartsWith("Closed", StringComparison.OrdinalIgnoreCase) || n.StartsWith("hat", StringComparison.OrdinalIgnoreCase)), Is.False, "no label repeats the card");
                Assert.That(hat.Params.Select(p => p.FullName), Has.Some.EqualTo("Closed hat tune"), "the parameter keeps its name");
            }
            finally { Remove(m); }
        }

        [AvaloniaTest]
        public void DockedCardsAreAsTallAsTheBand()
        {
            var m = Add("Neo Drums", "UX39 Band");
            var (window, view) = Stage(m, floating: false, width: 1100, height: 400);
            try
            {
                double band = view.Cards.Scroller.Viewport.Height;
                Assert.That(view.Cards.Shown, Is.Not.Empty);
                foreach (var (card, control) in view.Cards.Shown)
                    Assert.That(control.Bounds.Height + control.Margin.Top + control.Margin.Bottom, Is.EqualTo(band).Within(1), card.Title + " fills the band");
            }
            finally { window.Close(); Remove(m); }
        }
    }
}
