// 软媒系统雷达 · 罗技电量挂件
// 不动原版 exe 一个字节：按窗口类名找到软媒雷达，创建一个置顶/透明/鼠标穿透的分层窗口，
// 实时跟随并在其右侧画一个与原版 CPU/内存 同风格的圆角电量格。
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace BatteryOverlay
{
    internal static class Win32
    {
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; public POINT(int x, int y) { X = x; Y = y; } }
        [StructLayout(LayoutKind.Sequential)] public struct SIZE { public int CX, CY; public SIZE(int w, int h) { CX = w; CY = h; } }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] public struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAPINFOHEADER
        {
            public uint biSize;
            public int biWidth, biHeight;
            public ushort biPlanes, biBitCount;
            public uint biCompression, biSizeImage;
            public int biXPelsPerMeter, biYPelsPerMeter;
            public uint biClrUsed, biClrImportant;
        }
        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAPINFO { public BITMAPINFOHEADER bmiHeader; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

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
        [DllImport("gdi32.dll", SetLastError = true)]
        public static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO bmi, uint usage,
            out IntPtr ppvBits, IntPtr hSection, uint offset);
        [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
    }

    internal class OverlayForm : Form
    {
        const string TARGET_CLASS = "pcmaster_sysradar_flowwindow";

        static void OverlayDiag(string s)
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RadarNG");
                Directory.CreateDirectory(dir);
                string f = Path.Combine(dir, "overlay.log");
                var fi = new FileInfo(f);
                if (fi.Exists && fi.Length > 60000) File.WriteAllText(f, "");
                File.AppendAllText(f, DateTime.Now.ToString("HH:mm:ss") + " " + s + Environment.NewLine);
            }
            catch { }
        }

        readonly BatteryMonitor _mon = new BatteryMonitor();
        readonly object _lock = new object();
        int? _shownPct;
        bool _charging;
        BatState _state;

        System.Windows.Forms.Timer _follow;
        IntPtr _target = IntPtr.Zero;
        IntPtr _screenDc, _memDc;
        IntPtr _dib = IntPtr.Zero, _dibBits = IntPtr.Zero, _dibOld = IntPtr.Zero;
        int _dibW = -1, _dibH = -1;

        public OverlayForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            // 不用 TransparencyKey / BackColor：走 UpdateLayeredWindow 的 per-pixel alpha。
            TopMost = true;
            AutoScaleMode = AutoScaleMode.None;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                const int WS_EX_LAYERED = 0x80000;
                const int WS_EX_TRANSPARENT = 0x20;
                const int WS_EX_TOOLWINDOW = 0x80;
                const int WS_EX_NOACTIVATE = 0x08000000;
                const int WS_EX_TOPMOST = 0x8;
                cp.ExStyle |= WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST;
                return cp;
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnPaint(PaintEventArgs e) { }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            _screenDc = Win32.GetDC(IntPtr.Zero);
            _memDc = Win32.CreateCompatibleDC(_screenDc);

            var t = new Thread(() =>
            {
                while (true)
                {
                    bool present = false;
                    BatteryInfo bi = null;
                    try { bi = Logi.Read(out present); } catch (Exception ex) { OverlayDiag("读取异常: " + ex.Message); }
                    lock (_lock)
                    {
                        _mon.Update(bi, present);
                        _shownPct = _mon.Percent;
                        _charging = _mon.Charging;
                        _state = _mon.State;
                    }
                    OverlayDiag(bi == null
                        ? "未读到 (present=" + present + ", state=" + _mon.State + ")"
                        : "读到 " + _shownPct + "% " + bi.Source + " " + bi.Name + " state=" + _mon.State);
                    Thread.Sleep(_mon.NextDelay);
                }
            });
            t.IsBackground = true;
            t.Start();

            _follow = new System.Windows.Forms.Timer();
            _follow.Interval = 150;
            _follow.Tick += FollowTick;
            _follow.Start();
        }

        void FollowTick(object sender, EventArgs e)
        {
            if (_target == IntPtr.Zero || !Win32.IsWindowVisible(_target))
                _target = Win32.FindWindow(TARGET_CLASS, null);
            if (_target == IntPtr.Zero) return;

            Win32.RECT r;
            if (!Win32.GetWindowRect(_target, out r)) return;
            int h = r.Bottom - r.Top;
            int w = r.Right - r.Left;
            if (h < 20 || h > 400 || w < 20) return; // 收成细条/异常则不画

            int cell = h;
            // 紧贴软媒窗口右边缘，y 完全一致；不再留 gap，也不在绘制里留 pad。
            int x = r.Right;
            int y = r.Top;

            // 强制保持最顶层：软媒雷达自身置顶，重绘/焦点切换后 WinForms 的 TopMost 可能掉层。
            Win32.SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);

            int pct; bool charging; BatState state;
            lock (_lock) { pct = _shownPct ?? -1; charging = _charging; state = _state; }

            if (_dibW != cell || _dibH != cell) AllocDib(cell);
            using (var bmp = new Bitmap(cell, cell, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                DrawCell(bmp, cell, pct, charging, state);
                BlitToDib(bmp, cell);
            }
            PushLayered(x, y, cell, cell);
        }

        void AllocDib(int c)
        {
            if (_dib != IntPtr.Zero) { Win32.SelectObject(_memDc, _dibOld); Win32.DeleteObject(_dib); }
            var bi = new Win32.BITMAPINFO();
            bi.bmiHeader.biSize = 40;
            bi.bmiHeader.biWidth = c;
            bi.bmiHeader.biHeight = -c;              // top-down，和 GDI+ Bitmap 行序一致
            bi.bmiHeader.biPlanes = 1;
            bi.bmiHeader.biBitCount = 32;
            bi.bmiHeader.biCompression = 0;          // BI_RGB
            bi.bmiHeader.biSizeImage = (uint)(c * 4 * c);
            _dib = Win32.CreateDIBSection(_screenDc, ref bi, 0, out _dibBits, IntPtr.Zero, 0);
            _dibOld = Win32.SelectObject(_memDc, _dib);
            _dibW = c; _dibH = c;
            OverlayDiag("分配 DIB " + c + "x" + c + " ptr=" + (_dibBits != IntPtr.Zero));
        }

        void BlitToDib(Bitmap bmp, int c)
        {
            if (_dibBits == IntPtr.Zero) return;
            var data = bmp.LockBits(new Rectangle(0, 0, c, c), System.Drawing.Imaging.ImageLockMode.ReadOnly,
                System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                int stride = c * 4;
                var row = new byte[stride];
                for (int y = 0; y < c; y++)
                {
                    Marshal.Copy(new IntPtr(data.Scan0.ToInt64() + (long)y * data.Stride), row, 0, stride);
                    Marshal.Copy(row, 0, new IntPtr(_dibBits.ToInt64() + (long)y * stride), stride);
                }
            }
            finally { bmp.UnlockBits(data); }
        }

        void PushLayered(int x, int y, int w, int h)
        {
            if (!IsHandleCreated || _dib == IntPtr.Zero) return;
            var pptDst = new Win32.POINT(x, y);
            var psize = new Win32.SIZE(w, h);
            var pptSrc = new Win32.POINT(0, 0);
            var blend = new Win32.BLENDFUNCTION
            {
                BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1
            };
            bool ok = Win32.UpdateLayeredWindow(Handle, _screenDc, ref pptDst, ref psize,
                _memDc, ref pptSrc, 0, ref blend, 2); // ULW_ALPHA
            if (!ok) OverlayDiag("UpdateLayeredWindow 失败 err=" + Marshal.GetLastWin32Error());
        }

        void DrawCell(Bitmap bmp, int c, int pct, bool charging, BatState state)
        {
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

                Color fill;
                if (state == BatState.NoReceiver || state == BatState.Off || state == BatState.Sleeping)
                    fill = Color.FromArgb(255, 150, 158, 168);
                else if (charging)
                    fill = Color.FromArgb(255, 121, 187, 39);
                else if (pct >= 0 && pct <= 10)
                    fill = Color.FromArgb(255, 224, 68, 58);
                else if (pct >= 0 && pct <= 20)
                    fill = Color.FromArgb(255, 245, 166, 35);
                else
                    fill = Color.FromArgb(255, 57, 179, 214);

                // 与原版格子同尺寸同边界：铺满整格，不内缩。
                int pad = 0;
                float radius = c * 0.14f;
                var rect = new RectangleF(0, 0, c - 1, c - 1);
                using (var path = RoundRect(rect, radius))
                using (var br = new SolidBrush(fill))
                    g.FillPath(br, path);

                string label = "电量";
                string val = pct < 0 ? "--" : pct + "%";
                using (var fLabel = new Font("Microsoft YaHei", c * 0.28f, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var fVal = new Font("Microsoft YaHei", c * 0.29f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var wbr = new SolidBrush(Color.White))
                {
                    var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    g.DrawString(label, fLabel, wbr, new RectangleF(rect.X, rect.Y, rect.Width, rect.Height * 0.46f), sf);
                    g.DrawString(val, fVal, wbr, new RectangleF(rect.X, rect.Y + rect.Height * 0.48f, rect.Width, rect.Height * 0.50f), sf);
                }

                if (charging && pct < 99)
                {
                    float s = c * 0.15f;
                    float cx = rect.Right - s * 0.9f, cy = rect.Top + s * 0.9f;
                    PointF[] bolt = {
                        new PointF(cx, cy - s), new PointF(cx - s*0.55f, cy + s*0.1f),
                        new PointF(cx - s*0.05f, cy + s*0.1f), new PointF(cx - s*0.35f, cy + s),
                        new PointF(cx + s*0.6f, cy - s*0.15f), new PointF(cx + s*0.05f, cy - s*0.15f)
                    };
                    using (var br = new SolidBrush(Color.FromArgb(255, 255, 236, 120)))
                        g.FillPolygon(br, bolt);
                }
            }
        }

        static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = radius * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        protected override void Dispose(bool disposing)
        {
            if (_follow != null) { _follow.Stop(); _follow.Dispose(); }
            if (_dib != IntPtr.Zero) { Win32.SelectObject(_memDc, _dibOld); Win32.DeleteObject(_dib); }
            if (_memDc != IntPtr.Zero) Win32.DeleteDC(_memDc);
            if (_screenDc != IntPtr.Zero) Win32.ReleaseDC(IntPtr.Zero, _screenDc);
            base.Dispose(disposing);
        }
    }

    internal static class Program
    {
        [STAThread]
        static void Main()
        {
            try { Win32.SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { } // PerMonitorV2
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new OverlayForm());
        }
    }
}
