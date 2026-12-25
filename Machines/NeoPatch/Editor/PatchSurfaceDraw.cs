#nullable disable
// Neo Patch NP2: drawing the inner canvas (docs/specs/neo-patch.md §4.5), on the kit's canvas. The look is the main canvas's: the design tokens' surfaces,
// a box with a band in the identity colour of its group (the machine boxes' band), the type scale (11 / 13 / 15), the 8 pt grid for the box's
// rows; wires in the colour of the signal they carry; a per-voice node drawn as a stack of two cards behind it.

using System;
using System.Collections.Generic;
using System.Linq;
using NeoBuzz.Editor;

namespace NeoBuzz.Patch
{
    internal sealed partial class PatchSurface
    {
        /// <summary>The refusal banner stays this long (ms).</summary>
        public const long RefusalMs = 8000;

        public void Draw(INeoCanvas cv, NeoRect r)
        {
            w = r.Width > 0 ? r.Width : Width;
            h = r.Height > 0 ? r.Height : Height;
            DrawCanvas(cv);
            PanelPass(cv);
            DrawMacros(cv);
            DrawToolbar(cv);
            DrawCallout(cv);
            DrawTooltip(cv);
            Menu?.Draw(cv, w, h, accent);
        }

        // ------------------------------------------------------------------ canvas

        void DrawCanvas(INeoCanvas cv)
        {
            var c = CanvasRect;
            cv.Rect(c, Tokens.SurfaceBase, NeoStroke.None);
            cv.PushClip(c);
            // The grid: a line every 32 world units, stronger every 128.
            if (Zoom >= 0.4)
            {
                double step = 32 * Zoom;
                double ox = c.X + ((PanX % step) + step) % step, oy = c.Y + ((PanY % step) + step) % step;
                var grid = new NeoStroke(Tokens.GridLine, 1);
                for (double x = ox; x < c.Right; x += step) cv.Line(x, c.Y, x, c.Bottom, grid);
                for (double y = oy; y < c.Bottom; y += step) cv.Line(c.X, y, c.Right, y, grid);
            }
            var g = model.Graph;
            var refusal = ActiveRefusal();
            var loopWires = refusal == null ? new HashSet<WireKey>() : new HashSet<WireKey>(refusal.Wires);
            var loopNodes = refusal == null ? new HashSet<int>() : new HashSet<int>(refusal.Nodes);

            foreach (var wire in g.Wires) DrawWire(cv, wire, loopWires.Contains(WireKey.Of(wire)));
            foreach (var n in g.Nodes) DrawNode(cv, n, loopNodes.Contains(n.Id));
            DrawPendingWire(cv, refusal);

            if (drag == Drag.Marquee && moved)
            {
                var box = new NeoRect(Math.Min(downX, pointerX), Math.Min(downY, pointerY), Math.Abs(pointerX - downX), Math.Abs(pointerY - downY));
                cv.Rect(box, accent.WithAlpha(0x20), new NeoStroke(accent, 1));
            }
            if (g.Nodes.Count == 0) DrawEmpty(cv);
            DrawBanner(cv, refusal);
            cv.PopClip();
            cv.Line(c.X, c.Bottom, c.Right, c.Bottom, new NeoStroke(Palette.PanelEdge, 1));
        }

        Refusal ActiveRefusal()
        {
            var rf = model.LastRefusal;
            if (rf == null || rf.At == dismissedRefusalAt) return null;
            return clock() - rf.At <= RefusalMs ? rf : null;
        }

        void DrawEmpty(INeoCanvas cv)
        {
            var c = CanvasRect;
            double cx = c.X + c.Width / 2, cy = c.Y + c.Height / 2;
            cv.Text("An empty patch", cx, cy - 74, Tokens.FontHeading, Palette.Text, true, NeoAlign.Center);
            string[] steps =
            {
                "1  Add Keys: it brings in the notes you play.",
                "2  Add an Osc and wire Keys' Pitch to it: that is the sound.",
                "3  Add an Out and wire the Osc into it: that is what you hear.",
            };
            for (int i = 0; i < steps.Length; i++) cv.Text(steps[i], cx, cy - 40 + i * 18, Tokens.FontBody - 1, Palette.DimText, align: NeoAlign.Center);
            cv.Text("Or right-click anywhere to add a node.", cx, cy + 14 + 30 + 12, Tokens.FontBody - 1, Palette.DimText, align: NeoAlign.Center);
            var s = StarterRect;
            panelItems.Add(new PItem { Kind = PK.Button, Rect = s, Id = "starter" });
            cv.Rect(s, accent.WithAlpha(0x40), new NeoStroke(accent, 1), 6);
            cv.Text("Add a basic voice", s.X + s.Width / 2, s.Y + 7, Tokens.FontBody, Palette.Text, true, NeoAlign.Center);
        }

