using System; // Exception, GC, IntPtr
using System.Diagnostics; // Process
using System.Linq; // Any
using System.Runtime; // GCSettings
using System.Runtime.InteropServices; // DllImport, StructLayout

namespace DsoftEmu
{
    /// <summary>
    /// Dọn RAM mà KHÔNG làm gián đoạn game/app đang mở và KHÔNG tắt giả lập:
    ///  - Android (cần ADB): tắt các tiến trình nền an toàn để tắt (am kill-all, không đụng app đang hiện),
    ///    báo app đang mở nhả cache (onTrimMemory RUNNING_MODERATE - mức Android tự gửi khi hơi thiếu RAM),
    ///    xoá bộ đệm logcat trong RAM, sync.
    ///  - Windows: GC + nhả working set của chính app, nhả working set các tiến trình khác (TRỪ qemu/emulator,
    ///    RDP/Parsec, dwm...) để qemu có thêm RAM thật, đỡ bị đẩy ra pagefile.
    /// Không làm: force-stop app, pm trim-caches (xoá file cache khi app đang chạy), drop_caches (cần root,
    /// image Play Store không có), xoá standby list (chỉ làm đẹp số liệu, mất cache đĩa).
    /// </summary>
    public static class RamClean
    {
        // Một lệnh adb shell: B = RAM trống/swap trống trước (kB), F = app đang mở, A = sau khi dọn.
        // Không dùng dấu " bên trong (cả chuỗi đã nằm trong "..." khi truyền cho adb.exe).
        const string AndroidCmd = "\"" +
            "m(){ grep -E '^(MemAvailable|SwapFree):' /proc/meminfo | tr -s ' ' | cut -d' ' -f2 | tr '\\n' ' '; }; " +
            "echo B $(m); " +
            "fg=$(dumpsys activity activities | grep -m1 -E 'mResumedActivity|topResumedActivity' | grep -oE '[a-zA-Z0-9_.]+/' | head -1 | tr -d /); " +
            "echo F $fg; " +
            "am kill-all; " +
            "if [ x$fg != x ]; then am send-trim-memory $fg RUNNING_MODERATE >/dev/null 2>&1; fi; " +
            "logcat -c; sync; sleep 2; " +
            "echo A $(m)\"";

        /// <summary>Dọn phía Android. Trả về 1 dòng tóm tắt cho log.</summary>
        public static string CleanAndroid(Adb adb)
        {
            string o = adb.Shell(AndroidCmd, 30000);
            long bAvail = -1, bSwap = -1, aAvail = -1, aSwap = -1; string fg = "";
            foreach (var raw in o.Split('\n'))
            {
                var f = raw.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (f.Length == 0) continue;
                if (f[0] == "B" && f.Length >= 3) { long.TryParse(f[1], out bAvail); long.TryParse(f[2], out bSwap); }
                else if (f[0] == "A" && f.Length >= 3) { long.TryParse(f[1], out aAvail); long.TryParse(f[2], out aSwap); }
                else if (f[0] == "F" && f.Length >= 2) fg = f[1];
            }
            if (bAvail < 0 || aAvail < 0) throw new Exception("Không đọc được /proc/meminfo qua ADB: " + o.Trim());
            return "Android RAM trống " + bAvail / 1024 + " → " + aAvail / 1024 + " MB (" + Delta((aAvail - bAvail) / 1024) + ")" +
                   ", swap trống " + bSwap / 1024 + " → " + aSwap / 1024 + " MB" +
                   (fg.Length > 0 ? ", giữ nguyên app đang mở " + fg : "");
        }

        // Tiến trình KHÔNG đụng tới: giả lập, adb/scrcpy, đồ hoạ/âm thanh/điều khiển từ xa, tiến trình hệ thống lõi
        static readonly string[] Skip = { "qemu-system", "emulator", "crashpad_handler", "adb", "scrcpy", "dwm", "csrss", "smss", "wininit",
            "winlogon", "lsass", "services", "System", "Idle", "Registry", "Memory Compression", "audiodg", "parsecd", "pservice", "rdpclip",
            "remoting_host", "remoting_desktop", "AnyDesk", "TeamViewer", "Rustdesk" };

        /// <summary>Dọn phía Windows. Trả về 1 dòng tóm tắt cho log.</summary>
        public static string CleanHost()
        {
            long before = AvailMB();
            // 1) Chính app: dọn rác .NET, nén LOH, nhả working set
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            using (var me = Process.GetCurrentProcess()) SetProcessWorkingSetSize(me.Handle, (IntPtr)(-1), (IntPtr)(-1));
            // 2) Tiến trình khác: nhả working set (trang ít dùng ra standby/pagefile; tiến trình cần lại thì Windows nạp lại)
            int trimmed = 0, myPid = Process.GetCurrentProcess().Id;
            long qemuMB = 0;
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    string n = p.ProcessName;
                    if (n.StartsWith("qemu-system", StringComparison.OrdinalIgnoreCase)) { try { qemuMB += p.PrivateMemorySize64 / 1048576; } catch { } continue; }
                    if (p.Id == myPid || p.Id <= 4) continue;
                    if (Skip.Any(s => n.StartsWith(s, StringComparison.OrdinalIgnoreCase))) continue;
                    IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SET_QUOTA, false, p.Id);
                    if (h == IntPtr.Zero) continue; // Không có quyền (tiến trình hệ thống / user khác) -> bỏ qua
                    try { if (EmptyWorkingSet(h)) trimmed++; } finally { CloseHandle(h); }
                }
                catch { }
                finally { p.Dispose(); }
            }
            long after = AvailMB();
            return "Windows RAM trống " + before + " → " + after + " MB (" + Delta(after - before) + "), nhả RAM " + trimmed + " tiến trình" +
                   (qemuMB > 0 ? ", qemu đang giữ " + qemuMB + " MB" : "");
        }

        static string Delta(long mb) { return (mb >= 0 ? "+" : "") + mb + " MB"; }

        /// <summary>RAM vật lý còn trống trên Windows (MB), -1 nếu không đọc được.</summary>
        public static long AvailMB()
        {
            var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
            return GlobalMemoryStatusEx(ref m) ? (long)(m.ullAvailPhys / 1048576) : -1;
        }

        const uint PROCESS_SET_QUOTA = 0x0100, PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("psapi.dll")] static extern bool EmptyWorkingSet(IntPtr h);
        [DllImport("kernel32.dll")] static extern bool SetProcessWorkingSetSize(IntPtr h, IntPtr min, IntPtr max);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

        [StructLayout(LayoutKind.Sequential)]
        struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }
    }
}
