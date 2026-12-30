// The system's own file dialogs and message box for the editors in a plug-in. The kit asks Avalonia's window for them (EditorFiles, MessageBox), but a plug-in's
// editor has no window of its own: it draws offscreen into the host's. Modal, on the host's main thread, as plug-ins do.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using NeoBuzz.Editor;

namespace NeoExport
{
    internal static unsafe class FileDialogs
    {
        /// <summary>A dialog is up: the host's timer keeps running under it, and the editor must not draw into itself.</summary>
        public static bool Busy { get; private set; }
        /// <summary>Tests: the answer instead of a dialog.</summary>
        public static Func<string, string> TestOpen;

        public static void Install()
        {
            EditorFiles.NativeOpen = (title, filter) => Modal(() => TestOpen != null ? TestOpen(title) : Pick(title, filter, null));
            EditorFiles.NativeSave = (title, filter, name) => Modal(() => Pick(title, filter, name ?? ""));
            MessageBox.Native = (text, caption) => Modal(() => { Message(text, string.IsNullOrEmpty(caption) ? "NeoBuzz Live" : caption); return null; });
        }

        static string Modal(Func<string> f)
        {
            if (Busy) return null;
            Busy = true;
            try { return f(); }
            catch (Exception) { return null; }
            finally { Busy = false; }
        }

        /// <summary>"Name (*.ext)|*.ext;*.ext2|…": the patterns, without the ones that take any file.</summary>
        static List<string> Extensions(string filter)
        {
            var parts = (filter ?? "").Split('|');
            var l = new List<string>();
            for (int i = 1; i < parts.Length; i += 2) foreach (var p in parts[i].Split(';')) { var e = p.Trim().TrimStart('*', '.'); if (e.Length > 0 && e != "*" && !l.Contains(e)) l.Add(e); }
            return l;
        }

        static string Pick(string title, string filter, string saveAs)
        {
            if (OperatingSystem.IsWindows()) return PickWindows(title, filter, saveAs);
            if (OperatingSystem.IsMacOS()) return PickMac(title, filter, saveAs);
            return null;
        }

        static void Message(string text, string caption)
        {
            if (OperatingSystem.IsWindows()) MessageBoxW(GetActiveWindow(), text ?? "", caption, 0x40);
            else if (OperatingSystem.IsMacOS())
            {
                var a = Send(Send(objc_getClass("NSAlert"), Sel("alloc")), Sel("init"));
                Send(a, Sel("setMessageText:"), Str(caption)); Send(a, Sel("setInformativeText:"), Str(text ?? ""));
                Send(a, Sel("runModal")); Send(a, Sel("release"));
            }
            else Console.Error.WriteLine(caption + ": " + text);
        }

        // ---------------------------------------------------------------- Windows
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct OpenFileName
        {
            public int Size; public IntPtr Owner, Instance; public char* Filter; public char* CustomFilter; public int MaxCustFilter, FilterIndex;
            public char* File; public int MaxFile; public char* FileTitle; public int MaxFileTitle; public char* InitialDir; public char* Title;
            public int Flags; public short FileOffset, FileExtension; public char* DefExt; public IntPtr CustData, Hook; public char* TemplateName; public IntPtr Reserved; public int Reserved2, FlagsEx;
        }
        [DllImport("comdlg32.dll", ExactSpelling = true)] static extern int GetOpenFileNameW(OpenFileName* o);
        [DllImport("comdlg32.dll", ExactSpelling = true)] static extern int GetSaveFileNameW(OpenFileName* o);
        [DllImport("user32.dll", ExactSpelling = true)] static extern IntPtr GetActiveWindow();
        [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] static extern int MessageBoxW(IntPtr h, string text, string caption, uint type);

        static string PickWindows(string title, string filter, string saveAs)
        {
            const int Max = 4096;
            var file = stackalloc char[Max]; new Span<char>(file, Max).Clear();
            if (!string.IsNullOrEmpty(saveAs)) saveAs.AsSpan(0, Math.Min(saveAs.Length, Max - 1)).CopyTo(new Span<char>(file, Max));
            string f = (filter ?? "").Replace('|', '\0') + "\0\0", ext = saveAs != null ? Extensions(filter).FirstOrDefault() : null;
            fixed (char* pf = f, pt = title, pe = ext)
            {
                // OFN_EXPLORER | OFN_NOCHANGEDIR, and OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST to open, OFN_OVERWRITEPROMPT to save
                var o = new OpenFileName { Size = sizeof(OpenFileName), Owner = GetActiveWindow(), Filter = pf, FilterIndex = 1, File = file, MaxFile = Max, Title = pt, DefExt = pe, Flags = 0x80000 | 0x8 | (saveAs == null ? 0x1000 | 0x800 : 0x2) };
                return (saveAs == null ? GetOpenFileNameW(&o) : GetSaveFileNameW(&o)) != 0 ? new string(file) : null;
            }
        }

        // ---------------------------------------------------------------- macOS
        const string ObjC = "/usr/lib/libobjc.A.dylib";
        [DllImport(ObjC)] static extern IntPtr objc_getClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
        [DllImport(ObjC)] static extern IntPtr sel_registerName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern IntPtr Send(IntPtr o, IntPtr s);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern IntPtr Send(IntPtr o, IntPtr s, IntPtr a);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern IntPtr SendBool(IntPtr o, IntPtr s, byte a);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] static extern nint SendInt(IntPtr o, IntPtr s);
        static IntPtr Sel(string s) => sel_registerName(s);
        static IntPtr Str(string s)
        {
            var b = Marshal.StringToCoTaskMemUTF8(s);
            var r = Send(objc_getClass("NSString"), Sel("stringWithUTF8String:"), b);
            Marshal.FreeCoTaskMem(b);
            return r;
        }

        static string PickMac(string title, string filter, string saveAs)
        {
            var p = Send(objc_getClass(saveAs == null ? "NSOpenPanel" : "NSSavePanel"), Sel(saveAs == null ? "openPanel" : "savePanel"));
            if (p == IntPtr.Zero) return null;
            Send(p, Sel("setMessage:"), Str(title ?? ""));
            if (saveAs == null) { SendBool(p, Sel("setCanChooseFiles:"), 1); SendBool(p, Sel("setCanChooseDirectories:"), 0); SendBool(p, Sel("setAllowsMultipleSelection:"), 0); }
            else if (saveAs.Length > 0) Send(p, Sel("setNameFieldStringValue:"), Str(saveAs));
            var types = Send(objc_getClass("NSMutableArray"), Sel("array"));
            foreach (var e in Extensions(filter)) Send(types, Sel("addObject:"), Str(e));
            if (SendInt(types, Sel("count")) > 0) Send(p, Sel("setAllowedFileTypes:"), types);
            if (SendInt(p, Sel("runModal")) != 1) return null;           // NSModalResponseOK
            return Marshal.PtrToStringUTF8(Send(Send(Send(p, Sel("URL")), Sel("path")), Sel("UTF8String")));
        }
    }
}
