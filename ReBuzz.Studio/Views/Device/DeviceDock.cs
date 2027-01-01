// Fork (docs/specs/ux-overhaul.md P3e, decisions 62-70; AUD3-05): Detail ▸ Device. It shows the selected machine's device page,
// with the piano keyboard under it for a machine that plays notes, and follows the selection; Float moves the page to a window
// of its own (one per machine) and the dock says so until the window closes or Dock is pressed.
// Defers DevicePage construction while !IsEffectivelyVisible so hidden selection changes allocate zero controls or timers.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Studio.Platform;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Design;

namespace ReBuzz.Studio.Views.Device
{
    internal sealed class DeviceDock : Border
    {
        static readonly Dictionary<IMachine, Window> floating = new();

        /// <summary>#369: whether Detail ▸ Device shows one device in full (DevicePage) instead of the track's chain (ChainView).</summary>
        public const string OnePageKey = "DeviceOnePage";

        readonly ReBuzzCore core;
        readonly StudioSelection selection;
        readonly Shell.EmptyState hint;
        readonly Action<IMachine> followFloat;
        readonly List<Visual> watchedAncestors = new();
        IMachine shown;
        DevicePage page;
        ChainView chain;
        IMachine chainPlayer;      // whose keyboard is under the chain
        TopLevel top;
        bool onePage;
        bool attached;

        public DeviceDock(ReBuzzCore core)
        {
            this.core = core;
            selection = StudioSelection.For(core);
            onePage = DevicePage.Read(OnePageKey, false);
            Background = StudioTokens.SurfacePanelBrush;
            hint = new Shell.EmptyState(core);
            followFloat = m => { if (attached && m == shown) { shown = null; Follow(); } };
            Avalonia.Automation.AutomationProperties.SetName(this, "Device");
        }

        /// <summary>The device page of the selected machine, when it is docked here in full-page mode.</summary>
        public DevicePage Page => page;

        /// <summary>The track's device chain, when docked here in chain mode (#369).</summary>
        public ChainView Chain => chain;

        /// <summary>#369: true shows one machine's full DevicePage; false (default) shows the track's ChainView.</summary>
        public bool OnePage
        {
            get => onePage;
            set => SetOnePage(value);
        }

        public IMachine Machine => shown;

        /// <summary>The empty state shown while no machine is selected (P3i).</summary>
        internal Shell.EmptyState Empty => hint;

        /// <summary>The page, with the machine's keyboard under it, or null.</summary>
        public Avalonia.Controls.Control Frame => Child as Avalonia.Controls.Control;

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            if (attached) return;
            attached = true;
            selection.Changed += SelectionChanged;
            FloatChanged += followFloat;
            top = TopLevel.GetTopLevel(this);
            top?.AddHandler(KeyDownEvent, OnTopLevelKeyDown, RoutingStrategies.Tunnel);
            WatchAncestors();
            Follow();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            if (!attached) return;
            attached = false;
            UnwatchAncestors();
            top?.RemoveHandler(KeyDownEvent, OnTopLevelKeyDown);
            top = null;
            selection.Changed -= SelectionChanged;
            FloatChanged -= followFloat;
            Clear();
        }

        void OnTopLevelKeyDown(object sender, KeyEventArgs e)
        {
            // #369: Ctrl/Cmd+F with the chain in front opens the full DevicePage with its search focused.
            if (!IsEffectivelyVisible || onePage || shown == null) return;
            var command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
            if (e.Key == Key.F && e.KeyModifiers == command)
            {
                SetOnePage(true);
                page?.Parameters.FocusSearch();
                e.Handled = true;
            }
        }

        /// <summary>The selected machine's complete page, whichever view was in front (#369): finding a control needs all of them. Null: no machine, or it floats.</summary>
        public DevicePage FullPage()
        {
            SetOnePage(true);
            return page;
        }

