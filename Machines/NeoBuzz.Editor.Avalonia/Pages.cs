// Fork (docs/specs/studio-mvp.md S1): pages for an editor whose controls don't fit one screen with
// the machine keyboard under them (Dye Essence, docs/specs/dye-essence.md §8), on Avalonia, ported
// from the WPF kit's Pages.cs with the same API: tabs (Core/PageStrip.cs) over the page shown; the page shown
// last comes back when the editor opens again. Each tab is named for screen readers ("Page: …").
// UX9 (BP-13): the strip is under the title and as wide as the page under it, its rule running the whole width;
// pages are top-aligned; with a height the pages are at least that tall (the window keeps its size from page to
// page where they fit, for an editor with a keyboard under them), without one (0) the window sizes to the page shown. A tab
// can carry the on/off dot of a parameter (Add with a context and the parameter): the dot switches the page
// on and off, the name opens it, and a tab that is off is dimmed (Neo Chop's modes, Neo Prism's sections).

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace NeoBuzz.Editor
{
    /// <summary>An editor's pages: named tabs over one page at a time, each page the same size.</summary>
    internal sealed class Pages : DockPanel
    {
        static readonly Dictionary<string, int> remembered = new Dictionary<string, int>();
        readonly List<string> names = new List<string>();
        readonly List<Control> pages = new List<Control>();
        readonly Grid host;
        readonly PageTabs tabs;
        readonly string key;
        readonly List<ParamBinding> ons = new List<ParamBinding>();
        int selected = -1, wanted = -1;

        /// <param name="width">A page's width.</param>
        /// <param name="height">A page's height; 0 or less: the pages are as tall as each is, and the editor sizes to the page shown.</param>
        /// <param name="key">Remembers the page shown, across editors of this key (the machine's type); null: not remembered.</param>
        public Pages(NeoColor accent, double width, double height, string key = null)
        {
            this.key = key;
            if (key != null && remembered.TryGetValue(key, out int last)) wanted = last;
            LastChildFill = true;
            tabs = new PageTabs(this, accent) { MinWidth = width, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(4, 0, 4, 4) };
            SetDock(tabs, Dock.Top);
            Children.Add(tabs);
            host = new Grid
            {
                Width = width,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                ClipToBounds = true,
            };
            if (height > 0) host.MinHeight = height;   // a minimum: a page taller than that (a tempo-time knob in it) is shown whole, not cut
            Children.Add(host);
            AutomationProperties.SetName(this, "Pages");
        }

        public IReadOnlyList<string> Names => names;

        /// <summary>The pages' size.</summary>
        public Size PageSize => new Size(host.Width, double.IsNaN(host.Height) ? Math.Max(host.MinHeight, host.Bounds.Height) : host.Height);

        public Control Page(int i) => pages[i];

        /// <summary>Whether page <paramref name="i"/> is on: a page without a dot always is.</summary>
        public bool IsOn(int i) => ons[i] == null || ons[i].Value > 0;

        /// <summary>The tabs' strip (for tests).</summary>
        internal Control Tabs => tabs;

        /// <summary>Switches page <paramref name="i"/> on or off, as its dot does; a page without a dot stays on.</summary>
        public void SetOn(int i, bool on)
        {
            if (ons[i] == null || IsOn(i) == on) return;
            tabs.Gesture.Begin();
            ons[i].Set(on ? 1 : 0);
            tabs.Gesture.End();
            tabs.InvalidateVisual();
        }

        /// <summary>Shows the first page that is on: what an editor with dots opens at, in place of the page shown last (that one may be off, and a page that is off has nothing to show).</summary>
        public void ShowFirstOn()
        {
            if (pages.Count == 0) return;
            var on = new bool[pages.Count];
            for (int i = 0; i < on.Length; i++) on[i] = IsOn(i);
            Selected = PageStrip.FirstOn(tabs.HasDots, on);
        }

        /// <summary>Raised after another page is shown.</summary>
        public event Action<int> SelectedChanged;

        /// <summary>The page shown; setting it shows that page.</summary>
        public int Selected
        {
            get => selected;
            set
            {
                if (value < 0 || value >= pages.Count || value == selected) return;
                selected = value;
                for (int i = 0; i < pages.Count; i++) pages[i].IsVisible = i == selected;
                if (key != null) remembered[key] = selected;
                tabs.InvalidateVisual();
                SelectedChanged?.Invoke(selected);
            }
        }

        /// <summary>Adds a page (shown when it is the first, or the one shown last in an editor of this key).</summary>
        public void Add(string name, Control content) => Add(name, content, null, -1);

        /// <summary>Adds a page whose tab carries the dot of <paramref name="onParameter"/> (raw 0 off, 1 on) of the editor's machine.</summary>
        public void Add(string name, Control content, EditorContext ctx, int onParameter)
        {
            names.Add(name);
            ons.Add(ctx != null && onParameter >= 0 ? ctx.Bind(onParameter, _ => tabs.InvalidateVisual()) : null);
            pages.Add(content);
            content.IsVisible = false;
            content.HorizontalAlignment = HorizontalAlignment.Left;
            content.VerticalAlignment = VerticalAlignment.Top;
            AutomationProperties.SetName(content, "Page: " + name);
            host.Children.Add(content);
            tabs.Rebuild();
            int index = pages.Count - 1;
            if (selected < 0 || wanted == index) Selected = index;
        }

        sealed class PageTabs : NeoElement
        {
            readonly Pages owner;
            readonly NeoColor accent;
            readonly AvaloniaCanvas canvas;
            PageStrip strip;
            readonly EditGesture gesture;
            int hover = -1;

            public PageTabs(Pages owner, NeoColor accent)
            {
                this.owner = owner;
                this.accent = accent;
                canvas = new AvaloniaCanvas(this);
                gesture = new EditGesture(this);
                Height = PageStrip.Height;
                Cursor = Cursors.Hand;
                ToolTip = "Pages";
                AutomationProperties.SetName(this, "Page tabs");
                Focusable = true;   // P5a: Tab reaches the tabs, Left and Right (Home, End) change the page
                strip = new PageStrip(Array.Empty<string>(), canvas);
                Rebuild();
            }

            public EditGesture Gesture => gesture;

            /// <summary>Which tabs carry a dot.</summary>
            public bool[] HasDots => owner.ons.Select(b => b != null).ToArray();

            bool[] On => Enumerable.Range(0, owner.pages.Count).Select(owner.IsOn).ToArray();

            public void Rebuild()
            {
                strip = new PageStrip(owner.names.ToArray(), canvas, HasDots);
                if (HasDots.Any(d => d)) ToolTip = "Pages: the dot switches a page on or off, the name opens it";
                InvalidateVisual();
            }

            protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
            {
                var p = e.GetPosition(this);
                int dot = strip.DotAt(p.X, p.Y);
                if (dot >= 0) owner.SetOn(dot, !owner.IsOn(dot));
                else
                {
                    int i = strip.TabAt(p.X, p.Y);
                    if (i >= 0) owner.Selected = i;
                }
                Focus();
                e.Handled = true;
            }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                base.OnKeyDown(e);
                int last = owner.pages.Count - 1, to = owner.selected;
                switch (e.Key)
                {
                    case Key.Left: to = Math.Max(0, to - 1); break;
                    case Key.Right: to = Math.Min(last, to + 1); break;
                    case Key.Home: to = 0; break;
                    case Key.End: to = last; break;
                    case Key.Space when to >= 0 && to <= last && strip.HasDot(to):
                        owner.SetOn(to, !owner.IsOn(to));
                        e.Handled = true;
                        return;
                    default: return;
                }
                owner.Selected = to;
                e.Handled = true;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                var p = e.GetPosition(this);
                int i = strip.TabAt(p.X, p.Y);
                if (i == hover) return;
                hover = i;
                InvalidateVisual();
            }

            protected override void OnMouseLeave(MouseEventArgs e)
            {
                hover = -1;
                InvalidateVisual();
            }

            protected override void OnRender(DrawingContext dc)
            {
                strip.Draw(canvas.On(dc), Bounds.Width > 0 ? Bounds.Width : MinWidth, owner.selected, hover, accent, On);
                if (owner.selected >= 0 && owner.selected < strip.Count)
                {
                    var t = strip.Tab(owner.selected);
                    DrawFocusRing(dc, new Rect(t.X, t.Y, t.Width, t.Height));
                }
            }
        }
    }
}
