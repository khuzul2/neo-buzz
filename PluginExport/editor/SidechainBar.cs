// The row under the editors of plug-ins with a sidechain input (#376). A plug-in can't see the program's tracks or choose what is sent to it, so
// the row says whether anything arrives and, when nothing does, where that is chosen in the program it runs in. When audio arrives and the
// machine still listens to its own input, one button switches it.
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NeoBuzz.Editor;
using KitTheme = NeoBuzz.Editor.Theme;

namespace NeoExport
{
    internal sealed class SidechainBar : Decorator
    {
        internal enum State { Own, OwnArriving, Missing, Waiting, Arriving }

        const double Tall = 46;
        /// <summary>A kick is silent between its hits: audio counts as arriving this long after it was last heard, in ms.</summary>
        const long Hold = 2500;

        readonly FakeMachine fake;
        readonly EditorHost host;
        readonly List<FakeParameter> switches;
        readonly TextBlock head = Line(FontWeight.SemiBold), text = Line(FontWeight.Normal);
        readonly ActionButton use;
        State? shown;

        /// <summary>The steps for the program the plug-in runs in (tests set it).</summary>
        internal static string Steps = StepsFor(System.IO.Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? ""));

        /// <summary>The plug-ins with a sidechain, or null for the others.</summary>
        public static SidechainBar For(string pluginId, FakeMachine fake, EditorHost host)
        {
            if (host == null || pluginId is not ("org.neobuzz.neo-comp" or "org.neobuzz.neo-gate" or "org.neobuzz.neo-eq" or "org.neobuzz.neo-multiband" or "org.neobuzz.neo-vocoder")) return null;
            return new SidechainBar(pluginId, fake, host);
        }

        SidechainBar(string pluginId, FakeMachine fake, EditorHost host)
        {
            this.fake = fake; this.host = host;
            // Value 1 is the sidechain in every one of them; an equalizer and a multiband compressor have one per band.
            switches = Enumerable.Range(0, fake.Count).Select(fake.P).Where(p => p.Name is "Sidechain" or "Carrier" || p.Name.EndsWith(" sidechain") || p.Name.EndsWith(" detector")).ToList();
            PerBand = switches.Count == 1 ? null : pluginId == "org.neobuzz.neo-eq" ? "set a band's Detector to Sidechain" : "set a band's Key to External";
            use = new ActionButton(pluginId == "org.neobuzz.neo-comp" ? "Duck from Sidechain" : "Use Sidechain", NeoColor.FromRgb(0x4C, 0x9A, 0xFF), 140) { Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            use.Click += Use;
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { head, text } };
            var row = new DockPanel { Margin = new Thickness(12, 4, 12, 6), LastChildFill = true };
            DockPanel.SetDock(use, Dock.Left);
            row.Children.Add(use); row.Children.Add(words);
            Child = row;
            Refresh();
        }

        static TextBlock Line(FontWeight w) => new TextBlock { FontSize = 12, FontWeight = w, FontFamily = KitTheme.FontFamily, Foreground = KitTheme.Text, TextTrimming = TextTrimming.CharacterEllipsis };

        string PerBand { get; }
        internal State Now => shown ?? State.Own;
        internal string Words => head.Text + "\n" + text.Text;

        internal static string StepsFor(string program)
        {
            bool Is(string s) => program.StartsWith(s, StringComparison.OrdinalIgnoreCase);
            if (Is("Ableton Live") || program == "Live") return "Unfold this device with the triangle in its title bar, turn on Sidechain at the left, and choose the source under Audio From.";
            if (Is("Bitwig")) return "Click the sidechain icon at the top of this device and choose the source track.";
            return "Choose the source track for this plug-in's sidechain input in your music program.";
        }

        internal void Use()
        {
            if (PerBand == null && switches.Count == 1) switches[0].SetValue(0, 1);
            Refresh();
        }

        public void Refresh()
        {
            bool on = switches.Any(p => p.Value == 1), heard = host.KeyHeard != 0 && Environment.TickCount64 - host.KeyHeard < Hold;
            var now = on ? heard ? State.Arriving : host.KeyHeard != 0 ? State.Waiting : State.Missing : heard ? State.OwnArriving : State.Own;
            if (now == shown) return;
            shown = now;
            (head.Text, text.Text) = now switch
            {
                State.Arriving => ("Sidechain audio is arriving", "Lower the threshold until you hear it work."),
                State.Waiting => ("Waiting for sidechain audio", "It arrived before and is silent now."),
                State.Missing => ("No sidechain audio yet", Steps + " Then press Play."),
                State.OwnArriving => ("Audio is arriving on the sidechain", PerBand != null ? "To use it, " + PerBand + "." : "This plug-in still listens to its own track."),
                _ => ("To listen to another track, such as a kick", Steps),
            };
            if (now == State.Arriving && switches.Count > 0 && switches[0].Name == "Carrier") text.Text = "It is the carrier the voice shapes.";
            head.Foreground = now == State.Missing ? KitTheme.Brush(Tokens.Warning) : KitTheme.Text;
            text.Foreground = KitTheme.DimText;
            ToolTip.SetTip(text, text.Text);
            use.IsVisible = now == State.OwnArriving && PerBand == null;
            AutomationProperties.SetName(this, head.Text);
        }

        /// <summary>As wide as the editor over it, never wider: long words are cut, not the window stretched.</summary>
        protected override Size MeasureOverride(Size available)
        {
            base.MeasureOverride(new Size(available.Width, Tall));
            return new Size(0, Tall);
        }
    }
}
