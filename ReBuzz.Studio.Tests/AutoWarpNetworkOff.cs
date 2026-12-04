// Fork addition (neo-buzz, docs/specs/neo-audio.md, AW4c as built): auto-warp in the package asks the pretrained network, in the background, where bar 1 is, and a step of its own may land
// after the command that asked. The tests of the Audio page, the layout and the agent count undo steps and compare exact markers, so none of them has the network unless it brings its own
// (NeoAudioClipPageTests.AutoWarpBars.cs sets BeatThis.HintOverride). The sets of the package job have the embedded file; without this, which tests would see a late step would depend on timing.
using NUnit.Framework;
using ReBuzz.Core.Clips;

namespace ReBuzz.Studio.Tests
{
    [SetUpFixture]
    public class AutoWarpNetworkOff
    {
        [OneTimeSetUp]
        public void NoPretrainedNetworkInTheseTests() => BeatThis.Use(null);
    }
}
