using System;  // Kiểu cơ bản: Action, Func, Math, DateTime...
using System.Collections.Generic;  // List, Dictionary
using System.ComponentModel;  // Win32Exception (lỗi khi huỷ quyền Admin)
using System.Diagnostics;  // Process, ProcessStartInfo
using System.Drawing;  // Color, Font, Size
using System.IO;  // File, Directory, Path, DriveInfo
using System.Linq;  // LINQ: Select, OrderBy, FirstOrDefault...
using System.Threading.Tasks;  // Task.Run để chạy việc ở luồng nền
using System.Windows.Forms;  // WinForms: Form, Button, Label...

// Không gian tên chung của ứng dụng
namespace DsoftEmu
{
    // Cửa sổ chính: thanh menu bên trái + các trang nội dung + ô log ở dưới
    public class MainForm : Form
    {
        // ---------- màu giao diện ----------
        static readonly Color CSide = Color.FromArgb(24, 26, 33);  // Nền thanh bên (sidebar)
        static readonly Color CSideHover = Color.FromArgb(38, 41, 52);  // Nền nút menu khi rê chuột
        static readonly Color CSideActive = Color.FromArgb(55, 60, 78);  // Nền nút menu đang được chọn
        static readonly Color CBg = Color.FromArgb(242, 244, 248);  // Nền vùng nội dung
        static readonly Color CCard = Color.White;  // Nền các thẻ (card)
        static readonly Color CText = Color.FromArgb(28, 30, 36);  // Màu chữ chính
        static readonly Color CMuted = Color.FromArgb(110, 116, 130);  // Màu chữ phụ (mờ)
        static readonly Color CBlue = Color.FromArgb(59, 120, 230);  // Xanh dương: nút hành động chính
        static readonly Color CGreen = Color.FromArgb(34, 150, 85);  // Xanh lá: đạt / đang chạy
        static readonly Color CRed = Color.FromArgb(215, 65, 65);  // Đỏ: lỗi / dừng
        static readonly Color COrange = Color.FromArgb(220, 135, 30);  // Cam: cảnh báo / đang xử lý
        static readonly Color CGray = Color.FromArgb(228, 231, 237);  // Xám: nút thường
        static readonly Font FBase = new Font("Segoe UI", 9.75f);  // Font mặc định
        static readonly Font FBold = new Font("Segoe UI Semibold", 9.75f);  // Font đậm
        static readonly Font FTitle = new Font("Segoe UI Semibold", 12f);  // Font tiêu đề thẻ
        static readonly Font FBig = new Font("Segoe UI Semibold", 17f);  // Font chữ lớn (tên bản Android)
        static readonly Font FMono = new Font("Consolas", 10.5f);  // Font đơn cách cho ô soạn thảo

        // ---------- trạng thái và dịch vụ chính ----------
        readonly string baseDir = AppDomain.CurrentDomain.BaseDirectory;  // Thư mục chứa file exe
        readonly Settings S;  // Cấu hình đọc/ghi settings.ini
        readonly HostInfo host;  // Thông tin phần cứng máy thật (CPU, RAM...)
        // Nhiều máy: mỗi máy một bộ điều khiển; "emu" = máy đang chọn (map phím, auto click, trang Tổng quan đều thao tác lên máy này)
        readonly List<EmulatorController> emus = new List<EmulatorController>();
        volatile int sel;  // Chỉ số máy đang chọn
        EmulatorController emu { get { return emus[Math.Min(sel, emus.Count - 1)]; } }
        readonly TouchService touch = new TouchService();  // Dịch vụ gửi thao tác chạm vào Android
        readonly KeyMapper mapper;  // Bộ map phím bàn phím -> thao tác chạm
        // Trạng thái của máy đang chọn (lưu trong từng bộ điều khiển). Luồng nền phải giữ biến máy riêng (var e = emu), không đọc lại emu.
        bool androidReady { get { return emu.Ready; } set { emu.Ready = value; } }  // Android đã boot xong
        int uiOp { get { return emu.UiOp; } set { emu.UiOp = value; } }  // 0 = rảnh, 1 = đang bật, 2 = đang dừng
        Button bRun, bCold, bStop;  // Nút Chạy, Cold boot, Dừng ở trang Tổng quan
        // Kết quả kiểm tra ảo hoá phần cứng (emulator -accel-check)
        string accel; // null = chưa kiểm tra

        // ---------- control khung chung ----------
        // Vùng chứa các trang nội dung, lề 18/16/18/10
        readonly Panel content = new Panel { Dock = DockStyle.Fill, BackColor = CBg, Padding = new Padding(18, 16, 18, 10) };
        readonly Dictionary<string, Control> pages = new Dictionary<string, Control>();  // Các trang theo khoá ("home", "images"...)
        readonly List<Button> nav = new List<Button>();  // Các nút menu ở thanh bên
        // Ô log chỉ đọc, nền tối, nằm ở đáy cửa sổ
        readonly TextBox logBox = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Bottom, Height = 130, Font = new Font("Consolas", 9), BackColor = Color.FromArgb(18, 19, 24), ForeColor = Color.FromArgb(200, 205, 215), BorderStyle = BorderStyle.None };
        // Nhãn trạng thái giả lập ở cuối thanh bên
        readonly Label sideStatus = new Label { AutoSize = false, Width = 200, Height = 46, ForeColor = Color.Silver, Padding = new Padding(18, 0, 0, 0), TextAlign = ContentAlignment.MiddleLeft };
        readonly Timer timer = new Timer { Interval = 1500 };  // Bộ đếm giờ làm mới trạng thái mỗi 1,5 giây

        // ---------- thanh bên: trạng thái map phím, số liệu mạng/FPS, thao tác nhanh ----------
        // Nhãn trạng thái map phím (xanh = bật, xám = tắt)
        readonly Label mapLbl = new Label { AutoSize = false, Width = 200, Height = 24, Padding = new Padding(18, 0, 0, 0), TextAlign = ContentAlignment.MiddleLeft, Font = new Font("Segoe UI Semibold", 9.5f) };
        // Nhãn số liệu: tốc độ mạng, ping, FPS (3 dòng)
        readonly Label statsLbl = new Label { AutoSize = false, Width = 200, Height = 66, Padding = new Padding(18, 2, 0, 0), ForeColor = Color.FromArgb(200, 204, 215), Font = new Font("Consolas", 9f) };
        readonly StatsPoller stats = new StatsPoller();  // Bộ đọc số liệu qua adb
        volatile bool polling;  // Đang đọc số liệu (tránh chạy chồng)
        DateTime lastPoll = DateTime.MinValue;  // Lần đọc số liệu gần nhất
        Button bNet, bRam, bSave, bRestart, bLoad, bAdb, bShot, bMax, bMini, bDisp, bFilter;  // Nút thao tác nhanh ở thanh bên
        Watchdog watch;  // Giám sát bất thường + gửi Discord
        TextBox tHook, tHookName, tRetry;  // Webhook Discord, tên máy hiện trong tin nhắn, lịch thử lại (phút)
        NumericUpDown nWatchSec, nShotMin, nScanSec, nFreeze;  // + đứng hình bao lâu thì báo
        CheckBox kShotStats;
        TextBox tDaily;  // Giờ gửi tóm tắt hằng ngày  // Ảnh định kỳ kèm dòng tài nguyên  // Chu kỳ kiểm tra (giây), chu kỳ chụp ảnh (phút), chu kỳ quét gửi (giây)
        CheckBox kAlerts, kAlertShot;  // Gửi cảnh báo, kèm ảnh trong cảnh báo
        bool syncingMap;  // Đang đồng bộ ô tick map phím từ code (không hỏi bật ADB)
        // App được dùng ADB ngay lúc này: người dùng cho phép và ADB trong Android chưa bị tắt
        bool AdbReady { get { return emu.AdbOn && !emu.AdbKilled; } }
        bool busy { get { return emu.Busy; } set { emu.Busy = value; } }  // Máy đang chọn đang làm thao tác nhanh
        FlowLayoutPanel machinesPanel;  // Danh sách máy ở thanh bên

        // tổng quan
        readonly Label lCurImg = new Label { AutoSize = true, Font = FBig, ForeColor = CText };  // Tên bản Android đang chọn (chữ lớn)
        readonly Label lCurSub = new Label { AutoSize = true, ForeColor = CMuted, Margin = new Padding(3, 0, 3, 8) };  // Dòng mô tả cấu hình máy ảo
        readonly Label lState = new RoundLabel { AutoSize = true, Font = FBold, ForeColor = Color.White, Padding = new Padding(10, 4, 10, 4), Margin = new Padding(3, 0, 3, 10) };  // Nhãn trạng thái có màu nền (Đang chạy / Đã tắt...)
        readonly TableLayoutPanel checks = new TableLayoutPanel { ColumnCount = 4, AutoSize = true, Dock = DockStyle.Fill };  // Bảng 4 cột: biểu tượng, tên mục, chi tiết, nút sửa
        readonly Dictionary<string, Label[]> checkRows = new Dictionary<string, Label[]>();  // Mỗi mục kiểm tra: [nhãn biểu tượng, nhãn chi tiết]
        readonly Dictionary<string, Button> checkBtns = new Dictionary<string, Button>();  // Nút sửa lỗi của từng mục kiểm tra

        // cấu hình
        NumericUpDown nCores, nRam, nW, nH, nDpi;  // Ô số: nhân CPU, RAM, rộng, cao, DPI (hồ sơ Mặc định)
        NumericUpDown nAW, nAH, nADpi, nCW, nCH, nCDpi;  // Hồ sơ Treo máy / Tuỳ chỉnh
        ComboBox cDisp;  // Hồ sơ hiển thị của máy đang chọn
        Label lDispFor;  // "Máy N dùng:"
        EmulatorController dispOf;  // Máy mà cDisp đang hiển thị
        string dispSeen;  // Hồ sơ của máy đó lúc đồng bộ cDisp lần cuối
        ComboBox cGpu, cDns;  // Ô chọn chế độ GPU, DNS
        CheckBox kQuick, kNoAudio, kNoVulkan, kRestart, kPrio, kBootAnim, kStats;  // Các ô tick tuỳ chọn
        const string DnsAuto = "Theo máy";  // Chữ hiển thị khi dùng DNS của Windows
        static string DnsLabel(string v) { return string.IsNullOrEmpty(v) ? DnsAuto : v; }  // Giá trị lưu -> chữ hiển thị
        TextBox tExtra;  // Tham số dòng lệnh thêm cho emulator

