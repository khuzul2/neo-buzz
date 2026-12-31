using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using ReBuzz.Audio;
using ReBuzz.Core.Clips;

namespace ReBuzz.SessionTests
{
    [TestFixture]
    public class Aud3EngineAudioTests
    {
        [Test]
        public void EngineInputConcurrentPushAgainstConfigureAndCloseThrowsZeroExceptions()
        {
            var input = new EngineInput();
            using var stop = new ManualResetEventSlim(false);
            Exception? captured = null;
            long pushes = 0;

            var producer = Task.Run(() =>
            {
                var samples = new float[256 * 8];
                for (int i = 0; i < samples.Length; i++)
                    samples[i] = ((i % 64) - 32) / 32f;

                while (!stop.IsSet)
                {
                    try
                    {
                        input.Push(samples, 128, 4);
                        input.Push(samples, 256, 2);
                        input.Push(samples, 64, 8);
                        Interlocked.Increment(ref pushes);
                    }
                    catch (Exception ex)
                    {
                        Interlocked.CompareExchange(ref captured, ex, null);
                        break;
                    }
                }
            });

            try
            {
                int[] channelChoices = { 1, 2, 4, 8, 2, 0 };
                int[] rateChoices = { 44100, 48000, 96000 };
                for (int iter = 0; iter < 600 && captured == null; iter++)
                {
                    int ch = channelChoices[iter % channelChoices.Length];
                    int sr = rateChoices[iter % rateChoices.Length];
                    if (ch == 0)
                    {
                        input.Close();
                    }
                    else
                    {
                        input.Configure(ch, new[] { "Mic A", "Line B" }, sr, 64);
                    }

                    lock (input.ConfigureGate)
                    {
                        input.BeginBlock(128);
                        _ = input.Channel(0)[0];
                        _ = input.TakePeak(0);
                    }

                    if ((iter & 7) == 0)
                        input.Flush();
                }
            }
            finally
            {
                stop.Set();
                producer.Wait(TimeSpan.FromSeconds(5));
            }

            Assert.That(captured, Is.Null, () => $"Concurrent Push/Configure threw: {captured}");
            Assert.That(Interlocked.Read(ref pushes), Is.GreaterThan(0));

            // After a clean Configure, pushing and reading delivers exact in-order samples with valid pointers.
            input.Configure(2, null, 48000, 32);
            var verifyIn = new float[] { 0.25f, -0.25f, 0.5f, -0.5f };
            input.Push(verifyIn, 2, 2);
            input.BeginBlock(2);
            Assert.That(input.Channel(0)[0], Is.EqualTo(0.25f));
            Assert.That(input.Channel(1)[0], Is.EqualTo(-0.25f));
            Assert.That(input.Channel(0)[1], Is.EqualTo(0.5f));
            Assert.That(input.Channel(1)[1], Is.EqualTo(-0.5f));
            Assert.That(input.PushedFrames, Is.EqualTo(2));
        }

