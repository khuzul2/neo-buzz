// Fork (UX51 of #303): the ratchets are closed. UX51 deleted every baseline (Ux/Baselines/) and the loader each check had, so each
// check is a hard failure; BaselinesTests says no baseline file comes back, and the repository root is found here, once.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Headless.NUnit;

namespace ReBuzz.Studio.Tests.Ux
{
    internal static class UxBaseline
    {
        /// <summary>The folder of the repository that holds ReBuzz.sln, found above the test's output; null if there is none.</summary>
        internal static string RepoRoot()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "ReBuzz.sln"))) return dir.FullName;
            return null;
        }

        internal static string Folder(string root) => Path.Combine(root, "ReBuzz.Studio.Tests", "Ux", "Baselines");
    }

    [TestFixture]
    public class BaselinesTests
    {
        // An AvaloniaTest like the rest of this folder: a plain test that sorts before them starts the headless session on the wrong thread.
        [AvaloniaTest]
        public void NoBaselineIsLeft()
        {
            string root = UxBaseline.RepoRoot();
            Assert.That(root, Is.Not.Null, "the repo root (ReBuzz.sln) is above the test's output");
            string folder = UxBaseline.Folder(root);
            var left = Directory.Exists(folder) ? Directory.GetFiles(folder).Select(Path.GetFileName).ToList() : new List<string>();
            Assert.That(left, Is.Empty, "every check is a hard failure (UX51): fix the violations, do not baseline them");
        }
    }
}