        long dismissedRefusalAt = -1, dismissedNoticeAt = -1;
        int bannerSource;
        NeoRect bannerClose;

        /// <summary>The banner's ✕ (empty while no banner with a close button is up), for tests and clicks.</summary>
        public NeoRect BannerClose => bannerClose;

        /// <summary>
        /// UX37 (B-058): the loop refusal in two short sentences ("That wire would make a loop (Osc 2 → VCA 4 → Osc 2). Add a Feedback node to loop."); the model's own
        /// message (a patch that must also be read in the agent API and the log) keeps its longer words.
        /// </summary>
        public static string ShortBanner(string message)
        {
            const string head = "That wire would make a loop (";
            if (message == null || !message.StartsWith(head, StringComparison.Ordinal)) return message;
            int end = message.IndexOf(")", head.Length, StringComparison.Ordinal);
            if (end < 0) return message;
            return head + message.Substring(head.Length, end - head.Length).Replace(" to ", " → ") + "). Add a Feedback node to loop.";
        }

        void DrawBanner(INeoCanvas cv, Refusal refusal)
        {
            string text = null;
            NeoColor col = Tokens.Error;
            bannerClose = default;
            bannerSource = 0;
            if (drag == Drag.Wire && !string.IsNullOrEmpty(HoverVerdict)) text = ShortBanner(HoverVerdict);
            else if (refusal != null) { text = ShortBanner(refusal.Message); bannerSource = 1; }
            else if (model.Notice != null && model.NoticeAt != dismissedNoticeAt && clock() - model.NoticeAt < 5000) { text = model.Notice; col = Tokens.Warning; bannerSource = 2; }
            if (text == null) return;
            var c = CanvasRect;
            double wi = Math.Min(c.Width - 32, 620);
            bool closable = bannerSource != 0;
            // At most two lines (B-058), with room at the right for the ✕.
            var lines = Wrap(cv, text, 12, wi - (closable ? 58 : 28)).Take(2).ToList();
            double hh = 16 + lines.Count * 16;
            var box = new NeoRect(c.X + (c.Width - wi) / 2, c.Y + 12, wi, hh);
            cv.Rect(box, Tokens.SurfacePanel, new NeoStroke(col, 1.5), 8);
            cv.Rect(new NeoRect(box.X + 10, box.Y + 8, 3, hh - 16), col, NeoStroke.None, 1.5);
            for (int i = 0; i < lines.Count; i++) cv.Text(lines[i], box.X + 22, box.Y + 8 + i * 16, 12, Palette.Text);
            if (closable)
            {
                bannerClose = new NeoRect(box.Right - 30, box.Y + 6, 24, 24);
                bool hot = pointerX >= 0 && bannerClose.Contains(pointerX, pointerY);
                if (hot) cv.Rect(bannerClose, Tokens.SurfaceControl, NeoStroke.None, 4);
                var st = new NeoStroke(hot ? Palette.Text : Palette.DimText, 1.6);
                double cx = bannerClose.X + 12, cy = bannerClose.Y + 12;
                cv.Line(cx - 4, cy - 4, cx + 4, cy + 4, st);
                cv.Line(cx - 4, cy + 4, cx + 4, cy - 4, st);
            }
        }

