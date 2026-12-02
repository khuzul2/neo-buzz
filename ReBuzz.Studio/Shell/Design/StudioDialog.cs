// Fork (docs/specs/ux-overhaul.md P4a): one dialog. Every question, sheet and small form in the studio is made of these: the same
// window (fixed size from its content, no taskbar entry, over its owner), the same 20 pt margin and 12 pt rhythm, buttons 88 pt
// wide in the platform's order (the default at the right on a Mac, first elsewhere), the default answer in the one blue and given to
// Return, Cancel given to Escape. UX4 (#246): every dialog has its title in the body (Heading), a default button and a Close or Cancel
// (Compose requires them), so a window with none of the three cannot be built; Problems(window) says what is missing, for tests.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace ReBuzz.Studio.Shell.Design
{
    using Control = Avalonia.Controls.Control;

    internal static class StudioDialog
    {
        public const double Margin = 20;
        public const double Spacing = 12;
        public const double ButtonSpacing = 8;

        /// <summary>The dialog's window: sized by its content, never resized, not in the taskbar.</summary>
        public static Window Create(string title) => new Window
        {
            Title = title,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            ShowInTaskbar = false,
        };

        /// <summary>The content: the controls one under the other inside the dialog's margin.</summary>
        public static StackPanel Body(params Control[] children)
        {
            var panel = new StackPanel { Margin = new Thickness(Margin), Spacing = Spacing };
            foreach (var c in children) panel.Children.Add(c);
            return panel;
        }

        /// <summary>What a dialog's title carries in <c>Tag</c>: how <see cref="Problems"/> finds it.</summary>
        public const string TitleTag = "dialog-title";

        /// <summary>The title in the body: what the dialog does, in the title font, above everything else.</summary>
        public static TextBlock Heading(string text)
        {
            var t = new TextBlock
            {
                Text = text,
                Tag = TitleTag,
                FontSize = StudioTokens.FontTitle,
                FontWeight = FontWeight.SemiBold,
                Foreground = StudioTokens.TextPrimaryBrush,
                TextWrapping = TextWrapping.Wrap,
            };
            AutomationProperties.SetAutomationId(t, TitleTag);
            return t;
        }

        /// <summary>
        /// The dialog's content: its title, the controls, the row of buttons. Throws when the buttons lack a default (Return) or a
        /// Close/Cancel (Escape): a dialog without them cannot be built. One button may be both (an OK that closes).
        /// </summary>
        public static StackPanel Compose(string title, IEnumerable<Control> content, Panel buttonRow)
        {
            Require(title, buttonRow);
            var panel = Body(Heading(title));
            foreach (var c in content) panel.Children.Add(c);
            panel.Children.Add(buttonRow);
            return panel;
        }

        /// <summary>As <see cref="Compose(string, IEnumerable{Control}, Panel)"/> with the buttons in the platform's order.</summary>
        public static StackPanel Compose(string title, IEnumerable<Control> content, params Button[] buttons) => Compose(title, content, Buttons(buttons));

        /// <summary>A dialog whose middle part takes the window's size (a list and its details): title above, buttons below, the content between.</summary>
        public static DockPanel ComposeFill(string title, Control content, Panel buttonRow)
        {
            Require(title, buttonRow);
            var heading = Heading(title);
            heading.Margin = new Thickness(0, 0, 0, Spacing);
            buttonRow.Margin = new Thickness(0, Spacing, 0, 0);
            DockPanel.SetDock(heading, Dock.Top);
            DockPanel.SetDock(buttonRow, Dock.Bottom);
            return new DockPanel { Margin = new Thickness(Margin), Children = { heading, buttonRow, content } };
        }

        static void Require(string title, Panel buttonRow)
        {
            if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("A dialog needs a title in its body.", nameof(title));
            var buttons = ButtonsIn(buttonRow).ToList();
            if (buttons.Count(b => b.IsDefault) != 1) throw new ArgumentException("A dialog needs exactly one default button (Return).", nameof(buttonRow));
            if (!buttons.Any(b => b.IsCancel)) throw new ArgumentException("A dialog needs a Close or Cancel button (Escape).", nameof(buttonRow));
        }

        static IEnumerable<Button> ButtonsIn(Control row)
        {
            if (row is Button b) yield return b;
            else if (row is Panel p) foreach (var c in p.Children) foreach (var x in ButtonsIn(c)) yield return x;
        }

        /// <summary>What a dialog window lacks: its title in the body, one default button, a Close or Cancel button. Empty when it is complete.</summary>
        public static IReadOnlyList<string> Problems(Window window)
        {
            var problems = new List<string>();
            var tree = window.GetVisualDescendants().ToList();
            if (string.IsNullOrWhiteSpace(window.Title)) problems.Add("no window title");
            if (!tree.OfType<TextBlock>().Any(t => Equals(t.Tag, TitleTag) && !string.IsNullOrWhiteSpace(t.Text))) problems.Add("no title in the body");
            var buttons = tree.OfType<Button>().Where(b => b.GetType() == typeof(Button)).ToList();
            int defaults = buttons.Count(b => b.IsDefault);
            if (defaults != 1) problems.Add(defaults + " default buttons");
            if (!buttons.Any(b => b.IsCancel)) problems.Add("no Close or Cancel button");
            return problems;
        }

        /// <summary>The default answer: Return gives it, drawn in the accent.</summary>
        public static Button Primary(string label = "OK")
        {
            var b = new Button { Content = label, IsDefault = true };
            b.Classes.Add("dialog");
            b.Classes.Add("accent");
            return b;
        }

        /// <summary>An answer that is not the default; <paramref name="cancel"/>: Escape gives it.</summary>
        public static Button Secondary(string label = "Cancel", bool cancel = true)
        {
            var b = new Button { Content = label, IsCancel = cancel };
            b.Classes.Add("dialog");
            return b;
        }

        /// <summary>The row of buttons at the bottom right, in the platform's order (<paramref name="buttons"/> as the elsewhere order).</summary>
        public static StackPanel Buttons(bool mac, params Button[] buttons)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = ButtonSpacing };
            foreach (var b in mac ? buttons.Reverse() : buttons) row.Children.Add(b);
            return row;
        }

        public static StackPanel Buttons(params Button[] buttons) => Buttons(OperatingSystem.IsMacOS(), buttons);

        /// <summary>Shows the window over the active window (centred on the screen without one) and completes when it closes.</summary>
        public static async Task Run(Window window)
        {
            var owner = Dialogs.Owner;
            window.WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
            if (owner != null) await window.ShowDialog(owner);
            else
            {
                var closed = new TaskCompletionSource();
                window.Closed += (s, e) => closed.TrySetResult();
                window.Show();
                await closed.Task;
            }
        }
    }
}
