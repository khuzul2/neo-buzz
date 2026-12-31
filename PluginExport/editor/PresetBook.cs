// The factory presets of an exported machine: Generated/Presets/<plug-in>.txt (tools/gen-plugin-export.py, from the machine's .prs.xml), embedded in the
// library and read when its editor opens.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace NeoExport
{
    internal sealed class PluginPreset
    {
        public string Name, Group, Short;
        public int[] Raw;
        /// <summary>What the preset keeps besides the parameters (Neo Patch's patch), as blocks of PluginData; null: nothing.</summary>
        public Dictionary<string, string> Data;
    }

    internal sealed class PresetBook
    {
        const string Dash = " \u2014 ";
        public string[] Names = Array.Empty<string>();
        public readonly List<PluginPreset> List = new List<PluginPreset>();

        public static PresetBook For(string pluginId)
        {
            var book = new PresetBook();
            using var s = typeof(PresetBook).Assembly.GetManifestResourceStream("presets/" + pluginId.Replace("org.neobuzz.", ""));
            if (s == null) return book;
            using var r = new StreamReader(s);
            int[] common = null;
            for (string line = r.ReadLine(); line != null; line = r.ReadLine())
            {
                var f = line.Split('\t');
                switch (f[0])
                {
                    case "N": book.Names = f[1..]; break;
                    case "B": common = f[1..].Select(Int).ToArray(); break;
                    case "P":
                    {
                        var p = new PluginPreset { Name = f[1], Raw = (int[])common.Clone() };
                        // As the app groups them: by what stands before the dash or a colon.
                        int at = p.Name.IndexOf(Dash, StringComparison.Ordinal), skip = Dash.Length;
                        if (at < 0) { at = p.Name.IndexOf(':'); skip = 1; }
                        p.Group = at > 0 ? p.Name[..at].Trim() : "";
                        p.Short = at > 0 ? p.Name[(at + skip)..].Trim() : p.Name;
                        foreach (var x in f[2].Split(' ', StringSplitOptions.RemoveEmptyEntries)) { int e = x.IndexOf('='); p.Raw[Int(x[..e])] = Int(x[(e + 1)..]); }
                        book.List.Add(p);
                        break;
                    }
                    case "D": (book.List[^1].Data ??= new Dictionary<string, string>())[f[1]] = f[2]; break;
                }
            }
            return book;
        }

        static int Int(string s) => int.Parse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
    }
}
