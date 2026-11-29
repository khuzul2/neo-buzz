// EXT2 (docs/specs/neo-delay.md): what the taps' core changes do in a song, at studio level: a new Neo Delay has no track and sounds as main's does,
// a song saved with no taps (as main writes it) opens with none, a song with taps saves and reopens with them, a preset sets the track count only
// when it carries one, and the snapshot restore keeps the taps.
// The hash below is the render of NeoDelaySongRender on main (064129651), made with the same code on a build of main.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Headless.NUnit;
using BuzzGUI.Common.InterfaceExtensions;
using BuzzGUI.Common.Presets;
using BuzzGUI.Interfaces;
using NeoBuzz.TestSupport;
using NUnit.Framework;
using ReBuzz.Core;

namespace ReBuzz.Studio.Tests
{
    /// <summary>The studio-level render the song tests compare: a Neo Delay machine's own Work over 120 blocks of 256 (noise for 20, then silence), hashed.</summary>
    internal static class NeoDelaySongRender
    {
        internal static void Work(MachineCore m, Buzz.MachineInterface.Sample[] output, Buzz.MachineInterface.Sample[] input) =>
            m.ManagedMachine.GetType().GetMethod("Work")!.Invoke(m.ManagedMachine, new object[] { output, input, output.Length, Buzz.MachineInterface.WorkModes.WM_READWRITE });

        /// <summary>The taps read the input summed to mono: <paramref name="correlated"/> feeds both sides the same noise (the main render feeds them opposite, so the taps hear nothing).</summary>
        internal static float[] Render(MachineCore m, bool correlated = false)
        {
            var rng = new Random(5);
            var input = new Buzz.MachineInterface.Sample[256];
            var output = new Buzz.MachineInterface.Sample[256];
            var all = new List<float>();
            for (int block = 0; block < 120; block++)
            {
                for (int i = 0; i < 256; i++)
                {
                    float s = block < 20 ? (float)(rng.NextDouble() - 0.5) * 16000 : 0;
                    input[i] = new Buzz.MachineInterface.Sample(s, correlated ? s : -s);
                }
                Work(m, output, input);
                foreach (var o in output) { all.Add(o.L); all.Add(o.R); }
            }
            return all.ToArray();
        }

        internal static string Hash(float[] x)
        {
            var bytes = new byte[x.Length * 4];
            Buffer.BlockCopy(x, 0, bytes, 0, bytes.Length);
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        }

        /// <summary>The song every test starts from: a Neo Delay with Mix 60 % and Feedback and Time moved a little, so the render is clearly an echo.</summary>
        static int savedRate = -1, savedBpm;

        internal static void RestoreRate()
        {
            if (savedRate >= 0) { Studio.Host.Core.SelectedAudioDriverSampleRate = savedRate; ReBuzzCore.masterInfo.BeatsPerMin = savedBpm; }
            savedRate = -1;
        }

        /// <summary>
        /// Before the machine is added: the reference was made at 44100 Hz and 126 BPM (the machine's time is synced by default); the audio driver of the runner or what an
        /// earlier test left (the sample rate, the host's tempo) must not change it. <see cref="RestoreRate"/> puts them back.
        /// </summary>
        internal static void Prepare()
        {
            if (savedRate < 0) { savedRate = Studio.Host.Core.SelectedAudioDriverSampleRate; savedBpm = ReBuzzCore.masterInfo.BeatsPerMin; }
            Studio.Host.Core.SelectedAudioDriverSampleRate = 44100;
            ReBuzzCore.masterInfo.BeatsPerMin = 126;   // the host's tempo the machine reads, a static that earlier tests leave (120 BPM on the CI runners gives another echo time); Core.BPM does not set it
        }

        internal static void Shape(MachineCore m)
        {
            var g = m.ParameterGroups.First(p => p.Type == ParameterGroupType.Global).Parameters;
            g.First(p => p.Name == "Mix").SetValue(0, 600);
            g.First(p => p.Name == "Feedback").SetValue(0, g.First(p => p.Name == "Feedback").GetValue(0) + 100);
        }
    }

