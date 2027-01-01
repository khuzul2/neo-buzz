// Fork (docs/specs/ux-overhaul.md, #367): the hint line, at the bottom of the main window. It names what is under the mouse (or what Tab moved to)
// and what it does, in the words of its tooltip: there is no second set of texts. The tooltip's first line is the name, the others follow it.
// It works only on a pointer or focus event, and only when the control or its tooltip is another one: a still mouse costs nothing.

using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using ReBuzz.Studio.Shell.Design;

namespace ReBuzz.Studio.Shell
{
    internal sealed class HintLine : TextBlock
    {
        readonly Run name = new Run { FontWeight = FontWeight.SemiBold, Foreground = StudioTokens.TextPrimaryBrush };
        readonly Run what = new Run();
        string shown = "";

        public HintLine()
        {
            FontSize = StudioTokens.FontBody;
            Foreground = StudioTokens.TextSecondaryBrush;
            Margin = new Thickness(8, 3);
            VerticalAlignment = VerticalAlignment.Center;
            TextTrimming = TextTrimming.CharacterEllipsis;
            MaxLines = 1;
            Inlines = new InlineCollection { name, what };
        }

        /// <summary>The tooltip it shows now, as written; empty for none.</summary>
        public string Shown => shown;

        /// <summary>What the line reads.</summary>
        public string Line => name.Text + what.Text;

        /// <summary>Follows the mouse and the keyboard focus in a window.</summary>
        public void Watch(Window window)
        {
            // After the controls' own handlers: a canvas sets its tooltip for what is under the mouse as the mouse moves.
            window.AddHandler(PointerMovedEvent, (s, e) => Show(TipOf(e.Source)), RoutingStrategies.Bubble, handledEventsToo: true);
            window.PointerExited += (s, e) => Show(null);
            window.AddHandler(GotFocusEvent, (s, e) =>
            {
                if (e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional) Show(TipOf(e.Source));
            }, RoutingStrategies.Bubble, handledEventsToo: true);
        }

        /// <summary>The tooltip of the control an event came from, or of the nearest one around it; its spoken name when it has no tooltip.</summary>
        internal static string TipOf(object source)
        {
            for (var v = source as Visual; v != null; v = v.GetVisualParent())
            {
                if (v is not Avalonia.Controls.Control c) continue;
                if (ToolTip.GetTip(c) is string { Length: > 0 } tip) return tip;
                if (c.Focusable && AutomationProperties.GetName(c) is { Length: > 0 } spoken) return spoken;
            }
            return null;
        }

        internal void Show(string tip)
        {
            tip ??= "";
            if (ReferenceEquals(tip, shown) || tip == shown) return;
            shown = tip;
            int end = tip.IndexOf('\n');
            name.Text = end < 0 ? tip : tip.Substring(0, end).TrimEnd();
            what.Text = end < 0 ? "" : "   " + string.Join(" · ", tip.Substring(end + 1).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }
    }
}
