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
            SessionMenu("220-session-menu-clip", session.SlotAt(1, 1), 0.6, "Session: a clip's menu (Launch, Stop, Edit notes…, Rename…, Duplicate, Delete, Colour ▸, Assign clip ▸, MIDI learn…, Clip View moves).", "Right-click a clip.");
            SessionMenu("221-session-menu-clip-colour", session.SlotAt(1, 1), 0.6, "Session: a clip's Colour ▸ palette.", "Right-click a clip ▸ Colour.", "Colour");
            SessionMenu("222-session-menu-empty-slot", session.SlotAt(1, 3), 0.6, "Session: an empty slot's menu (Create clip, Assign clip ▸, MIDI learn…).", "Right-click an empty slot.");
            SessionMenu("223-session-menu-scene", session.Scenes[2], 0.5, "Session: a scene's menu (Launch, Rename…, Tempo…, Time signature…, Colour ▸, Insert/Duplicate/Delete scene, Insert into arrangement…, Follow action).", "Right-click a scene's button.");
            SessionMenu("224-session-menu-track", session.Headers[0], 0.5, "Session: a track header's menu (colour, rename, arm, stop, remove the track…).", "Right-click a track's header.");
            Try("225-session-menu-settings", () =>
            {
                Click(window, Centre(session.SettingsButton, window));
                menus.Add(session.LastMenu!);
                Shot(window, "225-session-menu-settings", "Session: the ⚙ menu (new clip and record length, count-in, sync, controllers, return tracks, cue output, MIDI learn, keyboard shortcuts).", "The toolbar's ⚙ button.");
            });
            Try("226-session-menu-settings-returns", () =>
            {
                Click(window, Centre(session.SettingsButton, window));
                menus.Add(session.LastMenu!);
                Hover(ItemOf(session.LastMenu!, "Return tracks"));
                Shot(window, "226-session-menu-settings-returns", "Session: ⚙ ▸ Return tracks (Verb is a return).", "⚙ ▸ Return tracks.");
            });
            Try("227-session-menu-add-track", () =>
            {
                var add = session.GetVisualDescendants().OfType<Control>().First(c => c.GetType().Name == "FlatButton" && c.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "+ Track"));
                Click(window, Centre(add, window));
                menus.Add(session.LastMenu!);
                Shot(window, "227-session-menu-add-track", "Session: + Track, a track for a machine without one.", "The toolbar's + Track button.");
            });
        }
    }
}