        // bản Android
        static readonly string[] ImageTags = { "google_apis_playstore", "google_apis" };  // Loại image hỗ trợ: có Play Store / Google APIs
        // Bảng danh sách bản Android (chọn cả dòng, chỉ chọn 1 dòng)
        readonly ListView imgList = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, Font = new Font("Segoe UI", 10f), BorderStyle = BorderStyle.None };
        List<SdkInstaller.ImageInfo> images = new List<SdkInstaller.ImageInfo>();  // Danh sách image lấy từ SDK

        // map phím / macro
        readonly TextBox keyEdit = Editor();  // Ô soạn keymap
        readonly TextBox macroEdit = Editor();  // Ô soạn macro
        // Danh sách macro ở bên trái trang Auto click
        readonly ListBox macroList = new ListBox { Dock = DockStyle.Left, Width = 180, Font = new Font("Segoe UI", 10.5f), BorderStyle = BorderStyle.None, IntegralHeight = false };
        // Ô tick bật/tắt map phím, mặc định bật
        readonly CheckBox kMap = new CheckBox { Text = "Bật map phím", Checked = true, AutoSize = true, Font = FBold, Margin = new Padding(0, 9, 14, 0) };
        // Nhãn trạng thái kết nối input (cam = chưa kết nối)
        readonly Label inputLbl = new Label { AutoSize = true, Margin = new Padding(12, 10, 0, 0), ForeColor = COrange, Text = "Input: chưa kết nối" };

        string KeymapPath { get { return Path.Combine(baseDir, "keymaps", "default.txt"); } }  // Đường dẫn file keymap mặc định
        string MacroDir { get { return Path.Combine(baseDir, "macros"); } }  // Thư mục chứa các file macro

        // Hàm khởi tạo: tạo các dịch vụ, dựng giao diện, gắn sự kiện
        public MainForm()
        {
            S = new Settings(Path.Combine(baseDir, "settings.ini"));  // Nạp cấu hình từ settings.ini
            host = HostInfo.Detect();  // Dò phần cứng máy thật
            if (!S.Has("Cores")) { host.ApplyRecommended(S); S.Save(); }  // Lần đầu chạy (chưa có cấu hình): áp cấu hình đề xuất rồi lưu
            watch = new Watchdog(S, () => emus.ToList(), e => e.AdbOn && !e.AdbKilled);  // Bộ giám sát + Discord (bắt đầu chạy ở OnLoaded)
            int count = Math.Max(1, Math.Min(8, S.GetInt("Instances", 1)));  // Số máy đã tạo
            for (int i = 0; i < count; i++) AddMachine();  // Tạo bộ điều khiển cho từng máy
            mapper = new KeyMapper(touch);  // Tạo bộ map phím dùng dịch vụ chạm
            Log.KeepDays = S.GetInt("LogKeepDays", 14);  // Log theo ngày: giữ N ngày
            Task.Run(() => Log.Cleanup());
            mapper.ToggleMacro = ToggleMacro;  // Phím tắt macro trong keymap sẽ gọi ToggleMacro
            mapper.ToggleHud = () => UI(ToggleHud);  // Lệnh "hud <Phím>": ẩn/hiện tên phím trên giả lập

            Text = "Dsoft Android Emulator";  // Tiêu đề cửa sổ
            if (Program.AppIcon != null) Icon = Program.AppIcon;  // Dùng icon ứng dụng nếu có
            Size = new Size(1120, 780);  // Kích thước mặc định
            MinimumSize = new Size(900, 600);  // Kích thước tối thiểu
            Font = FBase;  // Font chung của form
            BackColor = CBg;  // Màu nền form
            AllowDrop = true;  // Cho phép kéo thả file vào (để cài APK)

            // Tạo 5 trang và nút menu tương ứng
            AddPage("home", "Tổng quan", BuildHome());  // Trang Tổng quan
            AddPage("images", "Bản Android", BuildImages());  // Trang Bản Android
            AddPage("config", "Cấu hình", BuildConfig());  // Trang Cấu hình
            AddPage("keys", "Map phím", BuildKeys());  // Trang Map phím
            AddPage("macro", "Auto click", BuildMacro());  // Trang Auto click

            Controls.Add(content);  // Vùng nội dung (Fill) - thêm trước để dock đúng thứ tự
            Controls.Add(logBox);  // Ô log ở đáy
            Controls.Add(BuildSidebar());  // Thanh bên trái (thêm sau cùng nên được dock trước)
            ShowPage("home");  // Mở trang Tổng quan

            // Mỗi dòng log mới: đẩy vào ô log trên luồng UI
            Log.Line += s => UI(() =>
            {
                if (logBox.TextLength > 60000) logBox.Text = logBox.Text.Substring(30000);  // Log quá 60000 ký tự thì cắt bỏ nửa đầu
                logBox.AppendText(s + "\r\n");  // Thêm dòng log mới kèm xuống dòng
            });
            MacroRunner.Changed += () => UI(RefreshMacroList);  // Danh sách macro đang chạy thay đổi -> vẽ lại danh sách
            timer.Tick += (s, e) => { System.Threading.Interlocked.Exchange(ref Program.UiBeatTicks, DateTime.Now.Ticks); FollowFocus(); ApplyEmuTopmost(false); SweepAdbServer(); PeriodicRestart(); AutoCleanRam(); RefreshRuntime(); KeepAwake(); };  // Mỗi nhịp: theo cửa sổ emulator đang focus, giữ trên cùng, cập nhật trạng thái
            TopMost = S.GetBool("TopApp", false);  // App luôn trên cùng (nếu bật)

            DragEnter += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };  // Kéo file vào: chấp nhận nếu dữ liệu là file
            // Thả file: cài từng file có đuôi .apk
            DragDrop += (s, e) =>
            {
                var apks = ((string[])e.Data.GetData(DataFormats.FileDrop)).Where(f => f.EndsWith(".apk", StringComparison.OrdinalIgnoreCase)).ToList();  // Chỉ lấy file .apk
                if (apks.Count > 0 && RequireAdb("Cài APK")) foreach (var f in apks) InstallApk(f);  // Cài khi được dùng ADB
            };

            Load += (s, e) => OnLoaded();  // Form hiện xong thì khởi động phần còn lại
            FormClosing += OnClosing;  // Xử lý khi đóng form
        }

        // =============== khung chung ===============

        // Dựng thanh bên: logo, nút menu, trạng thái
        Control BuildSidebar()
        {
            // Panel xếp dọc, nền tối; rộng 226 = nội dung 200 + lề 6 + thanh cuộn dọc khi nhiều máy (không sinh thanh cuộn ngang)
            var side = new FlowLayoutPanel { Dock = DockStyle.Left, Width = 226, BackColor = CSide, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
            // Chữ logo "Dsoft"
            side.Controls.Add(new Label { Text = "Dsoft", Font = new Font("Segoe UI Semibold", 20f), ForeColor = Color.White, AutoSize = false, Width = 200, Height = 50, Padding = new Padding(16, 10, 0, 0) });
            // Dòng phụ "Android Emulator"
            side.Controls.Add(new Label { Text = "Android Emulator", ForeColor = Color.Gray, AutoSize = false, Width = 200, Height = 34, Padding = new Padding(19, 0, 0, 0) });
            foreach (var b in nav) side.Controls.Add(b);  // Thêm các nút menu đã tạo trong AddPage
            // Danh sách máy: bấm tên = chọn máy để điều khiển, nút bên phải = Chạy/Dừng máy đó
            side.Controls.Add(new Label { Text = "MÁY ẢO", ForeColor = Color.Gray, AutoSize = false, Width = 200, Height = 26, Padding = new Padding(18, 8, 0, 0), Font = new Font("Segoe UI", 8f) });
            machinesPanel = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Width = 200, Margin = new Padding(0) };
            side.Controls.Add(machinesPanel);
            BuildMachineList();
            side.Controls.Add(new Panel { Height = 8, Width = 10 });  // Khoảng trống
            side.Controls.Add(sideStatus);  // Nhãn trạng thái giả lập
            side.Controls.Add(mapLbl);  // Nhãn trạng thái map phím
            side.Controls.Add(statsLbl);  // Nhãn tốc độ mạng / ping / FPS
            // Nút bật/tắt ADB (chữ và màu đổi theo trạng thái trong RefreshSide)
            bAdb = SideBtn(side, "ADB", (s, e) => ToggleAdb(), "ADB tắt: game không thấy USB debugging, nhưng map phím / auto click / số liệu / cài APK không dùng được.");
            // Tiêu đề nhóm thao tác nhanh
            side.Controls.Add(new Label { Text = "THAO TÁC NHANH", ForeColor = Color.Gray, AutoSize = false, Width = 200, Height = 26, Padding = new Padding(18, 8, 0, 0), Font = new Font("Segoe UI", 8f) });
            // Thứ tự: Ngắt RDP giữ phiên -> Lớp phủ tối -> Phóng to -> Thu nhỏ -> Chụp gửi Discord -> các nút còn lại
            var bRdp = SideBtn(side, "⏏  Ngắt RDP giữ phiên", (s, e) => RdpKeep(),
                "Rời RDP mà giả lập vẫn giữ GPU: chuyển phiên về màn hình thật của PC rồi ngắt RDP (tscon, cần Admin). Dùng thay cho nút X đóng cửa sổ RDP.");
            bRdp.Font = new Font("Segoe UI Semibold", 9.75f);
            bRdp.ForeColor = Color.FromArgb(255, 150, 150);  // đỏ nhạt
            bFilter = SideBtn(side, "◑  Lớp phủ tối: Tắt", (s, e) => ToggleFilter(),
                "Phủ lên cửa sổ giả lập của máy đang chọn: làm tối + đen trắng (chỉnh ở trang Cấu hình). Chuột/phím vẫn bấm xuyên qua; không đổi gì trong Android, ảnh gửi Discord vẫn có màu.");
            bMax = SideBtn(side, "⛶  Phóng to cửa sổ", (s, e) => ToggleEmuMax(), "Phóng cửa sổ giả lập của máy đang chọn vừa màn hình (giữ tỉ lệ). Bấm lại để trả kích thước cũ.");
            bMini = SideBtn(side, "▭  Thu nhỏ cửa sổ", (s, e) => ToggleEmuMini(), "Thu cửa sổ giả lập của máy đang chọn về cỡ nhỏ (cạnh dài 360px, giữ tỉ lệ). Bấm lại để trả kích thước cũ.");
            bShot = SideBtn(side, "▣  Chụp gửi Discord", (s, e) => ShotToDiscord(), "Chụp màn hình Android và gửi qua webhook Discord (không cần ADB). Cấu hình ở trang Cấu hình.");
            // 4 nút hay dùng: chữ đậm + màu riêng cho nổi (lớp phủ đổi màu theo bật/tắt trong RefreshSide)
            var fHot = new Font("Segoe UI Semibold", 9.75f);
            foreach (var b in new[] { bFilter, bMax, bMini, bShot }) b.Font = fHot;
            bFilter.ForeColor = CFilterOff;
            bMax.ForeColor = Color.FromArgb(110, 200, 255);   // xanh dương sáng
            bMini.ForeColor = Color.FromArgb(120, 225, 160);  // xanh lá sáng
            bShot.ForeColor = Color.FromArgb(170, 180, 255);  // tím Discord sáng
            bNet = SideBtn(side, "⇄  Làm mới mạng", (s, e) => RefreshNet(), "Tắt/bật lại Wi-Fi ảo trong Android (~15s). Dùng khi mạng chậm/mất.");
            bRam = SideBtn(side, "♻  Dọn RAM", (s, e) => CleanRam(emu, false), "Dọn RAM không tắt game/giả lập: Android tắt tiến trình nền (giữ app đang mở) + Windows nhả RAM các tiến trình khác (trừ giả lập). Phần Android cần ADB bật. Tự dọn định kỳ ở trang Cấu hình.");
            bSave = SideBtn(side, "⬇  Lưu trạng thái", (s, e) => SaveState(), "Lưu trạng thái hiện tại (Android đứng hình ~10-20s).");
            bLoad = SideBtn(side, "↺  Chạy từ bản lưu", (s, e) => RestartEmu(true), "Tắt rồi bật lại đúng trạng thái đã lưu.");
            bRestart = SideBtn(side, "⟳  Khởi động lại nhanh", (s, e) => RestartEmu(false), "Tắt rồi bật lại bằng Quick Boot, giữ nguyên trạng thái (~20-30s). Dùng khi chạy lâu bị chậm.");
            bDisp = SideBtn(side, "◐  Hiển thị: Mặc định", (s, e) => ApplyDisplay(emu.Display == "afk" ? "play" : "afk"),
                "Chuyển máy đang chọn giữa hồ sơ hiển thị Mặc định và Treo máy (độ phân giải thấp, nhẹ máy). Đang chạy thì phải khởi động NGUỘI (game bị đóng). Giá trị ở trang Cấu hình.");
            return side;  // Trả về thanh bên
        }

        static readonly Color CFilterOff = Color.FromArgb(255, 225, 120);  // Chữ nút lớp phủ tối khi đang tắt
        readonly ToolTip tips = new ToolTip();  // Chú thích khi rê chuột lên nút thanh bên

        // Tạo nút nhỏ kiểu tối cho thanh bên
        Button SideBtn(Control parent, string text, EventHandler h, string tip)
        {
            var b = new RoundButton
            {
                Text = text, Width = 176, Height = 34, Margin = new Padding(12, 3, 12, 3), FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(6, 0, 0, 0), ForeColor = Color.FromArgb(220, 224, 232), BackColor = CSideHover, Font = new Font("Segoe UI", 9.5f), Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderSize = 0;  // Bỏ viền
            b.FlatAppearance.MouseOverBackColor = CSideActive;  // Sáng hơn khi rê chuột
            b.Click += h;  // Gắn xử lý khi bấm
            tips.SetToolTip(b, tip);  // Chú thích
            parent.Controls.Add(b);  // Thêm vào thanh bên
            return b;  // Trả về nút
        }

        // =============== Nhiều máy ===============

        // Tạo bộ điều khiển cho máy tiếp theo và gắn sự kiện (chưa đụng giao diện)
        EmulatorController AddMachine()
        {
            var e = new EmulatorController(S, baseDir, emus.Count);
            emus.Add(e);
            EmulatorController.Count = emus.Count;
            EmulatorController.SetAll(emus);
            // Android boot xong -> đánh dấu sẵn sàng; chỉ kết nối input khi đó là máy đang chọn và được dùng ADB
            e.Booted += () => { e.Ready = true; if (e == emu) Task.Run(() => ConnectInput()); UI(RefreshAll); };
            e.Stopped += () => { e.Ready = false; UI(RefreshAll); };  // Máy tắt -> xoá cờ sẵn sàng
            watch.Attach(e);
            return e;
        }

        // Vẽ lại danh sách máy ở thanh bên: [● Máy N · trạng thái] [▶/■], cuối cùng là nút "+ Thêm máy"
        void BuildMachineList()
        {
            machinesPanel.SuspendLayout();
            machinesPanel.Controls.Clear();
            foreach (var e0 in emus)
            {
                var e = e0;
                var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(12, 2, 0, 2) };
                var name = new RoundButton { Width = 136, Height = 30, FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0), Font = new Font("Segoe UI", 9f), Cursor = Cursors.Hand, Tag = e };
                name.FlatAppearance.BorderSize = 0;
                name.Click += (s, a) => SelectMachine(e.Index, true);
                var act = new RoundButton { Width = 36, Height = 30, FlatStyle = FlatStyle.Flat, Margin = new Padding(4, 0, 0, 0), Font = new Font("Segoe UI", 9f), Cursor = Cursors.Hand, ForeColor = Color.White, Tag = e };
                act.FlatAppearance.BorderSize = 0;
                act.Click += (s, a) => { if (e.Running || e.Ready || e.UiOp != 0) StopEmu(e); else StartEmu(e, false); };
                tips.SetToolTip(act, "Chạy / Dừng " + e.Label);
                // Chuột phải: nhân bản / xoá máy
                var menu = new ContextMenuStrip();
                menu.Items.Add("Xoá " + e.Label + " (cả dữ liệu)", null, (s, a) => RemoveMachine(e)).Enabled = e.Index > 0 && e.Index == emus.Count - 1;
                name.ContextMenuStrip = menu;
                tips.SetToolTip(name, "Bấm để điều khiển " + e.Label + " (map phím, auto click, nút thao tác nhanh). Chuột phải để xoá.");
                row.Controls.Add(name);
                row.Controls.Add(act);
                machinesPanel.Controls.Add(row);
            }
            var add = new RoundButton { Text = "+  Thêm máy", Width = 176, Height = 28, FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(12, 2, 0, 2), Padding = new Padding(6, 0, 0, 0), ForeColor = Color.Gray, BackColor = CSide, Font = new Font("Segoe UI", 9f), Cursor = Cursors.Hand };
            add.FlatAppearance.BorderSize = 0;
            add.Click += (s, a) => NewMachine();
            add.Visible = emus.Count < 8;
            machinesPanel.Controls.Add(add);
            machinesPanel.ResumeLayout();
            RefreshMachines();
        }

        // Cập nhật chữ/màu từng dòng máy theo trạng thái (gọi mỗi nhịp timer)
        void RefreshMachines()
        {
            if (machinesPanel == null) return;
            foreach (Control row in machinesPanel.Controls)
            {
                if (!(row is FlowLayoutPanel) || row.Controls.Count < 2) continue;
                var name = (Button)row.Controls[0]; var act = (Button)row.Controls[1];
                var e = (EmulatorController)name.Tag;
                bool on = e.Running || e.Ready;
                string st = e.UiOp == 2 ? "đang dừng" : e.UiOp == 1 || (e.Running && !e.IsBooted && !e.Ready) ? "đang bật" : on ? "đang chạy" : "tắt";
                name.Text = (e == emu ? "▸ " : "   ") + e.Label + " · " + st;
                name.BackColor = e == emu ? CSideActive : CSideHover;
                name.ForeColor = st == "đang chạy" ? Color.FromArgb(80, 200, 120) : st == "tắt" ? Color.FromArgb(200, 204, 215) : Color.FromArgb(240, 170, 80);
                act.Text = on || e.UiOp != 0 ? "■" : "▶";
                act.BackColor = on || e.UiOp != 0 ? CRed : CGreen;
                act.Enabled = e.UiOp != 2;
            }
        }

        /// <summary>Chọn máy để điều khiển. Ngắt input/macro của máy cũ, nối input máy mới (nếu có ADB).</summary>
        void SelectMachine(int index, bool fromUser)
        {
            if (index < 0 || index >= emus.Count || index == sel) return;
            MacroRunner.StopAll();  // Macro đang chạy trên máy cũ -> dừng, tránh bấm nhầm sang máy mới
            sel = index;
            stats.Reset();
            var e = emu;
            Log.I("Đang điều khiển " + e.Label + (fromUser ? "" : " (theo cửa sổ đang focus)"));
            Task.Run(() =>
            {
                lock (touch)
                {
                    var i = touch.Inj; touch.Inj = null;  // Gỡ input của máy cũ
                    if (i != null) i.Dispose();
                    touch.Scr.Detach();
                }
                if (e == emu && e.Ready) ConnectInput();  // Nối input máy mới (scrcpy nếu có ADB, không thì console)
                UI(RefreshAll);
            });
            RefreshAll();
        }

        // Cửa sổ emulator nào đang focus thì tự chọn máy đó (map phím đi đúng máy)
        void FollowFocus()
        {
            if (emus.Count < 2) return;
            var sb = new System.Text.StringBuilder(256);
            GetWindowText(GetForegroundWindow(), sb, sb.Capacity);
            string t = sb.ToString();
            if (!t.StartsWith("Android Emulator - ")) return;
            int c = t.LastIndexOf(':'), port;
            if (c < 0 || !int.TryParse(t.Substring(c + 1), out port)) return;
            var m = emus.FirstOrDefault(x => x.Port == port);
            if (m != null && m != emu) SelectMachine(m.Index, false);
        }
        // Đặt/bỏ "luôn trên cùng" cho cửa sổ emulator của các máy đang chạy.
        // Gọi mỗi nhịp timer (force=false): chỉ đụng tới cửa sổ khi trạng thái chưa đúng (máy mới bật, cửa sổ mới tạo).
        // force=true khi người dùng đổi tuỳ chọn: tắt thì bỏ trên cùng cho mọi cửa sổ.
        void ApplyEmuTopmost(bool force)
        {
            bool want = S.GetBool("TopEmu", false);
            if (!want && !force) return;  // Tắt tuỳ chọn: không cần quét mỗi nhịp
            foreach (var e in emus)
            {
                if (!e.Running) continue;
                IntPtr h = Watchdog.FindEmuWindow(e.Port);
                if (h == IntPtr.Zero) continue;
                bool isTop = (GetWindowLong(h, -20) & 0x8) != 0;  // GWL_EXSTYLE & WS_EX_TOPMOST
                if (isTop != want)
                    SetWindowPos(h, want ? new IntPtr(-1) : new IntPtr(-2), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);  // HWND_TOPMOST/NOTOPMOST; NOSIZE|NOMOVE|NOACTIVATE
            }
        }
        // ---------- Phóng to cửa sổ giả lập vừa màn hình / trả lại kích thước cũ ----------
        // Theo cửa sổ: kích thước trước khi phóng to/thu nhỏ + chế độ đang áp dụng ("max"/"mini")
        readonly Dictionary<IntPtr, KeyValuePair<Rectangle, string>> emuPrevRect = new Dictionary<IntPtr, KeyValuePair<Rectangle, string>>();

        void ToggleEmuMax() { ResizeEmu("max"); }
        void ToggleEmuMini() { ResizeEmu("mini"); }

        // max = vừa màn hình; mini = rộng MiniWidth px (mặc định 360), giữ tỉ lệ, giữ góc trên-trái.
        // Bấm lại đúng nút đang áp dụng -> trả kích thước ban đầu.
        void ResizeEmu(string mode)
        {
            var e = emu;
            IntPtr h = Watchdog.FindEmuWindow(e.Port);
            if (h == IntPtr.Zero) { Log.I("Không tìm thấy cửa sổ giả lập của " + e.Label + "."); return; }
            RECT r; if (!GetWindowRect(h, out r)) return;
            var cur = new Rectangle(r.L, r.T, r.R - r.L, r.B - r.T);
            if (cur.Width < 10 || cur.Height < 10) return;
            KeyValuePair<Rectangle, string> st;
            bool had = emuPrevRect.TryGetValue(h, out st);
            if (had && st.Value == mode)  // Bấm lại cùng nút -> trả lại
            {
                emuPrevRect.Remove(h);
                var p = st.Key;
                SetWindowPos(h, IntPtr.Zero, p.X, p.Y, p.Width, p.Height, 0x0004 | 0x0010);  // NOZORDER|NOACTIVATE
                return;
            }
            var orig = had ? st.Key : cur;  // Đang ở chế độ kia -> vẫn nhớ kích thước gốc
            var wa = System.Windows.Forms.Screen.FromHandle(h).WorkingArea;  // Vùng làm việc của màn hình đang chứa cửa sổ (trừ taskbar)
            int toolW = 70;  // Chừa chỗ thanh công cụ bên phải cửa sổ emulator
            double k = mode == "max"
                ? Math.Min((double)(wa.Width - toolW) / cur.Width, (double)wa.Height / cur.Height)
                : (double)Math.Max(200, S.GetInt("MiniWidth", 360)) / (cur.Width >= cur.Height ? cur.Width : cur.Height);  // Cạnh dài = MiniWidth
            int w = (int)(cur.Width * k), hh = (int)(cur.Height * k);
            int x, y;
            if (mode == "max") { x = wa.Left + (wa.Width - toolW - w) / 2; y = wa.Top + (wa.Height - hh) / 2; }  // Căn giữa
            else { x = Math.Max(wa.Left, Math.Min(cur.X, wa.Right - toolW - w)); y = Math.Max(wa.Top, Math.Min(cur.Y, wa.Bottom - hh)); }  // Giữ góc trên-trái, không lọt khỏi màn hình
            emuPrevRect[h] = new KeyValuePair<Rectangle, string>(orig, mode);
            SetWindowPos(h, IntPtr.Zero, x, y, w, hh, 0x0004);  // NOZORDER
            SetForegroundWindow(h);
        }
        // ---------- Lớp phủ tối / đen trắng trên cửa sổ giả lập ----------
        void ToggleFilter()
        {
            var e = emu;
            int port = e.Port;
            bool now = ScreenFilter.Toggle(port, () => Watchdog.FindEmuWindow(port), S.GetInt("FilterDim", 50), S.GetBool("FilterGray", true));
            Log.I((now ? "Bật" : "Tắt") + " lớp phủ tối trên " + e.Label + ".");
            Program.Mark((now ? "bật" : "tắt") + " lớp phủ " + (S.GetBool("FilterGray", true) ? "đen trắng" : "làm tối"));
            RefreshRuntime();
        }

        // Đổi tuỳ chọn ở Cấu hình -> bật lại các lớp phủ đang bật để áp dụng ngay
        void ReapplyFilters()
        {
            foreach (var e in emus)
                if (ScreenFilter.IsOn(e.Port))
                {
                    int port = e.Port;
                    ScreenFilter.Toggle(port, null, 0, false);  // Tắt
                    ScreenFilter.Toggle(port, () => Watchdog.FindEmuWindow(port), S.GetInt("FilterDim", 50), S.GetBool("FilterGray", true));
                }
        }
        struct RECT { public int L, T, R, B; }
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern int GetWindowText(IntPtr h, System.Text.StringBuilder s, int n);

        // Thêm máy: nhân bản máy đang chọn hoặc tạo máy trắng
        void NewMachine()
        {
            var src = emu;
            var r = MessageBox.Show(this,
                "Thêm Máy " + (emus.Count + 1) + ":\r\n\r\n" +
                "YES  = Nhân bản " + src.Label + " (copy app, game, tài khoản; mất vài phút; " + src.Label + " phải đang tắt).\r\n" +
                "         Lưu ý: bản sao có cùng ID thiết bị với " + src.Label + ".\r\n" +
                "NO   = Máy mới trắng (như điện thoại mới, phải cài game lại).\r\n" +
                "Cancel = Huỷ",
                "Thêm máy", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (r == DialogResult.Cancel) return;
            if (r == DialogResult.Yes && (src.Running || src.Ready)) { MessageBox.Show(this, "Tắt " + src.Label + " trước khi nhân bản."); return; }
            var e = AddMachine();
            S.Set("Instances", emus.Count); S.Save();
            BuildMachineList();
            if (r == DialogResult.Yes)
            {
                e.UiOp = 1;  // Hiện "đang bật" trong lúc copy để không bấm Chạy giữa chừng
                Bg("Nhân bản " + src.Label + " → " + e.Label, () => { try { e.CloneFrom(src); } finally { e.UiOp = 0; } });
            }
            else Log.I("Đã thêm " + e.Label + " (máy trắng). Bấm ▶ cạnh tên máy để chạy; lần đầu boot 2-5 phút.");
        }

        // Xoá máy cuối danh sách (giữ số thứ tự liên tục)
        void RemoveMachine(EmulatorController e)
        {
            if (e.Index == 0 || e.Index != emus.Count - 1) return;
            if (e.Running || e.Ready) { MessageBox.Show(this, "Dừng " + e.Label + " trước."); return; }
            if (MessageBox.Show(this, "XOÁ " + e.Label + " cùng toàn bộ dữ liệu (app, game, tài khoản)?\r\nKhông khôi phục được.", "Xoá máy", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            if (sel == e.Index) SelectMachine(0, true);
            emus.Remove(e);
            EmulatorController.Count = emus.Count;
            EmulatorController.SetAll(emus);
            S.Set("Instances", emus.Count); S.Save();
            BuildMachineList();
            Bg("Xoá " + e.Label, e.DeleteOwnAvd);
        }

        // Đăng ký một trang và tạo nút menu cho nó
        void AddPage(string key, string title, Control page)
        {
            page.Dock = DockStyle.Fill;  // Trang lấp đầy vùng nội dung
            page.Visible = false;  // Ẩn mặc định
            pages[key] = page;  // Lưu trang theo khoá
            content.Controls.Add(page);  // Thêm trang vào vùng nội dung
            // Nút menu phẳng, chữ căn trái, Tag = khoá trang
            var b = new RoundButton
            {
                Text = title, Tag = key, Padding = new Padding(16, 0, 0, 0), Width = 200, Height = 44, FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = Color.FromArgb(200, 204, 215), BackColor = CSide, Font = new Font("Segoe UI", 10.5f), Margin = new Padding(0), Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderSize = 0;  // Bỏ viền nút
            b.FlatAppearance.MouseOverBackColor = CSideHover;  // Màu nền khi rê chuột
            b.Margin = new Padding(6, 1, 0, 1); b.Width = 188;  // Thụt vào 1 chút để thấy góc bo
            b.Click += (s, e) => ShowPage(key);  // Bấm nút -> mở trang tương ứng
            nav.Add(b);  // Lưu vào danh sách nút menu
        }

        // Hiện trang theo khoá và tô sáng nút menu tương ứng
        void ShowPage(string key)
        {
            foreach (var kv in pages) kv.Value.Visible = kv.Key == key;  // Chỉ trang được chọn hiển thị, còn lại ẩn
            // Duyệt các nút menu để đổi kiểu
            foreach (var b in nav)
            {
                bool on = (string)b.Tag == key;  // Nút này có phải trang đang mở không
                b.BackColor = on ? CSideActive : CSide;  // Đổi màu nền
                b.ForeColor = on ? Color.White : Color.FromArgb(200, 204, 215);  // Đổi màu chữ
                b.Font = on ? new Font("Segoe UI Semibold", 10.5f) : new Font("Segoe UI", 10.5f);  // Chữ đậm nếu đang chọn
            }
            if (key == "images" && images.Count == 0) LoadImages();  // Lần đầu mở trang Bản Android thì tải danh sách image
        }

        /// <summary>Thẻ trắng có tiêu đề.</summary>
        static Control Card(string title, Control body)
        {
            // Bảng 1 cột nền trắng, tự co giãn theo nội dung
            var t = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = CCard, Padding = new Padding(18, 14, 18, 16), Margin = new Padding(0, 0, 0, 14), Dock = DockStyle.Fill };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));  // Cột duy nhất rộng 100%
            if (title != null) t.Controls.Add(new Label { Text = title, Font = FTitle, ForeColor = CText, AutoSize = true, Margin = new Padding(0, 0, 0, 10) });  // Có tiêu đề thì thêm nhãn tiêu đề
            body.Margin = new Padding(0);  // Bỏ lề của nội dung
            body.Dock = DockStyle.Fill;  // Nội dung lấp đầy thẻ
            t.Controls.Add(body);  // Thêm nội dung vào thẻ
            return t;  // Trả về thẻ
        }

        /// <summary>Trang cuộn gồm các thẻ xếp dọc.</summary>
        static Control Stack(params Control[] cards)
        {
            var page = new Panel { AutoScroll = true };  // Panel cho phép cuộn
            var t = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };  // Bảng 1 cột xếp thẻ từ trên xuống
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));  // Cột rộng 100%
            foreach (var c in cards) t.Controls.Add(c);  // Thêm từng thẻ
            page.Controls.Add(t);  // Đặt bảng vào trang
            return page;  // Trả về trang
        }

        // Tạo hàng ngang tự co, không xuống dòng (dùng cho hàng nút)
        static FlowLayoutPanel Row() { return new FlowLayoutPanel { AutoSize = true, WrapContents = false }; }

        // Làm tối màu c theo tỉ lệ k (0..1)
        static Color Darker(Color c, double k) { return Color.FromArgb((int)(c.R * (1 - k)), (int)(c.G * (1 - k)), (int)(c.B * (1 - k))); }

        // Tạo nút phẳng; back = màu nền (null = nền xám, chữ đen)
        static Button Btn(Control parent, string text, EventHandler h, Color? back = null)
        {
            Color bg = back ?? CGray;  // Không truyền màu thì dùng xám
            // Nút tự co theo chữ, cao tối thiểu 36px; có màu nền thì chữ trắng
            var b = new RoundButton
            {
                Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(0, 36), FlatStyle = FlatStyle.Flat,
                Padding = new Padding(12, 2, 12, 2), Margin = new Padding(0, 4, 8, 4), Cursor = Cursors.Hand, Font = FBold,
                BackColor = bg, ForeColor = back.HasValue ? Color.White : CText
            };
            b.FlatAppearance.BorderSize = 0;  // Bỏ viền
            b.FlatAppearance.MouseOverBackColor = Darker(bg, 0.1);  // Tối hơn 10% khi rê chuột
            b.FlatAppearance.MouseDownBackColor = Darker(bg, 0.2);  // Tối hơn 20% khi nhấn
            b.Click += h;  // Gắn xử lý khi bấm
            if (parent != null) parent.Controls.Add(b);  // Có parent thì thêm nút vào luôn
            return b;  // Trả về nút
        }

        /// <summary>TextBox của Windows chỉ xuống dòng với \r\n.</summary>
        static string Crlf(string s) { return s.Replace("\r\n", "\n").Replace("\n", "\r\n"); }

        // Tạo ô soạn thảo nhiều dòng, font đơn cách (keymap/macro)
        static TextBox Editor()
        {
            // Không tự xuống dòng, có thanh cuộn 2 chiều, cho gõ Tab
            return new TextBox { Multiline = true, ScrollBars = ScrollBars.Both, WordWrap = false, Dock = DockStyle.Fill, Font = FMono, AcceptsTab = true, BorderStyle = BorderStyle.None };
        }

        /// <summary>Trang dạng: thanh công cụ trên + vùng chính lấp đầy.</summary>
        static Control ToolPage(Control toolbar, Control main, Control bottom)
        {
            var page = new Panel();  // Trang gốc
            var mainCard = new Panel { Dock = DockStyle.Fill, BackColor = CCard, Padding = new Padding(10) };  // Thẻ trắng chứa vùng chính
            mainCard.Controls.Add(main);  // Đặt vùng chính vào thẻ
            page.Controls.Add(mainCard);  // Thêm thẻ vào trang (Fill)
            if (bottom != null) { bottom.Dock = DockStyle.Bottom; page.Controls.Add(bottom); }  // Có phần dưới thì dock xuống đáy
            var top = new Panel { Dock = DockStyle.Top, Height = 58, BackColor = CCard, Padding = new Padding(12, 8, 12, 4) };  // Khung chứa thanh công cụ ở trên
            toolbar.Dock = DockStyle.Fill;  // Thanh công cụ lấp đầy khung
            top.Controls.Add(toolbar);  // Đặt thanh công cụ vào khung
            page.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 12 });  // Khoảng cách 12px giữa thanh công cụ và vùng chính
            page.Controls.Add(top);  // Thêm khung trên (thêm sau nên nằm trên cùng)
            return page;  // Trả về trang
        }

        // Chạy hành động trên luồng UI (an toàn khi gọi từ luồng nền)
        void UI(Action a)
        {
            if (IsDisposed || !IsHandleCreated) return;  // Form đã đóng hoặc chưa tạo handle thì bỏ qua
            if (InvokeRequired) BeginInvoke(a); else a();  // Khác luồng thì chuyển sang luồng UI, cùng luồng thì gọi luôn
        }

        // Chạy tác vụ ở luồng nền, ghi log bắt đầu/kết thúc rồi làm mới giao diện
        void Bg(string what, Action a)
        {
            Log.I(what + "...");  // Ghi log bắt đầu
            Task.Run(() =>  // Chạy ở luồng nền
            {
                try { a(); Log.I("✔ " + what + ": xong"); }  // Chạy tác vụ rồi báo xong
                catch (Exception ex) { Log.I("✖ " + what + ": " + ex.Message); }  // Lỗi thì ghi log thông báo lỗi
                UI(RefreshAll);  // Làm mới giao diện
            });
        }

        // Làm mới toàn bộ: mục kiểm tra, trạng thái chạy, bảng image (nếu đã tải)
        void RefreshAll() { RefreshChecks(); RefreshRuntime(); if (images.Count > 0) FillImages(); }

        // =============== Tổng quan ===============

        // Dựng trang Tổng quan
        Control BuildHome()
        {
            var head = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };  // Khối đầu trang xếp dọc
            head.Controls.Add(lCurImg);  // Tên bản Android
            head.Controls.Add(lCurSub);  // Dòng mô tả cấu hình
            head.Controls.Add(lState);  // Nhãn trạng thái
            var actions = Row();  // Hàng nút hành động
            bRun = Btn(actions, "▶  Chạy", (s, e) => StartEmu(false), CGreen);  // Nút Chạy (xanh lá)
            bCold = Btn(actions, "⟳  Cold boot", (s, e) => StartEmu(true));  // Nút Cold boot (khởi động nguội, bỏ snapshot)
            bStop = Btn(actions, "■  Dừng", (s, e) => StopEmu(), CRed);  // Nút Dừng (đỏ)
            // Nút Cài APK: chọn một hoặc nhiều file .apk rồi cài
            Btn(actions, "Cài APK...", (s, e) =>
            {
                using (var d = new OpenFileDialog { Filter = "APK|*.apk", Multiselect = true })  // Hộp thoại chọn file APK, cho chọn nhiều
                    if (d.ShowDialog(this) == DialogResult.OK && RequireAdb("Cài APK")) foreach (var f in d.FileNames) InstallApk(f);  // Bấm OK -> cài từng file (cần ADB)
            });
            Btn(actions, "Đổi bản Android", (s, e) => ShowPage("images"));  // Nút chuyển sang trang Bản Android
            head.Controls.Add(actions);  // Thêm hàng nút vào khối đầu
            // Dòng mẹo kéo thả APK
            head.Controls.Add(new Label { AutoSize = true, ForeColor = CMuted, Margin = new Padding(3, 6, 3, 0), Text = "Mẹo: kéo thả file .apk vào cửa sổ này để cài." });

            checks.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 34));  // Cột 1: biểu tượng (34px)
            checks.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 235));  // Cột 2: tên mục (235px)
            checks.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));  // Cột 3: chi tiết (phần còn lại)
            checks.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));  // Cột 4: nút sửa (tự co)
            AddCheck("accel", "Ảo hoá phần cứng (WHPX)");  // Mục ảo hoá phần cứng
            AddCheck("tools", "Emulator + ADB");  // Mục công cụ emulator + adb
            AddCheck("scrcpy", "scrcpy-server (map phím nhanh)");  // Mục scrcpy-server
            AddCheck("image", "Bản Android đã chọn");  // Mục bản Android đang chọn
            AddCheck("disk", "Ổ đĩa trống");  // Mục dung lượng ổ đĩa
            AddCheck("run", "Giả lập");  // Mục trạng thái giả lập
            AddCheck("input", "Điều khiển (map phím / auto click)");  // Mục kết nối input
            var reCheck = Row();  // Hàng chứa nút kiểm tra lại
            Btn(reCheck, "Kiểm tra lại", (s, e) => { accel = null; CheckAccel(); RefreshChecks(); });  // Xoá kết quả cũ, kiểm tra lại ảo hoá và các mục

            var checkBody = new TableLayoutPanel { ColumnCount = 1, AutoSize = true };  // Bảng chứa danh sách kiểm tra + nút
            checkBody.Controls.Add(checks);  // Thêm bảng kiểm tra
            checkBody.Controls.Add(reCheck);  // Thêm hàng nút

            var hostLbl = new Label { AutoSize = true, ForeColor = CText, Text = host.ToString() };  // Nhãn thông tin máy thật
            whpxCard = Card("Cách bật ảo hoá (Windows Hypervisor Platform)", BuildWhpxHelp());  // Thẻ hướng dẫn bật WHPX
            return Stack(Card(null, head), Card("Kiểm tra trước khi chạy", checkBody), whpxCard, Card("Máy tính này", hostLbl));  // Ghép các thẻ thành trang cuộn
        }

        Control whpxCard;  // Thẻ hướng dẫn WHPX (ẩn khi đã bật)
        const string WhpxCmd = "dism /online /enable-feature /featurename:HypervisorPlatform /all /norestart";  // Lệnh DISM bật Windows Hypervisor Platform

        // Nội dung hướng dẫn bật WHPX: 3 cách
        Control BuildWhpxHelp()
        {
            var body = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };  // Khối xếp dọc
            // Hàm tạo nhãn đoạn văn tự xuống dòng (rộng tối đa 780px)
            Func<string, Label> text = s => new Label { AutoSize = true, MaximumSize = new Size(780, 0), ForeColor = CText, Margin = new Padding(0, 6, 0, 2), Text = s };

            body.Controls.Add(text("Cách 1 - tự động: bấm nút dưới, chọn Yes khi Windows hỏi quyền Admin, chờ chạy xong rồi KHỞI ĐỘNG LẠI MÁY."));  // Cách 1
            var r1 = Row();  // Hàng nút
            Btn(r1, "Bật WHPX tự động (Admin)", (s, e) => EnableWhpx(), CBlue);  // Nút chạy lệnh với quyền Admin
            body.Controls.Add(r1);  // Thêm hàng

            body.Controls.Add(text("Cách 2 - chạy lệnh: mở CMD bằng 'Run as administrator', dán lệnh sau, Enter, rồi khởi động lại máy:"));  // Cách 2
            // Ô chứa lệnh, chỉ đọc, để người dùng copy
            var cmdBox = new TextBox { Text = WhpxCmd, ReadOnly = true, Width = 620, Font = FMono, BackColor = Color.FromArgb(246, 247, 250) };
            cmdBox.Click += (s, e) => cmdBox.SelectAll();  // Bấm vào thì chọn hết lệnh
            var r2 = Row();  // Hàng ô lệnh + nút copy
            cmdBox.Margin = new Padding(0, 8, 8, 0);  // Căn lề ô lệnh
            r2.Controls.Add(cmdBox);  // Thêm ô lệnh vào hàng
            // Nút copy lệnh vào clipboard (lỗi clipboard thì bỏ qua)
            Btn(r2, "Copy lệnh", (s, e) => { try { Clipboard.SetText(WhpxCmd); Log.I("Đã copy lệnh bật WHPX."); } catch { } });
            body.Controls.Add(r2);  // Thêm hàng

            // Cách 3
            body.Controls.Add(text("Cách 3 - bằng giao diện: bấm nút dưới (hoặc Win+R gõ optionalfeatures), tick ô \"Windows Hypervisor Platform\", OK, rồi khởi động lại máy."));
            var r3 = Row();  // Hàng nút
            // Nút mở hộp thoại Windows Features, lỗi thì ghi log
            Btn(r3, "Mở Windows Features", (s, e) => { try { Process.Start("optionalfeatures.exe"); } catch (Exception ex) { Log.I("Không mở được: " + ex.Message); } });
            body.Controls.Add(r3);  // Thêm hàng

            // Ghi chú bật VT-x/SVM trong BIOS
            body.Controls.Add(text("Bật rồi vẫn báo lỗi: vào BIOS bật Intel VT-x (Virtualization Technology) hoặc AMD SVM. Sau khi khởi động lại, bấm 'Kiểm tra lại' ở trên."));
            return body;  // Trả về nội dung
        }

        // Thêm một dòng kiểm tra vào bảng (biểu tượng, tên, chi tiết, nút sửa)
        void AddCheck(string key, string name)
        {
            // Nhãn biểu tượng trạng thái ✔ ✖ ! …
            var icon = new Label { AutoSize = false, Size = new Size(26, 26), Font = new Font("Segoe UI Symbol", 12f), TextAlign = ContentAlignment.MiddleCenter, Margin = new Padding(0, 6, 4, 6) };
            var title = new Label { Text = name, AutoSize = true, Font = FBold, ForeColor = CText, Margin = new Padding(0, 10, 8, 0) };  // Tên mục
            var detail = new Label { AutoSize = true, ForeColor = CMuted, Margin = new Padding(0, 10, 8, 0), MaximumSize = new Size(390, 0) };  // Chi tiết, tự xuống dòng khi rộng quá 390px
            var fix = Btn(null, "", (s, e) => { var a = ((Button)s).Tag as Action; if (a != null) a(); });  // Nút sửa: bấm thì gọi Action lưu trong Tag
            fix.Visible = false;  // Ẩn tới khi cần
            fix.Margin = new Padding(0, 3, 0, 3);  // Lề nút
            // đặt ô cố định: control ẩn trong TableLayoutPanel sẽ làm lệch cột nếu add tuần tự
            int row = checkRows.Count;  // Chỉ số dòng mới = số mục đã có
            checks.Controls.Add(icon, 0, row);  // Cột 0: biểu tượng
            checks.Controls.Add(title, 1, row);  // Cột 1: tên
            checks.Controls.Add(detail, 2, row);  // Cột 2: chi tiết
            checks.Controls.Add(fix, 3, row);  // Cột 3: nút sửa
            checkRows[key] = new[] { icon, detail };  // Lưu biểu tượng + chi tiết để cập nhật sau
            checkBtns[key] = fix;  // Lưu nút sửa
        }

        // Trạng thái mục kiểm tra: Đạt, Cảnh báo, Lỗi, Đang chờ
        enum St { Ok, Warn, Bad, Wait }

        // Cập nhật một mục kiểm tra; fixText null = ẩn nút sửa
        void SetCheck(string key, St st, string detail, string fixText, Action fix)
        {
            var r = checkRows[key];  // Lấy nhãn của mục
            r[0].Text = st == St.Ok ? "✔" : st == St.Bad ? "✖" : st == St.Warn ? "!" : "…";  // Ký hiệu theo trạng thái
            r[0].ForeColor = st == St.Ok ? CGreen : st == St.Bad ? CRed : st == St.Warn ? COrange : CMuted;  // Màu theo trạng thái
            r[1].Text = detail;  // Nội dung chi tiết
            var b = checkBtns[key];  // Nút sửa của mục
            b.Visible = fixText != null;  // Chỉ hiện nút khi có chữ
            if (fixText == null) return;  // Không có nút thì dừng ở đây
            b.Text = fixText;  // Chữ trên nút
            b.Tag = fix;  // Hành động khi bấm
            b.BackColor = st == St.Bad ? CBlue : CGray;  // Lỗi thì nút xanh nổi bật, còn lại xám
            b.ForeColor = st == St.Bad ? Color.White : CText;  // Màu chữ tương ứng
            b.FlatAppearance.MouseOverBackColor = Darker(b.BackColor, 0.1);  // Màu khi rê chuột
        }

        // Tên hiển thị bản đang chọn, ví dụ "Android 14 · Play Store"
        string CurImageName { get { return SdkInstaller.ImageInfo.AndroidName(emu.Api) + " · " + (emu.Tag.Contains("playstore") ? "Play Store" : "Google APIs"); } }
        // Bản đang chọn đã cài chưa (có file system.img)
        bool CurImageInstalled { get { return File.Exists(Path.Combine(new SdkInstaller(emu.SdkDir).ImageDir(emu.Api, emu.Tag, emu.Abi), "system.img")); } }

        // Kiểm tra ảo hoá phần cứng ở luồng nền
        void CheckAccel()
        {
            if (!File.Exists(emu.EmulatorExe)) return;  // Chưa có emulator thì chưa kiểm tra được
            Task.Run(() =>  // Chạy nền vì lệnh mất vài giây
            {
                string r = emu.AccelCheck();  // Gọi emulator -accel-check
                accel = r;  // Lưu kết quả
                UI(RefreshChecks);  // Cập nhật bảng kiểm tra trên luồng UI
            });
        }

        // Cập nhật các mục kiểm tra trước khi chạy và dòng thông tin máy ảo
        void RefreshChecks()
        {
            var inst = new SdkInstaller(emu.SdkDir);  // Trình cài SDK theo thư mục lưu hiện tại
            bool tools = inst.ToolsInstalled;  // Đã có emulator + adb chưa

            bool accelOk = accel != null && accel.Contains("usable");  // Ảo hoá dùng được khi kết quả có chữ "usable"
            // Chưa có emulator: chưa kiểm tra được, vẫn cho bấm bật WHPX
            if (!tools) SetCheck("accel", St.Wait, "Chưa kiểm tra được (cần tải Emulator). Nếu chưa bật thì làm theo hướng dẫn bên dưới.", "Bật WHPX (Admin)", EnableWhpx);
            else if (accel == null) SetCheck("accel", St.Wait, "Đang kiểm tra...", null, null);  // Đang chờ kết quả kiểm tra
            // Đạt: hiện dòng kết quả có chữ "usable"
            else if (accelOk) SetCheck("accel", St.Ok, accel.Split('\n').Select(x => x.Trim()).FirstOrDefault(x => x.Contains("usable")), null, null);
            // Không đạt: báo lỗi và hiện nút bật WHPX
            else SetCheck("accel", St.Bad, "Chưa bật - xem hướng dẫn bên dưới. Bật xong phải khởi động lại máy.", "Bật WHPX (Admin)", EnableWhpx);
            // Chỉ hiện thẻ hướng dẫn khi ảo hoá chưa dùng được
            whpxCard.Visible = !accelOk; // đã bật thì ẩn hướng dẫn

            // Mục Emulator + ADB: thiếu thì có nút Tải về
            SetCheck("tools", tools ? St.Ok : St.Bad, tools ? "Đã cài (bin\\sdk)" : "Chưa cài (~450 MB)", tools ? null : "Tải về", InstallTools);

            bool scr = File.Exists(SdkInstaller.ScrcpyFile(emu.SdkDir));  // File scrcpy-server đã có chưa
            // Mục scrcpy: thiếu thì cảnh báo (vẫn chạy được nhưng chậm)
            SetCheck("scrcpy", scr ? St.Ok : St.Warn, scr ? "Phiên bản " + SdkInstaller.ScrcpyVersion : "Thiếu: map phím sẽ chậm (dùng adb input)", scr ? null : "Tải về", InstallTools);

            bool img = CurImageInstalled;  // Bản đang chọn đã cài chưa
            string wipe = emu.WipePendingFor(emu.Api, emu.Tag) ? " · đã xoá trắng, lần chạy tới như máy mới" : "";  // Ghi chú thêm nếu bản này vừa bị xoá trắng
            // Mục bản Android: đã cài -> nút Đổi bản, chưa cài -> nút Tải bản này
            SetCheck("image", img ? St.Ok : St.Bad, CurImageName + (img ? " · đã cài" + wipe : " · chưa tải"), img ? "Đổi bản" : "Tải bản này", img ? (Action)(() => ShowPage("images")) : InstallCurrentImage);

            try  // Đọc thông tin ổ đĩa có thể lỗi nên bọc try
            {
                var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(emu.SdkDir)));  // Ổ chứa thư mục SDK
                double gb = drive.AvailableFreeSpace / 1073741824.0;  // Dung lượng trống (GB)
                // Mục ổ đĩa: ≥10 GB đạt, ≥4 GB cảnh báo, ít hơn là lỗi
                SetCheck("disk", gb >= 10 ? St.Ok : gb >= 4 ? St.Warn : St.Bad, "Nơi lưu ở ổ " + drive.Name + " còn " + gb.ToString("0.0") + " GB" + (gb < 10 ? " (nên ≥ 10 GB)" : ""),
                         "Đổi nơi lưu", () => ShowPage("config"));  // Nút mở trang Cấu hình để đổi nơi lưu
            }
            catch { }  // Lỗi đọc ổ thì bỏ qua

            lCurImg.Text = CurImageName;  // Hiện tên bản đang chọn
            // Dòng mô tả: tên máy ảo, nhân, RAM, độ phân giải, GPU
            int sw, sh, sd; emu.ScreenOf(emu.Display, out sw, out sh, out sd);  // Độ phân giải theo hồ sơ hiển thị của máy
            lCurSub.Text = (emus.Count > 1 ? emu.Label + " · " : "") + "Máy ảo " + emu.AvdName + "  ·  " + S.GetInt("Cores", 4) + " nhân  ·  " + S.GetInt("RamMB", 4096) + " MB RAM  ·  " +
                           sw + "x" + sh + " (" + EmulatorController.DisplayName(emu.Display) + ")  ·  GPU " + S.Get("Gpu", "host");  // Phần sau của chuỗi mô tả
        }

        // Cập nhật trạng thái chạy: các nút, nhãn trạng thái, mục "run" và "input"
        void RefreshRuntime()
        {
            string st; Color c;  // Chữ và màu trạng thái
            bool on = emu.Running || androidReady;  // Coi là đang bật nếu process còn chạy hoặc Android đã sẵn sàng
            // Chỉ hiện Chạy khi đã tắt hẳn, chỉ hiện Dừng khi đang bật/đang chạy
            bRun.Visible = bCold.Visible = uiOp == 0 && !on;  // Hiện Chạy/Cold boot khi rảnh và đã tắt
            bStop.Visible = uiOp != 0 || on;  // Hiện Dừng khi đang thao tác hoặc đang bật
            bStop.Enabled = uiOp != 2;  // Đang dừng thì khoá nút Dừng
            bStop.Text = uiOp == 2 ? "Đang dừng..." : "■  Dừng";  // Đổi chữ nút khi đang dừng
            // Trường hợp đang dừng
            if (uiOp == 2)
            {
                st = "●  Đang dừng...";  // Chữ trạng thái
                c = COrange;  // Màu cam
                SetCheck("run", St.Wait, "Đang tắt giả lập (lưu trạng thái nếu bật Quick boot)", null, null);  // Mục giả lập: đang chờ tắt
            }
            // Đang bật nhưng process emulator chưa chạy
            else if (uiOp == 1 && !emu.Running)
            {
                st = "●  Đang bật...";  // Chữ trạng thái
                c = COrange;  // Màu cam
                SetCheck("run", St.Wait, "Đang chuẩn bị máy ảo", null, null);  // Mục giả lập: đang chuẩn bị
            }
            // Process đã chạy nhưng Android chưa boot xong
            else if (emu.Running && !emu.IsBooted && !androidReady)
            {
                int sec = (int)(DateTime.Now - emu.StartedAt).TotalSeconds;  // Số giây kể từ lúc bật
                st = "●  Đang khởi động... " + sec + "s";  // Chữ trạng thái kèm số giây
                c = COrange;  // Màu cam
                SetCheck("run", St.Wait, "Đang boot " + sec + "s (lần đầu của mỗi bản có thể mất 2-5 phút, màn hình đen là bình thường)", null, null);  // Mục giả lập: đang boot
            }
            // Đã chạy, Android sẵn sàng
            else if (emu.Running || androidReady)
            {
                st = "●  Đang chạy";  // Chữ trạng thái
                c = CGreen;  // Màu xanh lá
                SetCheck("run", St.Ok, "Android đã sẵn sàng", "■ Dừng", StopEmu);  // Mục giả lập: đạt, có nút Dừng
            }
            else  // Còn lại: đã tắt
            {
                st = "●  Đã tắt";  // Chữ trạng thái
                c = Color.FromArgb(140, 145, 155);  // Màu xám
                bool can = CurImageInstalled && File.Exists(emu.EmulatorExe);  // Đủ điều kiện chạy: có image và emulator
                SetCheck("run", can ? St.Wait : St.Bad, can ? "Chưa chạy" : "Cần đủ các mục trên", can ? "▶ Chạy" : null, () => StartEmu(false));  // Đủ thì hiện nút Chạy, thiếu thì báo lỗi
            }
            lState.Text = st;  // Cập nhật nhãn trạng thái ở trang Tổng quan
            lState.BackColor = c;  // Màu nền nhãn
            sideStatus.Text = st;  // Nhãn trạng thái ở thanh bên
            sideStatus.ForeColor = c == Color.FromArgb(140, 145, 155) ? Color.Gray : c;  // Màu xám thì dùng Gray cho dễ nhìn trên nền tối

            var inj = touch.Inj;  // Bộ gửi chạm hiện tại
            // Đã kết nối input
            if (touch.Ready)
            {
                bool fast = inj is ScrcpyTouch || inj is ConsoleTouch;  // scrcpy / console là kiểu nhanh
                SetCheck("input", fast ? St.Ok : St.Warn, inj.Name, "Kết nối lại", () => Task.Run(() => ConnectInput()));  // Mục input: scrcpy đạt, adb cảnh báo; có nút kết nối lại
                inputLbl.Text = "Input: " + inj.Name;  // Hiện tên kiểu input trên trang Map phím
                inputLbl.ForeColor = fast ? CGreen : COrange;  // Xanh nếu nhanh, cam nếu chậm
            }
            else  // Chưa kết nối input
            {
                // Chỉ hiện nút Kết nối khi Android đã boot
                SetCheck("input", St.Wait, "Tự kết nối khi Android boot xong", androidReady || emu.IsBooted ? "Kết nối" : null, () => Task.Run(() => ConnectInput()));
                inputLbl.Text = "Input: chưa kết nối";  // Nhãn báo chưa kết nối
                inputLbl.ForeColor = COrange;  // Màu cam
            }
            RefreshSide(on);  // Cập nhật thanh bên: map phím, số liệu, nút thao tác nhanh
        }

        // Cập nhật phần thêm ở thanh bên; on = giả lập đang bật
        void RefreshSide(bool on)
        {
            // Phím toggle trong keymap đổi mapper.Enabled ở luồng hook -> đồng bộ lại ô tick trên trang Map phím
            if (kMap.Checked != mapper.Enabled) { syncingMap = true; kMap.Checked = mapper.Enabled; syncingMap = false; }
            bool inOk = touch.Ready;  // Đã có kênh gửi chạm
            mapLbl.Text = "Map phím: " + (mapper.Enabled ? (inOk ? "BẬT" : "BẬT · chờ input") : "TẮT");  // Chữ trạng thái map phím
            mapLbl.ForeColor = !mapper.Enabled ? Color.Gray : inOk ? Color.FromArgb(80, 200, 120) : Color.FromArgb(240, 170, 80);  // Xanh / cam (chưa có input) / xám

            // Nút ADB: tắt = xanh (an toàn với game), bật = cam (game có thể phát hiện)
            bAdb.Text = !emu.AdbOn ? "●  ADB: TẮT  (bấm để bật)" : emu.AdbKilled && (emu.Running || androidReady) ? "●  ADB: BẬT  (chờ cold boot)" : "●  ADB: BẬT  (bấm để tắt)";
            bAdb.ForeColor = emu.AdbOn ? Color.FromArgb(240, 170, 80) : Color.FromArgb(80, 200, 120);
            bAdb.Enabled = uiOp == 0 && !busy;  // Không cho đổi khi đang bật/tắt giả lập

            bool ready = on && androidReady && uiOp == 0;  // Android sẵn sàng và không đang bật/tắt
            bNet.Enabled = bSave.Enabled = ready && !busy;  // Làm mới mạng / lưu: cần Android sẵn sàng
            bRam.Enabled = emu.Running && uiOp == 0 && !busy && !cleaning.Contains(emu);  // Dọn RAM: cần giả lập đang chạy (phần Android cần thêm ADB)
            bRestart.Enabled = emu.Running && uiOp == 0 && !busy;  // Khởi động lại: chỉ cần emulator đang chạy
            bLoad.Enabled = uiOp == 0 && !busy && emu.HasSave;  // Chạy từ bản lưu: cần có bản lưu (tắt hay bật đều được)
            bShot.Enabled = emus.Any(Watchdog.Shootable) && !shooting;  // Chụp gửi Discord: cần ít nhất 1 máy chụp được (ghép ảnh mọi máy)
            bMax.Enabled = bMini.Enabled = emu.Running;  // Phóng to / thu nhỏ: cần cửa sổ giả lập
            bool flt = ScreenFilter.IsOn(emu.Port);
            bFilter.Text = "◑  Lớp phủ tối: " + (flt ? "Bật" : "Tắt");
            bFilter.ForeColor = flt ? Color.FromArgb(255, 175, 70) : CFilterOff;  // Bật: cam, tắt: vàng nhạt
            bDisp.Enabled = uiOp == 0 && !busy;
            bDisp.Text = "◐  Hiển thị: " + EmulatorController.DisplayName(emu.Display);
            if (cDisp != null && (dispOf != emu || dispSeen != emu.Display))  // Đổi máy / đổi hồ sơ (vd từ nút thanh bên) -> ô chọn theo máy đó
            {
                dispOf = emu; dispSeen = emu.Display;
                cDisp.SelectedIndex = Array.IndexOf(EmulatorController.DisplayModes, emu.Display);
                lDispFor.Text = emus.Count > 1 ? emu.Label + " dùng:" : "Máy ảo dùng:";
            }
            RefreshMachines();  // Danh sách máy

            bool show = S.GetBool("ShowStats", true) && ready;  // Có hiện số liệu không
            statsLbl.Visible = show;  // Ẩn khi tắt tuỳ chọn hoặc chưa sẵn sàng
            if (show && !AdbReady) { statsLbl.Text = "Mạng / FPS: cần ADB"; statsLbl.ForeColor = Color.Gray; return; }  // ADB tắt: không đọc được số liệu
            if (!show || busy || polling || (DateTime.Now - lastPoll).TotalSeconds < 2) return;  // Mỗi 2 giây đọc 1 lần, không chạy chồng
            polling = true;  // Đánh dấu đang đọc
            lastPoll = DateTime.Now;  // Ghi mốc
            var adb = emu.NewAdb();  // adb nhắm vào emulator
            string host = S.Get("PingHost", "8.8.8.8");  // Địa chỉ ping
            Task.Run(() =>  // Đọc ở luồng nền vì adb + ping mất 1-2 giây
            {
                try { stats.Poll(adb, host); } catch { }  // Lỗi đọc thì bỏ qua lần này
                finally { polling = false; }  // Xong thì cho phép lần sau
                UI(ShowStats);  // Hiện kết quả trên luồng UI
            });
        }

        // Hiện số liệu đã đọc lên nhãn thanh bên
        void ShowStats()
        {
            if (!stats.Valid) { statsLbl.Text = "Mạng: đang đọc..."; statsLbl.ForeColor = Color.Gray; return; }  // Chưa có số liệu
            string ping = stats.PingMs < 0 ? "mất mạng" : stats.PingMs.ToString("0") + " ms";  // Không có phản hồi ping = mất mạng
            statsLbl.Text = "↓ " + StatsPoller.Speed(stats.DownKBs) + "  ↑ " + StatsPoller.Speed(stats.UpKBs) + "\r\n" +  // Dòng 1: tốc độ
                            "Ping " + ping + "\r\n" +  // Dòng 2: ping
                            "FPS  " + (stats.Fps < 0 ? "-" : stats.Fps.ToString("0"));  // Dòng 3: FPS
            // Màu theo ping: <100ms xanh, <250ms cam, còn lại / mất mạng đỏ
            statsLbl.ForeColor = stats.PingMs < 0 ? Color.FromArgb(240, 110, 110) : stats.PingMs < 100 ? Color.FromArgb(200, 204, 215) : stats.PingMs < 250 ? Color.FromArgb(240, 170, 80) : Color.FromArgb(240, 110, 110);
        }

        // Chạy một thao tác nhanh ở nền, khoá các nút tới khi xong
        void QuickOp(string what, Action a)
        {
            var e = emu;  // Giữ máy hiện tại (người dùng có thể đổi máy khi thao tác đang chạy)
            if (e.Busy) return;  // Đang làm thao tác khác thì bỏ qua
            e.Busy = true;  // Khoá nút
            RefreshRuntime();  // Cập nhật nút ngay
            Bg(what + (emus.Count > 1 ? " (" + e.Label + ")" : ""), () => { try { a(); } finally { e.Busy = false; } });  // Chạy nền, luôn mở khoá khi xong
        }

        // ---------- ADB ----------

        /// <summary>Gọi trước tính năng cần ADB (luồng UI). ADB đang tắt thì hỏi có bật không.
        /// Trả true nếu dùng được ngay; false nếu người dùng từ chối hoặc phải chờ cold boot.</summary>
        bool RequireAdb(string what)
        {
            if (AdbReady) return true;  // Đang dùng được
            bool needCold = emu.AdbKilled && (emu.Running || androidReady);  // ADB đã bị tắt trong Android đang chạy -> phải cold boot
            string msg = what + " cần ADB, mà ADB đang tắt (để game không phát hiện USB debugging).\r\n\r\nBật ADB?" +
                         (needCold ? "\r\n\r\nAndroid sẽ KHỞI ĐỘNG NGUỘI (~1-2 phút): app/game đang mở sẽ bị đóng." : "");
            if (MessageBox.Show(this, msg, "Cần ADB", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return false;  // Không đồng ý
            EnableAdb();  // Bật
            return AdbReady;  // Không cần cold boot thì dùng được ngay
        }

        // Bấm nút ADB ở thanh bên
        void ToggleAdb()
        {
            if (emu.AdbOn) { DisableAdb(); return; }  // Đang bật -> tắt
            RequireAdb("Số liệu mạng/FPS, cài APK, làm mới mạng (map phím / auto click KHÔNG cần ADB)");  // Đang tắt -> hỏi rồi bật
        }

        // Cho phép dùng ADB; ADB đã bị tắt trong Android đang chạy thì cold boot để bật lại
        void EnableAdb()
        {
            var e = emu;  // Máy đang chọn
            e.SetAdbOn(true);  // Lưu lựa chọn (riêng từng máy)
            Log.I("Đã cho phép dùng ADB" + (emus.Count > 1 ? " trên " + e.Label : "") + ".");  // Ghi log
            if (!e.AdbKilled)  // ADB trong Android vẫn còn chạy
            {
                if (e.Ready && !(touch.Inj is ScrcpyTouch)) Task.Run(() => ConnectInput());  // Chuyển sang scrcpy (nhanh hơn console) nếu được
                RefreshAll();  // Làm mới giao diện
                return;
            }
            if (!(e.Running || e.Ready)) { Log.I("Lần ▶ Chạy tới sẽ khởi động nguội để bật lại ADB."); RefreshAll(); return; }  // Giả lập đang tắt
            // Đang chạy và ADB đã tắt: tắt rồi cold boot
            e.Busy = true; e.UiOp = 2; RefreshRuntime();  // Khoá nút, trạng thái "Đang dừng"
            Bg("Khởi động nguội để bật ADB", () =>
            {
                try
                {
                    if (e.Running) e.Stop();  // Tắt (Quick Boot lưu trạng thái lúc ADB tắt)
                    e.Ready = false; stats.Reset();  // Xoá trạng thái cũ
                    e.UiOp = 1;  // "Đang bật"
                    e.Start(true);  // Cold boot -> ADB bật lại
                }
                finally { e.UiOp = 0; e.Busy = false; }  // Luôn mở khoá
            });
        }

        // Không cho dùng ADB: dừng macro, ngắt input, tắt adbd trong Android
        void DisableAdb()
        {
            var e = emu;  // Máy đang chọn
            e.SetAdbOn(false);  // Lưu lựa chọn
            MacroRunner.StopAll();  // Macro cần ADB -> dừng
            bool alive = e.Ready && !e.AdbKilled;  // ADB trong Android đang chạy
            Bg("Tắt ADB", () =>
            {
                lock (touch)  // Không để ConnectInput chạy song song
                {
                    var i = touch.Inj; touch.Inj = null;  // Gỡ bộ gửi chạm
                    if (i != null) i.Dispose();  // Đóng scrcpy-server (cần ADB nên làm trước khi tắt)
                    touch.Scr.Detach();  // Dừng đọc kích thước màn hình qua adb
                }
                if (alive) e.KillAdb();  // Tắt adbd trong Android
                e.ReleaseAdbIfIdle();  // Không máy nào cần ADB nữa -> tắt adb server riêng
                if (e == emu && e.Ready) ConnectInput();  // Chuyển sang console emulator (map phím / auto click vẫn chạy)
            });
        }

        // Tắt/bật Wi-Fi ảo trong Android
        void RefreshNet()
        {
            if (!RequireAdb("Làm mới mạng")) return;  // Cần ADB
            var e = emu;
            QuickOp("Làm mới mạng", () =>
            {
                if (!e.RefreshNetwork()) throw new Exception("Chưa có Internet sau ~60s - thử 'Khởi động lại nhanh'.");  // Không có mạng lại thì báo lỗi
                stats.Reset();  // Số liệu cũ không còn đúng
            });
        }

        // Lưu trạng thái vào snapshot dsoft_save
        void SaveState()
        {
            QuickOp("Lưu trạng thái (Android đứng hình ~10-20s)", emu.SaveState);
        }

        // Tắt rồi bật lại giả lập; fromSave = bật từ bản lưu thay vì Quick Boot
        void RestartEmu(bool fromSave) { RestartEmu(emu, fromSave, true); }

        // ask = false: app tự gọi (khởi động lại định kỳ), không hỏi
        void RestartEmu(EmulatorController e, bool fromSave, bool ask)
        {
            if (e.Busy || e.UiOp != 0) return;  // Đang thao tác khác thì bỏ qua
            if (fromSave && !e.HasSave) { Log.I("Chưa có bản lưu - bấm 'Lưu trạng thái' khi đang chạy."); return; }  // Chưa lưu thì báo
            // Chạy từ bản lưu sẽ thay trạng thái hiện tại -> hỏi trước
            if (ask && fromSave && (e.Running || e.Ready) &&
                MessageBox.Show(this, "Bật lại " + e.Label + " từ bản lưu? Màn hình/app đang mở sẽ quay về lúc bấm 'Lưu trạng thái'.", "Chạy từ bản lưu", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            if (ask) SaveUi();  // Lưu cấu hình trên giao diện trước khi bật lại (tự động thì không đụng chỗ người dùng đang sửa dở)
            e.Busy = true;  // Khoá nút thao tác nhanh
            e.UiOp = e.Running ? 2 : 1;  // Đang chạy thì trạng thái "Đang dừng", không thì "Đang bật"
            RefreshRuntime();  // Cập nhật nút ngay
            Bg((fromSave ? "Chạy từ bản lưu" : "Khởi động lại nhanh") + (emus.Count > 1 ? " (" + e.Label + ")" : ""), () =>
            {
                try
                {
                    if (e.Running) e.Stop();  // Tắt mềm (Quick Boot tự lưu trạng thái)
                    e.Ready = false;  // Android chưa sẵn sàng
                    if (e == emu) stats.Reset();  // Xoá số liệu cũ (số liệu hiển thị của máy đang chọn)
                    e.UiOp = 1;  // Chuyển sang "Đang bật"
                    e.Restart(fromSave);  // Bật lại
                }
                finally { e.UiOp = 0; e.Busy = false; }  // Luôn mở khoá
            });
        }

        // Tự khởi động lại nhanh mỗi N giờ chạy liên tục (PeriodicRestartHours, 0 = tắt - mặc định).
        // Android mất mạng vài chục giây khi bật lại -> chỉ bật nếu game chịu được.
        bool periodicDeferred;
        void PeriodicRestart()
        {
            int hours = S.GetInt("PeriodicRestartHours", 0);
            if (hours <= 0) return;
            if (SysLog.SessionDisconnected)  // RDP đã ngắt: bật lại lúc này GPU không dùng được -> treo; để tới khi kết nối lại
            {
                if (!periodicDeferred && emus.Any(e => e.Running && e.IsBooted && (DateTime.Now - e.StartedAt).TotalHours >= hours))
                { periodicDeferred = true; Log.I("⟳ Tới giờ khởi động lại định kỳ nhưng phiên RDP đang ngắt (không có GPU) -> hoãn tới khi kết nối lại."); }
                return;
            }
            periodicDeferred = false;
            foreach (var e in emus.ToArray())
            {
                if (!e.Running || !e.IsBooted || e.Busy || e.UiOp != 0) continue;
                if ((DateTime.Now - e.StartedAt).TotalHours < hours) continue;
                Log.I("⟳ " + e.Label + " đã chạy " + hours + " giờ -> khởi động lại nhanh định kỳ.");
                RestartEmu(e, false, false);
            }
        }

        readonly HashSet<EmulatorController> cleaning = new HashSet<EmulatorController>();  // Máy đang dọn RAM (chỉ đọc/ghi ở luồng UI)
        readonly Dictionary<EmulatorController, DateTime> lastClean = new Dictionary<EmulatorController, DateTime>();  // Lần dọn RAM gần nhất của từng máy

        /// <summary>Dọn RAM 1 máy, không làm gián đoạn game (xem RamClean). auto = gọi theo lịch.
        /// ADB tắt thì chỉ dọn phía Windows (bật ADB phải cold boot = đóng game).</summary>
        void CleanRam(EmulatorController e, bool auto)
        {
            if (!e.Running || e.UiOp != 0 || cleaning.Contains(e)) return;
            bool android = e.Ready && e.IsBooted && e.AdbOn && !e.AdbKilled;  // Phần Android dùng được không
            cleaning.Add(e); lastClean[e] = DateTime.Now;
            RefreshRuntime();
            string tag = (auto ? "Tự dọn RAM" : "Dọn RAM") + (emus.Count > 1 ? " (" + e.Label + ")" : "");
            Task.Run(() =>
            {
                try
                {
                    string a;
                    if (android) { try { a = RamClean.CleanAndroid(e.NewAdb()); } catch (Exception ex) { a = "Android: lỗi - " + ex.Message; } }
                    else a = "Android: bỏ qua (" + (e.Ready ? "ADB đang tắt" : "Android chưa sẵn sàng") + ")";
                    Log.I("♻ " + tag + ": " + a + " · " + RamClean.CleanHost());
                }
                catch (Exception ex) { Log.I("✖ " + tag + ": " + ex.Message); }
                UI(() => { cleaning.Remove(e); RefreshRuntime(); });
            });
        }

        // Tự dọn RAM mỗi N phút cho mọi máy đang chạy (AutoCleanRamMin, 0 = tắt - mặc định)
        void AutoCleanRam()
        {
            int min = S.GetInt("AutoCleanRamMin", 0);
            if (min <= 0) return;
            foreach (var e in emus.ToArray())
            {
                if (!e.Running || !e.IsBooted || e.Busy || e.UiOp != 0) continue;
                DateTime t;
                if (!lastClean.TryGetValue(e, out t)) { lastClean[e] = DateTime.Now; continue; }  // Lần đầu: lấy mốc từ lúc thấy máy chạy
                if ((DateTime.Now - t).TotalMinutes >= min) CleanRam(e, true);
            }
        }

        // Bật WHPX bằng DISM với quyền Admin (cửa sổ cmd giữ lại để xem kết quả)
        void EnableWhpx()
        {
            try  // Bọc lỗi khi người dùng huỷ cấp quyền
            {
                // Chạy cmd /k lệnh DISM; xong thì in nhắc khởi động lại máy
                Process.Start(new ProcessStartInfo("cmd.exe", "/k dism /online /enable-feature /featurename:HypervisorPlatform /all /norestart && echo. && echo XONG - hay khoi dong lai may tinh.")
                { Verb = "runas", UseShellExecute = true });  // runas = Windows hỏi quyền Admin
            }
            catch (Win32Exception) { Log.I("Đã huỷ cấp quyền Admin."); }  // Người dùng bấm No khi hỏi quyền
        }

        // Tải emulator, adb, scrcpy-server ở nền
        void InstallTools() { Bg("Tải Emulator + ADB + scrcpy-server", () => new SdkInstaller(emu.SdkDir).InstallTools()); }

        // Tải bản Android đang chọn ở nền
        void InstallCurrentImage()
        {
            Bg("Tải " + CurImageName, () => new SdkInstaller(emu.SdkDir).InstallAll(emu.Api, emu.Tag, emu.Abi));  // Cài công cụ + image theo API, loại, ABI
        }

        // Bật giả lập; cold = true thì khởi động nguội (bỏ snapshot)
        void StartEmu(bool cold) { StartEmu(emu, cold); }

        // Bật máy e (nút trên trang Tổng quan dùng máy đang chọn, nút ▶ ở danh sách máy dùng máy của dòng đó)
        void StartEmu(EmulatorController e, bool cold)
        {
            if (e.UiOp != 0 || e.Running) return;  // Đang bật/tắt hoặc đã chạy
            SaveUi();  // Lưu cấu hình trên giao diện trước
            if (!File.Exists(e.EmulatorExe)) { Log.I("Chưa có Emulator - bấm 'Tải về' ở mục Emulator + ADB."); ShowPage("home"); return; }  // Thiếu emulator thì báo và về Tổng quan
            if (!CurImageInstalled) { Log.I("Chưa tải " + CurImageName + "."); ShowPage("images"); return; }  // Chưa có image thì mở trang Bản Android
            // Nhiều máy cùng lúc: tổng RAM máy ảo vượt RAM thật (chừa ~3 GB cho Windows) thì hỏi lại
            int runningCount = emus.Count(x => x != e && (x.Running || x.Ready));
            long needMB = (long)(runningCount + 1) * S.GetInt("RamMB", 4096);
            if (runningCount > 0 && needMB > host.RamMB - 3072 &&
                MessageBox.Show(this, (runningCount + 1) + " máy × " + S.GetInt("RamMB", 4096) + " MB = " + needMB / 1024 + " GB RAM, máy thật chỉ có " + host.RamMB / 1024 + " GB.\r\n" +
                    "Có thể giật, lag hoặc crash. Giảm RAM máy ảo ở trang Cấu hình nếu cần.\r\n\r\nVẫn chạy " + e.Label + "?", "Thiếu RAM", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            e.UiOp = 1;  // Đánh dấu đang bật
            RefreshRuntime();  // Cập nhật nút ngay
            string who = emus.Count > 1 ? e.Label + " · " : "";
            // Chạy emulator ở nền; xong hay lỗi đều trả về trạng thái rảnh
            Bg((cold ? "Cold boot " : "Khởi động ") + who + CurImageName, () => { try { e.Start(cold); } finally { e.UiOp = 0; } });
        }

        // Dừng giả lập ở nền
        void StopEmu() { StopEmu(emu); }

        void StopEmu(EmulatorController e)
        {
            if (e.UiOp == 2) return;  // Đang dừng rồi thì bỏ qua
            e.UiOp = 2;  // Đánh dấu đang dừng
            RefreshRuntime();  // Cập nhật nút ngay
            // Dừng emulator; luôn reset cờ dù có lỗi
            Bg("Dừng " + (emus.Count > 1 ? e.Label : "giả lập"), () => { try { e.Stop(); } finally { e.Ready = false; e.UiOp = 0; } });
        }

        // =============== Bản Android ===============

        // Dựng trang Bản Android
        Control BuildImages()
        {
            // Khai báo các cột dạng "Tên|độ rộng"
            foreach (var c in new[] { "Phiên bản|120", "API|50", "Loại|110", "Dung lượng|95", "Image|170", "Máy ảo (dữ liệu)|210" })
                imgList.Columns.Add(c.Split('|')[0], int.Parse(c.Split('|')[1]));  // Tách tên và độ rộng rồi thêm cột
            imgList.DoubleClick += (s, e) => UseSelectedImage();  // Nhấp đúp = dùng bản này

            var bar = Row();  // Thanh công cụ
            Btn(bar, "✔ Dùng bản này", (s, e) => UseSelectedImage(), CGreen);  // Nút dùng bản đang chọn
            Btn(bar, "⬇ Cài", (s, e) => InstallSelectedImage(false), CBlue);  // Nút cài bản đang chọn
            Btn(bar, "Xoá trắng dữ liệu", (s, e) => WipeSelected(), COrange);  // Nút xoá trắng dữ liệu máy ảo
            Btn(bar, "Xoá máy ảo", (s, e) => DeleteSelectedAvd(), CRed);  // Nút xoá hẳn máy ảo
            Btn(bar, "Xoá image", (s, e) => DeleteSelectedImage());  // Nút xoá file image
            Btn(bar, "Làm mới", (s, e) => LoadImages());  // Nút tải lại danh sách

            // Ghi chú giải thích các nút xoá
            var note = new Label
            {
                Height = 64, ForeColor = CMuted, Padding = new Padding(4, 10, 4, 0),  // Cao 64px, chữ mờ
                Text = "• Xoá trắng dữ liệu: như reset máy - mất app/tài khoản, GIỮ bản Android và cấu hình.\r\n" +  // Dòng 1
                       "• Xoá máy ảo: xoá hẳn máy ảo của bản đó (dùng lại sẽ tạo mới).   • Xoá image: xoá file hệ điều hành, tải lại được.\r\n" +  // Dòng 2
                       "• Mỗi bản có máy ảo riêng, đổi bản không ảnh hưởng dữ liệu bản khác. Play Store = có CH Play."  // Dòng 3
            };
            return ToolPage(bar, imgList, note);  // Ghép thành trang
        }

        // Tải danh sách image từ SDK ở nền
        void LoadImages()
        {
            Bg("Tải danh sách bản Android", () =>  // Chạy ở luồng nền
            {
                var l = new SdkInstaller(emu.SdkDir).ListImages(ImageTags, emu.Abi);  // Lấy danh sách image theo loại và ABI
                UI(() => { images = l; FillImages(); });  // Gán và vẽ lại bảng trên luồng UI
            });
        }

        // Vẽ lại bảng image, giữ dòng đang chọn
        void FillImages()
        {
            var sel = SelImage();  // Nhớ dòng đang chọn
            imgList.BeginUpdate();  // Tạm dừng vẽ cho nhanh
            imgList.Items.Clear();  // Xoá các dòng cũ
            // Sắp API mới nhất trước, bản Play Store đứng trước Google APIs
            foreach (var i in images.OrderByDescending(x => x.Api).ThenBy(x => x.Tag.Contains("playstore") ? 0 : 1))
            {
                bool cur = i.Api == emu.Api && i.Tag == emu.Tag;  // Bản đang dùng
                string avd = emu.WipePendingFor(i.Api, i.Tag) ? "Đã xoá trắng" : emu.AvdExistsFor(i.Api, i.Tag) ? "Có dữ liệu" : "";  // Trạng thái dữ liệu máy ảo
                // Một dòng: phiên bản, API, loại, dung lượng, trạng thái image, máy ảo
                var it = new ListViewItem(new[]
                {
                    i.Version, i.Api.ToString(), i.Kind, i.SizeMB > 0 ? i.SizeMB + " MB" : "",  // Phiên bản, API, loại, dung lượng
                    i.Installed ? (cur ? "✔ Đã cài · đang dùng" : "Đã cài") : (cur ? "Chưa cài · đang chọn" : "Chưa cài"), avd  // Trạng thái cài đặt, trạng thái máy ảo
                }) { Tag = i };  // Tag lưu ImageInfo để lấy lại khi chọn
                if (cur) it.Font = new Font(imgList.Font, FontStyle.Bold);  // Bản đang dùng in đậm
                if (i.Installed) it.ForeColor = CGreen;  // Đã cài thì chữ xanh
                imgList.Items.Add(it);  // Thêm dòng vào bảng
                if (sel != null && sel.Api == i.Api && sel.Tag == i.Tag) it.Selected = true;  // Chọn lại dòng đã chọn trước đó
            }
            imgList.EndUpdate();  // Vẽ lại bảng
        }

        // Lấy image đang chọn trong bảng (null nếu chưa chọn)
        SdkInstaller.ImageInfo SelImage()
        {
            return imgList.SelectedItems.Count == 0 ? null : (SdkInstaller.ImageInfo)imgList.SelectedItems[0].Tag;  // Không chọn thì null, có thì lấy Tag
        }

        // Bản này là bản đang dùng và giả lập đang chạy?
        bool IsCurrentAndRunning(SdkInstaller.ImageInfo i)
        {
            return i.Api == emu.Api && i.Tag == emu.Tag && emus.Any(x => x.Running || x.Ready);  // Cùng API, cùng loại và có máy đang chạy
        }

        // Cài bản đang chọn; useAfter = dùng luôn sau khi cài
        void InstallSelectedImage(bool useAfter)
        {
            var i = SelImage();  // Lấy bản đang chọn
            if (i == null) { Log.I("Chọn 1 bản trong danh sách trước."); return; }  // Chưa chọn thì báo
            if (i.Installed) { Log.I(i.Version + " (" + i.Kind + ") đã cài rồi."); if (useAfter) UseImage(i); return; }  // Đã cài rồi thì báo, nếu cần thì dùng luôn
            // Cài ở nền
            Bg("Cài " + i.Version + " " + i.Kind, () =>
            {
                var inst = new SdkInstaller(emu.SdkDir);  // Trình cài SDK
                if (!inst.ToolsInstalled) inst.InstallTools();  // Thiếu công cụ thì tải trước
                inst.InstallImage(i);  // Tải image
                i.Installed = true;  // Đánh dấu đã cài
                if (useAfter) UI(() => UseImage(i));  // Cần dùng luôn thì chọn bản này trên luồng UI
            });
        }

        // Dùng bản đang chọn (hỏi tải nếu chưa cài)
        void UseSelectedImage()
        {
            var i = SelImage();  // Lấy bản đang chọn
            if (i == null) return;  // Chưa chọn thì thôi
            // Chưa cài: hỏi có tải và dùng luôn không
            if (!i.Installed)
            {
                // Hộp thoại Yes/No
                if (MessageBox.Show(this, i.Version + " (" + i.Kind + ", " + i.SizeMB + " MB) chưa cài. Tải và dùng luôn?", "Cài bản Android", MessageBoxButtons.YesNo) == DialogResult.Yes)
                    InstallSelectedImage(true);  // Đồng ý -> cài rồi dùng
                return;  // Kết thúc
            }
            UseImage(i);  // Đã cài thì dùng ngay
        }

        // Lưu bản được chọn vào cấu hình và làm mới giao diện
        void UseImage(SdkInstaller.ImageInfo i)
        {
            S.Set("Api", i.Api);  // Lưu API
            S.Set("ImageTag", i.Tag);  // Lưu loại image
            S.Save();  // Ghi file cấu hình
            RefreshAll();  // Làm mới giao diện
            // Báo đã chọn và hướng dẫn cách chuyển bản
            Log.I("Đã chọn " + i.Version + " (" + i.Kind + "), máy ảo " + emu.AvdName + ". " +
                  (emu.Running ? "Bấm ■ Dừng rồi ▶ Chạy để chuyển." : "Bấm ▶ Chạy ở Tổng quan."));  // Đang chạy thì phải dừng rồi chạy lại
        }

        // Xoá file image (giữ dữ liệu máy ảo)
        void DeleteSelectedImage()
        {
            var i = SelImage();  // Lấy bản đang chọn
            if (i == null || !i.Installed) return;  // Chưa chọn hoặc chưa cài thì thôi
            if (IsCurrentAndRunning(i)) { MessageBox.Show(this, "Bản này đang chạy, dừng giả lập trước."); return; }  // Đang chạy thì không cho xoá
            // Hỏi xác nhận, không đồng ý thì thôi
            if (MessageBox.Show(this, "Xoá image " + i.Version + " (" + i.Kind + ")?\r\nDữ liệu máy ảo vẫn giữ, muốn dùng lại phải tải lại image.", "Xoá image", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            Bg("Xoá image", () => { new SdkInstaller(emu.SdkDir).DeleteImage(i.Api, i.Tag, i.Abi); i.Installed = false; });  // Xoá image ở nền và đánh dấu chưa cài
        }

        // Xoá trắng dữ liệu máy ảo của bản đang chọn
        void WipeSelected()
        {
            var i = SelImage();  // Lấy bản đang chọn
            if (i == null || !emu.AvdExistsFor(i.Api, i.Tag)) { Log.I("Bản này chưa có máy ảo/dữ liệu để xoá."); return; }  // Chưa có máy ảo thì báo
            if (IsCurrentAndRunning(i)) { MessageBox.Show(this, "Máy ảo này đang chạy, bấm ■ Dừng trước."); return; }  // Đang chạy thì không cho xoá
            // Hỏi xác nhận (cảnh báo không khôi phục được)
            if (MessageBox.Show(this, "Xoá trắng toàn bộ app, tài khoản, dữ liệu trong " + i.Version + " (" + i.Kind + ")?\r\n\r\nBản Android và cấu hình vẫn giữ. Không khôi phục được.",
                    "Xoá trắng dữ liệu", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;  // Không đồng ý thì thôi
            Bg("Xoá trắng dữ liệu " + i.Version, () => emu.WipeAvd(i.Api, i.Tag));  // Xoá trắng ở nền
        }

        // Xoá hẳn máy ảo của bản đang chọn
        void DeleteSelectedAvd()
        {
            var i = SelImage();  // Lấy bản đang chọn
            if (i == null || !emu.AvdExistsFor(i.Api, i.Tag)) return;  // Chưa có máy ảo thì thôi
            if (IsCurrentAndRunning(i)) { MessageBox.Show(this, "Máy ảo này đang chạy, dừng giả lập trước."); return; }  // Đang chạy thì không cho xoá
            // Hỏi xác nhận, không đồng ý thì thôi
            if (MessageBox.Show(this, "XOÁ hẳn máy ảo " + i.Version + " (" + i.Kind + ") cùng toàn bộ dữ liệu?\r\nKhông khôi phục được.", "Xoá máy ảo", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            Bg("Xoá máy ảo", () => emu.DeleteAvd(i.Api, i.Tag));  // Xoá máy ảo ở nền
        }

        // =============== Cấu hình ===============

        // Dựng trang Cấu hình
        Control BuildConfig()
        {
            var grid = new TableLayoutPanel { ColumnCount = 4, AutoSize = true };  // Lưới 4 cột: nhãn, ô nhập, gợi ý, cột đệm
            // Hàm thêm 1 dòng cấu hình, trả về control để gán vào biến
            Func<string, string, Control, Control> row = (label, hint, c) =>
            {
                grid.Controls.Add(new Label { Text = label, AutoSize = true, Font = FBold, Margin = new Padding(0, 9, 10, 0) });  // Nhãn tên
                c.Margin = new Padding(0, 5, 10, 5);  // Lề ô nhập
                grid.Controls.Add(c);  // Ô nhập
                grid.Controls.Add(new Label { Text = hint, AutoSize = true, ForeColor = CMuted, Margin = new Padding(0, 9, 30, 0) });  // Gợi ý
                grid.Controls.Add(new Label { AutoSize = true });  // Ô trống cho cột đệm
                return c;  // Trả về ô nhập
            };
            // Số nhân CPU (tối đa = số luồng của máy)
            nCores = (NumericUpDown)row("Nhân CPU", "Máy có " + host.Threads + " luồng, nên để ≤ một nửa", Num(1, Math.Max(1, host.Threads), S.GetInt("Cores", 4), 1));
            // RAM máy ảo, bước 512 MB
            nRam = (NumericUpDown)row("RAM (MB)", "Máy có " + host.RamMB / 1024 + " GB", Num(1024, 16384, S.GetInt("RamMB", 4096), 512));
            // Chế độ GPU
            cGpu = (ComboBox)row("GPU", "host = nhanh nhất. Nhấp nháy/màn đen: thử swangle (vẽ bằng CPU, chậm hơn)", Combo(emu.GpuMode, EmulatorController.GpuModes));
            cGpu.DropDownStyle = ComboBoxStyle.DropDownList;  // Chỉ cho chọn trong danh sách, tránh gõ sai tên chế độ
            cGpu.SelectedItem = emu.GpuMode;  // Chọn lại giá trị hiện tại sau khi đổi kiểu ô
            // DNS cho Android: mặc định theo máy thật
            cDns = (ComboBox)row("DNS", "Theo máy = dùng DNS của Windows. Mạng công ty nên để Theo máy", Combo(DnsLabel(S.Get("Dns", "")), DnsAuto, "8.8.8.8,8.8.4.4", "1.1.1.1,1.0.0.1"));
            // Tham số thêm cho emulator
            tExtra = (TextBox)row("Tham số thêm", "Cho người dùng nâng cao", new TextBox { Width = 220, Text = S.Get("ExtraArgs", "") });

            var opts = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true };  // Khối các ô tick xếp dọc
            kQuick = Chk(opts, "Quick boot - lưu trạng thái khi tắt, mở lại nhanh", S.GetBool("QuickBoot", true));  // Quick boot
            kBootAnim = Chk(opts, "Hiện hoạt ảnh khởi động (để biết đang boot, không bị màn đen)", S.GetBool("BootAnim", true));  // Hiện hoạt ảnh boot
            kNoVulkan = Chk(opts, "Tắt Vulkan - ổn định hơn trên GPU Intel", S.GetBool("DisableVulkan", true));  // Tắt Vulkan
            kRestart = Chk(opts, "Tự khởi động lại khi giả lập crash", S.GetBool("AutoRestartCrash", false));  // Tự khởi động lại khi crash
            kPrio = Chk(opts, "Ưu tiên CPU cao cho giả lập", S.GetBool("HighPriority", true));  // Ưu tiên CPU cao
            kNoAudio = Chk(opts, "Tắt âm thanh - nhẹ hơn chút", S.GetBool("NoAudio", false));  // Tắt âm thanh
            kStats = Chk(opts, "Hiện tốc độ mạng / ping / FPS ở thanh bên (đọc qua adb mỗi 2 giây)", S.GetBool("ShowStats", true));  // Hiện số liệu
            kStats.CheckedChanged += (s, e) => { S.Set("ShowStats", kStats.Checked); S.Save(); RefreshRuntime(); };  // Áp dụng ngay, không cần bấm Lưu
            // Luôn trên cùng: áp dụng ngay
            var kTopApp = Chk(opts, "App Dsoft luôn nằm trên các cửa sổ khác", S.GetBool("TopApp", false));
            kTopApp.CheckedChanged += (s, e) => { S.Set("TopApp", kTopApp.Checked); S.Save(); TopMost = kTopApp.Checked; };
            var kTopEmu = Chk(opts, "Cửa sổ giả lập luôn nằm trên các cửa sổ khác (mọi máy đang chạy)", S.GetBool("TopEmu", false));
            kTopEmu.CheckedChanged += (s, e) => { S.Set("TopEmu", kTopEmu.Checked); S.Save(); ApplyEmuTopmost(true); };
            // Lớp phủ tối (nút ◑ ở thanh bên): đen trắng + mức tối, áp dụng ngay
            var kGray = Chk(opts, "Lớp phủ tối: chuyển đen trắng", S.GetBool("FilterGray", true));
            kGray.CheckedChanged += (s, e) => { S.Set("FilterGray", kGray.Checked); S.Save(); ReapplyFilters(); };
            var dimRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            dimRow.Controls.Add(new Label { AutoSize = true, Text = "Lớp phủ tối: độ tối (%)", Margin = new Padding(3, 6, 6, 0) });
            var nDim = Num(0, 90, S.GetInt("FilterDim", 50), 10);
            nDim.ValueChanged += (s, e) => { S.Set("FilterDim", (int)nDim.Value); S.Save(); ReapplyFilters(); };
            dimRow.Controls.Add(nDim);
            opts.Controls.Add(dimRow);
            // GPU lỗi khi boot -> tự chuyển swangle (áp dụng ngay)
            var kGpuFb = Chk(opts, "GPU lỗi lúc khởi động (driver reset / RDP): tự bật lại bằng swangle (vẽ bằng CPU)", S.GetBool("GpuFallback", true));
            kGpuFb.CheckedChanged += (s, e) => { S.Set("GpuFallback", kGpuFb.Checked); S.Save(); };
            // Khởi động lại nhanh định kỳ (mặc định tắt: Android mất mạng lúc bật lại)
            var prRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            prRow.Controls.Add(new Label { AutoSize = true, Text = "Tự khởi động lại nhanh mỗi (giờ, 0 = tắt; Android mất mạng lúc bật lại)", Margin = new Padding(3, 6, 6, 0) });
            var nPr = Num(0, 168, S.GetInt("PeriodicRestartHours", 0), 1);
            nPr.ValueChanged += (s, e) => { S.Set("PeriodicRestartHours", (int)nPr.Value); S.Save(); };
            prRow.Controls.Add(nPr);
            opts.Controls.Add(prRow);
            // Tự dọn RAM định kỳ (không tắt game/giả lập)
            var acRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            acRow.Controls.Add(new Label { AutoSize = true, Text = "Tự dọn RAM mỗi (phút, 0 = tắt; không tắt game, phần Android cần ADB)", Margin = new Padding(3, 6, 6, 0) });
            var nAc = Num(0, 1440, S.GetInt("AutoCleanRamMin", 0), 5);
            nAc.ValueChanged += (s, e) => { S.Set("AutoCleanRamMin", (int)nAc.Value); S.Save(); };
            acRow.Controls.Add(nAc);
            opts.Controls.Add(acRow);
            // Kiểu điều khiển (map phím / auto click): áp dụng ngay, nối lại input
            var inRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            inRow.Controls.Add(new Label { AutoSize = true, Text = "Điều khiển (map phím / auto click) qua", Margin = new Padding(3, 6, 6, 0) });
            var cIn = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 330, Font = FBase };
            cIn.Items.AddRange(InputModeLabels);
            cIn.SelectedIndex = Math.Max(0, Array.IndexOf(InputModes, S.Get("InputMode", "auto")));
            cIn.SelectedIndexChanged += (s, e) => { S.Set("InputMode", InputModes[cIn.SelectedIndex]); S.Save(); ReconnectInput(); };
            inRow.Controls.Add(cIn);
            inRow.Controls.Add(new Label { AutoSize = true, Text = "  xoay (console)", Margin = new Padding(3, 6, 6, 0) });
            var cRot = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150, Font = FBase };
            cRot.Items.AddRange(new object[] { "0° (ngang như cấu hình)", "90° (game dọc)", "180°", "270° (dọc ngược)" });
            cRot.SelectedIndex = S.GetInt("ConsoleRotation", 0) & 3;
            cRot.SelectedIndexChanged += (s, e) => { S.Set("ConsoleRotation", cRot.SelectedIndex); S.Save(); ReconnectInput(); };
            inRow.Controls.Add(cRot);
            opts.Controls.Add(inRow);
            // Log theo ngày (logs\yyyy-MM-dd.txt): giữ N ngày + mở thư mục
            var logRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            logRow.Controls.Add(new Label { AutoSize = true, Text = "Nhật ký lưu theo ngày (logs\\yyyy-MM-dd.txt), giữ (ngày, 0 = không xoá)", Margin = new Padding(3, 6, 6, 0) });
            var nLog = Num(0, 365, S.GetInt("LogKeepDays", 14), 1);
            nLog.ValueChanged += (s, e) => { S.Set("LogKeepDays", (int)nLog.Value); S.Save(); Log.KeepDays = (int)nLog.Value; };
            logRow.Controls.Add(nLog);
            Btn(logRow, "Mở thư mục log", (s, e) => { try { Process.Start("explorer.exe", "\"" + Log.Dir + "\""); } catch (Exception ex) { Log.I("Không mở được: " + ex.Message); } });
            Btn(logRow, "Dọn log cũ ngay", (s, e) => Log.I("Đã xoá " + Log.Cleanup() + " file log cũ hơn " + Log.KeepDays + " ngày."));
            opts.Controls.Add(logRow);

            var bar = Row();  // Thanh nút trên cùng
            // Nút Lưu cấu hình
            Btn(bar, "Lưu cấu hình", (s, e) => { SaveUi(); Log.I("Đã lưu cấu hình. Áp dụng ở lần ▶ Chạy tới."); RefreshAll(); }, CBlue);
            // Nút Đề xuất theo máy: điền lại giá trị đề xuất (chưa lưu)
            Btn(bar, "Đề xuất theo máy", (s, e) =>
            {
                host.ApplyRecommended(S);  // Ghi giá trị đề xuất vào S
                nCores.Value = S.GetInt("Cores", 4); nRam.Value = S.GetInt("RamMB", 4096);  // Cập nhật ô nhân CPU và RAM
                nW.Value = S.GetInt("Width", 1280); nH.Value = S.GetInt("Height", 720); nDpi.Value = S.GetInt("Dpi", 240);  // Cập nhật ô rộng, cao, DPI
                cGpu.Text = emu.GpuMode;  // Cập nhật ô GPU
                Log.I("Đã điền cấu hình đề xuất, bấm Lưu để áp dụng.");  // Nhắc bấm Lưu
            });
            // Ghi chú thời điểm áp dụng
            bar.Controls.Add(new Label { AutoSize = true, ForeColor = CMuted, Margin = new Padding(6, 13, 0, 0), Text = "Thay đổi có hiệu lực khi giả lập khởi động lần tới." });

            var store = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };  // Khối nơi lưu xếp dọc
            store.Controls.Add(lStore);  // Nhãn nơi lưu và dung lượng
            var sbar = Row();  // Hàng nút
            Btn(sbar, "Đổi thư mục lưu...", (s, e) => ChangeStorage(), CBlue);  // Nút đổi thư mục lưu
            // Nút mở thư mục cha của SDK trong Explorer
            Btn(sbar, "Mở thư mục", (s, e) => Process.Start("explorer.exe", "\"" + Path.GetDirectoryName(emu.SdkDir) + "\""));
            Btn(sbar, "Tính lại dung lượng", (s, e) => RefreshStorage());  // Nút tính lại dung lượng
            store.Controls.Add(sbar);  // Thêm hàng nút

            // Ghép các thẻ thành trang cuộn
            return Stack(Card(null, bar), Card("Nơi lưu dữ liệu (image + máy ảo)", store), Card("Phần cứng máy ảo", grid),
                         Card("Hiển thị (độ phân giải)", BuildDisplay()), Card("Tuỳ chọn", opts),
                         Card("Discord và giám sát (không cần ADB)", BuildDiscord()), Card("Treo máy khi khoá / tắt màn hình", BuildIdle()),
                         Card("Sao lưu / khôi phục cấu hình", BuildBackup()));
        }

        // Giữ PC không ngủ khi có giả lập chạy (gọi mỗi nhịp timer; chỉ gọi Windows khi đổi)
        void KeepAwake()
        {
            bool run = emus.Any(x => x.Running);
            Power.Keep(run && S.GetBool("KeepAwake", true), run && S.GetBool("KeepDisplay", false));
            IdleCpu(run);
        }

        // Giới hạn CPU giả lập khi treo: không chạm chuột/phím đủ N phút (kể cả khoá máy / RDP ngắt). Chạm lại -> gỡ ngay.
        DateTime nextCap = DateTime.MinValue;
        bool capOn;
        void IdleCpu(bool run)
        {
            if (DateTime.Now < nextCap) return;
            nextCap = DateTime.Now.AddSeconds(3);
            int pct = S.GetInt("IdleCpuPct", 50), min = S.GetInt("IdleCpuMin", 10);
            double idle = SysLog.IdleSeconds;
            bool want = run && pct > 0 && pct < 100 && idle >= min * 60.0
                        && !emus.Any(e => e.Running && !e.IsBooted);  // Đang boot -> để chạy hết sức
            int n;
            try { n = CpuCap.Update(want ? pct : 0, S.GetInt("Cores", 4)); } catch (Exception ex) { Log.I("Giới hạn CPU lỗi: " + ex.Message); return; }
            bool on = want && n > 0;
            if (on == capOn) return;
            capOn = on;
            Log.D(on ? "⏬ Treo máy: giới hạn CPU giả lập còn " + pct + "% (không chạm chuột/phím " + min + " phút)."
                     : "⏫ Bỏ giới hạn CPU giả lập" + (run ? " (có thao tác / đổi cài đặt)." : "."));
        }

        // Thẻ treo máy: giữ thức, báo sự kiện nguồn/RDP, kiểm tra + sửa cấu hình nguồn/card mạng, ngắt RDP giữ phiên
        Control BuildIdle()
        {
            var box = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
            var kAwake = Chk(box, "Giữ PC không ngủ khi có giả lập chạy (vẫn khoá máy Win+L / tắt màn hình bình thường)", S.GetBool("KeepAwake", true));
            kAwake.CheckedChanged += (s, e) => { S.Set("KeepAwake", kAwake.Checked); S.Save(); KeepAwake(); };
            var kDisp = Chk(box, "Giữ màn hình luôn sáng khi có giả lập chạy (máy Modern Standby / hay lỗi GPU khi màn hình tắt)", S.GetBool("KeepDisplay", false));
            kDisp.CheckedChanged += (s, e) => { S.Set("KeepDisplay", kDisp.Checked); S.Save(); KeepAwake(); };
            var kPw = Chk(box, "Báo Discord khi PC sắp ngủ / thức dậy, phiên RDP bị ngắt, Windows sắp tắt (cảnh báo mất mạng kèm sự kiện 10 phút trước)", S.GetBool("PowerAlerts", true));
            kPw.CheckedChanged += (s, e) => { S.Set("PowerAlerts", kPw.Checked); S.Save(); };
            var bar = Row();
            Button bChk = null;
            bChk = Btn(bar, "Kiểm tra nguồn && mạng", (s, e) => CheckPower(bChk), CBlue);
            Btn(bar, "Ngắt RDP giữ phiên (Admin)", (s, e) => RdpKeep());
            var cap = Row();
            cap.Controls.Add(new Label { AutoSize = true, Text = "Giới hạn CPU giả lập khi treo còn (% sức nhân ảo, 0 = tắt)", Margin = new Padding(0, 7, 6, 0) });
            var nPct = Num(0, 95, S.GetInt("IdleCpuPct", 50), 5);
            cap.Controls.Add(nPct);
            cap.Controls.Add(new Label { AutoSize = true, Text = "sau khi không chạm chuột/phím (phút)", Margin = new Padding(12, 7, 6, 0) });
            var nMin = Num(1, 720, S.GetInt("IdleCpuMin", 10), 5);
            cap.Controls.Add(nMin);
            nPct.ValueChanged += (s, e) => { S.Set("IdleCpuPct", (int)nPct.Value); S.Save(); nextCap = DateTime.MinValue; };
            nMin.ValueChanged += (s, e) => { S.Set("IdleCpuMin", (int)nMin.Value); S.Save(); nextCap = DateTime.MinValue; };
            box.Controls.Add(cap);
            box.Controls.Add(bar);
            box.Controls.Add(new Label
            {
                AutoSize = true, ForeColor = CMuted, Margin = new Padding(0, 6, 0, 0),
                Text = "Giới hạn CPU: áp/gỡ ngay không cần khởi động lại; chạm chuột/phím là gỡ. Không phải khoá FPS chính xác - game nặng có thể giật / lag hơn khi treo.\r\n" +
                       "Khoá máy: dùng Win+L (KHÔNG bấm nút nguồn / gập laptop). Tắt màn hình: tắt nút trên màn hình hoặc để Windows tự tắt.\r\n" +
                       "RDP: đừng đóng cửa sổ RDP - bấm \"Ngắt RDP giữ phiên\" để phiên chuyển về màn hình thật, giả lập giữ GPU (màn hình thật sẽ hiện desktop, nên khoá máy tại chỗ nếu cần).\r\n" +
                       "\"Kiểm tra\" xem: ngủ / ngủ đông / gập máy / Modern Standby / tiết kiệm điện card mạng + Wi-Fi - thứ hay làm rớt mạng khi treo qua đêm."
            });
            return box;
        }

        // Kiểm tra cấu hình nguồn + card mạng (nền), in kết quả, hỏi sửa bằng Admin
        void CheckPower(Button b)
        {
            b.Enabled = false;
            Task.Run(() =>
            {
                var ok = new List<string>(); var issues = new List<Power.Issue>();
                try { Power.Check(ok, issues); } catch (Exception ex) { Log.I("Kiểm tra nguồn lỗi: " + ex.Message); }
                UI(() =>
                {
                    b.Enabled = true;
                    Log.I("=== Kiểm tra treo máy: " + ok.Count + " mục ổn, " + issues.Count + " cần chú ý ===");
                    foreach (var o in ok) Log.I("  ✔ " + o);
                    foreach (var i in issues) Log.I("  ⚠ " + i.Text + (i.Fix != null ? " [sửa được]" : ""));
                    var fix = issues.Where(i => i.Fix != null).ToList();
                    if (fix.Count == 0)
                    {
                        MessageBox.Show(this, issues.Count == 0 ? "Mọi mục đều ổn cho treo máy qua đêm." : "Có " + issues.Count + " mục cần chú ý (xem nhật ký), không tự sửa được - làm theo hướng dẫn trong nhật ký.", "Kiểm tra treo máy");
                        return;
                    }
                    if (MessageBox.Show(this, "Sửa " + fix.Count + " mục bằng quyền Admin (chỉ đổi khi CẮM SẠC, chạy pin giữ nguyên)?\r\n\r\n" +
                            string.Join("\r\n", fix.Select(i => "• " + i.Text)), "Sửa cấu hình treo máy", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                    Task.Run(() =>
                    {
                        string err = Power.FixAdmin(fix.Select(i => i.Fix));
                        Log.I(err == null ? "✔ Đã sửa cấu hình nguồn / card mạng. Bấm Kiểm tra lần nữa để xác nhận." : "✖ Sửa lỗi: " + err);
                    });
                });
            });
        }

        // Ngắt RDP mà giữ phiên chạy (tscon -> console)
        void RdpKeep()
        {
            if (!SystemInformation.TerminalServerSession) { MessageBox.Show(this, "Đang ngồi tại máy, không phải phiên RDP - không cần.", "Ngắt RDP giữ phiên"); return; }
            if (MessageBox.Show(this, "Chuyển phiên này về màn hình thật của PC rồi ngắt RDP?\r\n\r\n" +
                    "• Giả lập + macro tiếp tục chạy, giữ GPU (khác với đóng cửa sổ RDP).\r\n" +
                    "• Màn hình thật của PC sẽ hiện desktop KHÔNG khoá - khoá tại chỗ (Win+L) nếu có người khác dùng.\r\n" +
                    "• Độ phân giải có thể đổi theo màn hình thật; cửa sổ giả lập có thể bị dời chỗ.\r\n" +
                    "• Cần quyền Admin. Muốn vào lại thì cứ kết nối RDP như bình thường.", "Ngắt RDP giữ phiên",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Log.I("Ngắt RDP giữ phiên: chuyển phiên " + Process.GetCurrentProcess().SessionId + " về màn hình thật...");
            SysLog.TsconAt = DateTime.Now;  // Giám sát biết lần ngắt RDP sắp tới là do nút này (không báo "đóng cửa sổ RDP")
            Task.Run(() => { string err = Power.RdpToConsole(); if (err != null) Log.I("✖ Ngắt RDP giữ phiên lỗi: " + err); });
        }

        // Thẻ sao lưu/khôi phục: settings.ini + keymaps + macros trong 1 file zip
        Control BuildBackup()
        {
            var box = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
            var bar = Row();
            Btn(bar, "⬇ Sao lưu ra file zip...", (s, e) => BackupConfig(), CBlue);
            Btn(bar, "⬆ Khôi phục từ file zip...", (s, e) => RestoreConfig());
            Btn(bar, "Mở thư mục bản tự lưu", (s, e) => { var d = Path.Combine(baseDir, "backups"); Directory.CreateDirectory(d); Process.Start("explorer.exe", "\"" + d + "\""); });
            box.Controls.Add(bar);
            box.Controls.Add(new Label
            {
                AutoSize = true, ForeColor = CMuted, Margin = new Padding(0, 6, 0, 0),
                Text = "Gồm settings.ini (cấu hình, Discord, giám sát) + toàn bộ keymaps và macros. Dùng để chuyển sang máy khác.\r\n" +
                       "Khôi phục: tự lưu bản hiện tại vào thư mục backups trước; mặc định giữ nguyên thư mục SDK / máy ảo / cổng của máy này."
            });
            return box;
        }

        void BackupConfig()
        {
            try
            {
                bool hook = S.Get("DiscordWebhook", "").Trim().Length > 0 &&
                    MessageBox.Show(this, "Kèm Discord webhook trong file sao lưu?\r\n\r\nAi có file này sẽ gửi được tin vào kênh Discord của bạn.", "Sao lưu",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
                using (var dlg = new SaveFileDialog { Filter = "File zip|*.zip", FileName = "DsoftEmu-cauhinh-" + DateTime.Now.ToString("yyyyMMdd-HHmm") + ".zip" })
                {
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    int n = ConfigBackup.Create(dlg.FileName, baseDir, S, hook);
                    Log.I("✔ Đã sao lưu " + n + " file" + (hook ? " (kèm webhook)" : " (không kèm webhook)") + ": " + dlg.FileName);
                }
            }
            catch (Exception ex) { Log.I("✖ Sao lưu lỗi: " + ex.Message); }
        }

        void RestoreConfig()
        {
            try
            {
                string zip;
                using (var dlg = new OpenFileDialog { Filter = "File zip|*.zip" })
                {
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    zip = dlg.FileName;
                }
                var keep = MessageBox.Show(this, "Khôi phục cấu hình từ:\r\n" + zip + "\r\n\r\nKeymap/macro trùng tên sẽ bị ghi đè (bản hiện tại được tự lưu vào thư mục backups).\r\n\r\n" +
                    "Giữ nguyên thư mục SDK / máy ảo / cổng / bản Android của máy NÀY?\r\n  Có = nên chọn khi chuyển sang máy khác\r\n  Không = lấy y nguyên từ file", "Khôi phục",
                    MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (keep == DialogResult.Cancel) return;
                // Tự sao lưu bản hiện tại (kèm webhook, chỉ nằm trên máy này)
                string bdir = Path.Combine(baseDir, "backups"); Directory.CreateDirectory(bdir);
                string auto = Path.Combine(bdir, "truoc-khoi-phuc-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".zip");
                ConfigBackup.Create(auto, baseDir, S, true);
                string r = ConfigBackup.Restore(zip, baseDir, S, keep == DialogResult.Yes);
                Log.I("✔ Đã khôi phục: " + r + ". Bản cũ: " + auto);
                if (File.Exists(KeymapPath)) { keyEdit.Text = Crlf(File.ReadAllText(KeymapPath)); ApplyKeymap(false); }
                RefreshMacroList();
                if (MessageBox.Show(this, "Đã khôi phục: " + r + ".\r\n\r\nMở lại app ngay để mọi ô cấu hình hiện đúng giá trị mới?\r\n" +
                        "(Nếu để sau: đừng bấm \"Lưu cấu hình\" trước khi mở lại, kẻo ghi đè bằng giá trị cũ đang hiện trên màn hình.)",
                        "Khôi phục", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    Application.Restart();
            }
            catch (Exception ex) { Log.I("✖ Khôi phục lỗi: " + ex.Message); }
        }

        // Thẻ hồ sơ hiển thị: 3 bộ giá trị (Mặc định / Treo máy / Tuỳ chỉnh) + chọn hồ sơ cho máy đang chọn
        Control BuildDisplay()
        {
            var g = new TableLayoutPanel { ColumnCount = 5, AutoSize = true };  // nhãn | rộng | cao | dpi | gợi ý
            Func<string, Label> head = t => new Label { Text = t, AutoSize = true, ForeColor = CMuted, Margin = new Padding(0, 2, 10, 0) };
            g.Controls.Add(head("")); g.Controls.Add(head("Rộng")); g.Controls.Add(head("Cao")); g.Controls.Add(head("DPI")); g.Controls.Add(head(""));
            Action<string, NumericUpDown, NumericUpDown, NumericUpDown, string> line = (label, w, h, d, hint) =>
            {
                g.Controls.Add(new Label { Text = label, AutoSize = true, Font = FBold, Margin = new Padding(0, 9, 10, 0) });
                foreach (var c in new[] { w, h, d }) { c.Width = 80; c.Margin = new Padding(0, 5, 10, 5); g.Controls.Add(c); }
                g.Controls.Add(new Label { Text = hint, AutoSize = true, ForeColor = CMuted, Margin = new Padding(0, 9, 0, 0) });
            };
            int aw, ah, ad, cw, ch, cd;
            emu.ScreenOf("afk", out aw, out ah, out ad);
            emu.ScreenOf("custom", out cw, out ch, out cd);
            nW = Num(320, 3840, S.GetInt("Width", 1280), 8); nH = Num(320, 3840, S.GetInt("Height", 720), 8); nDpi = Num(80, 640, S.GetInt("Dpi", 240), 20);
            nAW = Num(320, 3840, aw, 8); nAH = Num(320, 3840, ah, 8); nADpi = Num(80, 640, ad, 20);
            nCW = Num(320, 3840, cw, 8); nCH = Num(320, 3840, ch, 8); nCDpi = Num(80, 640, cd, 20);
            line("Mặc định", nW, nH, nDpi, "Khi chơi. Rộng > Cao = màn ngang");
            line("Treo máy", nAW, nAH, nADpi, "Nhẹ máy khi treo. Giữ cùng tỉ lệ (vd 16:9) để map phím / auto click vẫn đúng chỗ");
            line("Tuỳ chỉnh", nCW, nCH, nCDpi, "Nhập tuỳ ý");

            var bar = Row();
            lDispFor = new Label { Text = "Máy ảo dùng:", AutoSize = true, Font = FBold, Margin = new Padding(0, 13, 8, 0) };
            bar.Controls.Add(lDispFor);
            cDisp = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140, Font = FBase, Margin = new Padding(0, 9, 10, 0) };
            cDisp.Items.AddRange(EmulatorController.DisplayModes.Select(EmulatorController.DisplayName).ToArray());
            cDisp.SelectedIndex = Array.IndexOf(EmulatorController.DisplayModes, emu.Display);
            dispOf = emu; dispSeen = emu.Display;
            bar.Controls.Add(cDisp);
            Btn(bar, "Áp dụng", (s, e) => ApplyDisplay(EmulatorController.DisplayModes[Math.Max(0, cDisp.SelectedIndex)]), CBlue);
            bar.Controls.Add(new Label { AutoSize = true, ForeColor = CMuted, Margin = new Padding(6, 13, 0, 0), Text = "Máy đang chạy sẽ phải khởi động NGUỘI (game bị đóng) để đổi độ phân giải." });

            var box = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
            box.Controls.Add(g); box.Controls.Add(bar);
            return box;
        }

        // Đổi hồ sơ hiển thị của máy đang chọn (lưu cả giá trị trên trang Cấu hình); đang chạy thì hỏi khởi động lại
        void ApplyDisplay(string mode)
        {
            var e = emu;
            if (e.Busy || e.UiOp != 0) return;
            SaveUi();  // Lấy luôn giá trị rộng/cao/DPI đang nhập
            bool changed = e.Display != mode;
            e.Display = mode;
            int w, h, d; e.ScreenOf(mode, out w, out h, out d);
            Log.I((emus.Count > 1 ? e.Label + ": " : "") + "Hiển thị " + EmulatorController.DisplayName(mode) + " " + w + "x" + h + " DPI " + d + ".");
            RefreshAll();
            if (!e.Running) { Log.I("Áp dụng ở lần ▶ Chạy tới."); return; }
            // Đã thử: đổi độ phân giải thì emulator không nạp được trạng thái Quick Boot ("cannot load snapshot") -> boot nguội
            if (MessageBox.Show(this, "Khởi động lại " + e.Label + " ngay để áp dụng " + w + "x" + h + " DPI " + d + "?\r\n\r\n" +
                    "Đổi độ phân giải thì Quick Boot KHÔNG giữ được trạng thái: Android sẽ khởi động nguội (~1-2 phút), game đang mở sẽ bị đóng." +
                    (changed ? "" : "\r\n\r\n(Hồ sơ không đổi - chỉ cần khi bạn vừa sửa giá trị.)"),
                    "Đổi hiển thị", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) { Log.I("Áp dụng ở lần khởi động lại tới."); return; }
            RestartEmu(false);
        }

        // Thẻ cấu hình Discord webhook + giám sát; bấm "Lưu & áp dụng" là có hiệu lực ngay
        Control BuildDiscord()
        {
            var g = new TableLayoutPanel { ColumnCount = 3, AutoSize = true };  // nhãn | ô nhập | gợi ý
            Func<string, string, Control, Control> row = (label, hint, c) =>
            {
                g.Controls.Add(new Label { Text = label, AutoSize = true, Font = FBold, Margin = new Padding(0, 9, 10, 0) });
                c.Margin = new Padding(0, 5, 10, 5);
                g.Controls.Add(c);
                g.Controls.Add(new Label { Text = hint, AutoSize = true, ForeColor = CMuted, Margin = new Padding(0, 9, 0, 0) });
                return c;
            };
            tHook = (TextBox)row("Webhook URL", "Kênh → Tích hợp → Webhook", new TextBox { Width = 380, Text = S.Get("DiscordWebhook", "") });
            tHookName = (TextBox)row("Tên máy", "Hiện đầu mỗi tin", new TextBox { Width = 220, Text = S.Get("DiscordName", Environment.MachineName) });
            nWatchSec = (NumericUpDown)row("Kiểm tra mỗi (giây)", "Nhẹ: 1 ping + 1 lệnh console", Num(10, 600, S.GetInt("WatchSec", 30), 5));
            nShotMin = (NumericUpDown)row("Chụp ảnh mỗi (phút)", "0 = tắt", Num(0, 1440, S.GetInt("ShotMin", 30), 5));
            nScanSec = (NumericUpDown)row("Quét gửi mỗi (giây)", "Ảnh chờ trong RAM, luồng nền gửi theo chu kỳ này", Num(2, 300, S.GetInt("SendScanSec", 10), 1));
            tRetry = (TextBox)row("Thử lại sau (phút)", "Lỗi thì thử lại lần lượt, hết thì bỏ tin", new TextBox { Width = 120, Text = S.Get("RetryMins", "1,3,5") });
            tDaily = (TextBox)row("Tóm tắt hằng ngày lúc", "HH:mm, để trống = tắt. Giờ chạy, số lần crash / treo / đứng hình / mất mạng, macro", new TextBox { Width = 80, Text = S.Get("DailyAt", "22:00") });
            nFreeze = (NumericUpDown)row("Báo đứng hình sau (phút)", "So ảnh chụp mỗi ≥ 60 giây, màn hình không đổi đủ lâu thì báo kèm ảnh. 0 = tắt", Num(0, 720, S.GetInt("FreezeMin", 10), 5));

            var opts = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true };
            kAlerts = Chk(opts, "Gửi cảnh báo khi có bất thường (mất mạng, treo, crash, RAM/ổ đĩa sắp hết) và khi hồi phục", S.GetBool("WatchAlerts", true));
            kAlertShot = Chk(opts, "Kèm ảnh màn hình trong cảnh báo", S.GetBool("WatchAlertShot", true));
            kShotStats = Chk(opts, "Ảnh định kỳ kèm 1 dòng tài nguyên (CPU, RAM, giả lập dùng bao nhiêu, ổ trống, thời gian chạy, macro)", S.GetBool("ShotStats", true));

            var bar = Row();
            Btn(bar, "Lưu và áp dụng", (s, e) =>
            {
                if (!SaveDiscordUi()) return;
                Log.I(watch.Enabled ? "Đã lưu Discord. Giám sát đang bật." : "Đã lưu. Chưa khai webhook nên giám sát/Discord đang tắt.");
            }, CBlue);
            Btn(bar, "Gửi tóm tắt ngay", (s, e) =>
            {
                if (!SaveDiscordUi()) return;
                if (!watch.Enabled) { Log.I("Chưa khai webhook."); return; }
                Task.Run(() => { watch.SendSummaryNow(); Log.I("Đã đưa tin tóm tắt vào hàng đợi gửi Discord."); });
            });
            Button bTest = null;
            bTest = Btn(bar, "Gửi thử", (s, e) =>
            {
                if (!SaveDiscordUi()) return;
                bTest.Enabled = false;
                Task.Run(() =>
                {
                    string err = watch.SendTest();
                    Log.I(err == null ? "✔ Đã gửi thử lên Discord." : "✖ Gửi Discord lỗi: " + err);
                    UI(() => bTest.Enabled = true);
                });
            });

            var box = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
            box.Controls.Add(g);
            box.Controls.Add(opts);
            box.Controls.Add(bar);
            box.Controls.Add(new Label
            {
                AutoSize = true, ForeColor = CMuted, Margin = new Padding(0, 6, 0, 0),
                Text = "Chỉ gửi khi trạng thái đổi (mất → có lại), không spam. PC mất mạng thì tin được giữ lại và gửi bù.\r\n" +
                       "Mạng TRONG Android chỉ kiểm tra được khi ADB bật; ADB tắt thì chỉ biết mạng PC và emulator còn sống.\r\n" +
                       "Webhook lưu trong settings.ini (không lên git). Ai có URL đều gửi được vào kênh - đừng chia sẻ."
            });
            return box;
        }

        // Lưu thẻ Discord; trả false nếu URL sai
        bool SaveDiscordUi()
        {
            string url = tHook.Text.Trim();
            if (url.Length > 0 && !Discord.ValidUrl(url))
            {
                MessageBox.Show(this, "Webhook không hợp lệ.\r\nCần dạng: https://discord.com/api/webhooks/<id>/<token>", "Discord", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            S.Set("DiscordWebhook", url);
            S.Set("DiscordName", tHookName.Text.Trim());
            S.Set("WatchSec", (int)nWatchSec.Value);
            S.Set("ShotMin", (int)nShotMin.Value);
            S.Set("SendScanSec", (int)nScanSec.Value);
            // Lịch thử lại: chỉ giữ số phút hợp lệ, vd "1, 3,5" -> "1,3,5"
            var mins = tRetry.Text.Split(',', ';', ' ').Select(x => { int v; return int.TryParse(x.Trim(), out v) && v > 0 ? Math.Min(v, 1440) : 0; }).Where(v => v > 0).ToArray();
            S.Set("RetryMins", string.Join(",", mins));
            tRetry.Text = string.Join(",", mins);
            S.Set("WatchAlerts", kAlerts.Checked);
            S.Set("WatchAlertShot", kAlertShot.Checked);
            S.Set("ShotStats", kShotStats.Checked);
            S.Set("FreezeMin", (int)nFreeze.Value);
            TimeSpan dt;
            string da = tDaily.Text.Trim();
            if (da.Length > 0 && !(TimeSpan.TryParse(da, out dt) && dt < TimeSpan.FromDays(1)))
            {
                MessageBox.Show(this, "Giờ tóm tắt không hợp lệ, cần dạng HH:mm (vd 22:00) hoặc để trống.", "Discord", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            S.Set("DailyAt", da);
            S.Save();
            return true;
        }

        volatile bool shooting;  // Đang chụp/gửi (tránh bấm liên tục)

        // Nút thanh bên: chụp và gửi Discord ngay
        void ShotToDiscord()
        {
            if (!watch.Enabled) { MessageBox.Show(this, "Chưa khai webhook Discord. Vào Cấu hình → Discord và giám sát.", "Discord"); ShowPage("config"); return; }
            shooting = true;
            Task.Run(() =>
            {
                try { if (watch.SendShot("Ảnh chụp thủ công", true)) Log.I("Đã chụp, đưa vào hàng đợi gửi Discord."); }
                finally { shooting = false; }
            });
        }

        // Nhãn hiển thị nơi lưu và dung lượng
        readonly Label lStore = new Label { AutoSize = true, ForeColor = CText, Margin = new Padding(0, 0, 0, 8), Text = "Đang tính dung lượng..." };

        // Tính dung lượng thư mục ở nền (có thể chậm)
        void RefreshStorage()
        {
            string sdk = emu.SdkDir, avd = emu.AvdHome;  // Chép đường dẫn ra biến cục bộ trước khi sang luồng nền
            Task.Run(() =>  // Chạy nền
            {
                string t;  // Chuỗi kết quả
                try  // Bọc lỗi đọc ổ/thư mục
                {
                    var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(sdk)));  // Ổ chứa thư mục SDK
                    // Ghép chuỗi: dung lượng image, máy ảo, ổ trống
                    t = "Image + emulator:  " + sdk + "   (" + (FileUtil.DirSize(sdk) / 1073741824.0).ToString("0.0") + " GB)\r\n" +
                        "Máy ảo (dữ liệu):  " + avd + "   (" + (FileUtil.DirSize(avd) / 1073741824.0).ToString("0.0") + " GB)\r\n" +  // Dòng máy ảo
                        "Ổ " + drive.Name + " còn trống " + (drive.AvailableFreeSpace / 1073741824.0).ToString("0.0") + " GB.  " +  // Dòng ổ trống
                        "Mỗi bản Android cần ~2-3 GB image + 2-8 GB dữ liệu máy ảo.";  // Dòng gợi ý dung lượng cần
                }
                catch (Exception ex) { t = "Không đọc được: " + ex.Message; }  // Lỗi thì hiện thông báo lỗi
                UI(() => lStore.Text = t);  // Hiện kết quả trên luồng UI
            });
        }

        // Đổi thư mục lưu image + máy ảo, có thể chuyển dữ liệu cũ sang
        void ChangeStorage()
        {
            if (emus.Any(x => x.Running || x.Ready)) { MessageBox.Show(this, "Dừng tất cả máy trước khi đổi nơi lưu."); return; }  // Đang chạy thì không cho đổi
            string dir;  // Thư mục mới
            // Hộp thoại chọn thư mục
            using (var d = new FolderBrowserDialog { Description = "Chọn thư mục lưu image + máy ảo (nên chọn ổ còn nhiều chỗ, ví dụ D:\\DsoftData)", ShowNewFolderButton = true })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;  // Huỷ thì thôi
                dir = d.SelectedPath;  // Lấy thư mục đã chọn
            }
            bool hasData = Directory.Exists(emu.SdkDir) || Directory.Exists(emu.AvdHome);  // Có dữ liệu cũ không
            // Không có dữ liệu thì coi như No; có thì hỏi Yes/No/Cancel
            var r = !hasData ? DialogResult.No : MessageBox.Show(this,
                "Lưu vào: " + dir + "\r\n\r\nChuyển dữ liệu hiện có (image + máy ảo) sang đó?\r\n\r\n" +  // Nội dung câu hỏi
                "Yes = chuyển sang (khác ổ sẽ copy, có thể mất vài phút)\r\nNo = chỉ đổi chỗ lưu, phải tải lại image\r\nCancel = huỷ",  // Giải thích các lựa chọn
                "Đổi nơi lưu", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);  // Tiêu đề và nút
            if (r == DialogResult.Cancel) return;  // Cancel thì huỷ
            bool move = r == DialogResult.Yes;  // Yes = chuyển dữ liệu
            // Chạy ở nền
            Bg(move ? "Chuyển dữ liệu sang " + dir : "Đổi nơi lưu sang " + dir, () =>
            {
                emu.MoveData(dir, move);  // Chuyển dữ liệu hoặc chỉ đổi nơi lưu
                images.Clear();  // Xoá danh sách image cũ
                UI(() => { RefreshStorage(); LoadImages(); });  // Tính lại dung lượng và tải lại danh sách
            });
        }

        // Tạo ô số có giới hạn và bước nhảy
        static NumericUpDown Num(int min, int max, int val, int inc)
        {
            return new NumericUpDown { Minimum = min, Maximum = max, Value = Math.Max(min, Math.Min(max, val)), Increment = inc, Width = 100, Font = FBase };  // Giá trị được kẹp trong [min, max]
        }

        // Tạo ô chọn có sẵn danh sách (vẫn gõ tay được)
        static ComboBox Combo(string val, params string[] items)
        {
            var c = new ComboBox { Width = 180, Font = FBase };  // Ô chọn rộng 180px
            c.Items.AddRange(items);  // Thêm các lựa chọn
            c.Text = val;  // Giá trị hiện tại
            return c;  // Trả về ô chọn
        }

        // Tạo ô tick và thêm vào parent
        static CheckBox Chk(Control parent, string text, bool v)
        {
            var c = new CheckBox { Text = text, Checked = v, AutoSize = true, Margin = new Padding(0, 4, 0, 4) };  // Ô tick với giá trị ban đầu
            parent.Controls.Add(c);  // Thêm vào parent
            return c;  // Trả về ô tick
        }

        // Lưu giá trị trên trang Cấu hình vào settings.ini
        void SaveUi()
        {
            S.Set("Cores", (int)nCores.Value);  // Nhân CPU
            S.Set("RamMB", (int)nRam.Value);  // RAM
            S.Set("Width", (int)nW.Value);  // Rộng
            S.Set("Height", (int)nH.Value);  // Cao
            S.Set("Dpi", (int)nDpi.Value);  // DPI
            S.Set("AfkWidth", (int)nAW.Value); S.Set("AfkHeight", (int)nAH.Value); S.Set("AfkDpi", (int)nADpi.Value);  // Hồ sơ Treo máy
            S.Set("CustomWidth", (int)nCW.Value); S.Set("CustomHeight", (int)nCH.Value); S.Set("CustomDpi", (int)nCDpi.Value);  // Hồ sơ Tuỳ chỉnh
            S.Set("Gpu", cGpu.Text.Trim());  // GPU
            S.Set("Dns", cDns.Text.Trim() == DnsAuto ? "" : cDns.Text.Trim().Replace(" ", ""));  // DNS: "Theo máy" lưu thành rỗng
            S.Set("ExtraArgs", tExtra.Text.Trim());  // Tham số thêm
            S.Set("QuickBoot", kQuick.Checked);  // Quick boot
            S.Set("BootAnim", kBootAnim.Checked);  // Hoạt ảnh boot
            S.Set("NoAudio", kNoAudio.Checked);  // Tắt âm thanh
            S.Set("DisableVulkan", kNoVulkan.Checked);  // Tắt Vulkan
            S.Set("AutoRestartCrash", kRestart.Checked);  // Tự khởi động lại
            S.Set("HighPriority", kPrio.Checked);  // Ưu tiên CPU cao
            S.Save();  // Ghi file
        }

        // =============== Map phím ===============

        // Dựng trang Map phím
        Control BuildKeys()
        {
            var bar = Row();  // Thanh công cụ
            bar.Controls.Add(kMap);  // Ô tick bật map phím
            // Bật/tắt map phím theo ô tick; người dùng tự tick bật khi ADB tắt -> hỏi bật ADB, từ chối thì bỏ tick
            kMap.CheckedChanged += (s, e) =>
            {
                mapper.Enabled = kMap.Checked;  // Không cần ADB: không có ADB thì gửi chạm qua console emulator
            };
            Btn(bar, "Lưu && áp dụng  (Ctrl+S)", (s, e) => ApplyKeymap(true), CBlue);  // "&&" hiển thị thành "&" trên nút
            Btn(bar, "Lấy toạ độ từ màn hình...", (s, e) => Pick(keyEdit));  // Nút lấy toạ độ từ ảnh chụp màn hình
            Btn(bar, "◎ Sửa phím trên ảnh", (s, e) => ShowKeyView());  // Ảnh màn hình + vòng tròn: kéo để dời, click/kéo để thêm phím
            bHud = Btn(bar, "◉ Tên phím trên giả lập: Tắt", (s, e) => ToggleHud());  // Lớp tên phím đè lên cửa sổ giả lập
            keyEdit.TextChanged += (s, e) => { if (keyView != null) keyView.Redraw(); KeyHud.RefreshAll(); };
            // Nút Mẫu: chèn đoạn keymap mẫu (kèm combo/repeat) vào vị trí con trỏ
            TemplateBtn(bar, Templates.Keymap.Select(t => new KeyValuePair<string, Action>(t[0], () =>
            {
                string txt = Crlf(t[1]);
                if (keyEdit.SelectionStart > 0 && !keyEdit.Text.Substring(0, keyEdit.SelectionStart).EndsWith("\n")) txt = "\r\n" + txt;
                keyEdit.SelectedText = txt; keyEdit.Focus();
                Log.I("Đã chèn mẫu '" + t[0] + "' - sửa toạ độ rồi Lưu && áp dụng (Ctrl+S).");
            })));
            bar.Controls.Add(inputLbl);  // Nhãn trạng thái input
            // Ctrl+S trong ô soạn = lưu và áp dụng
            keyEdit.KeyDown += (s, e) => { if (e.Control && e.KeyCode == Keys.S) { ApplyKeymap(true); e.SuppressKeyPress = true; } };
            return ToolPage(bar, keyEdit, null);  // Ghép thành trang
        }

        // Nạp keymap từ ô soạn; save = ghi ra file trước
        void ApplyKeymap(bool save)
        {
            if (save) File.WriteAllText(KeymapPath, keyEdit.Text);  // Ghi file keymap
            foreach (var e in mapper.Load(keyEdit.Text)) Log.I("  keymap " + e);  // Nạp keymap, ghi log từng lỗi
        }

        // Nút "Mẫu ▾" mở menu chọn mẫu
        void TemplateBtn(Control bar, IEnumerable<KeyValuePair<string, Action>> items)
        {
            var menu = new ContextMenuStrip();
            foreach (var it in items) { var a = it.Value; menu.Items.Add(it.Key, null, (s, e) => a()); }
            Button b = null;
            b = Btn(bar, "Mẫu ▾", (s, e) => menu.Show(b, new Point(0, b.Height)));
        }

        static bool IsPng(byte[] b)
        {
            return b != null && b.Length > 100 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47;
        }

        // Mở cửa sổ chọn toạ độ trên ảnh chụp màn hình, chèn kết quả vào ô soạn
        void Pick(TextBox target)
        {
            new PickerForm(Grabber(), t => UI(() => { target.SelectedText = t; target.Focus(); })).Show(this);
        }

        // Xem map phím: ảnh màn hình + vòng tròn/tên phím theo nội dung ô soạn (sửa là vẽ lại ngay)
        KeyViewForm keyView;
        void ShowKeyView()
        {
            if (keyView != null && !keyView.IsDisposed) { keyView.Activate(); return; }
            // Sửa trên ảnh = ghi thẳng vào ô soạn rồi lưu + áp dụng luôn
            keyView = new KeyViewForm(Grabber(), () => keyEdit.Text, t => { keyEdit.Text = t; ApplyKeymap(true); });
            keyView.Show(this);
        }

        Button bHud;  // Nút ẩn/hiện tên phím trên giả lập

        // Ẩn/hiện tên phím trên cửa sổ giả lập của máy đang chọn
        void ToggleHud()
        {
            int port = emu.Port;
            if (!KeyHud.IsOn(port) && !emu.Running) { Log.I("Giả lập chưa chạy - chưa hiện tên phím được."); return; }
            bool on = KeyHud.Toggle(port, () => Watchdog.FindEmuWindow(port), () => KeyMapper.Marks(keyEdit.Text));
            if (bHud != null) bHud.Text = "◉ Tên phím trên giả lập: " + (on ? "Bật" : "Tắt");
            Log.I("Tên phím trên giả lập: " + (on ? "BẬT (chuột/phím vẫn bấm xuyên qua)" : "TẮT"));
        }

        // Hàm chụp màn hình máy đang chọn: ADB trước, lỗi thì console emulator
        Func<byte[]> Grabber()
        {
            // Có ADB: chụp qua adb (đúng hướng xoay). Không có: chụp qua console emulator (hướng gốc - đúng khi game chạy ngang như cấu hình)
            // ADB lỗi/offline (vd USB debugging bị tắt) thì tự chuyển sang console
            bool useAdb = AdbReady; var adb = useAdb ? emu.NewAdb() : null; int port = emu.Port;
            Func<byte[]> grab = () =>
            {
                if (useAdb)
                {
                    try
                    {
                        var b = adb.Screencap();
                        if (IsPng(b)) return b;
                        Log.I("Chụp qua ADB không ra ảnh (adb offline?) - thử qua console emulator");
                    }
                    catch (Exception ex) { Log.I("Chụp qua ADB lỗi: " + ex.Message + " - thử qua console emulator"); }
                }
                try { return EmuConsoleConn.Screenshot(port); }
                catch (Exception ex) { Log.I("Chụp màn hình lỗi: " + ex.Message); throw; }
            };
            return grab;
        }

        // =============== Auto click ===============

        // Dựng trang Auto click
        Control BuildMacro()
        {
            var bar = Row();  // Thanh công cụ
            // Nút Chạy: lưu rồi bật macro đang chọn nếu chưa chạy
            Btn(bar, "▶ Chạy", (s, e) => { SaveMacro(); var n = CurMacro(); if (n != null && !MacroRunner.IsRunning(n)) ToggleMacro(n); }, CGreen);
            // Nút Dừng macro đang chọn
            Btn(bar, "■ Dừng", (s, e) => { var n = CurMacro(); if (n != null) MacroRunner.Stop(n); }, CRed);
            Btn(bar, "Dừng tất cả", (s, e) => MacroRunner.StopAll());  // Nút dừng tất cả macro
            Btn(bar, "Mới", (s, e) => NewMacro());  // Nút tạo macro mới
            Btn(bar, "Lưu (Ctrl+S)", (s, e) => SaveMacro(), CBlue);  // Nút lưu macro
            Btn(bar, "Lấy toạ độ...", (s, e) => Pick(macroEdit));  // Nút lấy toạ độ
            bRec = Btn(bar, "⏺ Ghi macro", (s, e) => { if (rec == null) StartRecord(); else StopRecord(true); }, CRed);  // Ghi thao tác chuột trên giả lập
            // Nút Mẫu: tạo file macro mới từ mẫu (trùng tên thì thêm số)
            TemplateBtn(bar, Templates.Macros.Select(t => new KeyValuePair<string, Action>(t[1], () =>
            {
                Directory.CreateDirectory(MacroDir);
                string name = t[0];
                for (int i = 2; File.Exists(Path.Combine(MacroDir, name + ".txt")); i++) name = t[0] + "_" + i;
                File.WriteAllText(Path.Combine(MacroDir, name + ".txt"), Crlf(t[2]));
                RefreshMacroList();
                macroList.SelectedItem = name;
                Log.I("Đã tạo macro '" + name + "' từ mẫu - sửa toạ độ rồi Lưu (Ctrl+S).");
            })));
            // Nút xoá macro đang chọn sau khi xác nhận
            Btn(bar, "Xoá", (s, e) =>
            {
                var n = CurMacro();  // Tên macro đang chọn
                if (n == null || MessageBox.Show(this, "Xoá macro '" + n + "'?", "Xác nhận", MessageBoxButtons.YesNo) != DialogResult.Yes) return;  // Chưa chọn hoặc không đồng ý thì thôi
                MacroRunner.Stop(n);  // Dừng macro nếu đang chạy
                File.Delete(Path.Combine(MacroDir, n + ".txt"));  // Xoá file macro
                RefreshMacroList();  // Vẽ lại danh sách
            });
            // Chọn macro khác -> nạp nội dung vào ô soạn
            macroList.SelectedIndexChanged += (s, e) =>
            {
                var n = CurMacro();  // Tên macro đang chọn
                if (n != null) macroEdit.Text = Crlf(File.ReadAllText(Path.Combine(MacroDir, n + ".txt")));  // Đọc file, đổi xuống dòng cho TextBox
            };
            // Ctrl+S trong ô soạn = lưu macro
            macroEdit.KeyDown += (s, e) => { if (e.Control && e.KeyCode == Keys.S) { SaveMacro(); e.SuppressKeyPress = true; } };

            var main = new Panel { Dock = DockStyle.Fill };  // Vùng chính
            main.Controls.Add(macroEdit);  // Ô soạn (Fill)
            main.Controls.Add(new Panel { Dock = DockStyle.Left, Width = 10 });  // Khoảng cách 10px
            main.Controls.Add(macroList);  // Danh sách macro bên trái
            return ToolPage(bar, main, null);  // Ghép thành trang
        }

        // Tên macro đang chọn (bỏ dấu ▶ ở đầu)
        string CurMacro()
        {
            var o = macroList.SelectedItem as string;  // Mục đang chọn
            return o == null ? null : o.TrimStart('▶', ' ');  // Bỏ ký tự ▶ và khoảng trắng đầu
        }

        // Vẽ lại danh sách macro, giữ lựa chọn hiện tại
        void RefreshMacroList()
        {
            string cur = CurMacro();  // Nhớ macro đang chọn
            Directory.CreateDirectory(MacroDir);  // Tạo thư mục nếu chưa có
            var names = Directory.GetFiles(MacroDir, "*.txt").Select(Path.GetFileNameWithoutExtension).OrderBy(x => x).ToList();  // Lấy tên các file .txt, sắp theo tên
            macroList.BeginUpdate();  // Tạm dừng vẽ
            macroList.Items.Clear();  // Xoá danh sách cũ
            foreach (var n in names) macroList.Items.Add((MacroRunner.IsRunning(n) ? "▶ " : "") + n);  // Thêm từng tên, macro đang chạy có dấu ▶
            int i = cur == null ? -1 : names.IndexOf(cur);  // Vị trí của macro đã chọn trước đó
            if (i >= 0) macroList.SelectedIndex = i;  // Chọn lại nếu còn
            else if (names.Count > 0 && cur == null) macroList.SelectedIndex = 0;  // Chưa chọn gì thì chọn mục đầu
            macroList.EndUpdate();  // Vẽ lại
        }

        // Tạo file macro mẫu mới
        void NewMacro()
        {
            string name = "macro" + DateTime.Now.ToString("HHmmss");  // Tên theo giờ phút giây
            // Nội dung mẫu: lặp vô hạn, chạm giữa màn hình, chờ 0,8-1,5 giây
            File.WriteAllText(Path.Combine(MacroDir, name + ".txt"), "# " + name + "\r\nloop 0\r\ntap 0.5 0.5 0.02\r\nwait 800 1500\r\n");
            RefreshMacroList();  // Vẽ lại danh sách
            macroList.SelectedItem = name;  // Chọn macro vừa tạo
        }

        // Lưu macro, kiểm tra cú pháp và báo lỗi
        void SaveMacro()
        {
            var n = CurMacro();  // Tên macro đang chọn
            if (n == null) return;  // Chưa chọn thì thôi
            File.WriteAllText(Path.Combine(MacroDir, n + ".txt"), macroEdit.Text);  // Ghi file
            var errs = new List<string>();  // Danh sách lỗi cú pháp
            Macro.Parse(n, macroEdit.Text, errs);  // Phân tích để tìm lỗi
            Log.I("Đã lưu macro '" + n + "'" + (errs.Count > 0 ? " - " + string.Join("; ", errs) : ""));  // Báo đã lưu kèm lỗi (nếu có)
        }

        MacroRecorder rec;  // Đang ghi macro (null = không)
        Button bRec;

        // Bắt đầu ghi chuột trái trên cửa sổ giả lập của máy đang chọn
        void StartRecord()
        {
            int port = emu.Port;
            if (!emu.Running || Watchdog.FindEmuWindow(port) == IntPtr.Zero) { Log.I("Giả lập chưa chạy / không thấy cửa sổ - chưa ghi được."); return; }
            rec = new MacroRecorder(() => Watchdog.FindEmuWindow(port));
            rec.Changed += () => BeginInvoke((Action)(() => { if (rec != null) bRec.Text = "⏹ Dừng ghi (" + rec.Count + " thao tác)"; }));
            if (!rec.Start()) { Log.I("✖ Không cài được hook chuột để ghi macro."); rec = null; return; }
            bRec.Text = "⏹ Dừng ghi (0 thao tác)";
            Log.I("⏺ Đang ghi: click / giữ / vuốt bằng chuột trái trên cửa sổ giả lập. Xong bấm ⏹ Dừng ghi.");
        }

        // Dừng ghi; save = tạo file macro mới từ thao tác đã ghi
        void StopRecord(bool save)
        {
            var r = rec; rec = null;
            if (r == null) return;
            r.Dispose();
            if (bRec != null && !bRec.IsDisposed) bRec.Text = "⏺ Ghi macro";
            if (!save) return;
            if (r.Count == 0) { Log.I("Không ghi được thao tác nào (chỉ ghi chuột trái trong vùng màn hình giả lập)."); return; }
            Directory.CreateDirectory(MacroDir);
            string name = "ghi_" + DateTime.Now.ToString("HHmmss");
            File.WriteAllText(Path.Combine(MacroDir, name + ".txt"), Crlf(r.Build()));
            RefreshMacroList();
            macroList.SelectedItem = name;
            Log.I("✔ Đã ghi " + r.Count + " thao tác vào macro '" + name + "' (loop 1 - sửa loop 0 để lặp mãi).");
        }

        /// <summary>Bật/tắt macro theo tên (gọi từ nút hoặc phím tắt trong keymap).</summary>
        void ToggleMacro(string name)
        {
            if (MacroRunner.IsRunning(name)) { MacroRunner.Stop(name); return; }  // Đang chạy thì dừng
            // Gọi từ phím tắt lúc đang chơi: không bật hộp thoại (sẽ che game), chỉ ghi log
            string f = Path.Combine(MacroDir, name + ".txt");  // Đường dẫn file macro
            if (!File.Exists(f)) { Log.I("Không có macro " + f); return; }  // Không có file thì báo
            var errs = new List<string>();  // Danh sách lỗi cú pháp
            var m = Macro.Parse(name, File.ReadAllText(f), errs);  // Phân tích file macro
            foreach (var e in errs) Log.I("  macro " + name + " " + e);  // Ghi log từng lỗi
            if (!touch.Ready) Log.I("⚠ Input chưa sẵn sàng, macro sẽ chờ tới khi kết nối.");  // Chưa có input thì cảnh báo
            MacroRunner.Start(m, touch);  // Chạy macro
        }

        // =============== Chung ===============

        // Kết nối điều khiển: ưu tiên scrcpy (nhanh), lỗi thì dùng adb input (chậm)
        // Kiểu điều khiển (settings InputMode): auto = scrcpy nếu có ADB, không thì console; còn lại ép đúng 1 kiểu
        static readonly string[] InputModes = { "auto", "console", "scrcpy", "adb" };
        static readonly string[] InputModeLabels = {
            "Tự động (scrcpy nếu có ADB, không thì console)",
            "Console emulator (không cần ADB, game không thấy)",
            "scrcpy (cần ADB, nhanh nhất)",
            "adb input (cần ADB, chậm, 1 ngón)" };

        // Đổi cấu hình điều khiển -> nối lại input ở nền
        void ReconnectInput()
        {
            Task.Run(() => { if (emu.Ready || emu.Running) ConnectInput(); UI(RefreshRuntime); });
        }

        // auto: scrcpy (khi được dùng ADB và adb online) > console emulator (không cần ADB) > adb input (chậm)
        void ConnectInput()
        {
            lock (touch)  // Khoá tránh 2 luồng kết nối cùng lúc
            {
                var e = emu;  // Máy đang chọn (input chỉ nối vào máy này)
                if (!e.Running && !e.Adopted && !e.Ready) return;  // Giả lập không chạy
                var old = touch.Inj;  // Bộ gửi chạm cũ
                touch.Inj = null;  // Gỡ bộ cũ
                if (old != null) old.Dispose();  // Giải phóng bộ cũ

                string mode = S.Get("InputMode", "auto");
                if (Array.IndexOf(InputModes, mode) < 0) mode = "auto";
                if (mode != "auto") { ConnectInputForced(e, mode); UI(RefreshRuntime); return; }

                ITouch inj = null;  // Bộ gửi chạm mới
                Adb adb = null;
                if (e.AdbOn && !e.AdbKilled)
                {
                    adb = e.NewAdb();
                    if (!adb.Online()) { Log.I("Chưa thấy thiết bị " + adb.Serial + " trong adb -> dùng console emulator."); adb = null; }
                }
                if (adb != null)
                {
                    e.Ready = true;  // Đánh dấu Android sẵn sàng
                    touch.Scr.Attach(adb);  // Gắn adb cho phần đọc thông tin màn hình
                    string jar = SdkInstaller.ScrcpyFile(emu.SdkDir);  // Đường dẫn scrcpy-server
                    if (File.Exists(jar))
                    {
                        var s = new ScrcpyTouch(adb, touch.Scr, jar);  // Tạo bộ gửi chạm scrcpy
                        if (s.Start()) inj = s;  // Khởi động được thì dùng
                        else Log.I("⚠ scrcpy-server không khởi động được, chuyển sang console emulator.");
                    }
                    else Log.I("⚠ Thiếu " + jar + " -> dùng console emulator.");
                }
                if (inj == null) inj = NewConsoleTouch(e);
                if (inj == null && adb != null) inj = new AdbTouch(adb, touch.Scr);  // Dự phòng cuối: adb input
                touch.Inj = inj;  // Gắn bộ gửi chạm mới
                UI(RefreshRuntime);  // Cập nhật trạng thái
            }
        }

        // Console emulator: kích thước lấy từ cấu hình máy ảo (hoặc từ adb nếu đang đọc được); hướng xoay theo ConsoleRotation khi không có adb
        ITouch NewConsoleTouch(EmulatorController e)
        {
            if (!touch.Scr.Attached || touch.Scr.W <= 0)
            {
                int w, h, dpi; e.ScreenOf(e.Display, out w, out h, out dpi);
                touch.Scr.SetNative(w, h, S.GetInt("ConsoleRotation", 0));
            }
            var c = new ConsoleTouch(e.Port, touch.Scr);
            if (c.Start()) return c;
            Log.I("⚠ Không kết nối được console emulator (cổng " + e.Port + ").");
            return null;
        }

        // Ép đúng 1 kiểu điều khiển theo cấu hình (không tự chuyển kiểu khác). Gọi trong lock(touch).
        void ConnectInputForced(EmulatorController e, string mode)
        {
            if (mode == "console")
            {
                touch.Scr.Detach();  // Không đọc adb: dùng kích thước cấu hình + xoay đã chọn
                touch.Inj = NewConsoleTouch(e);
                return;
            }
            // scrcpy / adb input cần ADB trong Android
            if (!e.AdbOn || e.AdbKilled) { Log.I("⚠ Điều khiển '" + mode + "' cần ADB, mà ADB đang tắt -> chưa có input. Đổi sang Console hoặc bật ADB."); return; }
            var adb = e.NewAdb();
            if (!adb.Online()) { Log.I("⚠ Điều khiển '" + mode + "': chưa thấy " + adb.Serial + " trong adb -> chưa có input."); return; }
            e.Ready = true;
            touch.Scr.Attach(adb);
            if (mode == "adb") { touch.Inj = new AdbTouch(adb, touch.Scr); return; }
            string jar = SdkInstaller.ScrcpyFile(e.SdkDir);
            if (!File.Exists(jar)) { Log.I("⚠ Thiếu " + jar + " -> chưa có input (scrcpy)."); return; }
            var s = new ScrcpyTouch(adb, touch.Scr, jar);
            if (s.Start()) touch.Inj = s;
            else Log.I("⚠ scrcpy-server không khởi động được -> chưa có input.");
        }

        // Cài APK qua adb ở nền
        void InstallApk(string file)
        {
            // -r = cài đè, -g = cấp sẵn quyền, timeout 5 phút
            var adb = emu.NewAdb();  // Cài vào máy đang chọn
            Bg("Cài " + Path.GetFileName(file) + (emus.Count > 1 ? " vào " + emu.Label : ""), () => Log.I(adb.Run("install -r -g \"" + file + "\"", 300000).Trim()));
        }

        // Khởi động phần còn lại sau khi form hiện
        void OnLoaded()
        {
            SysLog.Init();  // Ghi log sự kiện phiên Windows (RDP, khoá máy, ngủ...)
            Directory.CreateDirectory(Path.Combine(baseDir, "keymaps"));  // Tạo thư mục keymaps
            if (File.Exists(KeymapPath)) keyEdit.Text = Crlf(File.ReadAllText(KeymapPath));  // Có file keymap thì nạp vào ô soạn
            ApplyKeymap(false);  // Áp dụng keymap (không ghi file)
            mapper.Install();  // Cài hook bàn phím
            RefreshMacroList();  // Vẽ danh sách macro
            RefreshAll();  // Làm mới giao diện
            RefreshStorage();  // Tính dung lượng
            CheckAccel();  // Kiểm tra ảo hoá
            timer.Start();  // Bật timer làm mới
            watch.Start();  // Bật giám sát (chỉ gửi khi đã khai webhook)
            // Mở app khi giả lập đã chạy sẵn: có ADB thì kết nối input, không cho dùng ADB thì tắt nó đi
            // Chỉ gọi adb khi cổng console của máy đó đang mở (emulator thật sự đang chạy) - không thì KHÔNG bật adb server
            if (File.Exists(emu.AdbExe))
                foreach (var e0 in emus.ToList())
                {
                    var e = e0;
                    Task.Run(() =>
                    {
                        if (!AdbServer.Listening(e.Port)) return;  // Không có emulator ở cổng này -> không đụng adb
                        if (!(e.EmuConsole("ping", 5000) ?? "").Contains("OK")) return;  // Cổng mở nhưng không phải console emulator
                        e.Adopted = true;  // Emulator chạy sẵn từ phiên trước
                        try
                        {
                            if (e.AdbKilled || !e.NewAdb().Booted())  // ADB tắt sẵn / adb không kết nối: vẫn điều khiển được qua console
                            {
                                e.Ready = true;  // Console trả lời -> emulator đang chạy
                                if (e == emu) ConnectInput();
                                UI(RefreshAll);
                                return;
                            }
                            e.Ready = true;  // Android đang chạy
                            e.AdbKilled = false;  // ADB đang chạy
                            if (!e.AdbOn) e.KillAdb();  // Không cho dùng ADB -> tắt
                            if (e == emu) ConnectInput();  // Nối input nếu là máy đang chọn (scrcpy hoặc console)
                            UI(RefreshAll);  // Làm mới giao diện
                        }
                        finally { e.ReleaseAdbIfIdle(); }  // Không máy nào cần ADB -> tắt adb server riêng
                    });
                }
        }

        // Mỗi 15s: còn máy chạy -> giữ adb server riêng ở chế độ không nhận USB (thay server thường nếu emulator lỡ bật);
        // không còn máy nào -> tắt server. Rẻ: thường chỉ kiểm tra tiến trình server của app còn sống.
        DateTime nextAdbSweep = DateTime.MinValue;
        volatile bool sweeping;
        void SweepAdbServer()
        {
            if (sweeping || DateTime.Now < nextAdbSweep || emus.Count == 0) return;
            nextAdbSweep = DateTime.Now.AddSeconds(15);
            var e = emu;
            bool anyRun = emus.Any(x => x.NeedsAdbServer);
            if (!anyRun && !AdbServer.Listening(e.AdbServerPort)) return;  // Không máy, không server -> không làm gì
            sweeping = true;
            Task.Run(() => { try { e.MaintainAdbServer(); } catch { } finally { sweeping = false; } });
        }

        // Xử lý khi đóng form: hỏi tắt giả lập, dừng macro, giải phóng tài nguyên
        void OnClosing(object sender, FormClosingEventArgs e)
        {
            // Có máy đang chạy thì hỏi
            var running = emus.Where(x => x.Running).ToList();
            if (running.Count > 0)
            {
                var r = MessageBox.Show(this, running.Count > 1 ? "Tắt luôn " + running.Count + " máy đang chạy?" : "Tắt luôn giả lập?", "Thoát", MessageBoxButtons.YesNoCancel);  // Hỏi Yes/No/Cancel
                if (r == DialogResult.Cancel) { e.Cancel = true; return; }  // Cancel = không đóng form
                if (r == DialogResult.Yes) Task.WaitAll(running.Select(x => Task.Run(() => x.Stop())).ToArray());  // Yes = tắt hết (song song)
            }
            Program.MarkClosing();  // Thoát có chủ đích -> tiến trình canh không mở lại app
            timer.Stop();  // Dừng timer
            ScreenFilter.Off(-1);  // Gỡ mọi lớp phủ
            KeyHud.Off(-1);  // Gỡ lớp tên phím
            try { CpuCap.Release(); } catch { }  // Gỡ giới hạn CPU giả lập (không để qemu bị bóp sau khi app tắt)
            StopRecord(false);  // Đang ghi macro thì gỡ hook chuột
            watch.Stop();  // Dừng giám sát
            MacroRunner.StopAll();  // Dừng tất cả macro
            mapper.Dispose();  // Gỡ hook bàn phím
            var i = touch.Inj;  // Bộ gửi chạm hiện tại
            if (i != null) i.Dispose();  // Giải phóng nếu có
            // Thoát app: máy nào còn chạy (người dùng chọn không tắt) mà vẫn cần ADB thì giữ server, còn lại tắt hẳn adb.exe của app
            if (emus.Count > 0) try { emus[0].ReleaseAdbIfIdle(); } catch { }
        }
    }
}