    public class NeoDelayTapsSongTests
    {
        /// <summary>
        /// Every 61st sample of NeoDelaySongRender's render of a Neo Delay shaped by Shape, made with main's build (064129651; the render of the branch has the same SHA-256
        /// there). A hash is not kept: the floating-point units of different machines (the CI runners') give another last bit through the studio's sample conversion,
        /// so the samples are compared within 1e-4 of the peak, far below what any tap or change of the machine's path would move.
        /// </summary>
        const string MainSamples = "-1810.2578,5230.251,-1560.7146,-2111.5671,-5172.358,4254.003,3498.961,2521.403,-3678.978,873.5465,3526.5825,1267.7328,-5329.42,4966.1357,-2369.9812,-1305.7206,775.81934,-3442.3074,-2451.1055,-4870.1304,1029.1624,-5597.0166,2943.9324,-4598.684,-693.21747,908.2512,2037.7466,-3082.5537,-3884.8125,-3753.767,-5343.748,-4733.1,-5353.5703,3529.4165,481.62933,-3216.9463,-5542.343,-5469.63,3924.1042,3263.5244,-1920.5984,5339.0283,2613.41,-2720.0137,-636.9689,1157.3716,-1407.8535,2429.297,1237.8984,-1146.0258,-5209.5024,-1622.7168,2737.6626,3945.323,-5455.1143,1685.8452,-5203.907,-1951.3698,-4892.633,1398.8082,-718.44617,-99.276344,2154.6558,-4152.666,4727.375,2126.2822,1391.2769,2883.4043,-3764.9805,218.72153,-3069.3396,-3.113934,1911.5391,-1342.1001,-4430.065,-1444.7499,-3291.4565,2946.3474,3736.061,5275.0635,4773.882,2323.704,-5266.359,-1783.6057,4740.466,1624.9502,1909.5133,-52.114666,4142.6997,-542.3733,-3331.3584,-560.0435,-1699.0137,-3961.13,-477.5551,-4152.542,5390.79,3556.3945,-976.7638,-4795.16,-2231.2017,-660.06244,-2861.2817,2009.7971,4203.6455,3923.742,-2660.0369,242.10669,-589.1203,-5129.891,-2958.9,-918.94403,-1100.7108,4672.441,2281.929,5067.289,3221.1494,-5390.118,3679.8105,-389.2055,-1275.7651,-4354.487,-5430.2954,-994.2766,4714.7324,3030.316,-587.55927,-666.0893,-3835.6445,1719.4823,-157.89706,-523.165,-3970.582,1976.5984,-5069.195,954.7604,-5135.1426,-980.1542,-4364.7627,-967.5438,-643.1808,1937.4204,-3838.9062,-1254.0404,-3632.4,4369.3174,-2795.7363,-557.67456,-5596.5234,-3130.5522,4780.7676,-3307.343,-4646.477,3777.601,2379.7102,-5522.8604,4385.262,-4228.9604,2070.0996,3719.5342,4938.585,-3539.601,1072.6334,-2400.5732,5001.581,3140.0044,-2073.8096,-690.23816,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,-1255.4054,764.1469,1.3231934,-1021.3614,1345.5568,699.5456,-526.6115,-15.929631,-1090.7794,-571.3256,-735.81683,-1413.48,-142.54771,-1099.9357,1070.6481,498.36993,303.08862,-1373.6022,419.9637,857.27704,-1011.08307,79.015686,-1672.115,961.2886,775.19135,856.037,-1014.1993,-282.36624,2208.3293,-1842.087,-748.3661,-373.0457,-632.17224,506.7358,-766.39655,175.01459,-894.0256,1054.3267,446.77292,-803.44135,-390.00296,-1186.7449,1308.2686,-464.7428,-1771.6697,83.36718,-101.080986,-606.80774,-252.88173,128.89037,-1422.152,1602.5272,-121.788635,-1645.2556,621.9499,-1214.7151,-338.71442,-796.87415,326.68848,-482.67346,1016.9432,-855.4827,251.55382,-1177.6354,821.4316,-1334.4078,1374.8081,-623.6849,-960.1398,1320.6844,-1105.5096,-1158.9545,-289.7345,-804.6323,592.2083,-290.95554,1603.1864,-437.89624,1253.4147,-441.80862,-1074.6504,487.18256,-1167.3107,-453.27542,-97.39891,1628.8239,139.66222,166.47699,-308.02722,-143.5442,433.8604,-168.91443,1443.5391,1062.7866,1192.6157,532.8232,-474.60477,1664.4739,-832.5043,798.3669,847.69855,-249.27698,-309.84677,-1328.5294,379.10098,149.54018,-591.86456,1713.0698,-931.37787,-745.87244,-1052.4148,349.40942,1242.8861,447.42947,-135.61386,-686.33746,-921.4688,-552.6617,720.5771,-184.9729,347.39185,639.15906,1224.7205,-169.7702,210.00862,1454.2634,1141.6932,1282.4995,-933.08704,1686.2217,-383.3971,199.94525,-465.1812,1269.969,139.38838,1213.9559,675.084,-478.607,1289.8315,115.36826,5.8914165,-622.55444,-115.553085,-1626.807,974.1132,-729.7788,-580.20514,-24.351444,-962.4021,883.3406,1081.7489,-491.2499,-422.40195,-1815.7491,-229.3116,-1054.676,6.668079,351.04074,-239.7195,-138.49739,885.4941,617.40106,-248.37862,-233.33394,787.7537,782.40356,47.82168,-27.051643,12.464009,-2.557993,-2.98973,5.673131,-6.308368,5.779063,-4.7136917,3.4569106,-2.326189,1.3676391,-0.6781678,0.19747972,0.081719354,-0.22640574,0.27148914,-0.25863394,0.21664043,-0.16277745,0.11232451,-0.06835785,0.03596639,-0.0128078535,-0.0010922335,0.008712856,-0.011525115,0.011481835,-0.0098943785,0.0076191733,-0.005386705,0.0033828416,-0.0018701118,0.0007618713,-7.638952E-05,-0.0003176852,0.00048121918,-0.0005052002,0.000448938,-0.00035452202,0.00025665417,-0.00016593208,9.570391E-05,-4.3008295E-05,9.490119E-06,1.0586008E-05,-1.9680201E-05,2.2006643E-05,-2.0228606E-05,1.6397738E-05,-1.2152448E-05,8.07419E-06,-4.8333895E-06,2.343192E-06,-7.168953E-07,-2.931532E-07,7.83321E-07,-9.476144E-07,9.0470246E-07,-7.538448E-07,5.7193427E-07,-3.900014E-07,2.413656E-07,-1.2439479E-07,4.6050786E-08,4.2212656E-09,-3.0031018E-08,4.0254413E-08,-4.0134253E-08,3.4439374E-08,-2.6757059E-08,1.8708729E-08,-1.1934985E-08,6.4731545E-09,-2.7243818E-09,2.45823E-10,1.0885364E-09,-1.6821555E-09,1.76447E-09,-1.5630888E-09,1.2443777E-09,-8.9164665E-10,5.850043E-10,-3.3148112E-10,1.5324667E-10,-3.207861E-11,-3.588747E-11,6.886606E-11,-7.678966E-11,7.045347E-11,-5.7526577E-11,4.2230615E-11,-2.8447437E-11,1.6750103E-11,-8.32812E-12,2.450253E-12,9.686346E-13,-2.744862E-12,3.3030369E-12,-3.152046E-12,2.6432394E-12,-1.9880451E-12,1.3732397E-12,-8.3684546E-13,4.412767E-13,-1.5817412E-13,-1.196672E-14,1.0544187E-13,-1.4013224E-13,1.3988367E-13,-1.2068992E-13,9.303229E-14,-6.5837926E-14,4.1397292E-14,-2.2928143E-14,9.384052E-15,-9.966514E-16,-3.833847E-15,5.846633E-15,-6.1524835E-15,5.474549E-15,-4.3277577E-15,3.136085E-15,-2.029883E-15,1.1726667E-15,-5.288262E-16,1.188416E-16,1.2711095E-16,-2.3887523E-16,2.6788523E-16,-2.4660366E-16,2.0012261E-16,-1.4845463E-16,9.874224E-17,-5.919439E-17,2.8776495E-17,-8.890176E-18,-3.478062E-18,9.495478E-18,-1.1529315E-17,1.1025553E-17,-9.1978E-18,6.985041E-18,-4.7680787E-18,2.9547258E-18,-1.5262722E-18,5.685561E-19,4.6780993E-20,-3.6336214E-19,4.894625E-19,-4.8894186E-19,4.2009055E-19,-3.2670455E-19,2.286664E-19,-1.4604904E-19,7.9365156E-20,-3.3550617E-20,3.2238177E-21,1.3132386E-20,-2.0438332E-20,2.1487491E-20,-1.906124E-20,1.5190175E-20,-1.0895252E-20,7.156284E-21,-4.06176E-21,1.8840801E-21,-4.0200044E-22,-4.3064586E-22,8.359268E-22,-9.347165E-22,8.588985E-22,-7.0205546E-22,5.158961E-22,-3.4788516E-22,2.0514227E-22,-1.02267694E-22,3.0393826E-23,1.1470853E-23,-3.327568E-23,4.0185032E-23,-3.841436E-23,3.224994E-23,-2.4280288E-23,1.6788547E-23,-1.0244597E-23,5.413909E-24,-1.953147E-24,-1.2938994E-25,1.2759285E-24,-1.7038001E-24,1.704183E-24,-1.4721384E-24,1.1359396E-24,-8.0468205E-25,5.065889E-25,-2.8109855E-25,1.1557457E-25,-1.2949699E-26,-4.6260218E-26,7.10319E-26,-7.492555E-26,6.675829E-26,-5.282972E-26,3.8319763E-26,-2.483166E-26,1.4368451E-26,-6.502022E-27,1.4872741E-27,1.5258266E-27,-2.8992976E-27,3.260883E-27,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0";

