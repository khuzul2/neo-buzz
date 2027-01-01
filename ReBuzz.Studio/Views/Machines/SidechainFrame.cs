using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using BuzzGUI.Interfaces;
using ReBuzz.Core;

namespace ReBuzz.Studio.Views.Machines
{
    /// <summary>#376: a machine's editor with its sidechain's source menu over it, in the editor's window.</summary>
    internal sealed class SidechainFrame : UserControl
    {
        public SidechainFrame(ReBuzzCore core, IMachine machine, Avalonia.Controls.Control editor)
        {
            Editor = editor;
            Picker = new SidechainPicker(core, machine, poll: true) { Margin = new Thickness(12, 8, 12, 2) };
            // The window's own background comes from its content (MachineKeyboardFrame), so the editor's passes through.
            Background = (editor as TemplatedControl)?.Background;
            var panel = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(Picker, Dock.Top);
            panel.Children.Add(Picker);
            panel.Children.Add(editor);
            Content = panel;
        }

        public Avalonia.Controls.Control Editor { get; }
        public SidechainPicker Picker { get; }
    }
}
