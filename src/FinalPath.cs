using System;
using System.Runtime.InteropServices;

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
}