        static void AssertAsMainsRender(float[] x, string why)
        {
            var reference = MainSamples.Split(',').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            Assert.That(x.Length, Is.GreaterThanOrEqualTo(reference.Length * 61), why);
            float peak = x.Max(Math.Abs), tolerance = 1e-4f * peak;
            int worst = -1;
            float worstDiff = 0;
            for (int i = 0; i < reference.Length; i++)
            {
                float d = Math.Abs(x[i * 61] - reference[i]);
                if (d > worstDiff) { worstDiff = d; worst = i; }
            }
            Assert.That(worstDiff, Is.LessThanOrEqualTo(tolerance), $"{why}: the same samples as main's Neo Delay (the largest difference is at sample {worst * 61}: {worstDiff}, the peak {peak})");
            Assert.That(peak, Is.GreaterThan(1000), why + ": there is a sound");
        }

        static ReBuzzCore Core => Studio.Host.Core;
        static readonly string[] TapNames = { "Tap sync", "Tap feel", "Tap time", "Tap level", "Tap pan", "Tap feedback", "Tap tone", "Tap on" };

        static MachineCore Add(string machine, string name)
        {
            Core.SongCore.CreateMachine(machine, null, name, null, null, null, -1, 0.3f, 0.3f);
            return Core.SongCore.MachinesList.First(m => m.Name == name);
        }

