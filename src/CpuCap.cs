using System; // IntPtr, Environment
using System.Collections.Generic; // Dictionary
using System.Diagnostics; // Process
using System.Linq; // ToList
using System.Runtime.InteropServices; // DllImport, StructLayout

namespace DsoftEmu
{
    /// <summary>
    /// Giới hạn % CPU của giả lập (tiến trình qemu-system-*) bằng Windows Job Object (CPU rate hard cap).
    /// Bật / tắt tức thì, không cần khởi động lại giả lập. Không phải giới hạn FPS chính xác: chỉ cắt bớt thời gian CPU.
    /// Lưu ý: nếu app bị tắt đột ngột (crash / kill) thì giới hạn còn tới khi qemu thoát. Tắt app bình thường thì gỡ trước.
    /// </summary>
    public static class CpuCap
    {
        static readonly Dictionary<int, IntPtr> jobs = new Dictionary<int, IntPtr>(); // pid qemu -> job
        static readonly Dictionary<int, int> rates = new Dictionary<int, int>(); // pid -> CpuRate đang áp (0 = không giới hạn)

        /// <summary>Áp giới hạn cho mọi qemu-system-*: pctOfVcpu = % sức của số nhân ảo (0 = bỏ giới hạn).
        /// Trả về số tiến trình đang bị giới hạn.</summary>
        public static int Update(int pctOfVcpu, int vcpu)
        {
            // CpuRate tính theo cả máy, đơn vị 1/100 %: 50% của 6 nhân ảo trên PC 12 luồng = 25% máy = 2500
            int rate = pctOfVcpu <= 0 ? 0 : Math.Max(100, Math.Min(10000, pctOfVcpu * 100 * Math.Max(1, vcpu) / Math.Max(1, Environment.ProcessorCount)));
            if (rate >= 10000) rate = 0; // >= 100% máy: giới hạn vô nghĩa
            var alive = new HashSet<int>();
            int capped = 0;
            foreach (var q in Process.GetProcesses())
            {
                try
                {
                    if (!q.ProcessName.StartsWith("qemu-system", StringComparison.OrdinalIgnoreCase)) continue;
                    int pid = q.Id; alive.Add(pid);
                    IntPtr job;
                    if (!jobs.TryGetValue(pid, out job))
                    {
                        if (rate == 0) continue; // Chưa từng giới hạn và không cần -> không đụng tới
                        job = Attach(pid);
                        if (job == IntPtr.Zero) continue;
                        jobs[pid] = job; rates[pid] = -1;
                    }
                    if (rates[pid] != rate)
                    {
                        if (!SetRate(job, rate)) { Log.I("Giới hạn CPU: không đặt được cho " + q.ProcessName + " (pid " + pid + "), lỗi " + Marshal.GetLastWin32Error()); continue; }
                        rates[pid] = rate;
                    }
                    if (rate > 0) capped++;
                }
                catch { }
                finally { q.Dispose(); }
            }
            foreach (var pid in jobs.Keys.Where(p => !alive.Contains(p)).ToList()) { CloseHandle(jobs[pid]); jobs.Remove(pid); rates.Remove(pid); } // qemu đã thoát
            return capped;
        }

        /// <summary>Gỡ hết giới hạn (gọi khi tắt app).</summary>
        public static void Release()
        {
            foreach (var kv in jobs) { try { SetRate(kv.Value, 0); CloseHandle(kv.Value); } catch { } }
            jobs.Clear(); rates.Clear();
        }

        static IntPtr Attach(int pid)
        {
            IntPtr hp = OpenProcess(PROCESS_SET_QUOTA | PROCESS_TERMINATE, false, pid);
            if (hp == IntPtr.Zero) { Log.I("Giới hạn CPU: không mở được tiến trình qemu pid " + pid + " (lỗi " + Marshal.GetLastWin32Error() + ")"); return IntPtr.Zero; }
            try
            {
                IntPtr job = CreateJobObject(IntPtr.Zero, null);
                if (job == IntPtr.Zero) return IntPtr.Zero;
                if (!AssignProcessToJobObject(job, hp))
                {
                    Log.I("Giới hạn CPU: không gắn được qemu pid " + pid + " vào job (lỗi " + Marshal.GetLastWin32Error() + ")");
                    CloseHandle(job); return IntPtr.Zero;
                }
                return job;
            }
            finally { CloseHandle(hp); }
        }

        static bool SetRate(IntPtr job, int rate)
        {
            var i = new JOBOBJECT_CPU_RATE_CONTROL_INFORMATION { ControlFlags = rate > 0 ? CPU_RATE_ENABLE | CPU_RATE_HARD_CAP : 0, CpuRate = (uint)rate };
            return SetInformationJobObject(job, JobObjectCpuRateControlInformation, ref i, (uint)Marshal.SizeOf(i));
        }

        const uint PROCESS_SET_QUOTA = 0x0100, PROCESS_TERMINATE = 0x0001, CPU_RATE_ENABLE = 0x1, CPU_RATE_HARD_CAP = 0x4;
        const int JobObjectCpuRateControlInformation = 15;
        [StructLayout(LayoutKind.Sequential)] struct JOBOBJECT_CPU_RATE_CONTROL_INFORMATION { public uint ControlFlags; public uint CpuRate; }
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr attr, string name);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetInformationJobObject(IntPtr job, int cls, ref JOBOBJECT_CPU_RATE_CONTROL_INFORMATION info, uint len);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    }
}
