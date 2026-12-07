using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using NeoBuzz.Wave;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// Fork (AUD2 CR21, extra from CR18): each table bank has one builder thread, started by its type initialiser. Neo Wave's constructor runs it, so the
    /// audio thread's first Get of a table only asks the builder: no allocation, no thread.
    /// </summary>
    [TestFixture]
    public class NeoWaveFirstGetTests
    {
        /// <summary>The bytes the audio thread's first Get of every table allocates, in a copy of the engines whose Tables nobody has touched (the constructor's part is optional).</summary>
        static long FirstGets(bool constructorTouchedTables)
        {
            // A second copy of the engines in an assembly load context of its own: its statics are its own.
            var context = new AssemblyLoadContext("cr21-fresh-tables-" + constructorTouchedTables, isCollectible: false);
            var assembly = context.LoadFromAssemblyPath(typeof(Tables).Assembly.Location);
            var tables = assembly.GetType("NeoBuzz.Wave.Tables");
            Assert.That(tables, Is.Not.SameAs(typeof(Tables)), "a fresh copy");
            var get = (Func<int, object>)Delegate.CreateDelegate(typeof(Func<int, object>), tables.GetMethod("Get"));
            int count = Tables.Names.Length;
            if (constructorTouchedTables) RuntimeHelpers.RunClassConstructor(tables.TypeHandle);   // what the machine's constructor does
            long before = GC.GetAllocatedBytesForCurrentThread();        // starting a thread allocates its Thread object here
            for (int i = 0; i < count; i++) get(i);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        [Test]
        public void AfterTheConstructorHasTouchedTablesTheFirstGetOnTheAudioThreadAllocatesNothingAndStartsNoThread()
        {
            Assert.That(FirstGets(constructorTouchedTables: true), Is.EqualTo(0), "bytes the audio thread's first Get of each unbuilt table allocated");
        }

        [Test]
        public void WithoutThatTouchTheFirstGetStartsTheThread()
        {
            Assert.That(FirstGets(constructorTouchedTables: false), Is.GreaterThan(0), "the control: the first Get itself runs the initialiser, which starts the builder thread");
        }

        [Test]
        public void NeoWavesConstructorTouchesTheTablesBeforeAnyAudioThreadAsks()
        {
            string root = TestContext.CurrentContext.TestDirectory;
            while (root != null && !Directory.Exists(Path.Combine(root, "Machines", "NeoWave"))) root = Path.GetDirectoryName(root);
            var text = File.ReadAllText(Path.Combine(root, "Machines", "NeoWave", "NeoWave.cs"));
            int ctor = text.IndexOf("public NeoWaveMachine(", StringComparison.Ordinal);
            int end = text.IndexOf("internal WaveEngine Engine", ctor, StringComparison.Ordinal);
            Assert.That(ctor, Is.GreaterThan(0));
            Assert.That(text.Substring(ctor, end - ctor), Does.Contain("RunClassConstructor(typeof(Tables).TypeHandle)"), "the constructor runs the bank's type initialiser");
        }
    }
}