        void SetOnePage(bool value)
        {
            DevicePage.Write(OnePageKey, value);
            if (onePage == value) return;
            onePage = value;
            Clear();
            Follow();
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == IsVisibleProperty && attached && IsEffectivelyVisible)
                Follow();
        }

        void WatchAncestors()
        {
            UnwatchAncestors();
            foreach (var v in this.GetVisualAncestors().OfType<Visual>())
            {
                v.PropertyChanged += OnAncestorPropertyChanged;
                watchedAncestors.Add(v);
            }
        }

        void UnwatchAncestors()
        {
            foreach (var v in watchedAncestors)
                v.PropertyChanged -= OnAncestorPropertyChanged;
            watchedAncestors.Clear();
        }

        void OnAncestorPropertyChanged(object sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == IsVisibleProperty && attached && IsEffectivelyVisible)
                Follow();
        }

        void SelectionChanged(object source) => Follow();

        /// <summary>Shows the selected machine (deferred while !IsEffectivelyVisible, built immediately once visible).</summary>
        public void Follow()
        {
            if (attached && !IsEffectivelyVisible)
            {
                if ((page != null || chain != null) && !ReferenceEquals(shown, selection.Machine))
                    Clear();
                return;
            }
            var m = selection.Machine;
            if (m == null)
            {
                if (shown == null && ReferenceEquals(Child, hint)) return;
                Clear();
                bool bare = Shell.EmptyState.SongIsEmpty(core);
                hint.Update(true, bare ? "none:bare" : "none", "No machine selected",
                    bare ? "The device view shows a machine's parameters. Start with a sound, or search every machine."
                         : "Select a machine in any view to see its parameters here, grouped and searchable.",
                    Shell.EmptyState.AddMachineStep(), bare);
                Child = hint;
                return;
            }

            if (!onePage)
            {
                // #369: chain view by default; reuse the existing ChainView when selection moves so unchanged chains don't rebuild.
                if (page != null) { page.Release(); page = null; }
                if (chain == null)
                {
                    chain = new ChainView(core);
                    chain.OpenFullRequested += target =>
                    {
                        selection.SelectMachine(target, this);
                        SetOnePage(true);
                    };
                }
                shown = m;
                chain.Show(m);
                // The track's keyboard is under the chain as it is under a device's page: it plays the chain's instrument, whichever device is selected.
                var player = chain.Info.Instrument ?? m;
                if (Child != null && ReferenceEquals(chainPlayer, player)) return;
                Child = null;
                (chain.Parent as Panel)?.Children.Remove(chain);
                chainPlayer = player;
                Child = Framed(player, chain);
                return;
            }

            if (m == shown && page != null && Child != null) return;
            Clear();
            shown = m;
            if (floating.TryGetValue(m, out var w) && w.IsVisible)
            {
                var b = new Button { Content = "Dock" };
                b.Click += (s, e) => Dock(m);
                Child = new StackPanel { Margin = new Thickness(16), Spacing = 8, HorizontalAlignment = HorizontalAlignment.Left, Children = { new TextBlock { Text = m.Name + " is floating in its own window.", FontSize = StudioTokens.FontBody, Foreground = StudioTokens.TextSecondaryBrush }, b } };
                return;
            }
            page = new DevicePage(m, floating: false);
            page.FloatToggled += () => Float(m);
            page.ChainRequested += () => SetOnePage(false);
            Child = Framed(m, page);
        }

        /// <summary>The settings key of the device view's keyboard (hidden unless the person opened it; one choice for the docked page and the windows).</summary>
        public const string KeyboardKey = "DeviceKeyboard";

        /// <summary>The page with the machine's keyboard under it, collapsed at first and remembering its state apart from the machine windows'.</summary>
        static Avalonia.Controls.Control Framed(IMachine m, Avalonia.Controls.Control content)
        {
            var frame = NeoBuzz.Editor.MachineKeyboardFrame.Wrap(m, content, scroll: false);
            NeoBuzz.Editor.MachineKeyboardFrame.Of(frame)?.UseOwnState(DevicePage.Read(KeyboardKey, false), on => DevicePage.Write(KeyboardKey, on));
            return (Avalonia.Controls.Control)frame;
        }

        void Clear()
        {
            page?.Release();
            chain?.Release();
            shown = null;
            page = null;
            chain = null;
            chainPlayer = null;
            Child = null;
        }

        /// <summary>A machine's device moved into a window or back (the docks showing it follow).</summary>
        static event Action<IMachine> FloatChanged;

        /// <summary>Moves a machine's device page into a window of its own.</summary>
        public void Float(IMachine m) => OpenFloating(m, null);

        /// <summary>
        /// A machine's device page in a window of its own (one per machine), at the placement a song kept where there is one. This is what
        /// "Parameters...", a double click on a machine with no editor and the song's saved parameter windows open: the retired
        /// parameter window's place.
        /// </summary>
        public static void OpenFloating(IMachine m, WindowPlacement? at)
        {
            if (m == null) return;
            if (!floating.TryGetValue(m, out var w) || !w.IsVisible)
            {
                var content = new DevicePage(m, floating: true);
                w = new Window
                {
                    Title = m.Name + " — device",
                    Content = Framed(m, content),
                    Width = 720,
                    Height = 620,
                    ShowInTaskbar = false,
                };
                var window = w;
                content.FloatToggled += () => window.Close();
                _ = new TransportKeys(w, () => m.Graph?.Buzz as ReBuzzCore, () => false);
                if (at is WindowPlacement p && p.Width > 0)
                {
                    w.Position = new PixelPoint((int)p.Left, (int)p.Top);
                    w.Width = p.Width;
                    w.Height = Math.Max(240, p.Height + NeoBuzz.Editor.MachineKeyboardFrame.ExtraHeightOf(w.Content));
                }
                MachineWindowFit.Clamp(w);
                w.Closed += (s, e) =>
                {
                    content.Release();
                    floating.Remove(m);
                    FloatChanged?.Invoke(m);
                };
                floating[m] = w;
                var owner = Dialogs.Owner;
                if (owner != null) w.Show(owner); else w.Show();
                FloatChanged?.Invoke(m);
            }
            w.Activate();
        }

        /// <summary>Brings a floating device back into the panel.</summary>
        public void Dock(IMachine m)
        {
            if (m != null && floating.TryGetValue(m, out var w)) w.Close();
        }

        public static bool IsFloating(IMachine m) => m != null && floating.TryGetValue(m, out var w) && w.IsVisible;

        public static Window FloatingWindowOf(IMachine m) => m != null && floating.TryGetValue(m, out var w) ? w : null;
    }
}
