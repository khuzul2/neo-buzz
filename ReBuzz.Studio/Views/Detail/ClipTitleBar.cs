// #371: Single-row clip title bar (34 pt high) replacing the old Machine/Clip/New Clip row
// and the separate RollToolbar row. Hosts RollToolbar for overflow fitting and adds the clip
// color swatch, clip picker flyout, and quiet track/length metadata on the left.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using BuzzGUI.Interfaces;
using ReBuzz.Core.Session;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Views.Session;

namespace ReBuzz.Studio.Views.Detail
{
    using Control = Avalonia.Controls.Control;

    internal sealed class ClipTitleBar : Border
    {
        readonly RollToolbar toolbar = new RollToolbar();
        readonly Button clipButton;
        readonly Border swatch;
        readonly TextBlock clipNameText;
        readonly TextBlock metaText;
        readonly MenuFlyout clipMenu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };

        Func<IReadOnlyList<IMachine>> getMachines;
        Func<IMachine> getCurrentMachine;
        Func<IClip> getCurrentClip;
        Action<IClip> onChooseClip;
        Action<IMachine> onChooseMachine;
        Action onNewClip;
        bool hasClipPicker;

        public ClipTitleBar()
        {
            Height = RollToolbar.RowHeight;
            Background = StudioTokens.SurfacePanelBrush;
            BorderBrush = StudioTokens.SurfaceBorderBrush;
            BorderThickness = new Thickness(0, 0, 0, 1);
            AutomationProperties.SetName(this, "Clip title bar");

            swatch = new Border
            {
                Width = 10,
                Height = 10,
                CornerRadius = new CornerRadius(2),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                IsVisible = false,
            };
            clipNameText = new TextBlock
            {
                Text = "No Clip",
                FontWeight = FontWeight.SemiBold,
                FontSize = StudioTokens.FontBody,
                Foreground = StudioTokens.TextPrimaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 140,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var chevron = new TextBlock
            {
                Text = "▾",
                FontSize = StudioTokens.FontCaption,
                Foreground = StudioTokens.TextSecondaryBrush,
                Margin = new Thickness(5, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var buttonContent = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { swatch, clipNameText, chevron },
            };

            clipButton = StudioButtons.KeepFocus(new Button
            {
                Content = buttonContent,
                VerticalAlignment = VerticalAlignment.Center,
                Flyout = clipMenu,
                IsVisible = false,
            });
            clipButton.Classes.Add("ghost");
            AutomationProperties.SetName(clipButton, "Clip Picker");
            ToolTip.SetTip(clipButton, "Choose a clip from this machine, another machine, or create a new clip");
            clipMenu.Opening += (s, e) => RebuildClipMenu();

            metaText = new TextBlock
            {
                Text = "",
                FontSize = StudioTokens.FontCaption,
                Foreground = StudioTokens.TextSecondaryBrush,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                IsHitTestVisible = false,
                Margin = new Thickness(2, 0, 4, 0),
            };
            AutomationProperties.SetName(metaText, "Clip info");

            // #371: Clip picker and quiet metadata sit at the left of RollToolbar so narrow-width overflow drops the rightmost controls first.
            toolbar.Add(clipButton);
            toolbar.Add(metaText);
            Child = toolbar;
        }

        internal RollToolbar Toolbar => toolbar;
        internal Button ClipButton => clipButton;
        internal MenuFlyout ClipMenu => clipMenu;
        internal TextBlock MetaText => metaText;
        internal Border Swatch => swatch;
        internal TextBlock ClipNameText => clipNameText;

        /// <summary>Wires the clip picker flyout when hosted inside ClipPage; omit for standalone rolls (Arrangement, FloatingRoll).</summary>
        internal void AttachClipPicker(
            Func<IReadOnlyList<IMachine>> machines,
            Func<IMachine> currentMachine,
            Func<IClip> currentClip,
            Action<IClip> chooseClip,
            Action<IMachine> chooseMachine,
            Action newClip)
        {
            getMachines = machines;
            getCurrentMachine = currentMachine;
            getCurrentClip = currentClip;
            onChooseClip = chooseClip;
            onChooseMachine = chooseMachine;
            onNewClip = newClip;
            hasClipPicker = true;
            clipButton.IsVisible = true;
            RebuildClipMenu();
        }

        /// <summary>Updates the swatch, clip name, and quiet track/length metadata.</summary>
        internal void UpdateClip(IMachine machine, IClip clip, int lengthTicks, int ticksPerBeat, int beatsPerBar)
        {
            string lengthText = clip != null ? TimeText.Length(Math.Max(1, lengthTicks), ticksPerBeat, beatsPerBar) : "";
            string trackName = clip?.Machine?.Name ?? machine?.Name ?? "";

            if (clip != null)
            {
                var brush = SessionPalette.ColorBrush(ClipColors.Get(clip)) ?? SessionPalette.DefaultFill(clip.Machine);
                swatch.Background = brush;
                swatch.IsVisible = brush != null;
                clipNameText.Text = clip.Name;
                metaText.Text = hasClipPicker
                    ? (string.IsNullOrEmpty(trackName) ? lengthText : $"{trackName} · {lengthText}")
                    : (string.IsNullOrEmpty(trackName) ? $"{clip.Name} · {lengthText}" : $"{clip.Name} · {trackName} · {lengthText}");
                metaText.IsVisible = true;
            }
            else
            {
                swatch.IsVisible = false;
                clipNameText.Text = machine != null ? $"{machine.Name}: No Clip" : "No Clip";
                metaText.Text = "";
                metaText.IsVisible = false;
            }
        }

        /// <summary>Rebuilds the clip picker flyout: current machine's clips, a submenu per other machine, and New Clip.</summary>
        internal void RebuildClipMenu()
        {
            clipMenu.Items.Clear();
            if (!hasClipPicker) return;

            var currentMachine = getCurrentMachine?.Invoke();
            var currentClip = getCurrentClip?.Invoke();
            var machines = getMachines?.Invoke() ?? Array.Empty<IMachine>();

            if (currentMachine != null)
            {
                var ownClips = currentMachine.Clips.OrderBy(c => c.Name, StringComparer.Ordinal).ToList();
                if (ownClips.Count > 0)
                {
                    foreach (var c in ownClips)
                    {
                        var target = c;
                        var item = new MenuItem
                        {
                            Header = target.Name,
                            ToggleType = MenuItemToggleType.Radio,
                            IsChecked = ReferenceEquals(target, currentClip),
                        };
                        item.Click += (s, e) => onChooseClip?.Invoke(target);
                        clipMenu.Items.Add(item);
                    }
                }
                else
                {
                    clipMenu.Items.Add(new MenuItem { Header = "No Clips", IsEnabled = false });
                }
            }

            var others = machines
                .Where(m => !ReferenceEquals(m, currentMachine) && m.DLL?.Info?.Type != MachineType.Master)
                .ToList();
            if (others.Count > 0)
            {
                if (clipMenu.Items.Count > 0) clipMenu.Items.Add(new Separator());
                foreach (var m in others)
                {
                    var otherMachine = m;
                    var sub = new MenuItem { Header = otherMachine.Name };
                    var clips = otherMachine.Clips.OrderBy(c => c.Name, StringComparer.Ordinal).ToList();
                    if (clips.Count > 0)
                    {
                        foreach (var c in clips)
                        {
                            var target = c;
                            var subItem = new MenuItem { Header = target.Name };
                            subItem.Click += (s, e) => onChooseClip?.Invoke(target);
                            sub.Items.Add(subItem);
                        }
                    }
                    else
                    {
                        var emptyItem = new MenuItem { Header = "Select Machine" };
                        emptyItem.Click += (s, e) => onChooseMachine?.Invoke(otherMachine);
                        sub.Items.Add(emptyItem);
                    }
                    clipMenu.Items.Add(sub);
                }
            }

            if (clipMenu.Items.Count > 0) clipMenu.Items.Add(new Separator());
            var newItem = new MenuItem
            {
                Header = "New Clip",
                IsEnabled = currentMachine != null,
            };
            newItem.Click += (s, e) => onNewClip?.Invoke();
            clipMenu.Items.Add(newItem);
        }
    }
}
