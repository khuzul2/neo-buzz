// Fork (UX55, audit D4): what the app shows for an audio device. The registry keeps the engine's name ("PortAudio: MacBook Pro Speakers
// (Core Audio)", "WASAPI: Shared - Speakers"); the status bar, the audio badge and Preferences ▸ Audio show the device and nothing of the plumbing:
// no driver prefix, and no host API in brackets. On a Mac the bracket is dropped. On Windows, where the same device can be reached several ways,
// the way is one neutral word in brackets: low latency, shared, exclusive. Display only: the stored value never changes.

using System;
using System.Collections.Generic;

namespace ReBuzz.Studio.Shell
{
    internal static class DeviceNames
    {
        const string PortAudioPrefix = "PortAudio: ", WasapiPrefix = "WASAPI: ", Separator = " - ";

        /// <summary>What an input or output device is called for the user.</summary>
        public static string Display(string stored) => Display(stored, OperatingSystem.IsWindows());

        /// <summary>The same with the platform given (the tests run it for both).</summary>
        public static string Display(string stored, bool windows)
        {
            if (string.IsNullOrEmpty(stored)) return stored ?? "";
            if (stored.StartsWith(WasapiPrefix, StringComparison.Ordinal)) return Wasapi(stored);
            if (!stored.StartsWith(PortAudioPrefix, StringComparison.Ordinal)) return stored;       // ASIO drivers and the like are named for the device already
            string name = stored.Substring(PortAudioPrefix.Length).Trim();
            if (name.Equals("default", StringComparison.OrdinalIgnoreCase)) return "System default";
            string api = null;
            if (name.EndsWith(")", StringComparison.Ordinal) && name.LastIndexOf(" (", StringComparison.Ordinal) is int open && open > 0)
            {
                api = name.Substring(open + 2, name.Length - open - 3);
                name = name.Substring(0, open);
            }
            string way = windows ? WindowsWay(api) : null;
            return way == null ? name : $"{name} ({way})";
        }

        /// <summary>"WASAPI: Shared, low latency - Speakers" is "Speakers (low latency)"; with no endpoint it is the system default.</summary>
        static string Wasapi(string stored)
        {
            string mode = stored, endpoint = null;
            int cut = stored.IndexOf(Separator, StringComparison.Ordinal);
            if (cut > 0) { mode = stored.Substring(0, cut); endpoint = stored.Substring(cut + Separator.Length); }
            string way = mode.StartsWith("WASAPI: Exclusive", StringComparison.Ordinal) ? "exclusive"
                : mode.StartsWith("WASAPI: Shared, low latency", StringComparison.Ordinal) ? "low latency" : "shared";
            return $"{(string.IsNullOrEmpty(endpoint) ? "System default" : endpoint)} ({way})";
        }

        static readonly Dictionary<string, string> Ways = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ASIO"] = "low latency",
            ["Windows WASAPI"] = "shared",
            ["WASAPI"] = "shared",
            ["Windows WDM-KS"] = "direct",
            ["Windows DirectSound"] = "compatible",
            ["DirectSound"] = "compatible",
            ["MME"] = "compatible",
        };

        static string WindowsWay(string hostApi) => hostApi != null && Ways.TryGetValue(hostApi, out var w) ? w : null;
    }
}