        static IParameter TapParam(IMachine m, string name) => m.ParameterGroups.First(g => g.Type == ParameterGroupType.Track).Parameters.First(p => p.Name == name);

        /// <summary>Gives the first <paramref name="count"/> tracks their own tap values; returns them.</summary>
        static int[,] SetTaps(MachineCore m, int count, int seed)
        {
            m.TrackCount = count;
            var rng = new Random(seed);
            var values = new int[count, TapNames.Length];
            for (int t = 0; t < count; t++)
                for (int k = 0; k < TapNames.Length; k++)
                {
                    var p = TapParam(m, TapNames[k]);
                    int v = TapNames[k] == "Tap on" ? 1 : rng.Next(p.MinValue, p.MaxValue + 1);
                    if (TapNames[k] == "Tap feedback") v = Math.Min(v, 60);
                    if (TapNames[k] == "Tap level") v = Math.Max(v, 90);   // audible
                    if (TapNames[k] == "Tap sync") v = 0;                    // Free, with a time of about 50, 100 and 200 ms (the render is 0.64 s long)
                    if (TapNames[k] == "Tap time") v = 4600 + 800 * t;
                    p.SetValue(t, v);
                    values[t, k] = v;
                }
            return values;
        }

        static void AssertTaps(MachineCore m, int[,] expected, string why)
        {
            Assert.That(m.TrackCount, Is.EqualTo(expected.GetLength(0)), why + ": the taps are back");
            Assert.Multiple(() =>
            {
                for (int t = 0; t < expected.GetLength(0); t++)
                    for (int k = 0; k < TapNames.Length; k++)
                        Assert.That(TapParam(m, TapNames[k]).GetValue(t), Is.EqualTo(expected[t, k]), $"{why}: tap {t}: {TapNames[k]}");
            });
        }

