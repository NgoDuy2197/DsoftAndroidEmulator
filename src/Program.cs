using System; // Kiểu cơ bản: AppDomain, STAThread
using System.Diagnostics; // Process
using System.IO; // Path, File
using System.Linq; // Any
using System.Runtime.InteropServices; // DllImport để gọi hàm Win32
using System.Threading; // Mutex, Timer
using System.Windows.Forms; // Application, MessageBox

[assembly: System.Reflection.AssemblyTitle("Dsoft Android Emulator")] // Tên hiển thị trong thuộc tính file exe
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")] // Phiên bản assembly

namespace DsoftEmu // Không gian tên chung của app
{
    /// <summary>Điểm vào chương trình: chặn chạy 2 bản, ghi log lỗi, bật DPI và mở cửa sổ chính.
    /// Ghi "nhịp sống" vào logs\alive.txt mỗi 30 giây; lần mở sau thấy lần trước không thoát sạch -> ghi lý do (Event Log) vào log.
    /// Tiến trình canh (DsoftEmu.exe --guard pid): app chết bất thường (không qua nút đóng) thì tự mở lại app.</summary>
    static class Program
    {
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware(); // Hàm Win32 báo app tự xử lý DPI (chữ không bị mờ)

        static System.Drawing.Icon appIcon; // Bộ nhớ đệm icon, nạp một lần

