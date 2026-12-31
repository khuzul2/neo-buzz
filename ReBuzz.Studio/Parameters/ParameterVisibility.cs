// Fork (docs/specs/studio-mvp.md S2): which parameters the parameter window hides, per machine
// type, ported from the WPF window's ParameterWindowProperties: the same XML file
// (ParameterWindowProperties.xml), in the studio's settings folder instead of %AppData%\ReBuzz.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Serialization;
using BuzzGUI.Interfaces;
using ReBuzz.Studio.Shell;

namespace ReBuzz.Studio.Parameters
{
    [XmlRoot("ParameterWindowProperties")]
    public sealed class ParameterVisibility
    {
        public List<Machine> Machines;

        static readonly object gate = new();
        static ParameterVisibility properties;
        static Dictionary<string, HashSet<(ParameterGroupType Type, string Name)>> hiddenIndex;

        /// <summary>The file (tests may point it elsewhere); default: the settings folder's.</summary>
        internal static string FilePath { get; set; }

        static string PathNow => FilePath ?? Path.Combine(
            StudioHost.Current?.SettingsFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ReBuzz"),
            "ParameterWindowProperties.xml");

        public static bool IsVisible(IParameter param)
        {
            if (param?.Group == null || string.IsNullOrEmpty(param.Name)) return true;
            string dllName = param.Group.Machine?.DLL?.Name;
            if (string.IsNullOrEmpty(dllName)) return true;
            lock (gate)
            {
                LoadLocked();
                return !(hiddenIndex != null
                    && hiddenIndex.TryGetValue(dllName, out var set)
                    && set.Contains((param.Group.Type, param.Name)));
            }
        }

        public static void SetVisible(IParameter param, bool visible)
        {
            if (param?.Group == null || param.Group.Type == ParameterGroupType.Input || string.IsNullOrEmpty(param.Name)) return;
            string dllName = param.Group.Machine?.DLL?.Name;
            if (string.IsNullOrEmpty(dllName)) return;
            lock (gate)
            {
                LoadLocked();
                var machine = properties.Machines.FirstOrDefault(m => m != null && m.Dll == dllName);
                if (machine == null)
                {
                    if (visible) return;
                    properties.Machines.Add(machine = new Machine { Dll = dllName, ParameterGroups = new List<ParameterGroup>() });
                }
                machine.ParameterGroups ??= new List<ParameterGroup>();
                var group = machine.ParameterGroups.FirstOrDefault(g => g != null && g.Type == param.Group.Type);
                if (group == null)
                {
                    if (visible) return;
                    machine.ParameterGroups.Add(group = new ParameterGroup { Type = param.Group.Type, Parameters = new List<Parameter>() });
                }
                group.Parameters ??= new List<Parameter>();
                bool hadHidden = group.Parameters.Any(p => p != null && p.Name == param.Name && !p.IsVisible);
                if (!visible)
                {
                    if (hadHidden) return;
                    group.Parameters.RemoveAll(p => p == null || p.Name == param.Name);
                    group.Parameters.Add(new Parameter { Name = param.Name, IsVisible = false });
                }
                else
                {
                    int removed = 0;
                    foreach (var m in properties.Machines.Where(m => m != null && m.Dll == dllName))
                        if (m.ParameterGroups != null)
                            foreach (var g in m.ParameterGroups.Where(g => g != null && g.Type == param.Group.Type))
                                if (g.Parameters != null)
                                    removed += g.Parameters.RemoveAll(p => p != null && p.Name == param.Name);
                    if (removed == 0) return;
                }
                RebuildIndexLocked();
                SaveLocked();
            }
        }

        /// <summary>Forgets what was read (tests).</summary>
        internal static void Reset()
        {
            lock (gate)
            {
                properties = null;
                hiddenIndex = null;
            }
        }

        static void LoadLocked()
        {
            if (properties != null) return;
            try
            {
                using var fs = File.OpenRead(PathNow);
                properties = (ParameterVisibility)new XmlSerializer(typeof(ParameterVisibility)).Deserialize(XmlReader.Create(fs));
            }
            catch (Exception)
            {
                properties = null;
            }
            properties ??= new ParameterVisibility();
            properties.Machines ??= new List<Machine>();
            RebuildIndexLocked();
        }

        static void RebuildIndexLocked()
        {
            var idx = new Dictionary<string, HashSet<(ParameterGroupType, string)>>(StringComparer.Ordinal);
            if (properties?.Machines != null)
            {
                foreach (var m in properties.Machines)
                {
                    if (string.IsNullOrEmpty(m?.Dll) || m.ParameterGroups == null) continue;
                    foreach (var g in m.ParameterGroups)
                    {
                        if (g?.Parameters == null) continue;
                        foreach (var p in g.Parameters)
                        {
                            if (p == null || string.IsNullOrEmpty(p.Name) || p.IsVisible) continue;
                            if (!idx.TryGetValue(m.Dll, out var set))
                                idx[m.Dll] = set = new HashSet<(ParameterGroupType, string)>();
                            set.Add((g.Type, p.Name));
                        }
                    }
                }
            }
            hiddenIndex = idx;
        }

        static void SaveLocked()
        {
            try
            {
                string dir = Path.GetDirectoryName(PathNow);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                using var fs = File.Create(PathNow);
                using var w = XmlWriter.Create(fs, new XmlWriterSettings { NamespaceHandling = NamespaceHandling.OmitDuplicates, Indent = true });
                new XmlSerializer(typeof(ParameterVisibility)).Serialize(w, properties);
            }
            catch (Exception e)
            {
                StudioHost.Current?.Log("Couldn't save the hidden parameters: " + e.Message);
            }
        }

        public sealed class Machine
        {
            [XmlAttribute]
            public string Dll;
            public List<ParameterGroup> ParameterGroups;
        }

        public sealed class ParameterGroup
        {
            [XmlAttribute]
            public ParameterGroupType Type;
            public List<Parameter> Parameters;
        }

        public sealed class Parameter
        {
            [XmlAttribute]
            public string Name;
            [XmlAttribute]
            public bool IsVisible;
        }
    }
}
