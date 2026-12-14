using System; // DateTime, TimeSpan, Func, Action
using System.Collections.Generic; // List, Dictionary
using System.Drawing; // Bitmap, Graphics
using System.Drawing.Drawing2D; // InterpolationMode
using System.Drawing.Imaging; // ImageFormat, ImageCodecInfo
using System.IO; // File, Directory, Path, DriveInfo, MemoryStream
using System.Linq; // FirstOrDefault, Any
using System.Net; // HttpWebRequest, WebException, ServicePointManager
using System.Net.NetworkInformation; // Ping
using System.Runtime.InteropServices; // DllImport
using System.Text; // Encoding, StringBuilder
using System.Threading; // Thread

namespace DsoftEmu // Không gian tên chung của app
{
    /// <summary>Gửi tin nhắn (kèm 1 ảnh nếu có) tới Discord webhook. Không cần thư viện ngoài.</summary>
    public static class Discord
    {
        /// <summary>Webhook hợp lệ: https://discord.com/api/webhooks/... (hoặc discordapp.com, ptb., canary.)</summary>
        public static bool ValidUrl(string url)
        {
            Uri u;
            if (!Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out u) || u.Scheme != "https") return false;
            string h = u.Host.ToLowerInvariant();
            bool host = h == "discord.com" || h == "discordapp.com" || h.EndsWith(".discord.com");
            return host && u.AbsolutePath.StartsWith("/api/webhooks/");
        }

