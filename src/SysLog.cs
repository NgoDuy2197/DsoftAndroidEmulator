using System; // DateTime, IntPtr, Environment
using System.Collections.Generic; // List
using System.Diagnostics; // Process
using System.Linq; // Where
using System.Runtime.InteropServices; // DllImport, StructLayout
using System.Text; // StringBuilder
using System.Windows.Forms; // NativeWindow, Message, SystemInformation
using Microsoft.Win32; // SystemEvents

namespace DsoftEmu
{
    /// <summary>Ghi vào log các sự kiện Windows (kết nối/ngắt từ xa, khoá máy, ngủ/thức, đăng xuất)
    /// và chụp trạng thái lúc emulator bị đóng ngoài ý muốn - để đối chiếu nguyên nhân.</summary>
    public static class SysLog
    {
        const int WM_WTSSESSION_CHANGE = 0x02B1;
        static Sink sink; // Cửa sổ ẩn nhận WM_WTSSESSION_CHANGE
        static volatile string lastEvt = "không có"; // Sự kiện phiên gần nhất
        static DateTime lastEvtAt = DateTime.MinValue;

        // Loại sự kiện (cho giám sát / Discord)
        public const int Suspend = 1, Resume = 2, RemoteDisconnect = 3, RemoteConnect = 4, ConsoleDisconnect = 5, ConsoleConnect = 6,
                         Lock = 7, Unlock = 8, DisplayOff = 9, DisplayOn = 10, DisplayDim = 11, Ending = 12, GpuDriver = 13, Other = 0;
        /// <summary>Phát mỗi khi có sự kiện Windows (loại, mô tả). Gọi trên luồng giao diện.</summary>
        public static event Action<int, string> Changed;
        static readonly List<KeyValuePair<DateTime, string>> recent = new List<KeyValuePair<DateTime, string>>(); // 40 sự kiện gần nhất
        static readonly Guid ConsoleDisplayState = new Guid("6fe69556-704a-47a0-8f24-c28d936fda47"); // GUID_CONSOLE_DISPLAY_STATE
        public static DateTime SuspendAt = DateTime.MinValue; // Lúc PC bắt đầu ngủ
        /// <summary>Lần gần nhất phiên / màn hình đổi (RDP vào-ra, chuyển về màn hình thật, khoá, đổi độ phân giải).</summary>
        static long lastSessTicks;
        public static DateTime LastSessionChange
        {
            get { return new DateTime(System.Threading.Interlocked.Read(ref lastSessTicks)); }
            set { System.Threading.Interlocked.Exchange(ref lastSessTicks, value.Ticks); }
        }

        /// <summary>Lỗi ứng dụng trong Event Log Application (Application Error 1000 / .NET Runtime 1026 / WER 1001) của tiến trình exeName
        /// trong khoảng [from, to]: module gây lỗi, mã lỗi, đoạn đầu stack .NET. Rỗng nếu không có.</summary>
        public static List<string> AppFaults(string exeName, DateTime from, DateTime to)
        {
            var res = new List<string>();
            try
            {
                long msAgo = Math.Max(60000, (long)(DateTime.Now - from).TotalMilliseconds + 60000);
                var q = new System.Diagnostics.Eventing.Reader.EventLogQuery("Application", System.Diagnostics.Eventing.Reader.PathType.LogName,
                    "*[System[(EventID=1000 or EventID=1026 or EventID=1001 or EventID=1002) and TimeCreated[timediff(@SystemTime) <= " + msAgo + "]]]");
                using (var r = new System.Diagnostics.Eventing.Reader.EventLogReader(q))
                    for (var ev = r.ReadEvent(); ev != null; ev = r.ReadEvent())
                        using (ev)
                        {
                            var t = ev.TimeCreated ?? DateTime.MinValue;
                            if (t < from || t > to) continue;
                            string msg; try { msg = ev.FormatDescription() ?? ""; } catch { msg = ""; }
                            if (msg.IndexOf(exeName, StringComparison.OrdinalIgnoreCase) < 0) continue;
                            res.Add(t.ToString("dd/MM HH:mm:ss") + " " + ev.ProviderName + " #" + ev.Id + ": " + FaultSummary(msg));
                        }
            }
            catch (Exception ex) { res.Add("không đọc được Event Log: " + ex.Message); }
            return res;
        }