        void DrawNode(INeoCanvas cv, Node n, bool inLoop)
        {
            var r = NodeRect(n);
            var c = CanvasRect;
            if (r.Right < c.X - 8 || r.X > c.Right + 8 || r.Bottom < c.Y - 8 || r.Y > c.Bottom + 8) return;
            var info = n.Info;
            var col = GroupColour(info.Group);
            bool selected = model.Selection.Contains(n.Id), heard = model.IsHeard(n.Id), global = model.IsGlobal(n.Id);
            double z = Zoom;
            byte alpha = heard ? (byte)0xFF : (byte)0x70;
            // A node that runs for each voice is a stack of cards: two edges show behind it. UX37 (B-055): every card is opaque (a node that is not heard is dimmed by a veil, not by
            // a see-through body), so a wire passing behind a node never shows through it.
            if (!global)
            {
                for (int k = 2; k >= 1; k--)
                {
                    var card = new NeoRect(r.X + 3.5 * k * z, r.Y + 3.5 * k * z, r.Width, r.Height);
                    cv.Rect(card, Tokens.SurfacePanel, new NeoStroke(Tokens.SurfaceBorder.WithAlpha(alpha), 1), 6 * z);
                    if (!heard) cv.Rect(card, Tokens.SurfaceBase.WithAlpha(0x60), NeoStroke.None, 6 * z);
                }
            }
            // UX37 (B-059): the selected node's outline is in the machine's accent, not the app's blue.
            var stroke = inLoop ? new NeoStroke(Tokens.Error, 2.5) : selected ? new NeoStroke(accent, 2) : new NeoStroke(Tokens.SurfaceBorder, 1);
            cv.Rect(r, Tokens.SurfacePanel, stroke, 6 * z);
            if (!heard) cv.Rect(r, Tokens.SurfaceBase.WithAlpha(0x40), NeoStroke.None, 6 * z);
            // The identity band, as on the machine boxes.
            cv.Rect(new NeoRect(r.X + 1, r.Y + 1, r.Width - 2, Math.Max(2, 3 * z)), col.WithAlpha(alpha), NeoStroke.None, 2);
            double titleSize = Math.Max(8, Tokens.FontBody * z);
            if (z >= 0.6)
                cv.Text(info.Name, r.X + 10 * z, r.Y + 6 * z, titleSize, Palette.Text.WithAlpha(alpha), true, maxWidth: r.Width - 40 * z);
            // UX37 (B-055): at a small zoom the caption keeps the node's number ("Osc #3"), so the six Oscs of a 20-node patch can be told apart.
            else cv.Text(Caption(n), r.X + 6 * z, r.Y + 5 * z, Math.Max(7, 12 * z * 1.4), Palette.Text.WithAlpha(alpha), true, maxWidth: r.Width - 8 * z);
            if (z >= 0.6) cv.Text("#" + n.Id, r.Right - 8 * z, r.Y + 8 * z, Math.Max(8, 10 * z), Palette.DimText.WithAlpha(alpha), align: NeoAlign.Right);

            double labelSize = Math.Max(8, Tokens.FontCaption * z);
            for (int p = 0; p < info.Ins.Length; p++)
            {
                var pos = PortPos(n, p, false);
                DrawPort(cv, n, p, false, pos);
                if (z >= 0.6) cv.Text(info.Ins[p].Name, pos.X + 10 * z, pos.Y - labelSize * 0.62, labelSize, Palette.DimText.WithAlpha(alpha), maxWidth: (NodeW / 2 - 14) * z);
            }
            for (int p = 0; p < info.Outs.Length; p++)
            {
                var pos = PortPos(n, p, true);
                DrawPort(cv, n, p, true, pos);
                if (z >= 0.6) cv.Text(info.Outs[p].Name, pos.X - 10 * z, pos.Y - labelSize * 0.62, labelSize, Palette.DimText.WithAlpha(alpha), align: NeoAlign.Right, maxWidth: (NodeW / 2 - 14) * z);
            }
            if (z >= 0.35)
            {
                // The summary line stays at a small zoom (B-055), in the smallest size that reads.
                string sum = Summary(n);
                if (sum.Length > 0) cv.Text(sum, r.X + (z >= 0.6 ? 10 : 6) * z, r.Bottom - (FooterH - 5) * z, Math.Max(z >= 0.6 ? 8 : 7, 10.5 * z), Palette.DimText.WithAlpha(alpha), maxWidth: r.Width - (z >= 0.6 ? 18 : 10) * z);
            }
            if (!heard && z >= 0.6) cv.Text("not heard", r.Right - 8 * z, r.Bottom - (FooterH - 5) * z, Math.Max(8, 10 * z), Tokens.Warning, align: NeoAlign.Right);
        }

