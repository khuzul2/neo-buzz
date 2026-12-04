#nullable disable
// Neo analysis library (docs/specs/mastering-tools.md §6): what the streaming services would do to a master,
// from its integrated loudness and peaks (BS.1770, as they measure). The "normal", "loud" and "quiet" targets
// follow the published rules of the largest audio streaming service (its artists' help page, "Loudness
// normalization", read 2026-11-06): Normal −14, Loud −11, Quiet −19 LUFS; a quiet master is raised only as
// far as its true peak allows, keeping 1 dB of headroom for lossy coding (a −20 LUFS master peaking at
// −5 dBTP plays at −16 LUFS); Loud raises it with a limiter that engages at −1 dB (sample values, 5 ms
// attack, 100 ms decay); masters louder than −14 LUFS should peak under −2 dBTP. The others publish no
// rules: their targets are the observed ones (−16 with a sound-check option, −14 for most video and music
// services, −15 for one), modelled as turning loud masters down and leaving quiet ones as they are.
// Every target has a neutral name and id; the old ids (service names, with a mode) still resolve (Find). Targets that behave the same are one.

using System;
using System.Collections.Generic;

namespace NeoBuzz.Analysis
{
    internal sealed class PlatformPlay
    {
        /// <summary>The target's id ("streaming-normal") and display name ("Streaming, normal (−14 LUFS)").</summary>
        public string Id, Name;
        public double TargetLufs;
        /// <summary>The gain the service applies, dB (negative: turned down).</summary>
        public double GainDb;
        /// <summary>The master's loudness as it plays there, LUFS.</summary>
        public double PlaysAtLufs;
        /// <summary>Its true peak there, dBTP (before any limiter of the service's).</summary>
        public double TruePeakDb;
        /// <summary>How far the service's limiter would reduce the loudest peaks, dB (the loud streaming target; 0 elsewhere).</summary>
        public double LimitedDb;
        /// <summary>"published" (the service's own rules) or "observed" (reported targets; no published rules).</summary>
        public string Source;
    }

    internal static class Platform
    {
        /// <summary>Id, display name, target, whether quiet masters are raised, whether a limiter catches what that raises, source.</summary>
        public static readonly (string Id, string Name, double Target, bool Raises, bool Limiter, string Source)[] Services =
        {
            ("streaming-normal", "Streaming, normal (−14 LUFS)", -14, true, false, "published"),
            ("streaming-loud", "Streaming, loud (−11 LUFS)", -11, true, true, "published"),
            ("streaming-quiet", "Streaming, quiet (−19 LUFS)", -19, true, false, "published"),
            ("streaming-sound-check", "Streaming with sound check (−16 LUFS)", -16, false, false, "observed"),
            ("video-streaming", "Video streaming (−14 LUFS)", -14, false, false, "observed"),
            ("streaming-turn-down-14", "Streaming, turn-down only (−14 LUFS)", -14, false, false, "observed"),
            ("streaming-turn-down-15", "Streaming, turn-down only (−15 LUFS)", -15, false, false, "observed"),
        };

        /// <summary>The ids this table used before the neutral names (a service, or a service and its mode): saved scripts and eval runs keep working.</summary>
        static readonly (string Old, string Id)[] Aliases =
        {
            ("spotify", "streaming-normal"), ("spotify normal", "streaming-normal"),
            ("spotify loud", "streaming-loud"), ("spotify quiet", "streaming-quiet"),
            ("apple music", "streaming-sound-check"), ("apple music sound check", "streaming-sound-check"),
            ("youtube", "video-streaming"), ("tidal", "streaming-turn-down-14"),
            // UX55: "Lossless streaming (−14 LUFS)" behaved exactly as "Streaming, turn-down only (−14 LUFS)" (turns loud masters down, leaves quiet ones): one target. Its id and name still resolve.
            ("streaming lossless", "streaming-turn-down-14"), ("lossless streaming −14 lufs", "streaming-turn-down-14"),
            ("amazon music", "streaming-turn-down-14"), ("deezer", "streaming-turn-down-15"),
        };

        /// <summary>The target an id names: the new id, the display name, or an old id ("Spotify", "spotify:loud", "Apple Music / Sound Check"); null when none.</summary>
        public static string Find(string idOrName)
        {
            if (string.IsNullOrWhiteSpace(idOrName)) return null;
            string t = idOrName.Trim();
            foreach (var s in Services)
                if (string.Equals(s.Id, t, StringComparison.OrdinalIgnoreCase) || string.Equals(s.Name, t, StringComparison.OrdinalIgnoreCase)) return s.Id;
            string k = string.Join(" ", t.ToLowerInvariant().Split(new[] { ' ', ':', '/', '-', '_', ',', '(', ')' }, StringSplitOptions.RemoveEmptyEntries));
            foreach (var (old, id) in Aliases)
                if (old == k) return id;
            return null;
        }

        /// <summary>The loudest-streaming target's headroom kept when it raises a quiet master (dBTP), and where its Loud limiter starts (dBFS).</summary>
        public const double RaiseCeiling = -1, LoudLimiter = -1;

        public static List<PlatformPlay> Preview(double integratedLufs, double truePeakDb, double samplePeakDb)
        {
            var plays = new List<PlatformPlay>();
            if (!double.IsFinite(integratedLufs)) return plays;
            foreach (var (id, name, target, raises, limiter, source) in Services)
            {
                double gain = target - integratedLufs;
                double limited = 0;
                if (gain > 0)
                {
                    if (!raises) gain = 0;
                    else if (limiter) limited = Math.Max(0, samplePeakDb + gain - LoudLimiter);
                    else gain = Math.Max(0, Math.Min(gain, RaiseCeiling - truePeakDb));
                }
                plays.Add(new PlatformPlay
                {
                    Id = id, Name = name, TargetLufs = target, GainDb = gain, PlaysAtLufs = integratedLufs + gain,
                    TruePeakDb = truePeakDb + gain, LimitedDb = limited, Source = source,
                });
            }
            return plays;
        }
    }
}
