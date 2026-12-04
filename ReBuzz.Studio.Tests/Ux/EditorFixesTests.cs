// UX12 (issue #242, AUD1 B-001, B-002, B-003, B-005): the editors' P1 quick fixes, headless. Dye Essence's Modulation page shows its
// whole content, Neo Patch's side panel scrolls with a bar that shows, Neo Looper's state pad never says what the Play pad says,
// and no Neo Ensemble preset is named after a brand.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BuzzGUI.Common.InterfaceExtensions;
using BuzzGUI.Interfaces;
using NUnit.Framework;
using ReBuzz.Core;
using ReBuzz.Studio.Platform;

namespace ReBuzz.Studio.Tests.Ux
{
    using Control = Avalonia.Controls.Control;

    public class EditorFixesTests
    {
        static ReBuzzCore Core => Studio.Host.Core;

        const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        static object Get(object o, string name) =>
            o.GetType().GetProperty(name, Any) is { } p ? p.GetValue(o)! : o.GetType().GetField(name, Any)!.GetValue(o)!;

        static void Pump()
        {
            for (int i = 0; i < 3; i++)
            {
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            }
        }

        static MachineCore Add(string type, string name)
        {
            Core.SongCore.CreateMachine(type, null, name, null, null, null, -1, 0.2f, 0.4f);
            return Core.SongCore.MachinesList.First(m => m.Name == name);
        }

        static void Remove(MachineCore m)
        {
            Core.UiHost.CloseWindows(m);
            Core.UiHost.ReleaseMachine(m);
            Core.SongCore.DeleteMachines(new[] { m });
        }

        [AvaloniaTest]
        public void DyeEssencesModulationPagesShowTheirWholeContent()
        {
            var m = Add("Dye Essence", "Fit Dye");
            try
            {
                Core.UiHost.OpenGui(m, null);
                var window = StudioMachineUiHost.GuiWindowOf(m)!;
                Pump();
                window.UpdateLayout();
                var outer = window.GetVisualDescendants().OfType<Control>().First(c => c.GetType().Name == "Pages");
                outer.GetType().GetProperty("Selected")!.SetValue(outer, 2);      // Modulation
                Pump();
                window.UpdateLayout();
                var inner = outer.GetVisualDescendants().OfType<Control>().Where(c => c.GetType().Name == "Pages" && c.IsEffectivelyVisible).ToList();
                Assert.That(inner, Has.Count.EqualTo(2), "the envelopes' pages and the LFOs' pages");
                Assert.Multiple(() =>
                {
                    foreach (var pages in inner)
                    {
                        var size = (Size)Get(pages, "PageSize");
                        int count = ((IReadOnlyList<string>)Get(pages, "Names")).Count;
                        for (int i = 0; i < count; i++)
                        {
                            var content = (Control)pages.GetType().GetMethod("Page")!.Invoke(pages, new object[] { i })!;
                            content.Measure(Size.Infinity);
                            Assert.That(content.DesiredSize.Height, Is.LessThanOrEqualTo(size.Height + 0.5), $"page {i} of {Get(pages, "Names")} needs {content.DesiredSize.Height:0} pt of {size.Height:0}");
                            Assert.That(content.DesiredSize.Width, Is.LessThanOrEqualTo(size.Width + 0.5), $"page {i} is {content.DesiredSize.Width:0} pt wide of {size.Width:0}");
                        }
                    }
                });
                // The outer page still fits its frame with the taller inner pages.
                var frame = (Size)Get(outer, "PageSize");
                var modulation = (Control)outer.GetType().GetMethod("Page")!.Invoke(outer, new object[] { 2 })!;
                modulation.Measure(Size.Infinity);
                Assert.That(modulation.DesiredSize.Height, Is.LessThanOrEqualTo(frame.Height + 0.5), "the Modulation page fits the editor's page height");
            }
            finally { Remove(m); }
        }

        [AvaloniaTest]
        public void NeoPatchsSidePanelScrollsAndItsBarShows()
        {
            var m = Add("Neo Patch", "Fit Patch");
            try
            {
                var window = NeoPatchStudioTests.GalleryShot("sync-delay", m);     // a Delay node selected, in Sync: the longest control list
                Pump();
                var surface = Get(StudioMachineUiHost.ContentOf(window)!, "Surface");
                var thumb = Get(surface, "PanelThumb");
                double thumbW = Convert.ToDouble(Get(thumb, "Width")), thumbH = Convert.ToDouble(Get(thumb, "Height"));
                Assert.That(thumbH, Is.GreaterThan(0), "the node's controls are longer than the panel: there is a bar");
                Assert.That(thumbW, Is.GreaterThanOrEqualTo(6), "and it is wide enough to see");
                var panel = Get(surface, "PanelRect");
                double px = Convert.ToDouble(Get(panel, "X")) + 100, py = Convert.ToDouble(Get(panel, "Y")) + 100;
                var graph = window.GetVisualDescendants().OfType<Control>().First(c => c.GetType().Name == "InteractiveGraph" && Math.Abs(c.Bounds.Width - 1180) < 2);
                double before = Convert.ToDouble(Get(surface, "panelScroll"));
                window.MouseWheel(graph.TranslatePoint(new Point(px, py), window)!.Value, new Vector(0, -3));
                Pump();
                double after = Convert.ToDouble(Get(surface, "panelScroll"));
                Assert.That(after, Is.GreaterThan(before), "the wheel over the panel scrolls its list");
                Assert.That(Convert.ToDouble(Get(Get(surface, "PanelThumb"), "Y")), Is.GreaterThan(Convert.ToDouble(Get(thumb, "Y"))), "and the thumb moves");
            }
            finally { Remove(m); }
        }

        [AvaloniaTest]
        public void NeoLoopersStatePadNamesItsNextActionAndNeverRepeatsThePlayPad()
        {
            var m = Add("Neo Looper", "Fit Looper");
            try
            {
                var asm = m.ManagedMachine.GetType().Assembly;
                var editor = asm.GetTypes().First(t => t.Name == "NeoLooperEditor");
                var state = asm.GetTypes().First(t => t.Name == "LooperState");
                string play = (string)editor.GetField("PlayWord", Any)!.GetValue(null)!;
                var word = editor.GetMethod("RecordWord", Any)!;
                var words = new List<string>();
                foreach (var s in Enum.GetValues(state))
                {
                    string w = (string)word.Invoke(null, new[] { s })!;
                    words.Add(w);
                    Assert.That(w, Is.Not.EqualTo(play), $"the state pad in {s} is not the Play pad's word");
                    if (s.ToString() != "Stopped") Assert.That(w, Is.Not.Empty);   // UX34: stopped, the pad's press is Play's, so it has no word and is hidden
                }
                Assert.That(words, Is.EqualTo(new[] { "REC", "CLOSE", "OVERDUB", "END DUB", "" }), "Empty, Recording, Playing, Overdubbing, Stopped: the next action (none when stopped: the Play pad does it)");
            }
            finally { Remove(m); }
        }

        [AvaloniaTest]
        public void NoNeoEnsemblePresetIsNamedAfterABrand()
        {
            var m = Add("Neo Ensemble", "Fit Ensemble");
            try
            {
                var names = m.GetPresetNames().ToList();
                Assert.That(names, Does.Contain("Rotary — Fast"));
                Assert.That(names.Where(n => n.Contains("Leslie", StringComparison.OrdinalIgnoreCase)), Is.Empty);
            }
            finally { Remove(m); }
        }
    }
}
