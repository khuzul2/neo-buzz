// Fork (docs/specs/ui-gallery.md): the UI gallery, the Session View context menus. A part of GalleryTests: the harness and the test methods that call
// these shots, in their order, are in GalleryTests.cs.

using System.IO;
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BuzzGUI.Common;
using BuzzGUI.Common.InterfaceExtensions;
using BuzzGUI.Common.Presets;
using BuzzGUI.Interfaces;
using ReBuzz.Core.AudioLibrary.AudioToMidi;
using ReBuzz.Audio;
using ReBuzz.Core;
using ReBuzz.Core.AudioLibrary;
using ReBuzz.Core.Keyboards;
using ReBuzz.Core.Session;
using ReBuzz.Gallery;
using ReBuzz.Studio.Platform;
using ReBuzz.Studio.Shell;
using ReBuzz.Studio.Shell.Preferences;
using ReBuzz.Studio.Views;
using ReBuzz.Studio.Views.Machines;
using ReBuzz.Studio.Views.Sequence;
using ReBuzz.Studio.Views.Session;
using NeoBuzz.TestSupport;

namespace ReBuzz.Studio.Tests
{
    using Control = Avalonia.Controls.Control;

    public partial class GalleryTests
    {
        static void SessionMenuShots(MainWindow window)
        {
            // The Session View's menus.
            window.ShowView("Session");
            Settle();
            var session = Tab<SessionView>(window, "Session");
            void SessionMenu(string id, Control target, double fx, string what, string how, params string[] path)
            {
                Try(id, () =>
                {
                    Click(window, Centre(target, window, fx), MouseButton.Right);
                    var menu = session.LastMenu;
                    Assert.That(menu?.IsOpen, Is.True, "a menu opened");
                    menus.Add(menu!);
                    MenuFits(menu!, window, id);
                    ItemsControl level = menu!;
                    foreach (var p in path)
                    {
                        var item = ItemOf(level, p);
                        Hover(item);
                        level = item;
                    }
                    Shot(window, id, what, how);
                });
            }
            SessionMenu("220-session-menu-clip", session.SlotAt(1, 1), 0.6, "Session: a clip's menu (Launch, Edit Clip, Clip Settings, Edit Notes…, Rename…, Duplicate, Send to Arrangement, Color ▸, Use Another Clip of the Track ▸, MIDI Map ▸, Remove from Slot, Delete Clip…).", "Right-click a clip.");
            SessionMenu("221-session-menu-clip-colour", session.SlotAt(1, 1), 0.6, "Session: a clip's Color ▸ palette.", "Right-click a clip ▸ Color.", "Color");
            SessionMenu("222-session-menu-empty-slot", session.SlotAt(1, 3), 0.6, "Session: an empty slot's menu (Create Clip, Record a Take Here, Use Another Clip of the Track ▸, MIDI Map ▸).", "Right-click an empty slot.");
            SessionMenu("223-session-menu-scene", session.Scenes[2], 0.5, "Session: a scene's menu (Launch Scene, Rename…, Color ▸, Tempo…, Beats per Bar…, Follow Action…, Insert, Duplicate and Delete Scene, Insert into Arrangement…, MIDI Map ▸).", "Right-click a scene's button.");
            SessionMenu("224-session-menu-track", session.Headers[0], 0.5, "Session: a track header's menu (Track Color ▸, Rename…, Arm, Stop Clips, Mute, Solo, Remove Track).", "Right-click a track's header.");
            Try("225-session-menu-settings", () =>
            {
                Click(window, Centre(session.SettingsButton, window));
                menus.Add(session.LastMenu!);
                MenuFits(session.LastMenu!, window, "225");
                Shot(window, "225-session-menu-settings", "Session: the ⚙ button's Session Options, a line of help under each (New Clip Length, Record Length, Count-In, Metronome, Scenes Stop Other Clips, Select on Launch, Time Launches to What You Hear, Sync, Controllers, Return Tracks, Cue Output, MIDI Map ▸, Keyboard Shortcuts…); Show Mixer is the toolbar's Mixer button.", "The toolbar's ⚙ button.");
            });
            Try("226-session-menu-settings-returns", () =>
            {
                Click(window, Centre(session.SettingsButton, window));
                menus.Add(session.LastMenu!);
                Hover(ItemOf(session.LastMenu!, "Return tracks"));
                Shot(window, "226-session-menu-settings-returns", "Session: ⚙ ▸ Return Tracks (Verb is a return).", "⚙ ▸ Return Tracks.");
            });
            Try("227-session-menu-add-track", () =>
            {
                var add = session.GetVisualDescendants().OfType<Control>().First(c => c.GetType().Name == "FlatButton" && c.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "+ Track"));
                Click(window, Centre(add, window));
                menus.Add(session.LastMenu!);
                MenuFits(session.LastMenu!, window, "227");
                Shot(window, "227-session-menu-add-track", "Session: + Track: New Audio Track, New Resampling Track, then Add a Track for the machines that have none (never the Master).", "The toolbar's + Track button.");
            });
        }
    }
}