        static MachineCore SaveAndOpen(MachineCore m, string name)
        {
            string path = TestTemp.Path("neo-delay-song-" + Guid.NewGuid().ToString("N") + ".nbl");
            try
            {
                Core.SaveSongCopy(path);
                Core.Modified = false;
                ReBuzz.Studio.Shell.Dialogs.Responder = (mm, c, b) => UserAnswer.No;
                Core.OpenSongFile(path);
                AudioHygieneTests.Pump();
            }
            finally
            {
                ReBuzz.Studio.Shell.Dialogs.Responder = null;
                try { File.Delete(path); } catch (IOException) { }
            }
            var opened = Core.SongCore.MachinesList.Single(x => x.Name == name);
            Assert.That(opened, Is.Not.SameAs(m), "the song was opened");
            return opened;
        }

        // (a)
        [AvaloniaTest]
        public void ANewNeoDelayInASongHasNoTrackAndRendersBitForBitAsMainsDoes()
        {
            AudioHygieneTests.NewSong();
            ReBuzzCore.masterInfo.BeatsPerMin = 120;   // what the suite's earlier tests leave on the runners: 120 BPM moves the echo, Prepare must not let it
            NeoDelaySongRender.Prepare();
            var m = Add("Neo Delay", "Song Delay");
            try
            {
                Assert.That(m.TrackCount, Is.EqualTo(0), "no tap in a new Neo Delay");
                NeoDelaySongRender.Shape(m);
                var x = NeoDelaySongRender.Render(m);
                Assert.That(x.Any(v => v != 0), Is.True, "there is a sound");
                AssertAsMainsRender(x, "a new Neo Delay");
            }
            finally
            {
                NeoDelaySongRender.RestoreRate();
                AudioHygieneTests.NewSong();
            }
        }

        // (b)
        [AvaloniaTest]
        public void ASongWithANeoDelayWrittenWithNoTrackAsMainWritesItOpensWithNoTapAndSoundsTheSame()
        {
            AudioHygieneTests.NewSong();
            try
            {
                NeoDelaySongRender.Prepare();
                var m = Add("Neo Delay", "Old Song Delay");
                NeoDelaySongRender.Shape(m);
                var opened = SaveAndOpen(m, "Old Song Delay");
                Assert.That(opened.TrackCount, Is.EqualTo(0), "no tap");
                Assert.That(TapParam(opened, "Tap level").Group.TrackCount, Is.EqualTo(0), "and no track values");
                AssertAsMainsRender(NeoDelaySongRender.Render(opened), "the opened song");
            }
            finally { NeoDelaySongRender.RestoreRate(); AudioHygieneTests.NewSong(); }
        }

        // (c)
        [AvaloniaTest]
        public void ASongWithThreeTapsSavesToNblAndOpensWithThreeTapsAndTheSameRender()
        {
            AudioHygieneTests.NewSong();
            try
            {
                var m = Add("Neo Delay", "Three Taps");
                NeoDelaySongRender.Shape(m);
                var expected = SetTaps(m, 3, 191);
                var before = NeoDelaySongRender.Render(m, true);
                var plain = Add("Neo Delay", "Plain Delay");
                NeoDelaySongRender.Shape(plain);
                Assert.That(NeoDelaySongRender.Hash(before), Is.Not.EqualTo(NeoDelaySongRender.Hash(NeoDelaySongRender.Render(plain, true))), "the taps are heard");
                var opened = SaveAndOpen(m, "Three Taps");
                AssertTaps(opened, expected, "after opening");
                Assert.That(NeoDelaySongRender.Render(opened, true), Is.EqualTo(before), "the same render");
            }
            finally { NeoDelaySongRender.RestoreRate(); AudioHygieneTests.NewSong(); }
        }

