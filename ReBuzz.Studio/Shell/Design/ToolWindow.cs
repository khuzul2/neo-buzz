// Fork (UX4 of #246): the header every tool window (the ones that stay open beside the work: Samples, Modulation Matrix, the CPU monitor...)
// starts with: its title at the left, Close at the right, a hairline under it. A dialog has its title in StudioDialog.Heading; a tool window
// has this. Escape closes it too (the Close button is the window's cancel button). Tool windows adopt it one by one (UX3 onward).

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace ReBuzz.Studio.Shell.Design
{
    using Control = Avalonia.Controls.Control;

    internal static class ToolWindowHeader
    {
        /// <summary>What the title carries in <c>Tag</c>: how a test finds the header.</summary>
        public const string TitleTag = "tool-title";

        public const double Height = 36;

        /// <summary>The header row: <paramref name="title"/> and a Close button that closes <paramref name="window"/>.</summary>
        public static Border Create(Window window, string title)
        {
            var text = new TextBlock
            {
                Text = title,
                Tag = TitleTag,
                FontSize = StudioTokens.FontTitle,
                FontWeight = FontWeight.SemiBold,
                Foreground = StudioTokens.TextPrimaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var close = new Button { Content = "Close", IsCancel = true, VerticalAlignment = VerticalAlignment.Center };
            close.Classes.Add("dialog");
            AutomationProperties.SetName(close, "Close");
            close.Click += (s, e) => window.Close();
            DockPanel.SetDock(close, Dock.Right);
            return new Border
            {
                Height = Height,
                Padding = new Thickness(StudioDialog.Margin - 4, 0, 12, 0),
                BorderBrush = StudioTokens.SurfaceBorderBrush,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = new DockPanel { Children = { close, text } },
            };
        }

        /// <summary>The window's content: the header over <paramref name="content"/>, which takes the rest.</summary>
        public static DockPanel Wrap(Window window, string title, Control content)
        {
            var header = Create(window, title);
            DockPanel.SetDock(header, Dock.Top);
            return new DockPanel { Children = { header, content } };
        }
    }
}
