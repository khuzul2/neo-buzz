#nullable disable
// Neo Plug FX's Mix (docs/specs/machines.md, "Mix and Amount"): the dry input against the plug-in's output, the dry delayed by the
// latency the plug-in reports, so a latency-reporting plug-in never combs against its own dry. Plain code with no native calls, so the
// machine tests compile this file and run it with a fake plug-in that reports a latency.
//
// Mix is 0 ... 1000 (1000 is only the plug-in, which is exactly what the effect did before Mix existed: nothing is touched). The weight
// glides over 20 ms and lands exactly, so 0 gives the input delayed by the latency, bit for bit. When the plug-in reports a new latency
// the dry tap crossfades from the old delay to the new one over 20 ms (and does not move at all while Mix is 100 %).
// All memory is allocated in the constructor; a block allocates nothing and takes no lock.

using System;
using Buzz.MachineInterface;

namespace NeoBuzz.Plug
{
    sealed class PlugMixStage
    {
        public const int Ring = 1 << 16;
        const int Mask = Ring - 1;

        readonly Sample[] dry = new Sample[Ring];
        int pos;
        float weight = 1f;       // the wet weight the glide has reached
        int fromLat, toLat;      // the dry tap's delay: moving from fromLat to toLat while fade < 1
        float fade = 1f;

        /// <summary>Keeps this block's input; call it before the plug-in runs (input and output may be the same array).</summary>
        public void Keep(Sample[] input, int n)
        {
            int p = pos;
            for (int i = 0; i < n; i++)
            {
                p = (p + 1) & Mask;
                dry[p] = input[i];
            }
        }

        /// <summary>A block that went by silent without the plug-in running (kept, nothing mixed).</summary>
        public void Advance(int n) => pos = (pos + n) & Mask;

        /// <summary>A block the plug-in did not run (none loaded): the input is kept so the dry history stays current, and nothing is mixed.</summary>
        public void Skip(Sample[] input, int n)
        {
            Keep(input, n);
            pos = (pos + n) & Mask;
        }

        /// <summary>
        /// Mixes the dry of this block (kept by <see cref="Keep"/>) into <paramref name="output"/>, the plug-in's output.
        /// <paramref name="latency"/> is what the plug-in reports, in samples; <paramref name="mixRaw"/> 0 ... 1000.
        /// </summary>
        public void Apply(Sample[] output, int n, int latency, int mixRaw, int rate)
        {
            float target = Math.Clamp(mixRaw, 0, 1000) / 1000f;
            int lat = Math.Clamp(latency, 0, Ring - n - 1);
            if (target == 1f && weight == 1f)
            {
                // Only the plug-in: the dry is not heard, so its tap simply follows the latency.
                fromLat = toLat = lat;
                fade = 1f;
                pos = (pos + n) & Mask;
                return;
            }
            if (lat != toLat)
            {
                fromLat = toLat;
                toLat = lat;
                fade = 0f;
            }
            int span = Math.Max(1, (int)(0.02 * rate));
            float step = 1f / span;
            for (int i = 0; i < n; i++)
            {
                if (weight < target) weight = Math.Min(target, weight + step);
                else if (weight > target) weight = Math.Max(target, weight - step);
                float w = weight;
                if (fade < 1f) fade = Math.Min(1f, fade + step);
                if (w >= 1f) continue;
                int at = pos + 1 + i;
                var d = dry[(at - toLat) & Mask];
                if (fade < 1f)
                {
                    var o = dry[(at - fromLat) & Mask];
                    d.L = o.L * (1f - fade) + d.L * fade;
                    d.R = o.R * (1f - fade) + d.R * fade;
                }
                if (w <= 0f) output[i] = d;
                else
                {
                    output[i].L = d.L * (1f - w) + output[i].L * w;
                    output[i].R = d.R * (1f - w) + output[i].R * w;
                }
            }
            pos = (pos + n) & Mask;
        }
    }
}