        /// <summary>A node's caption at a small zoom: its name and its number, which is distinct for every node ("Osc #3").</summary>
        public static string Caption(Node n) => n.Info.Name + " #" + n.Id;

        /// <summary>
        /// UX37 (B-055): a shape for each kind of signal, so the kinds do not rest on colour alone: Audio a circle, Control a diamond, Gate a square, Pitch a triangle.
        /// </summary>
        static void PortShape(INeoCanvas cv, PortType type, NeoPoint c, double r, NeoFill fill, NeoStroke stroke)
        {
            switch (type)
            {
                case PortType.Audio:
                    cv.Ellipse(c, r, r, fill, stroke);
                    break;
                case PortType.Control:
                    cv.Path(new NeoPath().MoveTo(c.X, c.Y - r * 1.3).LineTo(c.X + r * 1.3, c.Y).LineTo(c.X, c.Y + r * 1.3).LineTo(c.X - r * 1.3, c.Y).Close(), fill, stroke);
                    break;
                case PortType.Gate:
                    cv.Rect(new NeoRect(c.X - r * 0.95, c.Y - r * 0.95, r * 1.9, r * 1.9), fill, stroke, Math.Max(0.5, r * 0.15));
                    break;
                default:
                    cv.Path(new NeoPath().MoveTo(c.X, c.Y - r * 1.3).LineTo(c.X + r * 1.2, c.Y + r * 0.95).LineTo(c.X - r * 1.2, c.Y + r * 0.95).Close(), fill, stroke);
                    break;
            }
        }

        /// <summary>The line at the foot of a node: its first controls in their units.</summary>
        public static string Summary(Node n)
        {
            var info = n.Info;
            if (info.Controls.Length == 0) return "";
            var parts = new List<string>();
            for (int i = 0; i < Math.Min(2, info.Controls.Length); i++) parts.Add(PatchValueText.Format(info.Controls[i], n.Controls[i]));
            if (n.Kind == NodeKind.Envelope) parts[1] = "R " + PatchValueText.Format(info.Controls[NodeInfo.EnvR], n.Controls[NodeInfo.EnvR]);
            if (n.Kind == NodeKind.Out) parts[1] = "pan " + PatchValueText.Format(info.Controls[1], n.Controls[1]);
            if (n.Kind == NodeKind.Mixer) return "4 gains";
            return string.Join("  ·  ", parts);
        }

        void DrawPort(INeoCanvas cv, Node n, int port, bool output, NeoPoint pos)
        {
            var info = output ? n.Info.Outs[port] : n.Info.Ins[port];
            var col = PortColour(info.Type);
            double r = PortR * Math.Max(0.85, Zoom);
            bool wired = model.Graph.Wires.Any(wi => output ? wi.FromNode == n.Id && wi.FromPort == port : wi.ToNode == n.Id && wi.ToPort == port);
            bool hot = HoverPort is PortHit hp && hp.Node == n && hp.Port == port && hp.Output == output;
            bool target = drag == Drag.Wire && dragFrom.Output != output && HoverPort is PortHit h2 && h2.Node == n && h2.Port == port && h2.Output == output;
            if (target) col = string.IsNullOrEmpty(HoverVerdict) ? Tokens.Play : Tokens.Error;
            if (hot) r *= 1.35;
            PortShape(cv, info.Type, pos, r, wired || hot ? (NeoFill)col : (NeoFill)Tokens.SurfaceBase, new NeoStroke(col, 1.5));
        }

