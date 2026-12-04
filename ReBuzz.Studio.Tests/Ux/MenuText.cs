// A menu item's label, whether its header is the text itself or a row that also carries the shortcut hint (UX55, item 14).
using System.Linq;
using Avalonia.Controls;

namespace ReBuzz.Studio.Tests.Ux
{
    internal static class MenuText
    {
        /// <summary>The label of a menu item header: the string, or the label of a label-and-hint row (the text not docked right).</summary>
        internal static string? Of(object? header) => header switch
        {
            string s => s,
            DockPanel d => d.Children.OfType<TextBlock>().FirstOrDefault(t => DockPanel.GetDock(t) != Dock.Right)?.Text,
            Panel p => p.Children.OfType<TextBlock>().FirstOrDefault()?.Text,
            TextBlock t => t.Text,
            _ => null,
        };
    }
}
