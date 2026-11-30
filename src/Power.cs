using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace DsoftEmu
{
    /// <summary>
    /// Treo máy an toàn khi khoá / tắt màn hình:
    ///  - Giữ PC không ngủ khi có giả lập chạy (SetThreadExecutionState: màn hình vẫn được tắt / khoá bình thường).
    ///  - Kiểm tra cấu hình nguồn + card mạng (ngủ, Modern Standby, gập máy, tiết kiệm điện card mạng / Wi-Fi) và sửa bằng quyền Admin.
    ///  - Ngắt RDP mà vẫn giữ phiên chạy (tscon ... /dest:console) để giả lập không mất GPU.
    /// </summary>
    public static class Power
    {
        const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 0x1, ES_DISPLAY_REQUIRED = 0x2;
        static uint applied = uint.MaxValue;

        /// <summary>Cập nhật yêu cầu giữ thức (gọi trên luồng giao diện - luồng sống suốt đời app). Chỉ gọi Windows khi đổi.</summary>
        public static void Keep(bool system, bool display)
        {
            uint f = ES_CONTINUOUS | (system || display ? ES_SYSTEM_REQUIRED : 0) | (display ? ES_DISPLAY_REQUIRED : 0);
            if (f == applied) return;
            applied = f;
            SetThreadExecutionState(f);
            Log.I(f == ES_CONTINUOUS ? "Treo máy: bỏ giữ PC thức (không còn giả lập chạy)."
                : "Treo máy: giữ PC không ngủ" + (display ? " + giữ màn hình luôn sáng" : " (vẫn cho tắt màn hình / khoá máy)") + ".");
        }

        // ---------- Kiểm tra ----------

        public class Issue { public string Text; public string Fix; } // Fix = lệnh PowerShell sửa (chạy Admin), null nếu không tự sửa được

        static readonly Guid SubSleep = new Guid("238c9fa8-0aad-41ed-83f4-97be242c8f20"), StandbyIdle = new Guid("29f6c1db-86da-48c5-9fdb-f2b67b1f44da"),
            HibernateIdle = new Guid("9d7815a6-7ee4-497e-8888-515a05f02364"), SubButtons = new Guid("4f971e89-eebd-4455-a8de-9e59040e7347"),
            LidAction = new Guid("5ca83367-6e45-459f-a27b-476b1d01c936"), SubWifi = new Guid("19cbb8fa-5279-450e-9fac-8a3d5fedd0c1"),
            WifiSave = new Guid("12bbebe6-58d6-4636-95bb-3217ef867c1a");

        /// <summary>Kiểm tra (chạy nền). ok = các dòng đạt, issues = vấn đề (+ cách sửa).</summary>
        public static void Check(List<string> ok, List<Issue> issues)
        {
            // 1. Modern Standby (S0): ngủ kiểu điện thoại, có máy NGẮT mạng khi ngủ
            try
            {
                var b = new byte[76];
                if (CallNtPowerInformation(4 /*SystemPowerCapabilities*/, IntPtr.Zero, 0, b, b.Length) == 0)
                {
                    bool lid = b[2] != 0, aoac = b[20] != 0, aoacNet = b[23] != 0, batt = b[30] != 0;
                    if (aoac) issues.Add(new Issue { Text = "Máy dùng Modern Standby (S0)" + (aoacNet ? "" : " và NGẮT mạng khi ngủ") + ": bấm nút nguồn / gập máy là ngủ ngay, giả lập + mạng bị dừng. Chỉ khoá bằng Win+L, đừng bấm nút nguồn." });
                    else ok.Add("Không dùng Modern Standby (ngủ kiểu S3 cổ điển)");
                    if (lid)
                    {
                        uint ac = ReadAc(SubButtons, LidAction);
                        if (ac != 0) issues.Add(new Issue { Text = "Gập màn hình laptop (khi cắm sạc) = " + (ac == 1 ? "NGỦ" : ac == 2 ? "NGỦ ĐÔNG" : ac == 3 ? "TẮT MÁY" : "?") + " → giả lập dừng", Fix = "powercfg /setacvalueindex SCHEME_CURRENT SUB_BUTTONS LIDACTION 0" });
                        else ok.Add("Gập màn hình khi cắm sạc: không làm gì");
                    }
                    if (batt && SystemInformation.PowerStatus.PowerLineStatus != PowerLineStatus.Online)
                        issues.Add(new Issue { Text = "Đang chạy PIN, không cắm sạc: hết pin / chế độ tiết kiệm sẽ làm ngủ hoặc chậm" });
                }
            }
            catch (Exception ex) { ok.Add("(Không đọc được khả năng nguồn: " + ex.Message + ")"); }

            // 2. Thời gian tự ngủ / ngủ đông khi cắm sạc (app đã giữ thức khi có máy chạy, nhưng tắt hẳn cho chắc)
            try
            {
                uint st = ReadAc(SubSleep, StandbyIdle), hi = ReadAc(SubSleep, HibernateIdle);
                if (st != 0) issues.Add(new Issue { Text = "Tự NGỦ sau " + st / 60 + " phút không dùng (cắm sạc). App có giữ thức khi giả lập chạy, nhưng nên tắt hẳn", Fix = "powercfg /setacvalueindex SCHEME_CURRENT SUB_SLEEP STANDBYIDLE 0" });
                else ok.Add("Tự ngủ (cắm sạc): Không bao giờ");
                if (hi != 0) issues.Add(new Issue { Text = "Tự NGỦ ĐÔNG sau " + hi / 60 + " phút (cắm sạc)", Fix = "powercfg /setacvalueindex SCHEME_CURRENT SUB_SLEEP HIBERNATEIDLE 0" });
                else ok.Add("Tự ngủ đông (cắm sạc): Không bao giờ");
                uint w;
                if (TryReadAc(SubWifi, WifiSave, out w))
                {
                    if (w != 0) issues.Add(new Issue { Text = "Wi-Fi đang ở chế độ tiết kiệm điện (mức " + w + "): dễ chập chờn / rớt khi tắt màn hình", Fix = "powercfg /setacvalueindex SCHEME_CURRENT " + SubWifi + " " + WifiSave + " 0" });
                    else ok.Add("Wi-Fi: hiệu năng tối đa");
                }
            }
            catch (Exception ex) { ok.Add("(Không đọc được gói nguồn: " + ex.Message + ")"); }

            // 3. Card mạng: "Cho phép Windows tắt thiết bị này để tiết kiệm điện" -> hay rớt mạng khi màn hình tắt / lâu không dùng
            try
            {
                var nics = new List<KeyValuePair<string, string>>(); // PNPDeviceID, tên
                using (var q = new ManagementObjectSearcher("SELECT PNPDeviceID, NetConnectionID, Name FROM Win32_NetworkAdapter WHERE NetEnabled = TRUE AND PhysicalAdapter = TRUE"))
                    foreach (ManagementObject o in q.Get())
                        using (o) nics.Add(new KeyValuePair<string, string>((o["PNPDeviceID"] ?? "").ToString(), (o["NetConnectionID"] ?? o["Name"] ?? "").ToString()));
                if (nics.Count == 0) ok.Add("(Không tìm thấy card mạng đang bật)");
                bool any = false;
                try
                {
                    using (var q = new ManagementObjectSearcher(new ManagementScope(@"\\.\root\wmi"), new ObjectQuery("SELECT InstanceName, Enable FROM MSPower_DeviceEnable")))
                        foreach (ManagementObject o in q.Get())
                            using (o)
                            {
                                string inst = (o["InstanceName"] ?? "").ToString();
                                var nic = nics.FirstOrDefault(n => n.Key.Length > 0 && inst.StartsWith(n.Key, StringComparison.OrdinalIgnoreCase));
                                if (nic.Key == null) continue;
                                any = true;
                                if (o["Enable"] is bool && (bool)o["Enable"])
                                    issues.Add(new Issue
                                    {
                                        Text = "Card mạng \"" + nic.Value + "\": Windows được phép TẮT card để tiết kiệm điện → hay rớt mạng khi màn hình tắt / lâu không dùng",
                                        Fix = "Get-CimInstance -Namespace root/wmi -ClassName MSPower_DeviceEnable | Where-Object { $_.InstanceName.StartsWith('" + nic.Key.Replace("'", "''") + "', 'OrdinalIgnoreCase') } | Set-CimInstance -Property @{Enable=$false}"
                                    });
                                else ok.Add("Card mạng \"" + nic.Value + "\": không cho Windows tắt để tiết kiệm điện");
                            }
                }
                catch (ManagementException) { ok.Add("(Không đọc được chế độ tiết kiệm điện của card mạng - cần quyền Admin)"); any = true; }
                if (!any && nics.Count > 0) ok.Add("Card mạng: không có tuỳ chọn tiết kiệm điện (" + string.Join(", ", nics.Select(n => n.Value)) + ")");
            }
            catch (Exception ex) { ok.Add("(Không đọc được card mạng: " + ex.Message + ")"); }

            // 4. Phiên RDP
            if (SystemInformation.TerminalServerSession)
                issues.Add(new Issue { Text = "Đang điều khiển qua RDP: nếu ĐÓNG cửa sổ RDP, phiên bị ngắt → giả lập có thể mất GPU / đứng hình. Dùng nút \"Ngắt RDP giữ phiên\" thay vì đóng" });
            else ok.Add("Đang ngồi tại máy (không phải RDP)");
        }

        /// <summary>Chạy các lệnh sửa bằng PowerShell quyền Admin (hiện hộp UAC). Trả null nếu đã chạy, hoặc lý do lỗi.</summary>
        public static string FixAdmin(IEnumerable<string> cmds)
        {
            var sb = new StringBuilder("$ErrorActionPreference='Continue'\n");
            foreach (var c in cmds) sb.Append(c).Append('\n');
            sb.Append("powercfg /setactive SCHEME_CURRENT\n");
            return RunAdmin("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(sb.ToString())));
        }

        /// <summary>Ngắt RDP nhưng giữ phiên chạy: chuyển phiên hiện tại về màn hình thật (console). Cần quyền Admin.</summary>
        public static string RdpToConsole()
        {
            int sid = Process.GetCurrentProcess().SessionId;
            return RunAdmin(Environment.ExpandEnvironmentVariables(@"%SystemRoot%\System32\tscon.exe"), sid + " /dest:console");
        }

        static string RunAdmin(string exe, string args)
        {
            try
            {
                var p = Process.Start(new ProcessStartInfo(exe, args) { Verb = "runas", UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden });
                if (p != null) { p.WaitForExit(60000); return p.HasExited && p.ExitCode != 0 ? "mã thoát " + p.ExitCode : null; }
                return null;
            }
            catch (System.ComponentModel.Win32Exception) { return "đã huỷ hộp quyền Admin"; }
            catch (Exception ex) { return ex.Message; }
        }

        static uint ReadAc(Guid sub, Guid setting) { uint v; return TryReadAc(sub, setting, out v) ? v : 0; }

        static bool TryReadAc(Guid sub, Guid setting, out uint v)
        {
            v = 0;
            IntPtr scheme;
            if (PowerGetActiveScheme(IntPtr.Zero, out scheme) != 0) return false;
            try { return PowerReadACValueIndex(IntPtr.Zero, scheme, ref sub, ref setting, out v) == 0; }
            finally { LocalFree(scheme); }
        }

        [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint f);
        [DllImport("powrprof.dll")] static extern uint CallNtPowerInformation(int level, IntPtr inBuf, int inLen, [Out] byte[] outBuf, int outLen);
        [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
        [DllImport("powrprof.dll")] static extern uint PowerReadACValueIndex(IntPtr root, IntPtr scheme, ref Guid sub, ref Guid setting, out uint value);
        [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr h);
    }
}