        /// <summary>Gửi; trả null nếu thành công, ngược lại trả mô tả lỗi. retryAfterSec > 0 khi bị giới hạn tốc độ (429).
        /// fileName quyết định kiểu ảnh: .png hoặc .jpg</summary>
        public static string Send(string url, string text, byte[] img, string fileName, out int httpCode, out double retryAfterSec)
        {
            httpCode = 0; retryAfterSec = 0;
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; // .NET 4.8 mặc định có thể chưa bật TLS 1.2
            if (text != null && text.Length > 1900) text = text.Substring(0, 1900) + "…"; // Discord giới hạn 2000 ký tự
            string b = "----dsoft" + DateTime.Now.Ticks.ToString("x"); // Ranh giới multipart
            var ms = new MemoryStream();
            Action<string> w = t => { var x = Encoding.UTF8.GetBytes(t); ms.Write(x, 0, x.Length); };
            w("--" + b + "\r\nContent-Disposition: form-data; name=\"payload_json\"\r\nContent-Type: application/json\r\n\r\n");
            w("{\"content\":" + Json(text ?? "") + "}\r\n");
            if (img != null && img.Length > 0)
            {
                string fn = fileName ?? "screen.png";
                string ct = fn.EndsWith(".jpg") ? "image/jpeg" : "image/png";
                w("--" + b + "\r\nContent-Disposition: form-data; name=\"files[0]\"; filename=\"" + fn + "\"\r\nContent-Type: " + ct + "\r\n\r\n");
                ms.Write(img, 0, img.Length);
                w("\r\n");
            }
            w("--" + b + "--\r\n");

            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "POST";
                req.ContentType = "multipart/form-data; boundary=" + b;
                req.UserAgent = "DsoftEmu-Watch";
                req.Timeout = req.ReadWriteTimeout = 30000;
                req.ContentLength = ms.Length;
                using (var rs = req.GetRequestStream()) ms.WriteTo(rs);
                using (var r = (HttpWebResponse)req.GetResponse()) { httpCode = (int)r.StatusCode; return null; }
            }
            catch (WebException ex)
            {
                var r = ex.Response as HttpWebResponse;
                if (r == null) return ex.Message; // Lỗi mạng (không tới được Discord)
                httpCode = (int)r.StatusCode;
                string body = "";
                try { using (var sr = new StreamReader(r.GetResponseStream())) body = sr.ReadToEnd(); } catch { }
                if (httpCode == 429) { double.TryParse(r.Headers["Retry-After"], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out retryAfterSec); if (retryAfterSec <= 0) retryAfterSec = 5; }
                return "HTTP " + httpCode + " " + (body.Length > 200 ? body.Substring(0, 200) : body);
            }
            catch (Exception ex) { return ex.Message; }
        }

        // Chuỗi JSON an toàn
        static string Json(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in s)
            {
                if (c == '"' || c == '\\') sb.Append('\\').Append(c);
                else if (c == '\n') sb.Append("\\n");
                else if (c == '\r') { }
                else if (c == '\t') sb.Append("\\t");
                else if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                else sb.Append(c);
            }
            return sb.Append('"').ToString();
        }
    }

    /// <summary>
    /// Giám sát nhẹ + gửi Discord cho TẤT CẢ máy. Mỗi WatchSec giây kiểm tra:
    ///  - Chung: mạng PC (ping từ Windows, mất / chậm), RAM trống, ổ đĩa trống
    ///  - Từng máy đang chạy: emulator còn phản hồi (lệnh console "ping", không cần ADB),
    ///    mạng trong Android (CHỈ khi máy đó bật ADB), boot quá lâu; crash / bị đóng (theo sự kiện)
    /// Chỉ báo khi trạng thái ĐỔI (mất -> có lại), không spam.
    ///
    /// Gửi tách khỏi chụp: chụp xong chỉ bỏ tin (ảnh byte[] trong RAM) vào hàng đợi.
    /// Luồng gửi (ưu tiên thấp) quét mỗi SendScanSec giây; mọi tin đã tới hạn được GỘP thành 1 tin Discord,
    /// ảnh của các tin/máy được GHÉP thành 1 ảnh lưới có nhãn "Máy N".
    /// Gửi lỗi -> thử lại theo RetryMins (mặc định 1, 3, 5 phút), hết lượt thì bỏ.
    /// Đang biết PC mất mạng thì tạm dừng gửi, không tính lượt thử -> có mạng lại thì gửi bù.
    /// </summary>
    public class Watchdog
    {
        readonly Settings S;
        readonly Func<IList<EmulatorController>> machines; // Danh sách máy hiện tại
        readonly Func<EmulatorController, bool> adbReady; // Máy đó đang dùng được ADB (để ping trong Android)
        volatile bool quit;

        class Shot { public string Label; public byte[] Png; }
        class Msg
        {
            public DateTime At; public string Icon, Text; // Một dòng tin
            public List<Shot> Shots = new List<Shot>();   // Ảnh kèm (mỗi máy một ảnh)
            public int Tries; public DateTime NextTry;    // Lịch thử lại
            public string Body; public byte[] Img; public string ImgName; // Đã gộp sẵn (khi gửi lỗi giữ nguyên để thử lại)
        }
        readonly List<Msg> queue = new List<Msg>(); // Hàng đợi trong RAM
        const int MaxQueue = 30;
        readonly object qlk = new object();
        readonly AutoResetEvent wake = new AutoResetEvent(false); // Đánh thức luồng gửi sớm (chụp tay)

        // Trạng thái từng mục: số lần lỗi liên tiếp, đang báo lỗi chưa, từ lúc nào
        class Probe { public int Bad, Good; public bool Down; public DateTime Since; }
        readonly Probe pcNet = new Probe(), pcSlow = new Probe(), ram = new Probe(), disk = new Probe();
        class Inst
        {
            public Probe Console = new Probe(), DroidNet = new Probe(); public bool Crashed, BootSlowSent;
            // Phát hiện đứng hình: dấu vân ảnh lúc bắt đầu đứng yên, từ lúc nào, đã báo chưa, lần chụp tới
            public byte[] Fp; public DateTime SameSince, NextFreeze; public bool Frozen;
            // Thống kê ping trong Android theo giờ (để thấy rớt gói lẻ tẻ) + các lần ping lỗi gần đây (kèm vào chẩn đoán đứng hình)
            public int NetOk, NetFail; public double NetMsSum, NetMsMax; public DateTime NetHourAt = DateTime.Now;
            public readonly List<DateTime> NetFails = new List<DateTime>();
            public string NetDiag; // Chẩn đoán lúc Android bắt đầu rớt mạng (kèm vào cảnh báo)
        }
        readonly Dictionary<EmulatorController, Inst> inst = new Dictionary<EmulatorController, Inst>();
        DateTime nextCheck, nextShot = DateTime.MaxValue;
        int shotMinApplied = -1;

        public Watchdog(Settings s, Func<IList<EmulatorController>> machines, Func<EmulatorController, bool> adbReady)
        { S = s; this.machines = machines; this.adbReady = adbReady; SysLog.Changed += OnSys; }

        // ---------- Thống kê cho tin tóm tắt hằng ngày (trong RAM, tính từ lúc mở app / lần tóm tắt trước) ----------
        class Day
        {
            public DateTime Since = DateTime.Now;
            public Dictionary<string, double> RunSec = new Dictionary<string, double>(); // Máy -> số giây chạy
            public int Crash, Closed, Hang, Freeze, PcNet, DroidNet, Gpu, Sleep, RdpDrop;
            public double PcNetSec; // Tổng thời gian PC mất mạng
            public int MacroStarts0, MacroLoops0; // Mốc bộ đếm macro lúc bắt đầu kỳ
        }
        Day day = NewDay();
        DateTime lastTick = DateTime.Now;
        static Day NewDay() { return new Day { MacroStarts0 = MacroRunner.StatStarts, MacroLoops0 = MacroRunner.StatLoops }; }
        // Giờ gửi tóm tắt "HH:mm" (rỗng = tắt)
        TimeSpan? DailyAt
        {
            get { TimeSpan t; string v = S.Get("DailyAt", "22:00").Trim(); return v.Length > 0 && TimeSpan.TryParse(v, out t) && t < TimeSpan.FromDays(1) ? t : (TimeSpan?)null; }
        }
        bool PowerAlerts { get { return S.GetBool("PowerAlerts", true); } }
        // Ngữ cảnh: sự kiện Windows trong 10 phút trước (màn hình tắt, ngủ, RDP...) - để đoán nguyên nhân mất mạng / treo
        static string Ctx() { string r = SysLog.Recent(TimeSpan.FromMinutes(10)); return r.Length > 0 ? " · 10 phút trước có: " + r : ""; }

        // Sự kiện Windows (luồng giao diện): đếm + báo Discord những sự kiện ảnh hưởng tới treo máy
        void OnSys(int kind, string text)
        {
            if (kind == SysLog.Suspend) day.Sleep++;
            if (kind == SysLog.RemoteDisconnect) { OnRdpDisconnect(); return; }
            if (!Enabled || !Alerts || !PowerAlerts) return;
            bool running = All.Any(e => e.Running);
            if (!running) return;
            switch (kind)
            {
                case SysLog.Suspend:
                    Alert("💤", "PC sắp NGỦ → giả lập, macro và mạng sẽ dừng (tin này gửi khi PC thức dậy)", null, false);
                    break;
                case SysLog.Resume:
                    Alert("☀️", "PC thức dậy" + (SysLog.SuspendAt != DateTime.MinValue ? " sau " + Dur(DateTime.Now - SysLog.SuspendAt) + " ngủ" : "") + ". Mạng Android có thể cần ⇄ Làm mới mạng", null, false);
                    break;
                case SysLog.Ending:
                    Alert("🔴", text + " → giả lập sẽ bị đóng", null, false);
                    break;
                case SysLog.GpuDriver:
                    day.Gpu++;
                    Alert("🟠", text + " → giả lập có thể đứng hình / crash. " + SysLog.GpuContext(false), null, false);
                    break;
            }
        }

        // Ngắt RDP: chờ 6 giây xem phiên có được nối về màn hình thật không (nút "Ngắt RDP giữ phiên" / tscon)
        // -> có: báo OK (giả lập giữ GPU); không: cảnh báo đóng cửa sổ RDP như cũ
        void OnRdpDisconnect()
        {
            var at = DateTime.Now;
            bool byButton = (at - SysLog.TsconAt).TotalSeconds < 60;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                if (!byButton) Thread.Sleep(6000);
                bool toConsole = byButton || SysLog.ConsoleConnectAt >= at.AddSeconds(-3);
                if (toConsole) Log.I("[sys] Ngắt RDP " + (byButton ? "bằng nút \"Ngắt RDP giữ phiên\"" : "kèm chuyển phiên về màn hình thật") + " → phiên vẫn có màn hình, giả lập giữ GPU.");
                else day.RdpDrop++;
                if (!Enabled || !Alerts || !PowerAlerts || !All.Any(e => e.Running)) return;
                if (toConsole) Alert("✅", "Đã ngắt RDP giữ phiên: phiên chuyển về màn hình thật, giả lập giữ GPU (không phải đóng cửa sổ RDP).", null, false);
                else Alert("🟠", "Phiên RDP bị NGẮT (đóng cửa sổ RDP) → giả lập có thể mất GPU / đứng hình. Lần sau dùng nút \"Ngắt RDP giữ phiên\" (thanh bên)", null, false);
            });
        }

        // Cộng thời gian chạy + gửi tóm tắt khi qua mốc giờ (gọi mỗi giây)
        void DailyTick(DateTime now, IList<EmulatorController> all)
        {
            double dt = Math.Min(10, (now - lastTick).TotalSeconds); // PC ngủ / đứng lâu: không cộng khoảng trống
            var prev = lastTick; lastTick = now;
            foreach (var e in all.Where(x => x.Running))
            {
                double v; day.RunSec.TryGetValue(e.Label, out v); day.RunSec[e.Label] = v + Math.Max(0, dt);
            }
            var at = DailyAt;
            if (at == null) return;
            var mark = now.Date + at.Value;
            if (!(prev < mark && now >= mark)) return; // Chỉ gửi đúng lúc đi qua mốc giờ
            var d = day; day = NewDay();
            var m = new Msg { At = now, Icon = "📋", Text = Summary(d, now) + Stats() };
            if (all.Any(Shootable)) ShootAll(m, false);
            Log.I("Tóm tắt hằng ngày: " + m.Text.Replace("\n", " | "));
            Enqueue(m, true);
        }

        string Summary(Day d, DateTime now)
        {
            var sb = new StringBuilder("Tóm tắt từ " + d.Since.ToString("HH:mm dd/MM") + " (" + Dur(now - d.Since) + ")");
            sb.Append("\n⏱ Chạy: ").Append(d.RunSec.Count == 0 ? "không máy nào" : string.Join(", ", d.RunSec.OrderBy(x => x.Key).Select(x => x.Key + " " + Dur(TimeSpan.FromSeconds(x.Value)))));
            var bad = new List<string>();
            if (d.Crash > 0) bad.Add("crash " + d.Crash);
            if (d.Closed > 0) bad.Add("bị đóng " + d.Closed);
            if (d.Hang > 0) bad.Add("emulator treo " + d.Hang);
            if (d.Freeze > 0) bad.Add("đứng hình " + d.Freeze);
            if (d.Gpu > 0) bad.Add("lỗi GPU " + d.Gpu);
            if (d.PcNet > 0) bad.Add("PC mất mạng " + d.PcNet + " lần (" + Dur(TimeSpan.FromSeconds(d.PcNetSec)) + ")");
            if (d.DroidNet > 0) bad.Add("Android mất mạng " + d.DroidNet);
            if (d.Sleep > 0) bad.Add("PC ngủ " + d.Sleep);
            if (d.RdpDrop > 0) bad.Add("ngắt RDP " + d.RdpDrop);
            sb.Append("\n").Append(bad.Count == 0 ? "✅ Không có sự cố" : "⚠ " + string.Join(" · ", bad));
            int ms = MacroRunner.StatStarts - d.MacroStarts0, ml = MacroRunner.StatLoops - d.MacroLoops0;
            sb.Append("\n🤖 Macro: ").Append(ms == 0 && ml == 0 ? "không chạy" : ms + " lần bật, " + ml + " vòng xong");
            return sb.ToString();
        }

        /// <summary>Gửi tóm tắt ngay (nút trên UI), không reset bộ đếm. Chạy ở luồng nền.</summary>
        public void SendSummaryNow()
        {
            var m = new Msg { At = DateTime.Now, Icon = "📋", Text = Summary(day, DateTime.Now) + Stats() };
            ShootAll(m, false);
            Enqueue(m, true);
        }

        // Cấu hình (đọc trực tiếp settings mỗi lần -> đổi trên UI là áp dụng ngay)
        public string Url { get { return S.Get("DiscordWebhook", "").Trim(); } }
        public bool Enabled { get { return Discord.ValidUrl(Url); } }
        string Name { get { string n = S.Get("DiscordName", "").Trim(); return n.Length > 0 ? n : Environment.MachineName; } }
        bool Alerts { get { return S.GetBool("WatchAlerts", true); } }
        bool AlertShot { get { return S.GetBool("WatchAlertShot", true); } }
        int CheckSec { get { return Math.Max(10, S.GetInt("WatchSec", 30)); } }
        int ShotMin { get { return Math.Max(0, S.GetInt("ShotMin", 30)); } }
        int SendScanSec { get { return Math.Max(2, S.GetInt("SendScanSec", 10)); } }
        int SlowMs { get { return Math.Max(50, S.GetInt("WatchSlowMs", 300)); } }
        string PingHost { get { return S.Get("PingHost", "8.8.8.8"); } }
        int FreezeMin { get { return Math.Max(0, S.GetInt("FreezeMin", 10)); } } // Đứng hình bao lâu thì báo (0 = tắt)
        bool ShotStats { get { return S.GetBool("ShotStats", true); } } // Ảnh định kỳ kèm dòng tài nguyên
        // Lịch thử lại (phút), vd "1,3,5" = thử lại 3 lần sau 1, 3, 5 phút; rỗng = không thử lại
        int[] RetryMins
        {
            get
            {
                var r = new List<int>();
                foreach (var p in S.Get("RetryMins", "1,3,5").Split(',', ';', ' '))
                { int v; if (int.TryParse(p.Trim(), out v) && v > 0) r.Add(Math.Min(v, 1440)); }
                return r.ToArray();
            }
        }
        IList<EmulatorController> All { get { return machines().ToList(); } }
        bool Multi { get { return EmulatorController.Count > 1; } }
        string Who(EmulatorController e) { return Multi ? e.Label + ": " : ""; } // Tiền tố tên máy khi có nhiều máy

        Inst St(EmulatorController e)
        {
            lock (inst) { Inst s; if (!inst.TryGetValue(e, out s)) inst[e] = s = new Inst(); return s; }
        }

        /// <summary>Theo dõi sự kiện của một máy (gọi khi tạo máy).</summary>
        public void Attach(EmulatorController e)
        {
            e.Exited += (code, unexpected) => OnExit(e, code, unexpected);
            e.Booted += () => OnBooted(e);
            e.GpuFallback += () =>
            {
                var s = St(e); Reset(s.Console); s.BootSlowSent = false; s.Crashed = true; day.Gpu++;
                if (Enabled && Alerts) Alert("🟠", Who(e) + "GPU không dùng được (Android treo khi boot) · tự bật lại bằng swangle (vẽ bằng CPU)", null, false);
            };
        }

        public void Start()
        {
            new Thread(Loop) { IsBackground = true, Name = "watchdog", Priority = ThreadPriority.BelowNormal }.Start();
            new Thread(SendLoop) { IsBackground = true, Name = "discord-send", Priority = ThreadPriority.BelowNormal }.Start();
            if (Program.PrevCrash != null && Enabled && Alerts) Alert("🔴", "App DsoftEmu bị TẮT ĐỘT NGỘT ở lần chạy trước (giả lập có thể vẫn chạy nhưng không ai giám sát).\n" + Program.PrevCrash, null, false);
        }

        /// <summary>qemu crash: chờ Windows ghi Event Log rồi lấy module gây lỗi (vd driver đồ hoạ ig9icd64.dll) -> log + Discord.</summary>
        void CrashFault(EmulatorController e)
        {
            var at = DateTime.Now;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Thread.Sleep(5000);
                var f = SysLog.AppFaults("qemu-system", at.AddMinutes(-2), DateTime.Now.AddMinutes(1));
                if (f.Count == 0) { Log.I("[crash] Event Log không có lỗi qemu lúc " + at.ToString("HH:mm:ss")); return; }
                foreach (var l in f) Log.I("[crash] " + l);
                if (Enabled && Alerts) Alert("🔎", Who(e) + "Chi tiết crash (Event Log): " + f[f.Count - 1], null, false);
            });
        }

        public void Stop() { quit = true; wake.Set(); }

        // Luồng kiểm tra + chụp: thức mỗi giây chỉ để so mốc thời gian (gần như không tốn CPU)
        void Loop()
        {
            while (!quit)
            {
                try { Tick(); } catch (Exception ex) { Log.I("Giám sát lỗi: " + ex.Message); }
                Thread.Sleep(1000);
            }
        }

        // Luồng gửi: ngủ SendScanSec giây (hoặc tới khi được đánh thức) rồi quét hàng đợi
        void SendLoop()
        {
            while (!quit)
            {
                wake.WaitOne(SendScanSec * 1000);
                if (quit) return;
                try { Flush(); } catch (Exception ex) { Log.I("Gửi Discord lỗi: " + ex.Message); }
            }
        }

        void Tick()
        {
            if (!Enabled) { lastTick = DateTime.Now; return; }
            var now = DateTime.Now;
            var all = All;
            try { DailyTick(now, all); } catch (Exception ex) { Log.I("Tóm tắt hằng ngày lỗi: " + ex.Message); }

            // Đổi chu kỳ chụp trên UI -> tính lại mốc chụp
            if (ShotMin != shotMinApplied) { shotMinApplied = ShotMin; nextShot = ShotMin > 0 ? now.AddMinutes(ShotMin) : DateTime.MaxValue; }
            if (ShotMin > 0 && now >= nextShot)
            {
                nextShot = now.AddMinutes(ShotMin);
                if (all.Any(Shootable))
                {
                    SendShot("Ảnh định kỳ (mỗi " + ShotMin + " phút)", false);
                }
            }

            if (now < nextCheck) return;
            nextCheck = now.AddSeconds(CheckSec);
            var running = all.Where(e => e.Running).ToList();
            // Chỉ giám sát khi có máy đang chạy; ngừng giám sát thì bỏ cờ "PC mất mạng" để luồng gửi không bị chặn mãi
            if (!Alerts || running.Count == 0) { if (pcNet.Down) Reset(pcNet); return; }
            CheckPcNet();
            CheckHost();
            foreach (var e in running)
            {
                CheckConsole(e);
                CheckDroidNet(e);
                try { CheckFreeze(e); } catch (Exception ex) { Log.I("Kiểm tra đứng hình lỗi: " + ex.Message); }
                var s = St(e);
                if (!e.IsBooted && !s.BootSlowSent && (now - e.StartedAt).TotalMinutes > 6)
                {
                    s.BootSlowSent = true;
                    Alert("🟠", Who(e) + "Android chưa boot xong sau 6 phút (xem logs)", e, false);
                }
            }
        }

        // ---------- Các phép kiểm tra ----------

        void CheckPcNet()
        {
            long ms = PingHostMs();
            Track(pcNet, ms < 0, 2, 1,
                () => { day.PcNet++; Alert("🔴", "PC mất mạng (ping " + PingHost + " không phản hồi). Tin sẽ gửi bù khi có mạng lại." + Ctx(), null, false); },
                d => { day.PcNetSec += d.TotalSeconds; Alert("🟢", "PC có mạng lại · mất " + Dur(d) + Ctx(), null, false); });
            if (ms >= 0)
                Track(pcSlow, ms >= SlowMs, 3, 3,
                    () => Alert("🟠", "Mạng PC chậm: ping " + ms + " ms (ngưỡng " + SlowMs + " ms)", null, false),
                    d => Alert("🟢", "Mạng PC hết chậm: ping " + ms + " ms · kéo dài " + Dur(d), null, false));
        }

        void CheckConsole(EmulatorController e)
        {
            string r = e.EmuConsole("ping", 6000) ?? "";
            Track(St(e).Console, !r.Contains("OK"), 2, 1,
                () => { day.Hang++; Alert("🔴", Who(e) + "Emulator không phản hồi (có thể bị treo)" + Ctx(), e, true); },
                d => Alert("🟢", Who(e) + "Emulator phản hồi lại · treo " + Dur(d), null, false));
        }

        void CheckDroidNet(EmulatorController e)
        {
            var s = St(e);
            // Chỉ khi máy bật ADB, Android đã boot và PC đang có mạng (PC mất mạng thì Android mất theo, không báo trùng)
            if (!adbReady(e) || !e.IsBooted || pcNet.Down || s.Console.Down) { if (s.DroidNet.Down && !adbReady(e)) Reset(s.DroidNet); return; }
            // 2 phút đầu sau khi bật: Wi-Fi ảo chưa lên xong + adb hay "offline" -> chưa kiểm tra (trước đây báo nhầm sau mỗi lần boot)
            if ((DateTime.Now - e.StartedAt).TotalSeconds < 120) return;
            var adb = e.NewAdb();
            string st = adb.State();
            if (st != "device") return; // adb chưa kết nối / offline: không biết Android có mạng hay không -> không tính là mất mạng
            string r = adb.Shell("\"ping -c1 -W2 " + PingHost + " | grep -o 'time=[0-9.]*' || echo NET_FAIL\"", 8000) ?? "";
            bool ok = r.Contains("time=");
            if (!ok && !r.Contains("NET_FAIL")) return; // Lệnh adb hỏng giữa chừng (không phải kết quả ping) -> bỏ qua lượt này
            NetStat(e, s, ok, r);
            if (!ok && !s.DroidNet.Down)
            {
                Log.D("[net] " + e.Label + ": ping " + PingHost + " trong Android không phản hồi (lần " + (s.DroidNet.Bad + 1) + ")");
                // Lần rớt đầu: xem gãy ở khâu nào ngay lúc đang rớt (mạng hay tự hồi sau ~1 phút, đợi báo thì đã hết dấu vết)
                if (s.DroidNet.Bad == 0) { s.NetDiag = NetDiag(e); Log.D("[net] " + e.Label + " chẩn đoán: " + s.NetDiag); }
            }
            Track(s.DroidNet, !ok, 2, 1,
                () => { day.DroidNet++; Alert("🔴", Who(e) + "Android mất mạng (PC vẫn có mạng). Thử ⇄ Làm mới mạng." + (s.NetDiag != null ? "\n🔎 " + s.NetDiag : "") + Ctx(), e, false); },
                d => Alert("🟢", Who(e) + "Android có mạng lại · mất " + Dur(d), null, false));
        }

        /// <summary>Android rớt mạng mà PC vẫn có: tìm khâu bị gãy. Đường đi: Android -> Wi-Fi ảo (gateway) -> netsimd trên PC (NAT) -> Internet.
        /// Gateway không trả lời = Wi-Fi ảo / netsimd gãy; gateway trả lời nhưng IP ngoài không = NAT trên PC; chỉ tên miền lỗi = DNS.</summary>
        string NetDiag(EmulatorController e)
        {
            var sb = new StringBuilder();
            try { sb.Append("netsimd trên PC: ").Append(System.Diagnostics.Process.GetProcessesByName("netsimd").Length > 0 ? "đang chạy" : "KHÔNG CHẠY"); } catch { }
            string r = e.NewAdb().Shell("\"gw=$(ip route get 8.8.8.8 2>/dev/null | grep -o 'via [0-9.]*' | cut -d' ' -f2); echo GW=$gw; " +
                "if [ $gw ]; then ping -c1 -W1 $gw >/dev/null 2>&1 && echo GW_OK || echo GW_FAIL; fi; " +
                "ping -c1 -W2 1.1.1.1 >/dev/null 2>&1 && echo IP2_OK || echo IP2_FAIL; " +
                "ping -c1 -W2 google.com 2>&1 | grep -q 'unknown host' && echo DNS_FAIL || echo DNS_OK; " +
                "echo WIFI=$(cmd wifi status 2>/dev/null | head -1)\"", 15000) ?? "";
            if (!r.Contains("IP2_")) return sb.Append(" · không chạy được lệnh trong Android (adb lỗi)").ToString();
            string gw = Val(r, "GW=");
            if (gw.Length == 0) sb.Append(" · Android KHÔNG có đường ra Internet (Wi-Fi ảo mất kết nối)");
            else sb.Append(" · gateway Wi-Fi ảo ").Append(gw).Append(r.Contains("GW_OK") ? " trả lời" : " KHÔNG trả lời (Wi-Fi ảo / netsimd gãy)");
            sb.Append(" · ping 1.1.1.1 ").Append(r.Contains("IP2_OK") ? "OK" : "lỗi");
            sb.Append(" · DNS ").Append(r.Contains("DNS_FAIL") ? "LỖI (không phân giải được tên miền)" : "OK");
            string wifi = Val(r, "WIFI="); if (wifi.Length > 0) sb.Append(" · Wi-Fi: ").Append(wifi.Length > 80 ? wifi.Substring(0, 80) : wifi);
            if (SysLog.NetChangedAt != DateTime.MinValue) sb.Append(" · Windows đổi địa chỉ mạng lần cuối ").Append(SysLog.NetChangedAt.ToString("dd/MM HH:mm:ss"));
            return sb.ToString();
        }

        // Giá trị sau "key" tới hết dòng (rỗng nếu không có)
        static string Val(string text, string key)
        {
            int i = text.IndexOf(key); if (i < 0) return "";
            int j = text.IndexOfAny(new[] { '\r', '\n' }, i); if (j < 0) j = text.Length;
            return text.Substring(i + key.Length, j - i - key.Length).Trim();
        }

        // Cộng thống kê ping Android; mỗi giờ ghi 1 dòng [net] (số lần, rớt, ping trung bình / cao nhất)
        void NetStat(EmulatorController e, Inst s, bool ok, string r)
        {
            var now = DateTime.Now;
            if (ok)
            {
                double ms; var m = System.Text.RegularExpressions.Regex.Match(r, @"time=([0-9.]+)");
                if (m.Success && double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out ms))
                { s.NetOk++; s.NetMsSum += ms; if (ms > s.NetMsMax) s.NetMsMax = ms; }
            }
            else
            {
                s.NetFail++;
                lock (s.NetFails) { s.NetFails.Add(now); s.NetFails.RemoveAll(t => (now - t).TotalHours > 2); }
            }
            if ((now - s.NetHourAt).TotalMinutes < 60) return;
            int n = s.NetOk + s.NetFail;
            if (n > 0)
                Log.D("[net] " + e.Label + " Android 1 giờ qua: " + n + " lần ping " + PingHost + ", rớt " + s.NetFail +
                      (s.NetOk > 0 ? ", trung bình " + (s.NetMsSum / s.NetOk).ToString("0") + " ms, cao nhất " + s.NetMsMax.ToString("0") + " ms" : "") +
                      " · PC: " + (pcNet.Down ? "MẤT MẠNG" : "có mạng"));
            s.NetOk = s.NetFail = 0; s.NetMsSum = s.NetMsMax = 0; s.NetHourAt = now;
        }

        /// <summary>Chẩn đoán lúc đứng hình: app nào đang mở (game còn chạy hay văng ra), kết nối TCP của game,
        /// ping / DNS trong Android, ping rớt gần đây. Để phân biệt game mất kết nối máy chủ với giả lập / mạng hỏng.</summary>
        string FreezeDiag(EmulatorController e, Inst s, DateTime since)
        {
            var sb = new StringBuilder();
            sb.Append("PC: ").Append(pcNet.Down ? "MẤT MẠNG" : "có mạng").Append(pcSlow.Down ? " (chậm)" : "");
            int fails; lock (s.NetFails) fails = s.NetFails.Count(t => t >= since.AddMinutes(-10));
            sb.Append(" · ping Android rớt ").Append(fails).Append(" lần từ 10 phút trước lúc đứng hình");
            if (!adbReady(e)) return sb.Append(" · ADB tắt: không xem được trong Android").ToString();
            var adb = e.NewAdb();
            if (adb.State() != "device") return sb.Append(" · adb không kết nối").ToString();
            // 1 lệnh shell, không dùng dấu nháy kép (bọc ngoài). APP = activity đang hiện; TCP = trạng thái socket của uid app đó
            string sh = "P=$(dumpsys activity activities | grep -m1 -E 'topResumedActivity|mResumedActivity' | grep -oE '[A-Za-z0-9_.]+/' | head -1 | tr -d /); " +
                        "U=$(cmd package list packages -U $P 2>/dev/null | grep -oE 'uid:[0-9]+' | head -1 | cut -d: -f2); " +
                        "echo APP=$P UID=$U; " +
                        "echo TCP=$(cat /proc/net/tcp /proc/net/tcp6 2>/dev/null | awk -v u=$U '$8==u{print $4}' | sort | uniq -c | tr -s ' ' | tr '\\n' ','); " +
                        "echo PING=$(ping -c3 -W2 " + PingHost + " 2>&1 | grep -E 'packet loss|rtt' | tr '\\n' ' '); " +
                        "ping -c1 -W2 google.com >/dev/null 2>&1 && echo DNS=OK || echo DNS=FAIL";
            string r = adb.Shell("\"" + sh + "\"", 20000) ?? "";
            string app = Field(r, "APP="), tcp = Field(r, "TCP="), ping = Field(r, "PING="), dns = Field(r, "DNS=");
            sb.Append(" · app đang mở: ").Append(app.Length == 0 ? "?" : app);
            sb.Append(" · TCP của app: ").Append(TcpStates(tcp));
            sb.Append(" · ping: ").Append(ping.Length == 0 ? "?" : ping.Trim());
            sb.Append(" · DNS: ").Append(dns.Length == 0 ? "?" : dns);
            return sb.ToString();
        }

        static string Field(string r, string key)
        {
            foreach (var l in r.Replace("\r", "").Split('\n'))
                if (l.StartsWith(key)) return l.Substring(key.Length).Trim();
            return "";
        }

        // "3 01,1 06," -> "3 đang kết nối, 1 TIME_WAIT"
        static string TcpStates(string raw)
        {
            if (raw.Length == 0 || raw.Trim(',', ' ').Length == 0) return "KHÔNG có kết nối nào";
            var names = new Dictionary<string, string> { { "01", "đang kết nối (ESTABLISHED)" }, { "02", "đang mở (SYN_SENT)" }, { "06", "TIME_WAIT" }, { "08", "server đã đóng (CLOSE_WAIT)" }, { "0A", "LISTEN" }, { "04", "FIN_WAIT1" }, { "05", "FIN_WAIT2" }, { "07", "CLOSE" }, { "09", "LAST_ACK" }, { "0B", "CLOSING" } };
            var l = new List<string>();
            foreach (var part in raw.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var p = part.Trim().Split(' ');
                if (p.Length < 2) continue;
                string n; l.Add(p[0] + " " + (names.TryGetValue(p[1].ToUpperInvariant(), out n) ? n : p[1]));
            }
            return l.Count == 0 ? raw : string.Join(", ", l);
        }

        // Đứng hình: chụp mỗi >= 60 giây, so với ảnh lúc bắt đầu đứng yên; không đổi đủ FreezeMin phút -> báo kèm ảnh
        void CheckFreeze(EmulatorController e)
        {
            var s = St(e);
            int fm = FreezeMin;
            if (fm <= 0 || !e.IsBooted || s.Console.Down) { s.Fp = null; s.Frozen = false; return; } // Tắt / chưa boot / emulator treo (đã có cảnh báo riêng)
            var now = DateTime.Now;
            if (now < s.NextFreeze) return;
            s.NextFreeze = now.AddSeconds(Math.Max(60, CheckSec));
            var png = TakeShot(e, false);
            var fp = Fingerprint(png);
            if (fp == null) return;
            if (s.Fp != null && Same(s.Fp, fp))
            {
                var still = now - s.SameSince;
                if (!s.Frozen && still.TotalMinutes >= fm)
                {
                    s.Frozen = true; day.Freeze++;
                    string diag; try { diag = FreezeDiag(e, s, s.SameSince); } catch (Exception ex) { diag = "chẩn đoán lỗi: " + ex.Message; }
                    Log.I("[freeze] " + e.Label + " đứng yên từ " + s.SameSince.ToString("HH:mm:ss") + " · " + diag);
                    var m = new Msg { At = now, Icon = "🟠", Text = Who(e) + "Màn hình đứng yên " + Dur(still) + " (game treo / mất kết nối / bị văng?)\n🔎 " + diag + Ctx() };
                    Log.I("Giám sát: " + m.Text);
                    if (AlertShot && png != null) m.Shots.Add(new Shot { Label = e.Label, Png = png });
                    Enqueue(m, false);
                }
                return;
            }
            if (s.Frozen)
            {
                double idle = SysLog.IdleSeconds; // Chạy lại do người bấm (vd nút Kết nối lại) hay tự chạy lại (game tự kết nối lại)
                Log.I("[freeze] " + e.Label + " chạy lại · " + (idle >= 0 && idle < 120 ? "có người thao tác " + (int)idle + "s trước" : "TỰ chạy lại (không ai chạm)"));
                Alert("🟢", Who(e) + "Màn hình chạy lại · đứng yên " + Dur(now - s.SameSince), null, false);
            }
            s.Frozen = false; s.Fp = fp; s.SameSince = now;
        }

        // Dấu vân ảnh: thu về 64x36 thang xám
        static byte[] Fingerprint(byte[] png)
        {
            if (png == null) return null;
            try
            {
                using (var ms = new MemoryStream(png))
                using (var src = new Bitmap(ms))
                using (var small = new Bitmap(64, 36))
                {
                    using (var g = Graphics.FromImage(small)) { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.DrawImage(src, 0, 0, 64, 36); }
                    var r = new byte[64 * 36];
                    for (int y = 0; y < 36; y++)
                        for (int x = 0; x < 64; x++) { var c = small.GetPixel(x, y); r[y * 64 + x] = (byte)((c.R * 299 + c.G * 587 + c.B * 114) / 1000); }
                    return r;
                }
            }
            catch { return null; }
        }

        // Giống nhau: chênh lệch trung bình < 1 mức xám (đồng hồ thanh trạng thái đổi vài ô vẫn tính là đứng yên)
        static bool Same(byte[] a, byte[] b)
        {
            long d = 0;
            for (int i = 0; i < a.Length; i++) d += Math.Abs(a[i] - b[i]);
            return d < a.Length;
        }

        // "\n📊 ..." nối vào tin ảnh (định kỳ / thủ công / gửi thử); tắt tuỳ chọn hoặc lỗi gì thì trả rỗng - không làm hỏng tin chính
        string Stats()
        {
            if (!ShotStats) return "";
            try { string r = ResourceLine(All); return r.Length > 0 ? "\n📊 " + r : ""; } catch { return ""; }
        }

        // Dòng tài nguyên ngắn cho ảnh định kỳ; mục nào lấy được thì thêm
        string ResourceLine(IList<EmulatorController> all)
        {
            var p = new List<string>();
            try { int cpu = CpuPct(); if (cpu >= 0) p.Add("CPU " + cpu + "%"); } catch { }
            try
            {
                var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
                if (GlobalMemoryStatusEx(ref m))
                    p.Add("RAM " + ((m.ullTotalPhys - m.ullAvailPhys) / 1073741824.0).ToString("0.0") + "/" + (m.ullTotalPhys / 1073741824.0).ToString("0.0") + " GB");
            }
            catch { }
            try
            {
                long q = 0;
                foreach (var pr in System.Diagnostics.Process.GetProcesses())
                    using (pr) try { if (pr.ProcessName.StartsWith("qemu-system", StringComparison.OrdinalIgnoreCase)) q += pr.WorkingSet64; } catch { }
                if (q > 0) p.Add("giả lập dùng " + (q / 1073741824.0).ToString("0.0") + " GB");
            }
            catch { }
            try
            {
                var any = all.FirstOrDefault();
                if (any != null) { var drv = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(any.AvdHome))); p.Add("ổ " + drv.Name.TrimEnd('\\') + " trống " + (drv.AvailableFreeSpace / 1073741824.0).ToString("0") + " GB"); }
            }
            catch { }
            try
            {
                foreach (var e in all.Where(x => x.Running))
                {
                    var s = St(e);
                    p.Add((Multi ? e.Label + " " : "") + "chạy " + Dur(DateTime.Now - e.StartedAt) + (s.Frozen ? " (đứng hình)" : ""));
                }
            }
            catch { }
            try { int n = MacroRunner.UserCount; if (n > 0) p.Add(n + " macro đang chạy"); } catch { }
            return string.Join(" · ", p);
        }

        // % CPU toàn máy, đo trong 500ms (chạy ở luồng nền)
        static int CpuPct()
        {
            long i1, k1, u1, i2, k2, u2;
            if (!GetSystemTimes(out i1, out k1, out u1)) return -1;
            Thread.Sleep(500);
            if (!GetSystemTimes(out i2, out k2, out u2)) return -1;
            long idle = i2 - i1, total = (k2 - k1) + (u2 - u1); // kernel đã gồm idle
            return total <= 0 ? -1 : (int)Math.Round(100.0 * (total - idle) / total);
        }
        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

        void CheckHost()
        {
            var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
            if (GlobalMemoryStatusEx(ref m))
            {
                long freeMB = (long)(m.ullAvailPhys / 1048576);
                Track(ram, freeMB < 700, 2, 2,
                    () => Alert("🟠", "RAM máy sắp hết: còn " + freeMB + " MB trống (dùng " + m.dwMemoryLoad + "%). Giả lập có thể giật/crash.", null, false),
                    d => Alert("🟢", "RAM ổn lại: còn " + freeMB + " MB trống", null, false));
            }
            try
            {
                var any = All.FirstOrDefault();
                if (any == null) return;
                var drv = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(any.AvdHome)));
                double gb = drv.AvailableFreeSpace / 1073741824.0;
                Track(disk, gb < 2, 1, 1,
                    () => Alert("🟠", "Ổ " + drv.Name + " sắp đầy: còn " + gb.ToString("0.0") + " GB. Lưu trạng thái / Quick Boot có thể lỗi.", null, false),
                    d => Alert("🟢", "Ổ " + drv.Name + " đã có chỗ trống: " + gb.ToString("0.0") + " GB", null, false));
            }
            catch { }
        }

        // Cập nhật trạng thái một mục: lỗi liên tiếp >= badN -> báo; tốt liên tiếp >= goodN -> báo hồi phục
        static void Track(Probe p, bool bad, int badN, int goodN, Action onDown, Action<TimeSpan> onUp)
        {
            if (bad) { p.Good = 0; if (++p.Bad == 1 && !p.Down) p.Since = DateTime.Now; if (!p.Down && p.Bad >= badN) { p.Down = true; onDown(); } }
            else { p.Bad = 0; if (p.Down && ++p.Good >= goodN) { p.Down = false; p.Good = 0; onUp(DateTime.Now - p.Since); } }
        }

        static void Reset(Probe p) { p.Bad = p.Good = 0; p.Down = false; }

        // ---------- Sự kiện emulator ----------

        void OnExit(EmulatorController e, int code, bool unexpected)
        {
            var s = St(e);
            Reset(s.Console); Reset(s.DroidNet);
            s.Fp = null; s.Frozen = false;
            if (unexpected) { if (code != 0) day.Crash++; else day.Closed++; }
            if (unexpected && code != 0) CrashFault(e); // Module gây crash từ Event Log (log luôn, Discord nếu bật)
            if (!unexpected || !Enabled || !Alerts) return;
            bool restart = code != 0 && S.GetBool("AutoRestartCrash", false);
            s.Crashed = code != 0;
            if (code == 0) Alert("⚪", Who(e) + "Emulator đã bị đóng (không phải từ nút Dừng của app)", null, false);
            else Alert("🔴", Who(e) + "Emulator crash (mã " + code + ")" + (restart ? " · đang tự khởi động lại" : "") + Ctx(), null, false);
        }

        void OnBooted(EmulatorController e)
        {
            var s = St(e);
            s.BootSlowSent = false;
            if (!Enabled || !Alerts) return;
            Alert("🟢", Who(e) + (s.Crashed ? "Android đã chạy lại sau crash" : "Android đã sẵn sàng"), null, false);
            s.Crashed = false;
        }

        // ---------- Hàng đợi + gửi ----------

        // Thêm tin cảnh báo; shotOf = máy cần chụp kèm (nếu bật tuỳ chọn), windowOnly = emulator treo -> chụp cửa sổ
        void Alert(string icon, string text, EmulatorController shotOf, bool windowOnly)
        {
            Log.I("Giám sát: " + text);
            var m = new Msg { At = DateTime.Now, Icon = icon, Text = text };
            if (shotOf != null && AlertShot && shotOf.Running)
            {
                var png = TakeShot(shotOf, windowOnly);
                if (png != null) m.Shots.Add(new Shot { Label = shotOf.Label, Png = png });
            }
            Enqueue(m, false);
        }

        /// <summary>Chụp mọi máy đã sẵn sàng rồi bỏ 1 tin vào hàng đợi (nút trên UI / định kỳ). Chạy ở luồng nền.
        /// now = đánh thức luồng gửi ngay.</summary>
        public bool SendShot(string caption, bool now)
        {
            var m = new Msg { At = DateTime.Now, Icon = "📷", Text = caption + Stats() };
            ShootAll(m, true);
            if (m.Shots.Count == 0) return false;
            Enqueue(m, now);
            return true;
        }

        // Máy chụp được: đã sẵn sàng, hoặc đang chạy >= 30s (console chụp được cả khi app chưa xác nhận boot)
        public static bool Shootable(EmulatorController e)
        {
            return e.Running && (e.IsBooted || (DateTime.Now - e.StartedAt).TotalSeconds >= 30);
        }

        // Chụp mọi máy chụp được vào m; máy chưa xác nhận boot thì ghi chú thêm
        void ShootAll(Msg m, bool logFail)
        {
            var notReady = new List<string>();
            foreach (var e in All.Where(Shootable))
            {
                var png = TakeShot(e, false);
                if (png != null)
                {
                    m.Shots.Add(new Shot { Label = e.Label, Png = png });
                    if (!e.IsBooted) notReady.Add(e.Label);
                }
                else if (logFail) Log.I("Không chụp được màn hình " + e.Label + ".");
            }
            if (notReady.Count > 0) m.Text += " · " + string.Join(", ", notReady) + " đang khởi động (chưa xác nhận boot)";
        }

        /// <summary>Gửi thử trực tiếp (không qua hàng đợi), trả null nếu thành công.</summary>
        public string SendTest()
        {
            if (!Enabled) return "Webhook không hợp lệ (cần dạng https://discord.com/api/webhooks/...)";
            var m = new Msg { At = DateTime.Now, Icon = "✅", Text = "Gửi thử từ DsoftEmu" + Stats() };
            ShootAll(m, false);
            if (m.Shots.Count == 0) m.Text += All.Any(x => x.Running) ? " (máy vừa bật / chưa chụp được nên không kèm ảnh)" : " (chưa có máy nào chạy nên không kèm ảnh)";
            Build(new List<Msg> { m }, m);
            int code; double ra;
            return Discord.Send(Url, m.Body, m.Img, m.ImgName, out code, out ra);
        }

        /// <summary>Số tin đang chờ gửi.</summary>
        public int Pending { get { lock (qlk) return queue.Count; } }

        void Enqueue(Msg m, bool now)
        {
            lock (qlk)
            {
                queue.Add(m);
                while (queue.Count > MaxQueue) queue.RemoveAt(0); // Đầy thì bỏ tin cũ nhất (ảnh trong RAM tự được thu hồi)
            }
            if (now) wake.Set();
        }

        // Gộp các tin vào "into": 1 nội dung + 1 ảnh (ghép lưới nếu nhiều ảnh)
        void Build(List<Msg> parts, Msg into)
        {
            var sb = new StringBuilder();
            sb.Append("**").Append(Name).Append("** · ").Append(parts[0].At.ToString("HH:mm:ss dd/MM"));
            foreach (var p in parts)
            {
                sb.Append('\n').Append(p.Icon).Append(' ');
                if (parts.Count > 1) sb.Append('`').Append(p.At.ToString("HH:mm:ss")).Append("` ");
                sb.Append(p.Text);
            }
            var shots = parts.SelectMany(p => p.Shots).ToList();
            into.Body = sb.ToString();
            if (shots.Count == 1 && !Multi) { into.Img = shots[0].Png; into.ImgName = "screen.png"; } // 1 máy: ảnh gốc PNG
            else if (shots.Count > 0) { into.Img = Compose(shots); into.ImgName = into.Img != null ? "screens.jpg" : null; }
            into.Shots = new List<Shot>(); // Đã gộp vào Img -> giải phóng ảnh lẻ
        }

        // Gửi: lấy mọi tin đã tới hạn ở đầu hàng đợi, gộp thành 1 tin; lỗi thì giữ bản gộp để thử lại.
        void Flush()
        {
            if (!Enabled) return;
            while (!quit)
            {
                if (pcNet.Down) return; // Đang biết PC mất mạng: chờ, không tốn lượt thử
                Msg m;
                lock (qlk)
                {
                    var now = DateTime.Now;
                    if (queue.Count == 0 || queue[0].NextTry > now) return; // Tin đầu chưa tới giờ (giữ thứ tự)
                    if (queue[0].Body != null) m = queue[0]; // Bản đã gộp từ lần trước (đang thử lại) -> gửi y nguyên
                    else
                    {
                        // Gộp tối đa 15 tin mới liên tiếp (giữ đúng thứ tự mất -> có lại), nội dung không quá ~1700 ký tự
                        int n = 0, len = 0;
                        while (n < queue.Count && n < 15 && queue[n].Body == null && (len += queue[n].Text.Length + 20) < 1700) n++;
                        if (n == 0) n = 1;
                        var parts = queue.GetRange(0, n);
                        m = new Msg { At = parts[0].At };
                        Build(parts, m);
                        queue.RemoveRange(0, n);
                        queue.Insert(0, m);
                    }
                }
                int code; double ra;
                string err = Discord.Send(Url, m.Body, m.Img, m.ImgName, out code, out ra);
                bool drop = false;
                if (err == null) drop = true;
                else if (code == 429) { m.NextTry = DateTime.Now.AddSeconds(Math.Max(1, ra)); return; } // Bị giới hạn tốc độ: chờ đúng Retry-After, không tính lượt
                else if (code >= 400 && code < 500) { Log.I("Discord từ chối tin (" + err + "), bỏ tin."); drop = true; } // Webhook sai/bị xoá: thử lại cũng vô ích
                else
                {
                    var plan = RetryMins;
                    if (m.Tries >= plan.Length) { Log.I("Bỏ tin sau " + m.Tries + " lần thử lại: " + err); drop = true; }
                    else
                    {
                        m.NextTry = DateTime.Now.AddMinutes(plan[m.Tries]);
                        m.Tries++;
                        Log.I("Chưa gửi được Discord (" + err + "), thử lại lần " + m.Tries + "/" + plan.Length + " sau " + plan[m.Tries - 1] + " phút.");
                        return;
                    }
                }
                if (drop) lock (qlk) queue.Remove(m);
                Thread.Sleep(1000); // Còn tin tới hạn (vd vượt giới hạn gộp) thì cách 1 giây mới gửi tiếp, tránh 429
            }
        }

        // ---------- Ảnh ----------

        /// <summary>Ghép nhiều ảnh thành lưới (1 hàng nếu ≤ 3 ảnh), mỗi ô có nhãn tên máy. Trả JPEG (nhẹ hơn PNG nhiều).</summary>
        static byte[] Compose(List<Shot> shots)
        {
            var bmps = new List<Bitmap>();
            try
            {
                foreach (var s in shots) using (var ms = new MemoryStream(s.Png)) bmps.Add(new Bitmap(ms));
                int n = bmps.Count;
                int cols = n <= 3 ? n : (n <= 4 ? 2 : 3), rows = (n + cols - 1) / cols;
                // Ô rộng tối đa 960px (đủ đọc trên Discord, ảnh tổng không quá lớn)
                int tw = Math.Min(960, bmps.Max(b => b.Width));
                int th = (int)Math.Round(tw * (double)bmps[0].Height / bmps[0].Width);
                const int gap = 6;
                using (var outBmp = new Bitmap(cols * tw + (cols - 1) * gap, rows * th + (rows - 1) * gap))
                using (var g = Graphics.FromImage(outBmp))
                using (var font = new Font("Segoe UI", 16f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var bg = new SolidBrush(Color.FromArgb(170, 0, 0, 0)))
                {
                    g.Clear(Color.FromArgb(30, 31, 36));
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    for (int i = 0; i < n; i++)
                    {
                        int x = (i % cols) * (tw + gap), y = (i / cols) * (th + gap);
                        var b = bmps[i];
                        double k = Math.Min((double)tw / b.Width, (double)th / b.Height); // Giữ tỉ lệ (máy ngang/dọc khác nhau)
                        int w = (int)(b.Width * k), h = (int)(b.Height * k);
                        g.DrawImage(b, x + (tw - w) / 2, y + (th - h) / 2, w, h);
                        var sz = g.MeasureString(shots[i].Label, font);
                        g.FillRectangle(bg, x + 8, y + 8, sz.Width + 12, sz.Height + 4);
                        g.DrawString(shots[i].Label, font, Brushes.White, x + 14, y + 10);
                    }
                    var jpg = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
                    var ep = new EncoderParameters(1);
                    ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 85L);
                    using (var ms = new MemoryStream()) { outBmp.Save(ms, jpg, ep); return ms.ToArray(); }
                }
            }
            catch (Exception ex) { Log.I("Ghép ảnh lỗi: " + ex.Message); return shots.Count > 0 ? shots[0].Png : null; }
            finally { foreach (var b in bmps) b.Dispose(); }
        }

        /// <summary>Chụp màn hình Android của 1 máy, trả PNG trong RAM (file tạm xoá ngay); null nếu không chụp được.</summary>
        public byte[] TakeShot(EmulatorController e, bool windowOnly)
        {
            string dir = Path.Combine(Path.GetTempPath(), "dsoft_shot", DateTime.Now.Ticks.ToString() + "_" + e.Index);
            try
            {
                Directory.CreateDirectory(dir);
                // Cách 1: console emulator -> ảnh đúng độ phân giải gốc, không cần ADB trong Android
                // (đường dẫn có dấu cách thì console tách sai tham số -> bỏ qua, dùng cách 2)
                if (!windowOnly && !dir.Contains(" "))
                {
                    for (int i = 0; i < 2; i++)
                    {
                        e.EmuConsole("screenrecord screenshot " + dir, 8000);
                        for (int k = 0; k < 15; k++)
                        {
                            string f = Directory.GetFiles(dir, "*.png").FirstOrDefault();
                            if (f != null && new FileInfo(f).Length > 0)
                            {
                                Thread.Sleep(200); // Chờ emulator ghi xong file
                                return File.ReadAllBytes(f);
                            }
                            Thread.Sleep(200);
                        }
                    }
                }
                // Cách 2: chụp cửa sổ emulator, mã hoá PNG thẳng vào RAM
                using (var bmp = CaptureWindow(e.Port))
                {
                    if (bmp == null) return null;
                    using (var ms = new MemoryStream()) { bmp.Save(ms, ImageFormat.Png); return ms.ToArray(); }
                }
            }
            catch { return null; }
            finally { try { Directory.Delete(dir, true); } catch { } } // Không để lại file tạm
        }

        /// <summary>Tìm cửa sổ emulator theo cổng ("Android Emulator - &lt;avd&gt;:&lt;port&gt;"), IntPtr.Zero nếu không thấy.</summary>
        public static IntPtr FindEmuWindow(int port)
        {
            string suffix = ":" + port;
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, l) =>
            {
                var sb = new StringBuilder(256);
                GetWindowText(h, sb, sb.Capacity);
                string t = sb.ToString();
                if (IsWindowVisible(h) && t.StartsWith("Android Emulator - ") && t.EndsWith(suffix)) { found = h; return false; }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        // Chụp nội dung cửa sổ emulator
        static Bitmap CaptureWindow(int port)
        {
            IntPtr found = FindEmuWindow(port);
            if (found == IntPtr.Zero || IsIconic(found)) return null; // Không thấy hoặc đang thu nhỏ (ảnh sẽ đen)
            RECT r;
            if (!GetClientRect(found, out r) || r.R - r.L < 10 || r.B - r.T < 10) return null;
            var bmp = new Bitmap(r.R - r.L, r.B - r.T);
            using (var g = Graphics.FromImage(bmp))
            {
                IntPtr hdc = g.GetHdc();
                try { PrintWindow(found, hdc, 0x1 | 0x2); } // PW_CLIENTONLY | PW_RENDERFULLCONTENT (cần cho cửa sổ vẽ bằng GPU)
                finally { g.ReleaseHdc(hdc); }
            }
            return bmp;
        }

        // ---------- Tiện ích ----------

        long PingHostMs()
        {
            for (int i = 0; i < 2; i++) // Thử 2 gói, 1 gói rớt không tính là mất mạng
            {
                try
                {
                    using (var p = new Ping())
                    {
                        var r = p.Send(PingHost, 2000);
                        if (r.Status == IPStatus.Success) return r.RoundtripTime;
                    }
                }
                catch { }
            }
            return -1;
        }

        static string Dur(TimeSpan d)
        {
            if (d.TotalSeconds < 60) return (int)d.TotalSeconds + " giây";
            if (d.TotalMinutes < 60) return (int)d.TotalMinutes + " phút " + d.Seconds + " giây";
            return (int)d.TotalHours + " giờ " + d.Minutes + " phút";
        }

        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
        struct RECT { public int L, T, R, B; }

        [StructLayout(LayoutKind.Sequential)]
        struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
    }
}