        void DrawWire(INeoCanvas cv, Wire wire, bool inLoop)
        {
            var pts = WireCurve(wire);
            if (pts.Length == 0) return;
            var from = model.Graph.Find(wire.FromNode);
            var type = from.Info.Outs[wire.FromPort].Type;
            var key = WireKey.Of(wire);
            bool selected = model.SelectedWire is WireKey sw && sw.Equals(key);
            bool hot = HoverWire is WireKey hw && hw.Equals(key);
            var col = inLoop ? Tokens.Error : PortColour(type);
            double width = (selected ? 3.2 : hot ? 2.8 : 1.8) * Math.Max(0.8, Math.Min(1.3, Zoom));
            byte alpha = selected || hot || inLoop ? (byte)0xFF : (byte)0xB0;
            cv.Path(NeoPath.Polyline(pts), NeoFill.None, new NeoStroke(col.WithAlpha(alpha), width));
            var mid = pts[pts.Length / 2];
            if (Math.Abs(wire.Amount - 1f) > 0.001f && Zoom >= 0.6)
            {
                string t = "×" + wire.Amount.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                double tw = cv.MeasureText(t, 10) + 8;
                cv.Rect(new NeoRect(mid.X - tw / 2, mid.Y - 8, tw, 16), Tokens.SurfaceBase, new NeoStroke(col, 1), 8);
                cv.Text(t, mid.X, mid.Y - 6, 10, Palette.Text, false, NeoAlign.Center);
            }
            else if (Learn && Zoom >= 0.5)
            {
                // The Learn overlay: each wire says what it carries.
                string t = type.ToString();
                double tw = cv.MeasureText(t, 10) + 10;
                cv.Rect(new NeoRect(mid.X - tw / 2, mid.Y - 8, tw, 16), Tokens.SurfaceBase, new NeoStroke(col, 1), 8);
                cv.Text(t, mid.X, mid.Y - 6, 10, col, true, NeoAlign.Center);
            }
        }

        void DrawPendingWire(INeoCanvas cv, Refusal refusal)
        {
            if (drag != Drag.Wire) return;
            var from = dragFrom;
            var a = PortPos(from.Node, from.Port, from.Output);
            var b = new NeoPoint(pointerX, pointerY);
            if (HoverPort is PortHit t && t.Output != from.Output) b = PortPos(t.Node, t.Port, t.Output);
            var pts = from.Output ? WireCurve(a, b) : WireCurve(b, a);
            var type = (from.Output ? from.Node.Info.Outs[from.Port] : from.Node.Info.Ins[from.Port]).Type;
            var col = !string.IsNullOrEmpty(HoverVerdict) ? Tokens.Error : PortColour(type);
            cv.Path(NeoPath.Polyline(pts), NeoFill.None, new NeoStroke(col, 2.5));
        }

        // ------------------------------------------------------------------ the Learn overlay

        void DrawCallout(INeoCanvas cv)
        {
            if (Menu != null || drag != Drag.None || pointerX < 0) return;
            var g = model.Graph;
            string head = null, body1 = null, body2 = null;
            NeoColor col = Palette.Text;
            if (HoverWire is WireKey wk && Learn)
            {
                var from = g.Find(wk.FromNode);
                var to = g.Find(wk.ToNode);
                if (from == null || to == null) return;
                var type = from.Info.Outs[wk.FromPort].Type;
                var wire = g.Wires.FirstOrDefault(q => WireKey.Of(q).Equals(wk));
                head = from.Info.Name + " " + from.Id + " · " + from.Info.Outs[wk.FromPort].Name + "  →  " + to.Info.Name + " " + to.Id + " · " + to.Info.Ins[wk.ToPort].Name;
                body1 = NodeHelp.TypeWords(type);
                body2 = "Carries: " + NodeHelp.For(from.Kind).Outs[wk.FromPort] + "  Into: " + NodeHelp.For(to.Kind).Ins[wk.ToPort]
                    + (model.IsGlobal(from.Id) ? "  Runs once." : "  Runs for each voice.") + (Math.Abs(wire.Amount - 1f) > 0.001f ? "  Amount ×" + wire.Amount.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "." : "");
                col = PortColour(type);
            }
            else if (HoverPort is PortHit ph && Learn)
            {
                var pi = ph.Output ? ph.Node.Info.Outs[ph.Port] : ph.Node.Info.Ins[ph.Port];
                head = ph.Node.Info.Name + " " + ph.Node.Id + " · " + pi.Name + (ph.Output ? " (output)" : " (input)");
                body1 = NodeHelp.TypeWords(pi.Type);
                body2 = (ph.Output ? NodeHelp.For(ph.Node.Kind).Outs[ph.Port] : NodeHelp.For(ph.Node.Kind).Ins[ph.Port]);
                col = PortColour(pi.Type);
            }
            else if (HoverNode != null && Learn)
            {
                head = HoverNode.Info.Name + " " + HoverNode.Id;
                body1 = NodeHelp.For(HoverNode.Kind).Summary;
                col = GroupColour(HoverNode.Info.Group);
            }
            if (head == null) return;
            double wi = 360;
            var lines = new List<(string, NeoColor, bool)> { (head, col, true) };
            foreach (string l in Wrap(cv, body1, 11, wi - 20)) lines.Add((l, Palette.Text, false));
            if (body2 != null) foreach (string l in Wrap(cv, body2, 11, wi - 20)) lines.Add((l, Palette.DimText, false));
            double hh = 14 + lines.Count * 15;
            double bx = Math.Min(pointerX + 16, w - wi - 8), by = pointerY + 18;
            if (by + hh > CanvasRect.Bottom) by = pointerY - hh - 12;
            cv.Rect(new NeoRect(bx, by, wi, hh), Tokens.SurfacePanel, new NeoStroke(col, 1.2), 8);
            for (int i = 0; i < lines.Count; i++) cv.Text(lines[i].Item1, bx + 10, by + 8 + i * 15, lines[i].Item3 ? 12 : 11, lines[i].Item2, lines[i].Item3, maxWidth: wi - 20);
        }