        [Test]
        public void NeoStretchSafeHandleDisposeIsDeterministicAndSafeUnderConcurrentProcess()
        {
            if (Environment.GetEnvironmentVariable("NEO_STRETCH_OFF") == "1")
                Assert.Ignore("NEO_STRETCH_OFF is set");
            Assert.That(NeoStretch.Available, Is.True, "neostretch native library must be built");

            var inL = new float[8192];
            var inR = new float[8192];
            var outL = new float[256];
            var outR = new float[256];
            for (int i = 0; i < inL.Length; i++)
                inL[i] = inR[i] = MathF.Sin(2f * MathF.PI * 220f * i / 48000f) * 0.3f;

            using (var s = NeoStretch.Create(2, 48000))
            {
                Assert.That(s, Is.Not.Null);
                Assert.That(s!.IsDisposed, Is.False);
                Assert.That(s.Seek(inL, inR, Math.Max(s.InputLatency, 4096)), Is.True);
                Assert.That(s.Process(inL, inR, 256, outL, outR, 256), Is.True);
                s.Dispose();
                Assert.That(s.IsDisposed, Is.True);
                Assert.That(s.Process(inL, inR, 256, outL, outR, 256), Is.False, "disposed stretcher returns false without throwing");
                Assert.That(s.Seek(inL, inR, Math.Max(s.InputLatency, 4096)), Is.False);
            }

            // Concurrent Process vs Dispose race test: SafeHandle + atomic callState prevents mid-call native UAF.
            Exception? error = null;
            for (int round = 0; round < 60 && error == null; round++)
            {
                var stretcher = NeoStretch.Create(2, 48000)!;
                stretcher.Seek(inL, inR, Math.Max(stretcher.InputLatency, 4096));
                using var started = new ManualResetEventSlim(false);

                var worker = Task.Run(() =>
                {
                    var localOutL = new float[256];
                    var localOutR = new float[256];
                    started.Set();
                    try
                    {
                        for (int k = 0; k < 40; k++)
                        {
                            stretcher.SetTranspose(1.0 + (k & 1) * 0.01, 0);
                            if (!stretcher.Process(inL, inR, 256, localOutL, localOutR, 256))
                                break;
                        }
                    }
                    catch (Exception ex)
                    {
                        Interlocked.CompareExchange(ref error, ex, null);
                    }
                });

                started.Wait();
                stretcher.Dispose();
                worker.Wait(TimeSpan.FromSeconds(5));
                Assert.That(stretcher.IsDisposed, Is.True);
            }

            Assert.That(error, Is.Null, () => $"Concurrent NeoStretch Process/Dispose failed: {error}");
        }

        [Test]
        public void ClipVoicePrepareReconfiguresStretcherAcrossSourceAndEngineSampleRateSwitches()
        {
            if (Environment.GetEnvironmentVariable("NEO_STRETCH_OFF") == "1")
                Assert.Ignore("NEO_STRETCH_OFF is set");
            Assert.That(NeoStretch.Available, Is.True, "neostretch native library must be built");

            static AudioClipParams MakeClip(int rate)
            {
                var s = NeoStretchTests.Tone(3.0, 330.0, rate, stereo: true);
                return NeoStretchTests.Clip(s, 120.0, WarpMode.Pro);
            }

            using var playback = new ClipPlayback();
            var voice = playback.Voice;

            var clip44 = MakeClip(44100);
            playback.SetParams(clip44, 44100);
            var pro44 = voice.CurrentProVoice;
            Assert.That(pro44, Is.Not.Null);
            Assert.That(voice.ProSourceRate, Is.EqualTo(44100));
            Assert.That(voice.ProEngineRate, Is.EqualTo(44100));

            // Switch source rate to 48 kHz and engine rate to 96 kHz on the same active voice.
            var clip48 = MakeClip(48000);
            playback.SetParams(clip48, 96000);
            var pro48At96 = voice.CurrentProVoice;
            Assert.That(pro48At96, Is.Not.Null.And.Not.SameAs(pro44));
            Assert.That(pro44!.IsDisposed, Is.True, "retired stretcher is disposed when sample rate changes");
            Assert.That(voice.ProSourceRate, Is.EqualTo(48000));
            Assert.That(voice.ProEngineRate, Is.EqualTo(96000));

            // Switch source rate to 96 kHz at 96 kHz engine rate.
            var clip96 = MakeClip(96000);
            playback.SetParams(clip96, 96000);
            var pro96 = voice.CurrentProVoice;
            Assert.That(pro96, Is.Not.Null.And.Not.SameAs(pro48At96));
            Assert.That(pro48At96!.IsDisposed, Is.True);
            Assert.That(voice.ProSourceRate, Is.EqualTo(96000));
            Assert.That(voice.ProEngineRate, Is.EqualTo(96000));

            // Render blocks at 96 kHz and verify finite non-silent output.
            var l = new float[256];
            var r = new float[256];
            double bps = 120.0 / 60.0 / 96000.0;
            double energy = 0;
            for (int b = 0; b < 80; b++)
            {
                Array.Clear(l);
                Array.Clear(r);
                voice.Render(clip96, b * 256 * bps, bps, 96000, l, r, 0, 256);
                Assert.That(l.All(float.IsFinite), Is.True);
                for (int i = 0; i < 256; i++) energy += l[i] * l[i];
            }
            Assert.That(energy, Is.GreaterThan(0.1));

            playback.Dispose();
            Assert.That(pro96!.IsDisposed, Is.True);
        }
    }
}
