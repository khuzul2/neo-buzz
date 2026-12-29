// Fork (docs/specs/daw-modes.md EV1): persisted Arrangement view preferences.

using System;
using ReBuzz.Studio.Shell;

namespace ReBuzz.Studio.Views.Sequence
{
    /// <summary>Whether the arrangement's clips draw their envelope curves (EV1).</summary>
    internal static class SequenceEnvelopes
    {
        public const string Key = "ClipEnvelopes", Section = "Studio";

        public static bool On
        {
            get
            {
                try { return StudioHost.Current?.Registry?.Read(Key, false, Section) ?? false; }
                catch (Exception) { return false; }
            }
        }

        public static void Remember(bool on)
        {
            try { StudioHost.Current?.Registry?.Write(Key, on, Section); }
            catch (Exception) { /* the choice lasts this session */ }
        }
    }
}