        // Rút gọn nội dung sự kiện lỗi: module gây lỗi + phiên bản + mã lỗi + offset, hoặc loại exception .NET + vài dòng stack đầu
        static string FaultSummary(string msg)
        {
            string one = msg.Replace("\r", "");
            var keep = new List<string>();
            foreach (var raw in one.Split('\n'))
            {
                string l = raw.Trim();
                if (l.Length == 0) continue;
                if (l.StartsWith("Faulting module name") || l.StartsWith("Exception code") || l.StartsWith("Fault offset") || l.StartsWith("Faulting module path") ||
                    l.StartsWith("Exception Info") || l.StartsWith("Description") || l.StartsWith("Problem signature") || l.StartsWith("Event Name") ||
                    l.StartsWith("Tên mô-đun") || l.StartsWith("Mã ngoại lệ") || l.StartsWith("   at ") || l.StartsWith("at ") || l.StartsWith("System."))
                    keep.Add(l);
                if (keep.Count >= 8) break;
            }
            string s = keep.Count > 0 ? string.Join(" | ", keep) : one.Replace("\n", " ");
            return s.Length > 600 ? s.Substring(0, 600) + "..." : s;
        }

        public static void Init()
        {
            try
            {
                sink = new Sink();
                sink.CreateHandle(new CreateParams());
                if (!WTSRegisterSessionNotification(sink.Handle, 1)) Log.I("[sys] Không đăng ký được sự kiện phiên Windows.");
                var g = ConsoleDisplayState;
                if (RegisterPowerSettingNotification(sink.Handle, ref g, 0) == IntPtr.Zero) Log.I("[sys] Không đăng ký được sự kiện bật/tắt màn hình.");
            }
            catch (Exception ex) { Log.I("[sys] Lỗi đăng ký sự kiện phiên: " + ex.Message); }
            SystemEvents.PowerModeChanged += (s, e) =>
            {
                if (e.Mode == PowerModes.Suspend) { SuspendAt = DateTime.Now; Note(Suspend, "Nguồn: PC NGỦ (sleep/hibernate)"); }
                else if (e.Mode == PowerModes.Resume) Note(Resume, "Nguồn: PC THỨC DẬY" + (SuspendAt != DateTime.MinValue ? " (ngủ từ " + SuspendAt.ToString("HH:mm:ss") + ")" : ""));
                else Note(Other, "Nguồn: đổi chế độ pin/sạc (" + (SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online ? "đang cắm sạc" : "đang dùng PIN") + ")");
            };
            SystemEvents.SessionEnding += (s, e) => Note(Ending, "Windows sắp " + (e.Reason == SessionEndReasons.Logoff ? "ĐĂNG XUẤT" : "TẮT/KHỞI ĐỘNG LẠI"));
            SystemEvents.DisplaySettingsChanged += (s, e) => Note(Other, "Đổi màn hình/độ phân giải: " + System.Windows.Forms.Screen.PrimaryScreen.Bounds.Width + "x" + System.Windows.Forms.Screen.PrimaryScreen.Bounds.Height + " · " + ScreensText());
            // Mạng Windows đổi địa chỉ (DHCP gia hạn, IPv6 tạm, VPN...): emulator nạp lại DNS -> Android có thể rớt mạng chốc lát
            lastNet = NetText();
            System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += (s, e) => NetChanged(null);
            System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged += (s, e) => NetChanged(e.IsAvailable ? "có mạng lại" : "MẤT MẠNG (không card mạng nào hoạt động)");
            Log.I("[sys] Phiên Windows: " + (SystemInformation.TerminalServerSession ? "ĐIỀU KHIỂN TỪ XA (RDP)" : "tại máy") + ", session " + Process.GetCurrentProcess().SessionId);
            WatchGpuEvents();
        }

