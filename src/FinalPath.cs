using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LlamaGui {
    // Windows gives the final path of an open folder: every link and junction in the path is
    // followed, also one in a parent folder, and short names and letter case are made the real ones.
    public class FinalPath {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFinalPathNameByHandleW(Microsoft.Win32.SafeHandles.SafeFileHandle handle, System.Text.StringBuilder path, uint size, uint flags);

        public static string Get(string dir) {
            // access 0 (attributes only), share all, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS (needed for a folder)
            using (var h = CreateFileW(dir, 0, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero)) {
                if (h.IsInvalid) return null;
                var sb = new System.Text.StringBuilder(1024);
                uint n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
                if (n == 0) return null;
                if (n > sb.Capacity) { sb = new System.Text.StringBuilder((int)n + 1); if (GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0) == 0) return null; }
                string p = sb.ToString();
                if (p.StartsWith(@"\\?\UNC\")) return @"\\" + p.Substring(8);
                if (p.StartsWith(@"\\?\")) return p.Substring(4);
                return p;
            }
        }
    }

    // Borrow the caller's open file for one rename. Later checks never set a date.
    public sealed class MoveProof {
        [StructLayout(LayoutKind.Sequential)]
        struct Identity {
            public ulong Volume, Low, High;

            public bool Same(Identity other) {
                return Volume == other.Volume && Low == other.Low && High == other.High;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Basic {
            public long Created, Accessed, Written, Changed;
            public uint Attributes;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Standard {
            public long Allocation, Length;
            public uint Links;
            public byte PendingDelete, Directory;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, System.Text.StringBuilder path, uint size, uint flags);

        [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx")]
        static extern bool ReadId(SafeFileHandle file, int kind, out Identity value, int size);

        [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx")]
        static extern bool ReadBasic(SafeFileHandle file, int kind, out Basic value, int size);

        [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx")]
        static extern bool ReadStandard(SafeFileHandle file, int kind, out Standard value, int size);

        [DllImport("kernel32.dll")]
        static extern bool SetFileTime(SafeFileHandle file, ref long created, IntPtr accessed, IntPtr written);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern bool GetVolumeInformationByHandleW(SafeFileHandle file, IntPtr label, uint labelSize,
            IntPtr serial, IntPtr longestName, IntPtr flags, System.Text.StringBuilder name, uint size);

        // Only a missing child lets us try its parent. An unreadable folder can be on another volume.
        public static string DirectoryFileSystem(string path, out bool hasId) {
            hasId = false;
            if (string.IsNullOrEmpty(path) || path.IndexOf('\0') >= 0 || !System.IO.Path.IsPathFullyQualified(path) ||
                path.StartsWith(@"\\.\", StringComparison.Ordinal) || path.StartsWith(@"\\?\", StringComparison.Ordinal)) return null;
            try {
                if (path != System.IO.Path.GetFullPath(path)) return null;
                bool unc = path.StartsWith(@"\\", StringComparison.Ordinal);
                string root = System.IO.Path.GetPathRoot(path);
                var invalid = System.IO.Path.GetInvalidFileNameChars();
                foreach (string part in path.Substring(unc ? 2 : root.Length).Split('\\')) {
                    if (part.Length > 255 || part.IndexOfAny(invalid) >= 0 || part.EndsWith(".", StringComparison.Ordinal) ||
                        part.EndsWith(" ", StringComparison.Ordinal)) return null;
                }
                while (path != null) {
                    try {
                        if ((System.IO.File.GetAttributes(path) & System.IO.FileAttributes.Directory) == 0) return null;
                        break;
                    } catch (System.IO.IOException error) {
                        if (!(error is System.IO.FileNotFoundException || error is System.IO.DirectoryNotFoundException)) return null;
                        path = System.IO.Path.GetDirectoryName(path);
                    }
                }
                if (path == null) return null;
                // Follow a mounted folder. Ask the same open directory for the name and FileIdInfo.
                path = unc ? @"\\?\UNC\" + path.Substring(2) : @"\\?\" + path;
                const uint readAttributes = 0x80, shareAll = 7, existing = 3, backupSemantics = 0x02000000;
                using (var folder = CreateFileW(path, readAttributes, shareAll, IntPtr.Zero, existing, backupSemantics, IntPtr.Zero)) {
                    Standard info;
                    if (folder.IsInvalid || !ReadStandard(folder, 1, out info, Marshal.SizeOf(typeof(Standard))) ||
                        info.Directory == 0 || info.PendingDelete != 0) return null;
                    var name = new System.Text.StringBuilder(261);
                    if (!GetVolumeInformationByHandleW(folder, IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                        name, (uint)name.Capacity) || name.Length == 0) return null;
                    Identity id;
                    hasId = ReadId(folder, 18, out id, Marshal.SizeOf(typeof(Identity))) && (id.Low != 0 || id.High != 0);
                    return name.ToString();
                }
            } catch (System.IO.IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (ArgumentException) { return null; }
            catch (NotSupportedException) { return null; }
        }

        struct Facts {
            public Identity Id;
            public long Length, Written, Created;

            public bool Stable(Facts other) {
                return Length == other.Length && Written == other.Written;
            }
        }

        static bool Read(SafeFileHandle file, out Facts facts) {
            facts = new Facts();
            if (file == null || file.IsClosed || file.IsInvalid) return false;
            try {
                Basic dates;
                Standard info;
                if (!ReadBasic(file, 0, out dates, Marshal.SizeOf(typeof(Basic))) ||
                    (dates.Attributes & 0x410) != 0 || // directory or reparse point
                    !ReadStandard(file, 1, out info, Marshal.SizeOf(typeof(Standard))) ||
                    info.Directory != 0 || info.PendingDelete != 0 || info.Links != 1 ||
                    !ReadId(file, 18, out facts.Id, Marshal.SizeOf(typeof(Identity))) ||
                    (facts.Id.Low == 0 && facts.Id.High == 0)) return false;
                facts.Length = info.Length;
                facts.Written = dates.Written;
                facts.Created = dates.Created;
                return true;
            } catch (ObjectDisposedException) { return false; }
        }

        static string Name(SafeFileHandle file) {
            var path = new System.Text.StringBuilder(32768);
            uint count;
            try { count = GetFinalPathNameByHandleW(file, path, (uint)path.Capacity, 0); }
            catch (ObjectDisposedException) { return null; }
            if (count < 7 || count >= path.Capacity) return null;
            string name = path.ToString();
            // A named stream can share the file ID of the main data.
            return name.IndexOf(':', 6) < 0 ? name : null;
        }

        static SafeFileHandle Open(string path, bool correct, bool cleanup = false) {
            if (string.IsNullOrEmpty(path) || path.IndexOf('\0') >= 0 || !System.IO.Path.IsPathFullyQualified(path)) return null;
            if (!path.StartsWith(@"\\?\", StringComparison.Ordinal)) {
                if (path.StartsWith(@"\\", StringComparison.Ordinal)) path = @"\\?\UNC\" + path.Substring(2);
                else path = @"\\?\" + path;
            }
            // Read attributes only. For correction also request write attributes and block a rename.
            const uint read = 0x80, write = 0x100, existing = 3, openReparsePoint = 0x00200000;
            if (cleanup) {
                const uint delete = 0x10000, shareRead = 1;
                return CreateFileW(path, read | delete, shareRead, IntPtr.Zero, existing, openReparsePoint, IntPtr.Zero);
            }
            return CreateFileW(path, correct ? read | write : read, correct ? 1u : 7u,
                IntPtr.Zero, existing, openReparsePoint, IntPtr.Zero);
        }

        readonly Facts original;
        readonly string before;
        SafeFileHandle borrowed;
        string confirmedPath, confirmedName;
        int cleanupUsed;

        MoveProof(SafeFileHandle file, Facts facts, string name) {
            borrowed = file;
            original = facts;
            before = name;
        }

        public static MoveProof Capture(SafeFileHandle file, long length, long writtenUtcTicks, long createdUtcTicks) {
            Facts facts;
            long epoch = DateTime.FromFileTimeUtc(0).Ticks;
            if (!Read(file, out facts) || facts.Length != length || facts.Written != writtenUtcTicks - epoch ||
                facts.Created != createdUtcTicks - epoch || facts.Created <= 0) return null;
            string name = Name(file);
            return name == null ? null : new MoveProof(file, facts, name);
        }

        // Compare the held file with a fresh open of the destination. Only creation may differ.
        bool Pair(SafeFileHandle file, SafeFileHandle destination, out Facts live) {
            Facts other;
            return Read(file, out live) && original.Id.Same(live.Id) && original.Stable(live) &&
                Read(destination, out other) && live.Id.Same(other.Id) &&
                live.Stable(other) && live.Created == other.Created;
        }

        public bool AfterMove(SafeFileHandle file, string path) {
            if (System.Threading.Interlocked.Exchange(ref borrowed, null) != file || file == null) return false;
            Facts live;
            using (var destination = Open(path, false)) {
                if (!Pair(file, destination, out live)) return false;
                string name = Name(destination);
                if (name == null || string.Equals(before, name, StringComparison.OrdinalIgnoreCase)) return false;
                if (live.Created == original.Created) return Confirm(path, name);
            }
            using (var writer = Open(path, true)) {
                Facts current;
                if (!Pair(file, writer, out current) || current.Created != live.Created) return false;
                string name = Name(writer);
                if (name == null || string.Equals(before, name, StringComparison.OrdinalIgnoreCase)) return false;
                long created = original.Created;
                if (!SetFileTime(writer, ref created, IntPtr.Zero, IntPtr.Zero)) return false;
                using (var fresh = Open(path, false)) {
                    return Pair(file, fresh, out current) && current.Created == original.Created && Confirm(path, name);
                }
            }
        }

        public bool MatchesHandle(SafeFileHandle file) {
            Facts now;
            if (!Read(file, out now) || !original.Id.Same(now.Id)) return false;
            return original.Stable(now) && original.Created == now.Created && Name(file) != null;
        }

        public bool Matches(string path) {
            using (var file = Open(path, false)) return MatchesHandle(file);
        }

        bool Confirm(string path, string name) {
            confirmedName = name;
            confirmedPath = path;
            return true;
        }

        bool CanRemove(SafeFileHandle file, string path) {
            Facts now;
            return Read(file, out now) && original.Id.Same(now.Id) &&
                original.Stable(now) && original.Created == now.Created &&
                path == confirmedPath && confirmedName != null && Name(file) == confirmedName;
        }

        SafeFileHandle OpenForCleanup(string path) {
            if (System.Threading.Interlocked.Exchange(ref cleanupUsed, 1) != 0) return null;
            if (path == null || path != confirmedPath) return null;
            var file = Open(path, false, true);
            if (CanRemove(file, path)) return file;
            if (file != null) file.Dispose();
            return null;
        }

        [DllImport("kernel32.dll")]
        static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, ref byte remove, int size);

        bool RequestRemoval(SafeFileHandle file, string path) {
            if (!CanRemove(file, path)) return false;
            const int fileDispositionInfo = 4;
            byte remove = 1;
            return SetFileInformationByHandle(file, fileDispositionInfo, ref remove, 1);
        }

        // After a known save only. One attempt. A reader may keep removal pending.
        public bool RemoveMovedFile(string path) {
            using (var file = OpenForCleanup(path)) {
                return file != null && RequestRemoval(file, path);
            }
        }
    }
}
