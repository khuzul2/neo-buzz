// Fork (docs/specs/mcp-server.md §12.3, §12.11, U4; AUD3-05): the per-machine setting for the manifest editor.
// When it is on, opening a machine that has no GUI of its own (a double click) shows its manifest
// editor instead of the plain parameter list; the list stays on the machine's menu (Parameters...).
// Retired for all machines that ship their own GUI (HasOwnGui == true): Available returns false for them.

using System;
using System.Collections.Concurrent;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using BuzzGUI.Common;
using BuzzGUI.Interfaces;
using ReBuzz.Core;

namespace ReBuzz.Agent
{
    internal static class ManifestEditorSettings
    {
        /// <summary>The settings key (under the app's registry root) holding one value per gear: 1 on, 0 off.</summary>
        public const string Key = "ManifestEditor";

        static readonly ConcurrentDictionary<string, bool> fileGuiCache = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Whether the gear has a manifest to make an editor from (not the Master, and never a machine that ships its own GUI).</summary>
        public static bool Available(IMachineDLL dll) =>
            dll?.Info != null && dll.Info.Type != MachineType.Master && !HasOwnGui(dll) && SongModel.Manifest(dll) != null;

        /// <summary>
        /// Whether the machine brings a GUI of its own (a GUI factory: the Neo editors).
        /// Inspects managed DLL metadata without calling <see cref="IMachineDLL.GUIFactory"/> before <see cref="MachineDLL.ManagedDLL"/>
        /// is loaded, avoiding permanently caching a null factory on unloaded DLLs.
        /// </summary>
        public static bool HasOwnGui(IMachineDLL dll)
        {
            if (dll == null) return false;
            try
            {
                if (dll is MachineDLL md && md.ManagedDLL == null)
                    return HasGuiFactoryOnDisk(md.Path, md.Name);
                return dll.GUIFactory != null;
            }
            catch (Exception)
            {
                return false;
            }
        }

        static bool HasGuiFactoryOnDisk(string path, string name)
        {
            if (string.IsNullOrEmpty(path)) return false;
            return fileGuiCache.GetOrAdd(path, p =>
            {
                try
                {
                    string dir = Path.GetDirectoryName(p);
                    if (!string.IsNullOrEmpty(dir) && !string.IsNullOrEmpty(name) && File.Exists(Path.Combine(dir, name + ".GUI.dll")))
                        return true;
                    if (!File.Exists(p)) return false;
                    using var fs = File.OpenRead(p);
                    using var pe = new PEReader(fs);
                    if (!pe.HasMetadata) return false;
                    var reader = pe.GetMetadataReader();
                    foreach (var trHandle in reader.TypeReferences)
                    {
                        var tr = reader.GetTypeReference(trHandle);
                        string typeName = reader.GetString(tr.Name);
                        if (typeName == "IMachineGUIFactory" || typeName == "MachineGUIFactoryDecl")
                            return true;
                    }
                }
                catch (Exception) { }
                return false;
            });
        }

        /// <summary>The default as a rule: the curated manifest editor wins a double click only for a machine with no GUI of
        /// its own; a machine with one keeps opening it (the editor stays on its menu).</summary>
        public static bool DefaultFor(bool curated, bool hasOwnGui) => curated && !hasOwnGui;

        /// <summary>On for a curated manifest of a machine with no GUI of its own, off for a draft, a generated one or a
        /// machine whose GUI holds its own editors (the Neo machines).</summary>
        public static bool Default(IMachineDLL dll) => DefaultFor(SongModel.Manifest(dll)?.IsCurated == true, HasOwnGui(dll));

        /// <summary>Whether opening the machine (a double click) shows its manifest editor rather than its parameter list.</summary>
        public static bool OpensEditor(IMachineDLL dll)
        {
            if (!Available(dll)) return false;
            return RegistryEx.Read(dll.Name, Default(dll) ? 1 : 0, Key) != 0;
        }

        public static void Set(IMachineDLL dll, bool on)
        {
            if (dll?.Name is { Length: > 0 } name) RegistryEx.Write(name, on ? 1 : 0, Key);
        }
    }
}
