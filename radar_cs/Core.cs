// Core.cs — Win32 互操作 / 系统采样 / 罗技 HID++ 电量 / 系统操作 / 主题与绘制工具
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Net.NetworkInformation;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Text;

namespace Radar
{
    // ============================== Win32 ==============================
    internal static class Nat
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; public POINT(int x, int y) { X = x; Y = y; } }

        [StructLayout(LayoutKind.Sequential)]
        public struct SIZE { public int CX, CY; public SIZE(int w, int h) { CX = w; CY = h; } }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst,
            ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, int crKey,
            ref BLENDFUNCTION pblend, int dwFlags);

        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr h);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

        [StructLayout(LayoutKind.Sequential)]
        public struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile,
                         ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        [DllImport("psapi.dll")]
        public static extern bool EmptyWorkingSet(IntPtr hProcess);

        // ---------- HID ----------
        [StructLayout(LayoutKind.Sequential)]
        public struct SP_DEVICE_INTERFACE_DATA
        {
            public int cbSize;
            public Guid InterfaceClassGuid;
            public int Flags;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct HIDD_ATTRIBUTES
        {
            public int Size;
            public ushort VendorID, ProductID, VersionNumber;
        }

        [DllImport("hid.dll")] public static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll")] public static extern bool HidD_GetAttributes(IntPtr h, ref HIDD_ATTRIBUTES a);
        [DllImport("hid.dll", CharSet = CharSet.Unicode)]
        public static extern bool HidD_GetProductString(IntPtr h, StringBuilder buf, int len);
        [DllImport("hid.dll")] public static extern bool HidD_SetNumInputBuffers(IntPtr h, int n);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr enumerator, IntPtr parent, int flags);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr info, ref Guid g,
            int idx, ref SP_DEVICE_INTERFACE_DATA data);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data,
            IntPtr detail, int size, out int needed, IntPtr info);
        [DllImport("setupapi.dll")]
        public static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr sec,
            uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool ReadFile(IntPtr h, byte[] buf, int n, out int read, IntPtr ov);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool WriteFile(IntPtr h, byte[] buf, int n, out int written, IntPtr ov);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr h);

        // ---------- 异步 HID 读写（避免无应答时把电量线程永久卡死） ----------
        [StructLayout(LayoutKind.Sequential)]
        public struct OVERLAPPED
        {
            public IntPtr Internal, InternalHigh;
            public int Offset, OffsetHigh;
            public IntPtr hEvent;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr CreateEvent(IntPtr sa, bool manualReset, bool initialState, string name);
        [DllImport("kernel32.dll")]
        public static extern uint WaitForSingleObject(IntPtr h, uint milliseconds);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetOverlappedResult(IntPtr h, ref OVERLAPPED ov, out int transferred, bool wait);
        [DllImport("kernel32.dll")]
        public static extern bool ResetEvent(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CancelIoEx(IntPtr h, IntPtr ov);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool WriteFile(IntPtr h, byte[] buf, int n, out int written, ref OVERLAPPED ov);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool ReadFile(IntPtr h, byte[] buf, int n, out int read, ref OVERLAPPED ov);

        [DllImport("user32.dll")] public static extern uint GetDpiForSystem();

        // ---------- HID 设备能力（按 Usage Page 过滤，避开 G HUB 虚拟设备） ----------
        [StructLayout(LayoutKind.Sequential)]
        public struct HIDP_CAPS
        {
            public ushort Usage, UsagePage;
            public ushort InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes;
            public ushort NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices;
            public ushort NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices;
            public ushort NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
        }

        [DllImport("hid.dll")] public static extern bool HidD_GetPreparsedData(IntPtr h, ref IntPtr data);
        [DllImport("hid.dll")] public static extern bool HidD_FreePreparsedData(IntPtr data);
        [DllImport("hid.dll")] public static extern int HidP_GetCaps(IntPtr data, ref HIDP_CAPS caps);
    }

    // ============================== 字体 ==============================
    internal static class Fonts
    {
        static PrivateFontCollection _pfc;
        public static string Family = "Microsoft YaHei";
        static IntPtr _mem = IntPtr.Zero;

        public static void Load()
        {
            try
            {
                var asm = typeof(Fonts).Assembly;
                string res = null;
                foreach (var n in asm.GetManifestResourceNames())
                    if (n.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase)) { res = n; break; }
                if (res == null) return;

                byte[] buf;
                using (var s = asm.GetManifestResourceStream(res))
                {
                    buf = new byte[s.Length];
                    s.Read(buf, 0, buf.Length);
                }
                _mem = Marshal.AllocHGlobal(buf.Length);
                Marshal.Copy(buf, 0, _mem, buf.Length);

                _pfc = new PrivateFontCollection();
                _pfc.AddMemoryFont(_mem, buf.Length);
                if (_pfc.Families.Length > 0) Family = _pfc.Families[0].Name;
            }
            catch { Family = "Microsoft YaHei"; }
        }

        public static Font Get(float px, bool bold = false)
        {
            try
            {
                if (_pfc != null && _pfc.Families.Length > 0)
                    return new Font(_pfc.Families[0], px, bold ? FontStyle.Bold : FontStyle.Regular,
                                    GraphicsUnit.Pixel);
            }
            catch { }
            return new Font("Microsoft YaHei", px, bold ? FontStyle.Bold : FontStyle.Regular,
                            GraphicsUnit.Pixel);
        }
    }

    // ============================== 界面倍率 ==============================
    /// <summary>
    /// 4K@100% 下 DPI 仍是 96，按 96 基准绘制的条子物理尺寸和 1080p 一样，看起来极小。
    /// UiScale 在 DPI 缩放之外再乘一个倍率；0 = 自动（检测到 4K 且系统 DPI≤96 时用 200%）。
    /// </summary>
    internal static class UiScale
    {
        public static float Factor = 1f;

        public static float Resolve(float configured)
        {
            if (configured > 0f) return configured;

            // 自动 = 完全跟随 Windows 的 DPI 缩放（回到原版观感）。
            // 曾经按「最宽那块屏」算出一个全局固定倍率（4K 上约 1.73x），
            // 但窗口被拖到 1080p 副屏时仍套着它，导致两块屏都偏大。
            // S = DeviceDpi/96 已经能正确跟随每块屏的缩放，无需再叠倍率。
            // 4K 上想更大，用设置面板的「界面大小」手动选 125/150/200%。
            return 1f;
        }

        public static float Cycle(float configured)
        {
            float[] steps = { 0f, 1f, 1.25f, 1.5f, 2f };
            int i = 0;
            for (int k = 0; k < steps.Length; k++)
                if (Math.Abs(steps[k] - configured) < 0.01f) { i = k; break; }
            return steps[(i + 1) % steps.Length];
        }

        public static string Label(float configured)
        {
            if (configured <= 0f) return "自动 (" + Math.Round(Resolve(0f) * 100) + "%)";
            return Math.Round(configured * 100) + "%";
        }
    }

    // ============================== 主题 ==============================
    internal class Theme
    {
        public string Name;
        public bool Dark;
        public Color Card0, Card1, Card2;
        public Color Accent0, Accent1;
        public Color Cpu0, Cpu1;
        public Color Mem0, Mem1;
        public Color Title, Sub, Border, Line;

        static Color C(string hex) { return ColorTranslator.FromHtml(hex); }

        public static Theme[] All = new Theme[]
        {
            new Theme { Name = "水生蓝", Dark = false,
                Card0 = C("#FDFDFE"), Card1 = C("#F6FAFF"), Card2 = C("#EEF5FF"),
                Accent0 = C("#3482FF"), Accent1 = C("#5AA8FF"),
                Cpu0 = C("#8A9AAF"), Cpu1 = C("#8A9AAF"),
                Mem0 = C("#8A9AAF"), Mem1 = C("#8A9AAF"),
                Title = C("#1D2B3F"), Sub = C("#52647D"), Border = C("#FFFFFF"), Line = C("#D8E2EF") },
            new Theme { Name = "曜石黑", Dark = true,
                Card0 = C("#202734"), Card1 = C("#181E29"), Card2 = C("#12161C"),
                Accent0 = C("#6FA8FF"), Accent1 = C("#9AC4FF"),
                Cpu0 = C("#8998AE"), Cpu1 = C("#8998AE"),
                Mem0 = C("#8998AE"), Mem1 = C("#8998AE"),
                Title = C("#F4F7FB"), Sub = C("#A9B6C8"), Border = C("#3A465A"), Line = C("#354156") },
            new Theme { Name = "霞光粉", Dark = false,
                Card0 = C("#FFFDFE"), Card1 = C("#FFF7FA"), Card2 = C("#FFF0F6"),
                Accent0 = C("#FF6FA5"), Accent1 = C("#FFA8C8"),
                Cpu0 = C("#A58A98"), Cpu1 = C("#A58A98"),
                Mem0 = C("#A58A98"), Mem1 = C("#A58A98"),
                Title = C("#3A2A35"), Sub = C("#855267"), Border = C("#FFFFFF"), Line = C("#F1D9E3") },
            new Theme { Name = "薄荷青", Dark = false,
                Card0 = C("#FDFEFE"), Card1 = C("#F5FCF9"), Card2 = C("#ECF9F4"),
                Accent0 = C("#25B99A"), Accent1 = C("#6FE0C4"),
                Cpu0 = C("#7A9A92"), Cpu1 = C("#7A9A92"),
                Mem0 = C("#7A9A92"), Mem1 = C("#7A9A92"),
                Title = C("#1D3D36"), Sub = C("#406F65"), Border = C("#FFFFFF"), Line = C("#CFE9E1") },
            new Theme { Name = "暖阳橙", Dark = false,
                Card0 = C("#FFFEFC"), Card1 = C("#FFF9F1"), Card2 = C("#FFF3E4"),
                Accent0 = C("#FF9F43"), Accent1 = C("#FFC77E"),
                Cpu0 = C("#AA9274"), Cpu1 = C("#AA9274"),
                Mem0 = C("#AA9274"), Mem1 = C("#AA9274"),
                Title = C("#4A3418"), Sub = C("#7D5C34"), Border = C("#FFFFFF"), Line = C("#F0DEC5") },
        };

        public static Theme Get(int idx)
        {
            if (idx < 0 || idx >= All.Length) idx = 0;
            return All[idx];
        }
    }

    // ============================== 绘制工具 ==============================
    internal static class Dw
    {
        /// <summary>连续圆角（squircle / 超椭圆）路径。</summary>
        public static GraphicsPath Squircle(RectangleF r, float radius, float n = 4f, int steps = 14)
        {
            var path = new GraphicsPath();
            float rad = Math.Min(radius, Math.Min(r.Width, r.Height) / 2f);
            if (rad <= 0.3f) { path.AddRectangle(r); return path; }

            float[] cx = { r.Right - rad, r.Right - rad, r.Left + rad, r.Left + rad };
            float[] cy = { r.Top + rad, r.Bottom - rad, r.Bottom - rad, r.Top + rad };
            float[] a0 = { -90f, 0f, 90f, 180f };

            var pts = new List<PointF>();
            for (int k = 0; k < 4; k++)
            {
                for (int i = 0; i <= steps; i++)
                {
                    double t = (a0[k] + 90.0 * i / steps) * Math.PI / 180.0;
                    double ct = Math.Cos(t), st = Math.Sin(t);
                    float dx = (float)(rad * Math.Sign(ct) * Math.Pow(Math.Abs(ct), 2.0 / n));
                    float dy = (float)(rad * Math.Sign(st) * Math.Pow(Math.Abs(st), 2.0 / n));
                    pts.Add(new PointF(cx[k] + dx, cy[k] + dy));
                }
            }
            path.AddPolygon(pts.ToArray());
            return path;
        }

        /// <summary>真正的胶囊路径（两端为半圆，不是超椭圆）。</summary>
        public static GraphicsPath Pill(RectangleF r)
        {
            var path = new GraphicsPath();
            float d = Math.Min(r.Height, r.Width);
            if (d <= 0.5f) { path.AddRectangle(r); return path; }
            path.AddArc(r.Left, r.Top, d, d, 90f, 180f);
            path.AddArc(r.Right - d, r.Top, d, d, 270f, 180f);
            path.CloseFigure();
            return path;
        }

        /// <summary>标准圆角矩形（四段正圆弧，不是超椭圆）——气泡、列表用它。</summary>
        public static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            var path = new GraphicsPath();
            float d = radius * 2f;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            if (d <= 1f) { path.AddRectangle(r); return path; }
            path.AddArc(r.Left, r.Top, d, d, 180f, 90f);
            path.AddArc(r.Right - d, r.Top, d, d, 270f, 90f);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0f, 90f);
            path.AddArc(r.Left, r.Bottom - d, d, d, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        /// <summary>柔和外扩阴影（多层低透明度堆叠）。</summary>
        public static void SoftShadow(Graphics g, RectangleF r, float radius, int layers, float dy, Color c)
        {
            for (int i = layers; i >= 1; i--)
            {
                var rr = r;
                rr.Inflate(i, i);
                rr.Offset(0, dy * i / layers);
                using (var p = Squircle(rr, radius + i))
                using (var br = new SolidBrush(Color.FromArgb(Math.Max(2, 10 - i), c)))
                    g.FillPath(br, p);
            }
        }

        public static void Glossy(Graphics g, RectangleF r, float radius, bool dark)
        {
            using (var p = Squircle(r, radius))
            {
                var st = g.Save();
                g.SetClip(p);
                var hr = new RectangleF(r.Left, r.Top, r.Width, r.Height * 0.62f);
                using (var lg = new LinearGradientBrush(hr,
                    dark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(205, 255, 255, 255),
                    Color.FromArgb(0, 255, 255, 255), LinearGradientMode.Vertical))
                    g.FillRectangle(lg, hr);
                g.Restore(st);
            }
        }

        public static void Card(Graphics g, RectangleF r, Theme t, float radius)
        {
            using (var p = Squircle(r, radius))
            {
                using (var lg = new LinearGradientBrush(new PointF(r.Left, r.Top),
                    new PointF(r.Right, r.Bottom), t.Card0, t.Card2))
                {
                    lg.InterpolationColors = new ColorBlend
                    {
                        Colors = new[] { t.Card0, t.Card1, t.Card2 },
                        Positions = new[] { 0f, 0.5f, 1f }
                    };
                    g.FillPath(lg, p);
                }
                using (var pen = new Pen(Color.FromArgb(t.Dark ? 110 : 200, t.Border), 1.1f))
                    g.DrawPath(pen, p);
            }
            // 精修版去掉顶部高光，只保留弱渐变与细描边。
        }

        public static void Text(Graphics g, string s, Font f, Color c, RectangleF r, StringAlignment h,
            StringAlignment v)
        {
            using (var sf = new StringFormat { Alignment = h, LineAlignment = v, FormatFlags = StringFormatFlags.NoWrap })
            using (var br = new SolidBrush(c))
                g.DrawString(s, f, br, r, sf);
        }

        public static SizeF Measure(Graphics g, string s, Font f)
        {
            return g.MeasureString(s, f);
        }
    }

    // ============================== 系统采样 ==============================
    internal static class SysMon
    {
        static long _i, _k, _u;
        static bool _has;

        public static float CpuPercent()
        {
            long idle, kernel, user;
            if (!Nat.GetSystemTimes(out idle, out kernel, out user)) return 0f;
            if (!_has) { _i = idle; _k = kernel; _u = user; _has = true; return 0f; }
            long di = idle - _i, dk = kernel - _k, du = user - _u;
            _i = idle; _k = kernel; _u = user;
            long total = dk + du;
            if (total <= 0) return 0f;
            double pct = (total - di) * 100.0 / total;
            if (pct < 0) pct = 0;
            if (pct > 100) pct = 100;
            return (float)pct;
        }

        public static float MemPercent(out double usedGB, out double totalGB)
        {
            var ms = new Nat.MEMORYSTATUSEX();
            ms.dwLength = (uint)Marshal.SizeOf(typeof(Nat.MEMORYSTATUSEX));
            usedGB = 0; totalGB = 0;
            if (!Nat.GlobalMemoryStatusEx(ref ms)) return 0f;
            totalGB = ms.ullTotalPhys / 1073741824.0;
            usedGB = (ms.ullTotalPhys - ms.ullAvailPhys) / 1073741824.0;
            return ms.dwMemoryLoad;
        }
    }

    // ============================== 网络流量 ==============================
    internal class NetStat
    {
        public string NicName = "自动";
        public double DownBytes, UpBytes;
        long _lastIn, _lastOut;
        DateTime _lastT = DateTime.MinValue;

        static readonly string[] VirtualHints =
        {
            "vmware", "virtualbox", "hyper-v", "tap-", "tun", "loopback", "npcap",
            "vgate", "wintun", "wireguard", "zerotier", "clash", "tap-windows"
        };

        public static string[] ListNics()
        {
            var list = new List<string>();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    list.Add(ni.Name);
                }
            }
            catch { }
            return list.ToArray();
        }

        static bool IsVirtual(NetworkInterface ni)
        {
            string d = ((ni.Description ?? "") + " " + (ni.Name ?? "")).ToLowerInvariant();
            foreach (var h in VirtualHints) if (d.Contains(h)) return true;
            return false;
        }

        public void AutoPick()
        {
            try
            {
                NetworkInterface best = null;
                long bestVal = 0;
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    long val = 0;
                    try
                    {
                        var st = ni.GetIPv4Statistics();
                        val = st.BytesReceived + st.BytesSent;
                    }
                    catch { continue; }
                    if (IsVirtual(ni)) val -= 1L << 40;      // 虚拟网卡排到最后
                    if (val > bestVal) { bestVal = val; best = ni; }
                }
                if (best != null) NicName = best.Name;
            }
            catch { }
        }

        public void Sample()
        {
            long inB = 0, outB = 0;
            bool found = false;
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    if (!string.IsNullOrEmpty(NicName) && NicName != "自动" && ni.Name != NicName) continue;
                    try
                    {
                        var st = ni.GetIPv4Statistics();
                        inB += st.BytesReceived;
                        outB += st.BytesSent;
                        found = true;
                    }
                    catch { }
                }
            }
            catch { }

            var now = DateTime.UtcNow;
            if (!found || _lastT == DateTime.MinValue)
            {
                _lastIn = inB; _lastOut = outB; _lastT = now;
                DownBytes = 0; UpBytes = 0;
                return;
            }
            double sec = (now - _lastT).TotalSeconds;
            if (sec <= 0.05) return;
            long dIn = inB - _lastIn, dOut = outB - _lastOut;
            if (dIn < 0) dIn = 0;
            if (dOut < 0) dOut = 0;
            DownBytes = dIn / sec;
            UpBytes = dOut / sec;
            _lastIn = inB; _lastOut = outB; _lastT = now;
        }

        public static string Fmt(double bytesPerSec)
        {
            double k = bytesPerSec / 1024.0;
            if (k < 1) return "0 K/s";
            if (k < 1000) return k.ToString("0.#") + " K/s";
            if (k < 1000 * 1000) return (k / 1024).ToString("0.##") + " M/s";
            return (k / 1048576).ToString("0.##") + " G/s";
        }
    }

    // ============================== 罗技 HID++ 电量 ==============================
    internal class BatteryInfo
    {
        public int? Percent;
        public int? Voltage;
        public bool Charging;
        public bool Full;          // 固件明确报告已充满（0x1001 flags 低3位==1）
        public string Name;
        public string Source;
    }

    internal static class Logi
    {
        const ushort LOGI_VID = 0x046D;
        const byte SW_ID = 0x0B;
        const byte REPORT_LONG = 0x11;

        // 轻量诊断日志：只在 %APPDATA%\RadarNG\battery.log 写最近若干行，便于排查读不到电量的原因
        static void Diag(string s)
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RadarNG");
                Directory.CreateDirectory(dir);
                string f = Path.Combine(dir, "battery.log");
                var fi = new FileInfo(f);
                if (fi.Exists && fi.Length > 120000) File.WriteAllText(f, "");
                File.AppendAllText(f, DateTime.Now.ToString("MM-dd HH:mm:ss") + " " + s + Environment.NewLine);
            }
            catch { }
        }

        const ushort F_ROOT = 0x0000;
        const ushort F_NAME = 0x0005;
        const ushort F_BATTERY_STATUS = 0x1000;
        const ushort F_BATTERY_VOLTAGE = 0x1001;
        const ushort F_UNIFIED_BATTERY = 0x1004;

        // Solaar 官方 13 点单节锂电曲线（estimate_battery_level_percentage）。
        // 3500mV=0%、4186mV=100%；3811mV=50%、3579mV=2%。
        // 旧的自拟曲线在低压段偏乐观，且与 G HUB 差距大。
        static readonly int[][] Curve =
        {
            new[] { 3500, 0 }, new[] { 3579, 2 }, new[] { 3646, 5 }, new[] { 3671, 10 },
            new[] { 3717, 20 }, new[] { 3751, 30 }, new[] { 3778, 40 }, new[] { 3811, 50 },
            new[] { 3859, 60 }, new[] { 3922, 70 }, new[] { 3989, 80 }, new[] { 4067, 90 },
            new[] { 4186, 100 },
        };

        static int VoltageToPercent(int mv)
        {
            if (mv <= Curve[0][0]) return 0;
            if (mv >= Curve[Curve.Length - 1][0]) return 100;
            for (int i = 0; i < Curve.Length - 1; i++)
            {
                int v0 = Curve[i][0], p0 = Curve[i][1];
                int v1 = Curve[i + 1][0], p1 = Curve[i + 1][1];
                if (mv >= v0 && mv <= v1)
                    return (int)Math.Round(p0 + (p1 - p0) * (mv - v0) / (double)(v1 - v0));
            }
            return 0;
        }

        static List<string> FindLogiPaths()
        {
            var paths = new List<string>();
            Guid hidGuid;
            Nat.HidD_GetHidGuid(out hidGuid);
            IntPtr set = Nat.SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, 0x12); // PRESENT|DEVICEINTERFACE
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return paths;

            try
            {
                var did = new Nat.SP_DEVICE_INTERFACE_DATA();
                did.cbSize = Marshal.SizeOf(typeof(Nat.SP_DEVICE_INTERFACE_DATA));
                for (int i = 0; ; i++)
                {
                    if (!Nat.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, i, ref did)) break;

                    int need = 0;
                    Nat.SetupDiGetDeviceInterfaceDetail(set, ref did, IntPtr.Zero, 0, out need, IntPtr.Zero);
                    if (need <= 0) continue;

                    IntPtr buf = Marshal.AllocHGlobal(need);
                    try
                    {
                        // SP_DEVICE_INTERFACE_DETAIL_DATA: cbSize(4) + path
                        Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                        if (!Nat.SetupDiGetDeviceInterfaceDetail(set, ref did, buf, need, out need, IntPtr.Zero))
                            continue;
                        string path = Marshal.PtrToStringUni(new IntPtr(buf.ToInt64() + 4));
                        if (!string.IsNullOrEmpty(path)) paths.Add(path);
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            finally { Nat.SetupDiDestroyDeviceInfoList(set); }

            // 只留罗技的 HID++ 厂商集合。G HUB 虚拟键盘等同 VID 设备没有 HID++ 通道，
            // 以前会被当成候选逐个试，遇到同步读就直接卡死。
            var logi = new List<string>();
            foreach (var p in paths)
            {
                IntPtr h = Nat.CreateFile(p, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero); // 仅查询属性
                if (h == IntPtr.Zero || h == new IntPtr(-1)) continue;
                try
                {
                    var attr = new Nat.HIDD_ATTRIBUTES();
                    attr.Size = Marshal.SizeOf(typeof(Nat.HIDD_ATTRIBUTES));
                    if (!Nat.HidD_GetAttributes(h, ref attr) || attr.VendorID != LOGI_VID) continue;
                    if (attr.ProductID == 0xC232) continue;                 // G HUB Virtual Keyboard

                    bool vendor = false;
                    IntPtr pp = IntPtr.Zero;
                    try
                    {
                        if (Nat.HidD_GetPreparsedData(h, ref pp))
                        {
                            var caps = new Nat.HIDP_CAPS();
                            vendor = Nat.HidP_GetCaps(pp, ref caps) == 0 && caps.UsagePage == 0xFF00;
                        }
                    }
                    catch { }
                    finally { if (pp != IntPtr.Zero) Nat.HidD_FreePreparsedData(pp); }

                    if (vendor || attr.ProductID == 0xC08D || attr.ProductID == 0xC08F ||
                        attr.ProductID == 0xC081 || attr.ProductID == 0xC07F || attr.ProductID == 0xC24A)
                        logi.Add(p);
                }
                finally { Nat.CloseHandle(h); }
            }
            // HID++ 长报表(0x11)只在 usage=2 的 vendor 集合上收发（接收器 path 里的 "Col02"）。
            // 把该接口排到最前，命中后立刻返回，避免逐个接口空等超时。
            logi.Sort(delegate (string a, string b)
            {
                bool a2 = a.IndexOf("Col02", StringComparison.OrdinalIgnoreCase) >= 0;
                bool b2 = b.IndexOf("Col02", StringComparison.OrdinalIgnoreCase) >= 0;
                return b2.CompareTo(a2);
            });
            return logi;
        }

        static IntPtr Open(string path)
        {
            // FILE_FLAG_OVERLAPPED：读超时靠 CancelIoEx 打断，鼠标休眠时不会把线程挂死
            IntPtr h = Nat.CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
            if (h == IntPtr.Zero || h == new IntPtr(-1)) return IntPtr.Zero;
            Nat.HidD_SetNumInputBuffers(h, 64);
            return h;
        }

        /// <summary>带超时的 HID 读写。ERROR_IO_PENDING=997，WAIT_TIMEOUT=0x80。</summary>
        static bool Io(IntPtr h, byte[] buf, int len, bool write, int timeoutMs, out int done)
        {
            done = 0;
            IntPtr ev = Nat.CreateEvent(IntPtr.Zero, true, false, null);
            if (ev == IntPtr.Zero) return false;
            var ov = new Nat.OVERLAPPED(); ov.hEvent = ev;
            bool ok = write
                ? Nat.WriteFile(h, buf, len, out done, ref ov)
                : Nat.ReadFile(h, buf, len, out done, ref ov);
            if (!ok && Marshal.GetLastWin32Error() == 997)
            {
                if (Nat.WaitForSingleObject(ev, (uint)timeoutMs) == 0x80)
                {
                    Nat.CancelIoEx(h, IntPtr.Zero);
                    Nat.CloseHandle(ev);
                    return false;
                }
                ok = Nat.GetOverlappedResult(h, ref ov, out done, false);
            }
            Nat.CloseHandle(ev);
            return ok;
        }

        static byte[] Request(IntPtr h, byte devIdx, byte featIdx, byte func, byte[] pars, int timeoutMs = 900)
        {
            var rep = new byte[20];
            rep[0] = REPORT_LONG;
            rep[1] = devIdx;
            rep[2] = featIdx;
            // HID++ 2.0：byte3 高 4 位 = function，低 4 位 = software id（原来写反了）
            rep[3] = (byte)(((func & 0x0F) << 4) | (SW_ID & 0x0F));
            if (pars != null)
                for (int i = 0; i < pars.Length && i < 16; i++) rep[4 + i] = pars[i];

            int n;
            if (!Io(h, rep, rep.Length, true, timeoutMs, out n)) return null;

            var buf = new byte[20];
            if (!Io(h, buf, buf.Length, false, timeoutMs, out n) || n < 5) return null;
            if (buf[2] == 0xFF) return null;                    // HID++ 错误应答：feature index 0xFF
            if (buf[1] != devIdx || buf[3] != rep[3]) return null; // 串包 / 别人的回复
            return buf;
        }

        static int? FeatureIndex(IntPtr h, byte devIdx, ushort featureId)
        {
            // Root(0x0000) 的 getFeature 是 function 0；function 1 返回协议版本(4.2)，
            // 原来把它当索引用，导致每个 feature 都被解析成索引 4。
            var r = Request(h, devIdx, 0x00, 0, new[] { (byte)(featureId >> 8), (byte)(featureId & 0xFF) });
            if (r == null || r[4] == 0) return null;             // 0 = 设备不支持该 feature
            return r[4];
        }

        static string DeviceName(IntPtr h, byte devIdx)
        {
            int? idx = FeatureIndex(h, devIdx, F_NAME);
            if (idx == null) return null;
            var r = Request(h, devIdx, (byte)idx.Value, 1, null);
            if (r == null || (r[3] & 0x80) != 0) return null;

            var sb = new StringBuilder();
            for (int i = 4; i < 20; i++)
            {
                if (r[i] == 0) break;
                sb.Append((char)r[i]);
            }
            string s = sb.ToString().Trim();
            return s.Length > 0 ? s : null;
        }

        static BatteryInfo ReadIndex(IntPtr h, byte devIdx)
        {
            // 应答数据从 byte4 开始；状态字节在 byte6（原来误用了 byte5）
            Func<int, bool> chargingByStatus = st => st == 1 || st == 2 || st == 4; // 充电/近满/慢充

            // 1) Unified Battery 0x1004 func 1
            int? fi = FeatureIndex(h, devIdx, F_UNIFIED_BATTERY);
            if (fi != null)
            {
                var r = Request(h, devIdx, (byte)fi.Value, 1, null);
                if (r != null && r[4] <= 100)
                {
                    int pct = r[4];
                    int st = r.Length >= 7 ? r[6] : 0;
                    // 没有电量计时 byte0=0，用固件粗档位兜底
                    if (pct == 0 && r.Length >= 6)
                    {
                        if (r[5] == 1) pct = 10;
                        else if (r[5] == 2) pct = 30;
                        else if (r[5] == 4) pct = 75;
                        else if (r[5] == 8) pct = 100;
                    }
                    return new BatteryInfo
                    {
                        Percent = pct,
                        Charging = chargingByStatus(st),
                        Name = DeviceName(h, devIdx),
                        Source = "0x1004"
                    };
                }
            }

            // 2) Battery Status 0x1000 func 0
            fi = FeatureIndex(h, devIdx, F_BATTERY_STATUS);
            if (fi != null)
            {
                var r = Request(h, devIdx, (byte)fi.Value, 0, null);
                if (r != null && r[4] <= 100)
                {
                    int st = r.Length >= 7 ? r[6] : 0;
                    int pct = r[4] == 0 && st == 3 ? 100 : r[4];
                    return new BatteryInfo
                    {
                        Percent = pct,
                        Charging = chargingByStatus(st),
                        Name = DeviceName(h, devIdx),
                        Source = "0x1000"
                    };
                }
            }

            // 3) Battery Voltage 0x1001 func 0 —— G502 LIGHTSPEED 实际走这条
            fi = FeatureIndex(h, devIdx, F_BATTERY_VOLTAGE);
            if (fi != null)
            {
                var r = Request(h, devIdx, (byte)fi.Value, 0, null, 1500);
                if (r != null && r.Length >= 7)
                {
                    int mv = (r[4] << 8) | r[5];
                    int flags = r[6];
                    Diag("  0x1001 原始 mv=" + mv + " flags=0x" + flags.ToString("X2"));
                    if (mv > 2500 && mv < 5000)
                    {
                        int pct = VoltageToPercent(mv);
                        bool extPower = (flags & 0x80) != 0;
                        int chgStatus = flags & 0x07;
                        bool critical = (flags & 0x20) != 0;   // 固件致命低电标记
                        // G HUB 在 critical 时会直接显示极低电量（如 2%），即使电压曲线算出更高
                        if (critical && pct > 5) pct = 2;
                        return new BatteryInfo
                        {
                            Percent = pct,
                            Voltage = mv,
                            // bit7=外接电源；低3位 0=充电中 1=满 2=未充电
                            Charging = extPower && chgStatus == 0,
                            Full = extPower && chgStatus == 1,
                            Name = DeviceName(h, devIdx),
                            Source = critical ? "0x1001严重低电" : "0x1001估算"
                        };
                    }
                }
            }
            return null;
        }

        public static BatteryInfo Read()
        {
            bool present;
            return Read(out present);
        }

        /// <summary>读一次电量。logiPresent 表示是否枚举到罗技 HID 接口（接收器/直连设备）。</summary>
        public static BatteryInfo Read(out bool logiPresent)
        {
            logiPresent = false;
            List<string> paths;
            try { paths = FindLogiPaths(); }
            catch (Exception ex) { Diag("FindLogiPaths 异常: " + ex.Message); return null; }
            if (paths.Count == 0)
            {
                Diag("未枚举到罗技 HID++ 接口");
                return null;
            }
            logiPresent = true;
            Diag("枚举到 " + paths.Count + " 个候选接口");

            foreach (var path in paths)
            {
                IntPtr h = Open(path);
                if (h == IntPtr.Zero) continue;
                try
                {
                    // 接收器配对槽位通常从 1 开始；直连设备用 0xFF / 0x00。
                    byte[] idxs = { 0x01, 0x02, 0x03, 0xFF, 0x00, 0x04, 0x05, 0x06 };
                    foreach (byte di in idxs)
                    {
                        BatteryInfo bi = null;
                        try { bi = ReadIndex(h, di); }
                        catch (Exception ex) { Diag("  ReadIndex di=" + di.ToString("X2") + " 异常: " + ex.Message); }
                        if (bi != null)
                        {
                            Diag("OK di=" + di.ToString("X2") + " " + bi.Percent + "% " + bi.Source + " " + bi.Name);
                            return bi;
                        }
                    }
                }
                catch { }
                finally { Nat.CloseHandle(h); }
            }
            Diag("所有接口/槽位都未读到电量（鼠标可能已休眠或接收器被 G HUB 占用）");
            return null;
        }
    }

    // ============================== 电量状态机 ==============================
    internal enum BatState { NoReceiver, Online, Charging, Sleeping, Off }

    /// <summary>
    /// 参照 logi-batter-display / GearPower 的做法：区分「在线 / 充电 / 休眠 / 关闭 / 无接收器」，
    /// 休眠时保留最后一次读数，充电时估算每小时充多少，并按状态给下次轮询间隔。
    /// </summary>
    internal class BatteryMonitor
    {
        public BatState State = BatState.NoReceiver;
        public int? Percent;            // 用于显示（休眠/关闭时是最后已知值）
        public int? LastPercent;
        public bool Charging;
        public string Name;
        public string Source;
        public double? RatePerHour;     // 充电速率（%/小时）
        public DateTime? LastOkAt;

        /// <summary>无响应超过这个时长算「已关闭/超出范围」，否则算「休眠」。</summary>
        public TimeSpan OffAfter = TimeSpan.FromMinutes(5);

        public TimeSpan ChargingInterval = TimeSpan.FromSeconds(10);
        public TimeSpan OnlineInterval = TimeSpan.FromSeconds(60);
        public TimeSpan RetryInterval = TimeSpan.FromSeconds(30);

        DateTime _firstFail = DateTime.MinValue;
        int? _sPct;
        DateTime _sAt;

        // 充电计时估算：USB 浮充电压恒被拉到 ~4.2V，电压曲线必然误报 100%。
        // 改为「插电瞬间的真实电量 + 时长 × 速率」，封顶 99%，固件报满才 100%。
        int? _chargeFromPct;
        DateTime _chargeFromAt;
        const double ChargeRatePerHour = 40.0;   // G502 LIGHTSPEED 满充约 2.5h → ~40%/h

        /// <summary>在线时是否用最后一次读数继续显示（休眠/关闭都保留）。</summary>
        public bool HasValue { get { return LastPercent != null; } }

        public TimeSpan NextDelay
        {
            get
            {
                if (State == BatState.Charging) return ChargingInterval;
                if (State == BatState.Online) return OnlineInterval;
                return RetryInterval;
            }
        }

        public void Update(BatteryInfo bi, bool logiPresent)
        {
            var now = DateTime.Now;

            if (bi != null && bi.Percent != null)
            {
                bool wasCharging = Charging;
                Charging = bi.Charging;
                if (!string.IsNullOrEmpty(bi.Name)) Name = bi.Name;
                Source = bi.Source;
                LastOkAt = now;
                _firstFail = DateTime.MinValue;

                int shown;
                if (bi.Full)
                {
                    // 固件明确报满：真 100%，清掉估算基线
                    shown = 100;
                    _chargeFromPct = null;
                }
                else if (bi.Charging)
                {
                    // 充电中：不用虚高电压百分比，改用计时估算。
                    // 刚插电时以上一次真实读数为起点；之后按速率线性增长。
                    if (!wasCharging)
                    {
                        // 插电前最后的真实电量；若雷达是在充电中才启动（无历史），
                        // 保守从 0 起算——低估好过拿虚高电压当起点的假 100%。
                        _chargeFromPct = LastPercent ?? 0;
                        _chargeFromAt = now;
                    }
                    if (_chargeFromPct == null)
                    {
                        _chargeFromPct = 0;
                        _chargeFromAt = now;
                    }
                    double hours = Math.Max(0, (now - _chargeFromAt).TotalHours);
                    shown = (int)Math.Round(_chargeFromPct.Value + hours * ChargeRatePerHour);
                    if (shown > 99) shown = 99;       // 没报满就绝不显示 100%
                    if (shown < _chargeFromPct.Value) shown = _chargeFromPct.Value;
                }
                else
                {
                    // 未充电：电压曲线可信，直接用
                    shown = bi.Percent.Value;
                    _chargeFromPct = null;
                }

                LastPercent = shown;
                Percent = shown;
                State = Charging ? BatState.Charging : BatState.Online;

                UpdateRate(shown, now);
                if (!bi.Charging || wasCharging != bi.Charging) _sPct = null;
                return;
            }

            // 没读到
            Charging = false;
            RatePerHour = null;
            _sPct = null;

            if (!logiPresent)
            {
                State = BatState.NoReceiver;
                _firstFail = DateTime.MinValue;
                return;
            }

            if (_firstFail == DateTime.MinValue) _firstFail = now;
            bool off = LastOkAt == null || (now - _firstFail) >= OffAfter;
            State = off ? BatState.Off : BatState.Sleeping;
            Percent = LastPercent;
        }

        void UpdateRate(int pct, DateTime now)
        {
            if (!Charging) { _sPct = null; return; }
            if (_sPct == null || _sAt == DateTime.MinValue)
            {
                _sPct = pct;
                _sAt = now;
                return;
            }
            double hours = (now - _sAt).TotalHours;
            if (hours < 0.02) return;                       // 少于 ~1 分钟不参与估算
            double rate = (pct - _sPct.Value) / hours;
            if (rate < 0 || rate > 400) { _sPct = pct; _sAt = now; return; }
            RatePerHour = RatePerHour == null ? rate : RatePerHour.Value * 0.6 + rate * 0.4;
            _sPct = pct;
            _sAt = now;
        }

        /// <summary>悬浮提示文案。</summary>
        public string Tip
        {
            get
            {
                string nm = Name ?? "鼠标";
                switch (State)
                {
                    case BatState.Charging:
                        // 充电时电压虚高，显示的是按时间估算的电量，明确标注避免误导
                        return nm + " 充电中，约 " + Percent + "%（按时间估算，非实时电压）";
                    case BatState.Online:
                        string low = Percent != null && Percent.Value <= 20 ? "（低电量）" : "";
                        return nm + " " + Percent + "%" + low;
                    case BatState.Sleeping:
                        string v1 = LastPercent != null ? "（最后 " + LastPercent + "%）" : "";
                        return nm + " 休眠中" + v1 + "，动一下鼠标即可唤醒";
                    case BatState.Off:
                        string v2 = LastPercent != null ? "（最后 " + LastPercent + "%）" : "";
                        return nm + " 已关闭或超出范围" + v2;
                    default:
                        return "未检测到罗技接收器（插上接收器并唤醒鼠标，或退出 G HUB 后再试）";
                }
            }
        }
    }

    // ============================== 系统操作 ==============================
    internal static class Ops
    {
        static readonly HashSet<string> Protected = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "system", "idle", "csrss", "wininit", "winlogon", "services", "lsass",
            "smss", "svchost", "dwm", "explorer", "fontdrvhost", "registry",
            "memory compression", "msmpeng", "audiodg", "sihost", "ctfmon",
            "taskhostw", "runtimebroker", "searchhost", "startmenuexperiencehost"
        };

        /// <summary>清理所有进程工作集，返回处理进程数与释放字节数。</summary>
        public static int ReleaseMemory(out long freedBytes)
        {
            freedBytes = 0;
            double before;
            double total;
            SysMon.MemPercent(out before, out total);

            int n = 0;
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (Nat.EmptyWorkingSet(p.Handle)) n++;
                }
                catch { }
                finally { p.Dispose(); }
            }

            double after;
            SysMon.MemPercent(out after, out total);
            freedBytes = (long)Math.Max(0, (before - after) * 1073741824.0);
            return n;
        }

        /// <summary>把高占用且非关键的进程降到 BelowNormal 优先级，返回影响的进程数。</summary>
        public static int LowerCpu(out int freedPct, out List<string> details)
        {
            freedPct = 0;
            details = new List<string>();
            var targets = new List<Tuple<Process, float>>();

            int cores = Environment.ProcessorCount;
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (p.Id <= 4) { p.Dispose(); continue; }
                    string nm = p.ProcessName;
                    if (Protected.Contains(nm.ToLowerInvariant())) { p.Dispose(); continue; }
                    if (p.PriorityClass == ProcessPriorityClass.BelowNormal ||
                        p.PriorityClass == ProcessPriorityClass.Idle) { p.Dispose(); continue; }
                    if (p.MainWindowHandle == IntPtr.Zero && p.WorkingSet64 < 200L * 1024 * 1024)
                    { p.Dispose(); continue; }
                    targets.Add(Tuple.Create(p, 0f));
                }
                catch { try { p.Dispose(); } catch { } }
            }

            // 用 CPU 时间差分粗估占用，挑占用最高的几个
            var snap = new Dictionary<int, TimeSpan>();
            foreach (var t in targets)
            {
                try { snap[t.Item1.Id] = t.Item1.TotalProcessorTime; } catch { }
            }
            System.Threading.Thread.Sleep(350);

            var scored = new List<Tuple<Process, double>>();
            foreach (var t in targets)
            {
                try
                {
                    TimeSpan prev;
                    if (!snap.TryGetValue(t.Item1.Id, out prev)) continue;
                    double ms = (t.Item1.TotalProcessorTime - prev).TotalMilliseconds;
                    double pct = ms / (350.0 * cores) * 100.0;
                    if (pct >= 0.5) scored.Add(Tuple.Create(t.Item1, pct));
                }
                catch { }
            }
            scored.Sort((a, b) => b.Item2.CompareTo(a.Item2));

            int n = 0;
            double sum = 0;
            for (int i = 0; i < scored.Count && i < 6; i++)
            {
                var p = scored[i].Item1;
                try
                {
                    p.PriorityClass = ProcessPriorityClass.BelowNormal;
                    n++;
                    sum += scored[i].Item2;
                    details.Add(p.ProcessName + " " + scored[i].Item2.ToString("0") + "%");
                }
                catch { }
            }
            freedPct = (int)Math.Round(sum);
            foreach (var t in targets) { try { t.Item1.Dispose(); } catch { } }
            return n;
        }
    }

    // ============================== 开机启动 ==============================
    /// <summary>用 HKCU\...\Run 实现开机自启（免管理员，绿色免安装）。</summary>
    internal static class AutoStart
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ValName = "RadarNG";

        public static string ExePath
        {
            get
            {
                try
                {
                    var asm = System.Reflection.Assembly.GetEntryAssembly();
                    if (asm != null) return asm.Location;
                }
                catch { }
                try { return Process.GetCurrentProcess().MainModule.FileName; }
                catch { return null; }
            }
        }

        static string RegValue
        {
            get { return "\"" + ExePath + "\""; }
        }

        /// <summary>注册表里是否已有本程序的自启项。</summary>
        public static bool IsEnabled()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey))
                {
                    if (k == null) return false;
                    var v = k.GetValue(ValName) as string;
                    return !string.IsNullOrEmpty(v);
                }
            }
            catch { return false; }
        }

        /// <summary>写 / 删自启项，返回是否成功。</summary>
        public static bool Apply(bool on)
        {
            string exe = ExePath;
            if (string.IsNullOrEmpty(exe)) return false;
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (k == null) return false;
                    if (on) k.SetValue(ValName, RegValue, Microsoft.Win32.RegistryValueKind.String);
                    else if (k.GetValue(ValName) != null) k.DeleteValue(ValName, false);
                }
                return true;
            }
            catch { return false; }
        }

        /// <summary>启动时对齐：想让开就写（顺便修正被移动过的路径），想让关就删。</summary>
        public static void Sync(bool want)
        {
            try
            {
                if (!want) { Apply(false); return; }
                string exe = ExePath;
                if (string.IsNullOrEmpty(exe)) return;
                string cur = null;
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey))
                    if (k != null) cur = k.GetValue(ValName) as string;
                if (!string.Equals(cur, RegValue, StringComparison.OrdinalIgnoreCase)) Apply(true);
            }
            catch { }
        }
    }
}