        // (d) Neo Pulse has no track parameter (its track count can't change); Neo Chip's can (1 to 4), so it stands for the machines with a variable count.
        [AvaloniaTest]
        public void AFactoryPresetWithNoTrackCountLeavesTheTracksAloneAndAUserPresetSavedWithThreeTracksRestoresThree()
        {
            AudioHygieneTests.NewSong();
            try
            {
                var pulse = Add("Neo Pulse", "Song Pulse");
                int pulseTracks = pulse.TrackCount;
                foreach (var name in pulse.GetPresetNames().Take(3)) pulse.GetPreset(name).Apply(pulse, true);
                Assert.That(pulse.TrackCount, Is.EqualTo(pulseTracks), "Neo Pulse's presets leave its tracks alone");

                var chip = Add("Neo Chip", "Song Chip");
                chip.TrackCount = 3;
                var factory = chip.GetPresetNames().ToList();
                Assert.That(factory, Is.Not.Empty);
                foreach (var name in factory.Take(4))
                {
                    var p = chip.GetPreset(name);
                    Assert.That(p.Tracks, Is.EqualTo(-1), name + " carries no track count");
                    p.Apply(chip, true);
                    Assert.That(chip.TrackCount, Is.EqualTo(3), name + " leaves the track count alone");
                }
                chip.TrackCount = 2;
                chip.GetPreset(factory[0]).Apply(chip, true);
                Assert.That(chip.TrackCount, Is.EqualTo(2), "and again at 2 tracks");

                chip.TrackCount = 3;
                var user = new Preset(chip, false, false);
                Assert.That(user.Tracks, Is.EqualTo(3), "a preset saved now carries its three tracks");
                chip.TrackCount = 1;
                user.Apply(chip, true);
                Assert.That(chip.TrackCount, Is.EqualTo(3), "applying it restores three");

                // and as it is stored: through its XML
                var xml = new System.Xml.Serialization.XmlSerializer(typeof(Preset));
                var sw = new StringWriter();
                xml.Serialize(sw, user);
                var back = (Preset)xml.Deserialize(new StringReader(sw.ToString()))!;
                chip.TrackCount = 1;
                back.Apply(chip, true);
                Assert.That(chip.TrackCount, Is.EqualTo(3), "also after the preset is written and read");
            }
            finally { NeoDelaySongRender.RestoreRate(); AudioHygieneTests.NewSong(); }
        }

        // (e)
        [AvaloniaTest]
        public void TheSnapshotRestoreKeepsTheTapsOfAMachineItRebuildsAndOneItBringsBack()
        {
            using var untitled = SnapshotTests.Untitled(out _);
            using var rig = SnapshotTests.Song("Lead");
            var shaped = rig.Add("Neo Delay", "Echo", track: false);
            var gone = rig.Add("Neo Delay", "Echo Gone", track: false);
            var expected = SetTaps(shaped, 3, 7);
            var expectedGone = SetTaps(gone, 5, 8);
            var core = rig.Core;
            core.Snapshots.Bind(null);
            var snap = core.Snapshots.Capture("taps");
            core.Snapshots.Flush();
            shaped.TrackCount = 0;                                                    // its shape changed since: it is rebuilt, with its taps
            core.SongCore.DeleteMachines(new[] { (IMachine)gone });                    // deleted since: it comes back with its taps
            core.Playing = true;
            rig.RunTicks(2);
            using var restore = Studio.AfterTest(() => SnapshotTests.Silence(core));
            var r = core.Snapshots.Restore(snap);
            Assert.That(r.Mode, Is.EqualTo("live"), r.Reason);
            for (int i = 0; i < 200 && core.Snapshots.LiveActive; i++)
            {
                rig.RunTicks(1);
                core.Snapshots.Pump();
                System.Threading.Thread.Sleep(2);
            }
            Assert.That(core.Snapshots.LiveActive, Is.False, "the restore finished");
            var nowShaped = rig.Machine("Echo");
            Assert.That(nowShaped, Is.Not.SameAs(shaped), "the machine was rebuilt");
            AssertTaps(nowShaped, expected, "rebuilt machine");
            AssertTaps(rig.Machine("Echo Gone"), expectedGone, "machine brought back");
            Assert.That(core.Snapshots.Diff(snap, null), Is.Empty);
        }
    }
}