        // ---------- Theo dõi GPU: driver đồ hoạ reset / lỗi (Event Log System) + trạng thái phiên / màn hình / card ----------
        static volatile bool locked; // Đang khoá máy (theo sự kiện phiên)
        // Nguồn sự kiện driver đồ hoạ trong Event Log System: Display 4101 = driver bị reset (TDR); nvlddmkm/amdkmdag/igfx* = driver hãng
        static readonly string[] GpuSources = { "Display", "nvlddmkm", "amdkmdag", "amdwddmg", "igfx", "igfxn", "igfxnd", "igfxcui", "Microsoft-Windows-DxgKrnl", "dxgkrnl" };
        static bool IsGpuSource(string s) { return s != null && GpuSources.Any(g => string.Equals(g, s, StringComparison.OrdinalIgnoreCase)); }

        static void WatchGpuEvents()
        {
            try
            {
                var el = new EventLog("System");
                el.EntryWritten += (s, e) =>
                {
                    try
                    {
                        var en = e.Entry;
                        if (!IsGpuSource(en.Source)) return;
                        if (en.EntryType != EventLogEntryType.Error && en.EntryType != EventLogEntryType.Warning) return; // Bỏ tin thông thường
                        string msg = (en.Message ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
                        if (msg.Length > 220) msg = msg.Substring(0, 220) + "...";
                        Note(GpuDriver, "GPU/Driver đồ hoạ: " + en.Source + " #" + (en.InstanceId & 0xFFFF) + " " + msg);
                    }
                    catch { }
                };
                el.EnableRaisingEvents = true;
            }
            catch (Exception ex) { Log.I("[gpu] Không theo dõi được Event Log System: " + ex.Message); }
            // Lịch sử 3 ngày: driver đồ hoạ bị reset bao nhiêu lần, lúc nào
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    string prov = string.Join(" or ", GpuSources.Select(g => "@Name='" + g + "'"));
                    var q = new System.Diagnostics.Eventing.Reader.EventLogQuery("System", System.Diagnostics.Eventing.Reader.PathType.LogName,
                        "*[System[Provider[" + prov + "] and (Level=1 or Level=2 or Level=3) and TimeCreated[timediff(@SystemTime) <= 259200000]]]");
                    var l = new List<string>();
                    using (var r = new System.Diagnostics.Eventing.Reader.EventLogReader(q))
                        for (var ev = r.ReadEvent(); ev != null; ev = r.ReadEvent())
                            using (ev) l.Add((ev.TimeCreated.HasValue ? ev.TimeCreated.Value.ToString("dd/MM HH:mm:ss") : "?") + " " + ev.ProviderName + " #" + ev.Id);
                    Log.I("[gpu] Event Log 3 ngày qua: " + (l.Count == 0 ? "không có lỗi / reset driver đồ hoạ" : l.Count + " sự kiện driver đồ hoạ: " + string.Join("; ", l.Skip(Math.Max(0, l.Count - 15)))));
                }
                catch (Exception ex) { Log.I("[gpu] Không đọc được lịch sử Event Log: " + ex.Message); }
            });
        }

        public static bool Locked { get { return locked; } }
        /// <summary>Lúc app chạy tscon (nút Ngắt RDP giữ phiên) / lúc phiên được nối vào màn hình thật gần nhất.</summary>
        public static DateTime TsconAt = DateTime.MinValue, ConsoleConnectAt = DateTime.MinValue;

        static DateTime pauseAt = DateTime.MinValue; static bool pauseCached;
        /// <summary>Lớp phủ / lớp tên phím nên NGỪNG gọi API cửa sổ / Magnifier: máy đang khoá, màn hình tắt, phiên RDP đang ngắt,
        /// hoặc vừa chuyển phiên / đổi độ phân giải (8 giây). Không ai nhìn thấy -> không cần vẽ; tránh gọi API native đúng lúc Windows đổi desktop.
        /// Tính lại tối đa 1 lần/giây.</summary>
        public static bool OverlayPause
        {
            get
            {
                var now = DateTime.Now;
                if ((now - pauseAt).TotalMilliseconds < 1000) return pauseCached;
                pauseAt = now;
                pauseCached = locked || lastDisplay == 0 || (now - LastSessionChange).TotalSeconds < 8 || SessionDisconnected;
                return pauseCached;
            }
        }

        /// <summary>Danh sách màn hình + công cụ remote đang chạy (Chrome Remote Desktop / Parsec / RDP).</summary>
        public static string ScreensText()
        {
            var sb = new StringBuilder();
            try
            {
                var all = System.Windows.Forms.Screen.AllScreens;
                sb.Append(all.Length + " màn hình: ");
                for (int i = 0; i < all.Length; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append(all[i].DeviceName.Replace(@"\\.\", "") + " " + all[i].Bounds.Width + "x" + all[i].Bounds.Height + (all[i].Primary ? "*" : ""));
                }
            }
            catch { sb.Append("? màn hình"); }
            var tools = new List<string>();
            try
            {
                if (Running("remoting_desktop")) tools.Add("Chrome Remote Desktop ĐANG KẾT NỐI");
                else if (Running("remoting_host")) tools.Add("CRD chờ");
                if (Running("parsecd")) tools.Add("Parsec");
                if (SystemInformation.TerminalServerSession) tools.Add("RDP");
            }
            catch { }
            sb.Append(" · remote: " + (tools.Count > 0 ? string.Join(", ", tools.ToArray()) : "không"));
            return sb.ToString();
        }

        static bool Running(string name)
        {
            var ps = Process.GetProcessesByName(name);
            foreach (var p in ps) p.Dispose();
            return ps.Length > 0;
        }

        /// <summary>Trạng thái màn hình gần nhất: BẬT / TẮT / MỜ / ?</summary>
        public static string DisplayText { get { int d = lastDisplay; return d == 0 ? "TẮT" : d == 1 ? "BẬT" : d == 2 ? "MỜ" : "?"; } }

        /// <summary>Bối cảnh GPU: phiên (RDP / tại máy, đang ngắt), khoá máy, màn hình, idle, [card đồ hoạ + trạng thái driver].</summary>
        public static string GpuContext(bool adapters)
        {
            var sb = new StringBuilder();
            sb.Append("phiên ").Append(SystemInformation.TerminalServerSession ? "RDP" : "tại máy");
            if (SessionDisconnected) sb.Append(" ĐANG NGẮT");
            sb.Append(locked ? ", ĐANG KHOÁ" : ", không khoá").Append(", màn hình ").Append(DisplayText);
            double idle = IdleSeconds; if (idle >= 0) sb.Append(", không chạm chuột/phím ").Append((int)(idle / 60)).Append(" phút");
            if (adapters) sb.Append("; card: ").Append(Adapters());
            return sb.ToString();
        }

        /// <summary>Card đồ hoạ theo WMI: tên [trạng thái, mã lỗi Device Manager, driver]. Mã lỗi 43 / 22 / 45 = card bị lỗi / tắt / rút.</summary>
        public static string Adapters()
        {
            try
            {
                var l = new List<string>();
                using (var s = new System.Management.ManagementObjectSearcher("SELECT Name, Status, ConfigManagerErrorCode, DriverVersion FROM Win32_VideoController"))
                    foreach (System.Management.ManagementObject o in s.Get())
                        using (o)
                        {
                            uint code = o["ConfigManagerErrorCode"] == null ? 0 : Convert.ToUInt32(o["ConfigManagerErrorCode"]);
                            l.Add(o["Name"] + " [" + o["Status"] + (code != 0 ? ", LỖI mã " + code : "") + ", driver " + o["DriverVersion"] + "]");
                        }
                return l.Count == 0 ? "không thấy" : string.Join("; ", l);
            }
            catch (Exception ex) { return "lỗi WMI: " + ex.Message; }
        }

        /// <summary>Lần cuối Windows báo đổi địa chỉ mạng (kể cả chỉ IPv6). MinValue = chưa thấy.</summary>
        public static DateTime NetChangedAt = DateTime.MinValue;
        static string lastNet = "";
        static readonly object netLk = new object();

        // Đổi IPv4 / gateway / mất-có mạng -> sự kiện Windows (vào log + kèm cảnh báo); chỉ đổi IPv6 -> ghi diag (hay xảy ra, tránh ồn)
        static void NetChanged(string what)
        {
            try
            {
                NetChangedAt = DateTime.Now;
                string now = NetText();
                bool same;
                lock (netLk) { same = now == lastNet; lastNet = now; }
                if (what == null && same) { Log.D("[net] Windows báo đổi địa chỉ mạng (IPv4 không đổi, có thể IPv6): " + now); return; }
                Note(Other, "Mạng Windows: " + (what ?? "đổi địa chỉ IPv4/gateway") + " · " + now);
            }
            catch { }
        }

        // Card mạng đang bật có IPv4: tên, địa chỉ, gateway
        static string NetText()
        {
            try
            {
                var l = new List<string>();
                foreach (var n in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (n.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up || n.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue;
                    var p = n.GetIPProperties();
                    var v4 = p.UnicastAddresses.Where(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork).Select(a => a.Address.ToString()).ToList();
                    if (v4.Count == 0) continue;
                    var gw = p.GatewayAddresses.Where(g => g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork).Select(g => g.Address.ToString()).FirstOrDefault();
                    l.Add(n.Name + " " + string.Join(",", v4) + (gw != null ? " gw " + gw : ""));
                }
                return l.Count == 0 ? "không có card mạng IPv4" : string.Join("; ", l);
            }
            catch (Exception ex) { return "lỗi đọc card mạng: " + ex.Message; }
        }

        static void Note(int kind, string what)
        {
            if (kind == Lock) locked = true; else if (kind == Unlock) locked = false;
            if (kind == ConsoleConnect) ConsoleConnectAt = DateTime.Now;
            Program.Mark("sự kiện Windows: " + what);
            if (kind >= RemoteDisconnect && kind <= Unlock || kind == Other && what.StartsWith("Sự kiện phiên") || what.StartsWith("Đổi màn hình")) LastSessionChange = DateTime.Now;
            lastEvt = what; lastEvtAt = DateTime.Now;
            lock (recent) { recent.Add(new KeyValuePair<DateTime, string>(lastEvtAt, what)); if (recent.Count > 40) recent.RemoveAt(0); }
            Log.I("[sys] " + what);
            var h = Changed;
            if (h != null) try { h(kind, what); } catch (Exception ex) { Log.I("[sys] xử lý sự kiện lỗi: " + ex.Message); }
        }

        /// <summary>Các sự kiện Windows trong khoảng thời gian gần đây (để kèm vào cảnh báo mất mạng / treo). Rỗng nếu không có.</summary>
        public static string Recent(TimeSpan within)
        {
            var from = DateTime.Now - within;
            lock (recent)
            {
                var l = recent.Where(x => x.Key >= from).Select(x => x.Value.Replace("Nguồn: ", "") + " lúc " + x.Key.ToString("HH:mm:ss")).ToList();
                return l.Count == 0 ? "" : string.Join("; ", l);
            }
        }

        static int WtsKind(int code)
        {
            switch (code) { case 1: return ConsoleConnect; case 2: return ConsoleDisconnect; case 3: return RemoteConnect; case 4: return RemoteDisconnect; case 7: return Lock; case 8: return Unlock; default: return Other; }
        }

        static string Wts(int code)
        {
            switch (code)
            {
                case 1: return "Kết nối tại máy (console connect)";
                case 2: return "Ngắt tại máy (console disconnect)";
                case 3: return "Kết nối từ xa RDP (remote connect)";
                case 4: return "Ngắt kết nối từ xa RDP (remote disconnect)";
                case 5: return "Đăng nhập (logon)";
                case 6: return "Đăng xuất (logoff)";
                case 7: return "KHOÁ máy (lock)";
                case 8: return "Mở khoá (unlock)";
                case 9: return "Đổi chế độ điều khiển từ xa (remote control)";
                default: return "Sự kiện phiên " + code;
            }
        }

        /// <summary>Số giây kể từ lần chạm chuột/phím gần nhất trong phiên này (khoá máy / RDP đã ngắt thì tăng mãi). -1 nếu không đọc được.</summary>
        public static double IdleSeconds
        {
            get
            {
                try
                {
                    var li = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO)) };
                    if (GetLastInputInfo(ref li)) return ((uint)Environment.TickCount - li.dwTime) / 1000.0;
                }
                catch { }
                return -1;
            }
        }

        /// <summary>Phiên Windows của app đang ở trạng thái Disconnected (đóng RDP mà không đăng xuất): không có màn hình / GPU thật.</summary>
        public static bool SessionDisconnected
        {
            get
            {
                IntPtr buf; uint len;
                try
                {
                    if (!WTSQuerySessionInformation(IntPtr.Zero, -1, 8 /* WTSConnectState */, out buf, out len)) return false;
                    try { return Marshal.ReadInt32(buf) == 4; /* WTSDisconnected */ } finally { WTSFreeMemory(buf); }
                }
                catch { return false; }
            }
        }

        /// <summary>Trạng thái máy tại thời điểm hiện tại: lần thao tác chuột/phím gần nhất, cửa sổ đang active, phiên.</summary>
        public static string Snapshot()
        {
            var sb = new StringBuilder();
            try
            {
                var li = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO)) };
                if (GetLastInputInfo(ref li)) sb.Append("thao tác chuột/phím gần nhất ").Append(((uint)Environment.TickCount - li.dwTime) / 1000.0).Append("s trước");
            }
            catch { }
            try
            {
                IntPtr fg = GetForegroundWindow();
                var t = new StringBuilder(256); GetWindowText(fg, t, t.Capacity);
                uint pid; GetWindowThreadProcessId(fg, out pid);
                string pn = "?"; try { pn = Process.GetProcessById((int)pid).ProcessName; } catch { }
                sb.Append("; cửa sổ active: \"").Append(t).Append("\" (").Append(pn).Append(")");
            }
            catch { }
            sb.Append("; phiên: ").Append(SystemInformation.TerminalServerSession ? "từ xa (RDP)" : "tại máy");
            if (SessionDisconnected) sb.Append(" - ĐANG NGẮT (không có màn hình/GPU)");
            if (lastEvtAt != DateTime.MinValue) sb.Append("; sự kiện Windows gần nhất: ").Append(lastEvt).Append(" lúc ").Append(lastEvtAt.ToString("dd/MM HH:mm:ss"));
            return sb.ToString();
        }

        class Sink : NativeWindow
        {
            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_WTSSESSION_CHANGE) Note(WtsKind(m.WParam.ToInt32()), Wts(m.WParam.ToInt32()));
                else if (m.Msg == 0x218 && m.WParam.ToInt32() == 0x8013 && m.LParam != IntPtr.Zero) // WM_POWERBROADCAST / PBT_POWERSETTINGCHANGE
                {
                    try
                    {
                        var ps = (POWERBROADCAST_SETTING)Marshal.PtrToStructure(m.LParam, typeof(POWERBROADCAST_SETTING));
                        if (ps.PowerSetting == ConsoleDisplayState)
                        {
                            int st = Marshal.ReadInt32(m.LParam, 20); // Data (DWORD) ngay sau Guid(16) + DataLength(4)
                            if (st != lastDisplay)
                            {
                                bool first = lastDisplay < 0; lastDisplay = st;
                                if (!first) Note(st == 0 ? DisplayOff : st == 1 ? DisplayOn : DisplayDim, "Màn hình " + (st == 0 ? "TẮT" : st == 1 ? "BẬT" : "MỜ (sắp tắt)"));
                            }
                        }
                    }
                    catch { }
                }
                base.WndProc(ref m);
            }
        }

        static int lastDisplay = -1; // Trạng thái màn hình gần nhất (Windows gửi 1 lần ngay khi đăng ký -> không ghi lần đó)
        [StructLayout(LayoutKind.Sequential)] struct POWERBROADCAST_SETTING { public Guid PowerSetting; public uint DataLength; }
        [DllImport("user32.dll")] static extern IntPtr RegisterPowerSettingNotification(IntPtr h, ref Guid g, int flags);
        [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO p);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("wtsapi32.dll")] static extern bool WTSRegisterSessionNotification(IntPtr h, int flags);
        [DllImport("wtsapi32.dll")] static extern bool WTSQuerySessionInformation(IntPtr server, int session, int cls, out IntPtr buf, out uint len);
        [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr p);
    }
}