        /// <summary>UX37: the tooltip beside the pointer (see <see cref="Tooltip"/>), above it when it would run off the foot.</summary>
        void DrawTooltip(INeoCanvas cv)
        {
            string tip = Tooltip;
            if (string.IsNullOrEmpty(tip) || (HoverNode != null && Learn) || (HoverWire != null && Learn)) return;
            double wi = 260;
            var lines = Wrap(cv, tip, 11, wi - 16).ToList();
            double wmax = lines.Count == 0 ? 40 : lines.Max(l => cv.MeasureText(l, 11)) + 16;
            double hh = 10 + lines.Count * 15;
            double bx = Math.Clamp(pointerX + 12, 4, Math.Max(4, w - wmax - 4)), by = pointerY + 20;
            if (by + hh > h - 4) by = pointerY - hh - 10;
            cv.Rect(new NeoRect(bx, by, wmax, hh), Tokens.SurfacePanel, new NeoStroke(Tokens.SurfaceBorder, 1), 6);
            for (int i = 0; i < lines.Count; i++) cv.Text(lines[i], bx + 8, by + 6 + i * 15, 11, Palette.Text);
        }

        // ------------------------------------------------------------------ toolbar and macro strip

        void DrawToolbar(INeoCanvas cv)
        {
            var t = ToolbarRect;
            cv.Rect(t, Palette.Panel, NeoStroke.None);
            cv.Line(t.X, t.Bottom, t.Right, t.Bottom, new NeoStroke(Palette.PanelEdge, 1));
            var nr = NameRect;
            string name = string.IsNullOrEmpty(model.Graph.Name) ? "Untitled patch" : model.Graph.Name;
            cv.Text(name, nr.X + 4, nr.Y + 3, Tokens.FontTitle, accent, true, maxWidth: nr.Width - 8);
            foreach (var b in Buttons())
            {
                // One face for every button: only Explain, a switch, changes it while it is on.
                bool on = b.Id == "learn" && Learn;
                bool hot = hoverButton == b.Id;
                cv.Rect(b.Rect, on ? accent.WithAlpha(0x50) : hot ? Tokens.SurfaceBorder : Tokens.SurfaceControl, new NeoStroke(on ? accent : Tokens.SurfaceBorder, 1), 4);
                cv.Text(b.Label, b.Rect.X + b.Rect.Width / 2, b.Rect.Y + 4, 12, Palette.Text, on, NeoAlign.Center);
                if (b.Id == "zoomout") cv.Text(Math.Round(Zoom * 100) + "%", b.Rect.Right + 22, b.Rect.Y + 5, 11, Palette.DimText, align: NeoAlign.Center);
            }
            // The port types.
            double x = 616;
            foreach (PortType pt in new[] { PortType.Audio, PortType.Control, PortType.Gate, PortType.Pitch })
            {
                PortShape(cv, pt, new NeoPoint(x, 18), 4.5, PortColour(pt), NeoStroke.None);
                cv.Text(pt.ToString(), x + 10, 11, 11, Palette.DimText);
                x += 18 + cv.MeasureText(pt.ToString(), 11) + 10;
            }
            // The CPU readout, active voices and the node count, at the right.
            float cpu = model.Engine.CpuPercent;
            var cc = cpu >= 90 ? Tokens.MeterOver : cpu >= 60 ? Tokens.MeterHot : Tokens.MeterNormal;
            string cpuText = "CPU " + (cpu < 10 ? cpu.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) : Math.Round(cpu).ToString(System.Globalization.CultureInfo.InvariantCulture)) + "%";
            cv.Text(cpuText, t.Right - 12, 10, 12, cc, true, NeoAlign.Right);
            double cw = cv.MeasureText(cpuText, 12, true);
            string nodesText = model.Graph.Nodes.Count + "/" + NodeInfo.Cap + " nodes";
            cv.Text(nodesText, t.Right - 24 - cw, 11, 11, Palette.DimText, align: NeoAlign.Right);
            double nw = cv.MeasureText(nodesText, 11);
            string voicesText = model.Engine.Runtime.ActiveVoices + "/" + host.Voices + " voices";
            cv.Text(voicesText, t.Right - 36 - cw - nw, 11, 11, Palette.DimText, align: NeoAlign.Right);
        }

