// Fork (UX pass 2, Option 7A): dedicated Full Mixer window, opened from the top-right Mixer button,
// View ▸ Mixer Window, ⌥⌘3 / Ctrl+Alt+3, or clicking/double-clicking Master in Machines view.
// Session View keeps its own column-aligned inline mixer completely independent of this window.

using System;
using Avalonia.Automation;
using Avalonia.Controls;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Shell.Tools;

namespace ReBuzz.Studio.Views.Mixer
{
    internal sealed class MixerWindow : ToolWindow
    {
        public const string PlacementName = "Mixer";
        static MixerWindow current;

        /// <summary>Raised when the Mixer window opens or closes (top-bar toggle button sync).</summary>
        public static event Action StateChanged;

        readonly MixerView view;

        MixerWindow(StudioHost host) : base(host, "Mixer", PlacementName, 1040, 540)
        {
            MinWidth = 520;
            MinHeight = 360;
            AutomationProperties.SetName(this, "Mixer");
            view = new MixerView(host.Core, MixerDensity.Full) { IsShown = true };
            Content = ToolWindowHeader.Wrap(this, "Mixer", view);
            Closed += (s, e) =>
            {
                view.IsShown = false;
                if (current == this) current = null;
                StateChanged?.Invoke();
            };
        }

        public static MixerWindow Open(StudioHost host, Window owner = null)
        {
            if (current != null)
            {
                current.Activate();
                return current;
            }
            current = new MixerWindow(host);
            ShowOver(current, owner);
            StateChanged?.Invoke();
            return current;
        }

        public static void Toggle(StudioHost host, Window owner = null)
        {
            if (current != null) current.Close();
            else Open(host, owner);
        }

        internal static MixerWindow Current => current;
        internal static bool IsOpenNow => current != null;
        internal MixerView Mixer => view;

        internal void RevealMaster()
        {
            view.Rebuild();
            view.RevealMaster();
        }

        protected override void Detach()
        {
            view.IsShown = false;
        }
    }
}
