// Fork (docs/specs/neo-groove.md section 5, AUD2 CR35): the host's beat model for a machine that needs the beats of a recording.
namespace BuzzGUI.Interfaces
{
    /// <summary>
    /// The beat model of auto-warp, as the host offers it (implemented by the core: <c>machine.Graph.Buzz as IBeatAnalysisHost</c>). There is one copy of the model
    /// and its weights, in the host; a machine asks for the beats and does not carry the model. Runs on the caller's thread: never call it on the audio thread.
    /// </summary>
    public interface IBeatAnalysisHost
    {
        /// <summary>
        /// The beats of a mono recording. Returns false when no beats were found. <paramref name="beats"/> are the sample positions of the beats, ascending
        /// (fractional); <paramref name="down"/> is the model's downbeat activation at each beat (same length), or null when the beats come from no model.
        /// </summary>
        bool TrackBeats(float[] mono, int count, int sampleRate, out double[] beats, out double[] down);
    }
}