        void DrawMacros(INeoCanvas cv)
        {
            var m = MacroRect;
            cv.Rect(m, Palette.Panel, NeoStroke.None);
            cv.Line(m.X, m.Y, m.Right, m.Y, new NeoStroke(Palette.PanelEdge, 1));
            cv.Text("MACROS", 12, m.Y + 6, 10, accent, true);
            cv.Text("Clips, automation and MIDI move these; each moves the node controls mapped to it. Click one to see its mappings.", 74, m.Y + 6, 10, Palette.DimText, maxWidth: w - 90);
            var g = model.Graph;
            for (int i = 0; i < 16; i++)
            {
                var c = MacroCell(i);
                bool sel = model.SelectedMacro == i;
                int maps = g.Macros.Count(q => q.Macro == i);
                cv.Rect(c, Tokens.SurfaceBase, new NeoStroke(sel ? accent : hoverMacro == i ? Tokens.SurfaceBorder : Palette.PanelEdge, sel ? 2 : 1), 6);
                // UX37 (B-053): the number only until the macro is named (by the user or by the control it moves): the default "Macro 7" said the number twice and was cut in the narrow cells.
                if (MacroIsNamed(g, i))
                {
                    cv.Text((i + 1).ToString(), c.X + 7, c.Y + 5, 10, maps > 0 ? accent : Palette.DimText, true);
                    cv.Text(PatchEditModel.MacroName(g, i), c.X + 20, c.Y + 4, 11, maps > 0 ? Palette.Text : Palette.DimText, maps > 0, maxWidth: c.Width - 26);
                }
                else cv.Text((i + 1).ToString(), c.X + 7, c.Y + 3, 13, Palette.DimText, true);
                var bar = new NeoRect(c.X + 6, c.Y + 24, c.Width - 12, 6);
                cv.Rect(bar, Tokens.SurfaceBorder, NeoStroke.None, 3);
                float v = host.Macro(i);
                cv.Rect(new NeoRect(bar.X, bar.Y, Math.Max(2, bar.Width * v), bar.Height), maps > 0 ? accent : Tokens.ControlTrack, NeoStroke.None, 3);
                cv.Ellipse(new NeoPoint(bar.X + bar.Width * v, bar.Y + 3), 5, 5, Palette.Text, new NeoStroke(Palette.Background, 1.5));
                cv.Text(maps == 0 ? "no mapping" : maps == 1 ? "1 control" : maps + " controls", c.X + 7, c.Y + 36, 10, Palette.DimText, maxWidth: c.Width - 10);
            }
        }
    }
}