        /// <summary>Icon nhúng trong exe (từ ico.png lúc build), dùng cho thanh tiêu đề cửa sổ.</summary>
        public static System.Drawing.Icon AppIcon
        {
            get
            {
                if (appIcon == null) // Chưa nạp icon
                    try { appIcon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { } // Lấy icon từ chính file exe, lỗi thì để null
                return appIcon; // Trả icon (có thể null)
            }
        }

        /// <summary>Lần chạy trước tắt đột ngột: mô tả (để giám sát gửi Discord). null nếu lần trước thoát bình thường.</summary>
        public static string PrevCrash;

        static string AliveFile { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs", "alive.txt"); } }
        static string GuardFile { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs", "guard.txt"); } }
        static DateTime startedAt = DateTime.Now;
        static System.Threading.Timer beat;
        static volatile string exitReason; // != null: đang thoát có chủ đích (đóng app / Windows tắt)

        /// <summary>Hàm Main: khởi động app.</summary>
        [STAThread] // WinForms bắt buộc luồng chính kiểu STA
        static void Main(string[] args)
        {
            if (args.Length >= 2 && args[0] == "--guard") { Guard(args[1]); return; } // Tiến trình canh

            bool created; // true nếu mutex vừa được tạo mới (chưa có bản nào chạy)
            using (new Mutex(true, "DsoftEmu_single_instance", out created)) // Tạo mutex theo tên để chỉ cho chạy một bản
            {
                if (!created)
                {
                    if (args.Contains("--relaunch")) return; // Tiến trình canh mở lại nhưng đã có bản chạy -> thôi, không hiện hộp thoại
                    MessageBox.Show("Dsoft Emulator đang chạy rồi."); return; // Đã có bản khác chạy: báo và thoát
                }

                Log.Init(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs")); // Khởi tạo log ở thư mục logs cạnh exe
                // Lỗi không lường trước chỉ ghi log, không làm sập app.
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException); // Lỗi ở luồng UI đi vào sự kiện ThreadException
                Application.ThreadException += (s, e) => { Log.I("✖ Lỗi UI: " + e.Exception); Mark("lỗi UI " + e.Exception.GetType().Name + ": " + e.Exception.Message); }; // Ghi log lỗi luồng giao diện
                AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                {
                    Log.I("✖ Lỗi nghiêm trọng" + (e.IsTerminating ? " (app sẽ tắt)" : "") + ": " + e.ExceptionObject);
                    var ex = e.ExceptionObject as Exception;
                    Mark("✖ " + (ex != null ? ex.GetType().Name + ": " + ex.Message : "" + e.ExceptionObject)); // Để tiến trình canh báo kèm lỗi
                    Beat(null); // Không ghi lý do thoát -> tiến trình canh vẫn coi là sập, báo + mở lại
                };

                CheckPrevious(args.Contains("--relaunch")); // Lần trước có tắt đột ngột không -> ghi lý do
                Beat(null);
                beat = new System.Threading.Timer(_ => Beat(null), null, 10000, 10000); // Nhịp sống mỗi 10 giây (kèm trạng thái)
                Microsoft.Win32.SystemEvents.SessionEnding += (s, e) => { exitReason = "Windows đăng xuất / tắt máy"; Beat(exitReason); };
                StartGuard();

                try { SetProcessDPIAware(); } catch { } // Bật nhận biết DPI, lỗi thì bỏ qua
                Application.EnableVisualStyles(); // Dùng giao diện control kiểu Windows hiện đại
                Application.SetCompatibleTextRenderingDefault(false); // Vẽ chữ bằng GDI (TextRenderer) mặc định
                Application.Run(new MainForm()); // Mở cửa sổ chính và chạy vòng lặp sự kiện
                exitReason = exitReason ?? "đóng app";
                Log.I("App thoát (" + exitReason + ") sau " + Dur(DateTime.Now - startedAt) + ".");
                Beat(exitReason);
            }
        }

        /// <summary>Gọi từ MainForm khi người dùng đóng app (để tiến trình canh không mở lại).</summary>
        public static void MarkClosing() { exitReason = "đóng app"; Beat(exitReason); }

        // ---------- Dấu vết để biết app chết lúc đang làm gì ----------
        /// <summary>Việc / sự kiện đáng chú ý gần nhất (sự kiện Windows, bật/tắt lớp phủ...) kèm giờ.</summary>
        public static volatile string Crumb = "";
        public static void Mark(string what) { Crumb = DateTime.Now.ToString("HH:mm:ss") + " " + what; }
        /// <summary>Luồng giao diện còn chạy: MainForm cập nhật mỗi nhịp timer (1,5 giây).</summary>
        public static long UiBeatTicks = DateTime.Now.Ticks;

        [DllImport("user32.dll")] static extern uint GetGuiResources(IntPtr hProcess, uint flags); // 0 = GDI, 1 = USER
        static DateTime resLogAt = DateTime.MinValue, resWarnAt = DateTime.MinValue;

        /// <summary>Tài nguyên + trạng thái hiện tại của app (1 dòng). Đầy GDI/USER (giới hạn 10000) hay rò handle làm app sập không báo lỗi.</summary>
        public static string State()
        {
            var sb = new System.Text.StringBuilder();
            try
            {
                using (var p = Process.GetCurrentProcess())
                {
                    uint gdi = GetGuiResources(p.Handle, 0), user = GetGuiResources(p.Handle, 1);
                    sb.Append("RAM ").Append(p.PrivateMemorySize64 / 1048576).Append(" MB · handle ").Append(p.HandleCount)
                      .Append(" · GDI ").Append(gdi).Append(" · USER ").Append(user).Append(" · luồng ").Append(p.Threads.Count);
                    if ((gdi > 6000 || user > 6000 || p.HandleCount > 20000) && (DateTime.Now - resWarnAt).TotalHours >= 1)
                    { resWarnAt = DateTime.Now; Log.I("⚠ [app] Tài nguyên app cao bất thường (có thể rò rỉ, chạm 10000 GDI/USER là app sập): " + sb); }
                }
            }
            catch { }
            sb.Append(" · UI phản hồi ").Append((int)(DateTime.Now - new DateTime(Interlocked.Read(ref UiBeatTicks))).TotalSeconds).Append("s trước");
            try { sb.Append(" · lớp phủ ").Append(ScreenFilter.Summary).Append(" · tên phím ").Append(KeyHud.Count); } catch { }
            try { sb.Append(" · ").Append(SysLog.GpuContext(false)); } catch { }
            string c = Crumb; if (c.Length > 0) sb.Append(" · việc cuối: ").Append(c);
            return sb.ToString().Replace("|", "/").Replace("\r", " ").Replace("\n", " ");
        }

        // alive.txt: pid | lúc mở | lần ghi cuối | lý do thoát (rỗng = đang chạy) | trạng thái lúc ghi
        static void Beat(string reason)
        {
            try
            {
                string st = State();
                File.WriteAllText(AliveFile, Process.GetCurrentProcess().Id + "|" + startedAt.Ticks + "|" + DateTime.Now.Ticks + "|" + (reason ?? exitReason ?? "") + "|" + st);
                // Lịch sử nhịp sống mỗi 30 giây vào diag.log (xoay vòng, chỉ giữ gần đây): xem tài nguyên / trạng thái trước lúc sập
                if ((DateTime.Now - resLogAt).TotalSeconds >= 29) { resLogAt = DateTime.Now; Log.D("[app] " + st); }
            }
            catch { }
        }

        static bool ReadAlive(out int pid, out DateTime start, out DateTime last, out string reason) { string st; return ReadAlive(out pid, out start, out last, out reason, out st); }
        static bool ReadAlive(out int pid, out DateTime start, out DateTime last, out string reason, out string state)
        {
            pid = 0; start = last = DateTime.MinValue; reason = ""; state = "";
            try
            {
                var p = File.ReadAllText(AliveFile).Split('|');
                if (p.Length < 4) return false;
                pid = int.Parse(p[0]); start = new DateTime(long.Parse(p[1])); last = new DateTime(long.Parse(p[2])); reason = p[3];
                if (p.Length >= 5) state = p[4];
                return true;
            }
            catch { return false; }
        }

        // Mã thoát Windows hay gặp -> nghĩa
        static string ExitText(int code)
        {
            switch ((uint)code)
            {
                case 0xC0000005: return "0xC0000005 = lỗi truy cập bộ nhớ (sập ở code native / driver)";
                case 0xC0000409: return "0xC0000409 = tràn bộ đệm / FailFast (sập ngay, không qua bắt lỗi .NET)";
                case 0xC00000FD: return "0xC00000FD = tràn stack";
                case 0xE0434352: return "0xE0434352 = lỗi .NET không bắt được";
                case 0xC0000374: return "0xC0000374 = hỏng heap";
                case 0x80131506: return "0x80131506 = lỗi nội bộ .NET runtime";
                case 0xC000013A: return "0xC000013A = bị Ctrl+C / đóng console";
                case 1: return "1 = bị kill (Task Manager / taskkill) hoặc thoát lỗi";
                case 0xFFFFFFFF: return "-1 = bị kill cưỡng bức (Task Manager / Stop-Process / phần mềm khác)";
                case 0: return "0 = tự thoát (không qua nút đóng)";
                default: return "0x" + ((uint)code).ToString("X8");
            }
        }

        // Lần trước không ghi lý do thoát -> app bị sập / bị kill: tìm lỗi trong Event Log quanh lúc đó
        static void CheckPrevious(bool relaunched)
        {
            int pid; DateTime start, last; string reason, state;
            if (!ReadAlive(out pid, out start, out last, out reason, out state) || reason.Length > 0) return; // Thoát sạch / tiến trình canh đã báo
            string head = "⚠ Lần chạy trước (pid " + pid + ", mở lúc " + start.ToString("dd/MM HH:mm:ss") + ") TẮT ĐỘT NGỘT, lần cuối còn sống lúc " +
                          last.ToString("dd/MM HH:mm:ss") + " (" + Dur(last - start) + " sau khi mở)" + (relaunched ? " · tiến trình canh đã tự mở lại app" : "");
            Log.I(head);
            if (state.Length > 0) Log.I("   Trạng thái cuối: " + state);
            var faults = SysLog.AppFaults("DsoftEmu.exe", last.AddMinutes(-1), last.AddMinutes(3));
            if (faults.Count == 0) Log.I("   Event Log không có lỗi của DsoftEmu.exe lúc đó -> có thể bị kill (Task Manager / phần mềm khác) hoặc Windows không kịp ghi.");
            foreach (var f in faults) Log.I("   " + f);
            PrevCrash = head + (faults.Count > 0 ? "\n" + string.Join("\n", faults.Take(3)) : "\nEvent Log không có lỗi của app lúc đó");
        }

        // ---------- Tiến trình canh ----------
        static void StartGuard()
        {
            try
            {
                if (!new Settings(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.ini")).GetBool("AppGuard", true)) return; // Mặc định bật
                Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--guard " + Process.GetCurrentProcess().Id) { UseShellExecute = false, CreateNoWindow = true });
            }
            catch (Exception ex) { Log.I("Không bật được tiến trình canh: " + ex.Message); }
        }

        static void Guard(string pidText)
        {
            int pid; if (!int.TryParse(pidText, out pid)) return;
            int code = int.MinValue;
            // Mở handle NGAY (sau khi tiến trình chết mới mở thì không đọc được mã thoát), chờ app chính thoát, lấy mã thoát
            try { using (var p = Process.GetProcessById(pid)) { var keep = p.Handle; p.WaitForExit(); try { code = p.ExitCode; } catch { } } } catch { }
            var died = DateTime.Now;
            Thread.Sleep(1500);
            int p2; DateTime start, last; string reason, state;
            if (!ReadAlive(out p2, out start, out last, out reason, out state) || p2 != pid || reason.Length > 0) return; // Thoát sạch / có chủ đích
            // Đánh dấu đã xử lý TRƯỚC khi mở lại (bản mới không báo trùng, và bản mới sẽ ghi đè alive.txt bằng nhịp sống của nó)
            try { File.WriteAllText(AliveFile, pid + "|" + start.Ticks + "|" + last.Ticks + "|sập (tiến trình canh đã báo)|" + state); } catch { }
            // Chống mở lại liên tục: tối đa 3 lần / giờ
            var now = DateTime.Now;
            var times = new System.Collections.Generic.List<DateTime>();
            try { foreach (var l in File.ReadAllLines(GuardFile)) { long t; if (long.TryParse(l, out t) && (now - new DateTime(t)).TotalHours < 1) times.Add(new DateTime(t)); } } catch { }
            bool relaunch = times.Count < 3;
            if (relaunch)
            {
                times.Add(now);
                try { File.WriteAllLines(GuardFile, times.Select(t => t.Ticks.ToString()).ToArray()); } catch { }
                try { Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--relaunch") { UseShellExecute = false, WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory }); } catch { relaunch = false; }
            }
            Report(pid, code, died, start, last, state, relaunch); // Log + Event Log + Discord (sau khi đã mở lại app cho nhanh)
        }

        // Tiến trình canh: ghi log + báo Discord NGAY lúc app chết (mã thoát, trạng thái cuối, lỗi trong Event Log), đánh dấu đã báo
        static void Report(int pid, int code, DateTime died, DateTime start, DateTime last, string state, bool relaunched)
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            try { Log.Init(Path.Combine(baseDir, "logs")); } catch { }
            string head = "App DsoftEmu (pid " + pid + ") TẮT ĐỘT NGỘT lúc " + died.ToString("dd/MM HH:mm:ss") + " · " +
                          (code == int.MinValue ? "không đọc được mã thoát" : "mã " + ExitText(code)) + " · đã chạy " + Dur(died - start) +
                          " · nhịp sống cuối " + last.ToString("HH:mm:ss");
            Log.I("✖ [canh] " + head);
            if (state.Length > 0) Log.I("✖ [canh] Trạng thái cuối: " + state);
            try // 6 nhịp sống gần nhất (mỗi 30 giây) từ diag.log -> thấy tài nguyên / trạng thái thay đổi thế nào trước lúc sập
            {
                string dl = Path.Combine(baseDir, "logs", "diag.log");
                if (File.Exists(dl))
                    foreach (var l in File.ReadAllLines(dl).Where(x => x.Contains("[app]")).Reverse().Take(6).Reverse())
                        Log.I("✖ [canh] trước đó: " + l);
            }
            catch { }
            Thread.Sleep(3500); // Chờ Windows ghi Event Log
            var faults = SysLog.AppFaults("DsoftEmu.exe", start.AddMinutes(-1) > died.AddMinutes(-10) ? start.AddMinutes(-1) : died.AddMinutes(-10), DateTime.Now.AddMinutes(1));
            if (faults.Count == 0) Log.I("✖ [canh] Event Log không có lỗi của DsoftEmu.exe" + (code == 1 ? " -> nhiều khả năng bị kill" : ""));
            foreach (var f in faults) Log.I("✖ [canh] " + f);
            try
            {
                var S = new Settings(Path.Combine(baseDir, "settings.ini"));
                string url = S.Get("DiscordWebhook", "").Trim();
                if (!Discord.ValidUrl(url) || !S.GetBool("WatchAlerts", true)) return;
                string name = S.Get("DiscordName", "").Trim(); if (name.Length == 0) name = Environment.MachineName;
                string text = "**[" + name + "]** 🔴 " + head + (relaunched ? " → đã tự mở lại app." : " → KHÔNG tự mở lại (quá 3 lần / giờ).") + "\n📋 " + (state.Length > 0 ? state : "không có trạng thái") +
                              (faults.Count > 0 ? "\n🔎 " + faults[faults.Count - 1] : "\n🔎 Event Log không có lỗi của app");
                for (int i = 0; i < 3; i++) // Mạng chập chờn: thử 3 lần
                {
                    int http; double ra;
                    string err = Discord.Send(url, text, null, null, out http, out ra);
                    if (err == null) { Log.I("[canh] Đã báo Discord."); break; }
                    Log.I("[canh] Gửi Discord lỗi: " + err);
                    Thread.Sleep(ra > 0 ? (int)(ra * 1000) : 5000);
                }
            }
            catch (Exception ex) { Log.I("[canh] Báo Discord lỗi: " + ex.Message); }
        }

        static string Dur(TimeSpan t)
        {
            if (t.TotalHours >= 1) return (int)t.TotalHours + " giờ " + t.Minutes + " phút";
            if (t.TotalMinutes >= 1) return (int)t.TotalMinutes + " phút " + t.Seconds + " giây";
            return Math.Max(0, (int)t.TotalSeconds) + " giây";
        }
    }
}
