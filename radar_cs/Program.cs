// Program.cs — 配置 / 入口 / 托盘 / 电量后台线程
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace Radar
{
    // ==================== 配置（ini，无第三方依赖） ====================
    internal class AppCfg
    {
        public int Theme = 0;
        public int Opacity = 100;
        public bool AlwaysOnTop = true;
        public bool LockPos = false;
        public bool EdgeCollapse = false;
        public bool ShowCpu = true;
        public bool ShowMem = true;
        public bool ShowNet = true;
        public bool ShowBattery = true;
        public bool AutoStart = true;
        public string Nic = null;
        public int RefreshMs = 1000;
        public int X = -1;
        public int Y = -1;

        static string Dir
        {
            get
            {
                string d = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RadarNG");
                try { if (!Directory.Exists(d)) Directory.CreateDirectory(d); } catch { }
                return d;
            }
        }

        static string FilePath { get { return Path.Combine(Dir, "config.ini"); } }

        public static AppCfg Load()
        {
            var c = new AppCfg();
            try
            {
                if (!File.Exists(FilePath)) return c;
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    int i = line.IndexOf('=');
                    if (i <= 0) continue;
                    string k = line.Substring(0, i).Trim();
                    string v = line.Substring(i + 1).Trim();
                    switch (k)
                    {
                        case "theme": c.Theme = I(v, c.Theme); break;
                        case "opacity": c.Opacity = I(v, c.Opacity); break;
                        case "always_on_top": c.AlwaysOnTop = B(v, c.AlwaysOnTop); break;
                        case "lock_pos": c.LockPos = B(v, c.LockPos); break;
                        case "edge_collapse": c.EdgeCollapse = B(v, c.EdgeCollapse); break;
                        case "show_cpu": c.ShowCpu = B(v, c.ShowCpu); break;
                        case "show_mem": c.ShowMem = B(v, c.ShowMem); break;
                        case "show_net": c.ShowNet = B(v, c.ShowNet); break;
                        case "show_battery": c.ShowBattery = B(v, c.ShowBattery); break;
                        case "auto_start": c.AutoStart = B(v, c.AutoStart); break;
                        case "nic": c.Nic = string.IsNullOrEmpty(v) ? null : v; break;
                        case "refresh_ms": c.RefreshMs = I(v, c.RefreshMs); break;
                        case "x": c.X = I(v, c.X); break;
                        case "y": c.Y = I(v, c.Y); break;
                    }
                }
            }
            catch { }
            return c;
        }

        static int I(string s, int d) { int r; return int.TryParse(s, out r) ? r : d; }
        static bool B(string s, bool d) { bool r; return bool.TryParse(s, out r) ? r : d; }

        public void Save()
        {
            try
            {
                var lines = new List<string>();
                lines.Add("theme=" + Theme);
                lines.Add("opacity=" + Opacity);
                lines.Add("always_on_top=" + AlwaysOnTop);
                lines.Add("lock_pos=" + LockPos);
                lines.Add("edge_collapse=" + EdgeCollapse);
                lines.Add("show_cpu=" + ShowCpu);
                lines.Add("show_mem=" + ShowMem);
                lines.Add("show_net=" + ShowNet);
                lines.Add("show_battery=" + ShowBattery);
                lines.Add("auto_start=" + AutoStart);
                lines.Add("nic=" + (Nic ?? ""));
                lines.Add("refresh_ms=" + RefreshMs);
                lines.Add("x=" + X);
                lines.Add("y=" + Y);
                File.WriteAllLines(FilePath, lines.ToArray());
            }
            catch { }
        }
    }

    // ==================== 程序入口 ====================
    internal static class Program
    {
        [DllImport("shcore.dll")]
        static extern int SetProcessDpiAwareness(int value);
        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        static NotifyIcon _tray;
        static Icon _icon;

        static Icon BuildIcon()
        {
            var bmp = new Bitmap(32, 32);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (var lg = new LinearGradientBrush(new Rectangle(0, 0, 32, 32),
                    ColorTranslator.FromHtml("#3482FF"), ColorTranslator.FromHtml("#5AA8FF"), 45f))
                    g.FillEllipse(lg, 1, 1, 30, 30);
                using (var pen = new Pen(Color.FromArgb(240, 255, 255, 255), 3.6f))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    g.DrawArc(pen, 9, 9, 14, 14, -90, 280);
                }
            }
            return Icon.FromHandle(bmp.GetHicon());
        }

        [STAThread]
        static void Main()
        {
            bool created;
            using (var mutex = new Mutex(true, "RadarNG_SingleInstance_7A3F", out created))
            {
                if (!created) return;

                try { SetProcessDpiAwareness(2); }
                catch { try { SetProcessDPIAware(); } catch { } }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                Fonts.Load();

                // 开机自启对齐（路径被移动过时自动修正）
                var cfg0 = AppCfg.Load();
                AutoStart.Sync(cfg0.AutoStart);

                var form = new BarForm();

                _icon = BuildIcon();
                _tray = new NotifyIcon();
                _tray.Icon = _icon;
                _tray.Text = "雷达";
                _tray.Visible = true;

                var menu = new ContextMenuStrip();
                menu.Items.Add("显示 / 隐藏", null, delegate
                {
                    if (form.Visible) form.Hide(); else { form.Show(); form.Activate(); }
                });
                menu.Items.Add("立即读电量", null, delegate
                {
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        bool present = false;
                        BatteryInfo bi = null;
                        try { bi = Logi.Read(out present); } catch { }
                        try { form.BatMon.Update(bi, present); form.BatWake.Set(); } catch { }
                        try { form.BeginInvoke(new Action(delegate { form.RefreshBatteryUi(); })); }
                        catch { }
                    });
                });
                menu.Items.Add("打开设置", null, delegate
                {
                    var dlg = new SettingsForm(form.Cfg, form);
                    var p = new Point(form.Left + form.Width, form.Top + form.Height);
                    dlg.ShowAt(p);
                });
                menu.Items.Add(new ToolStripSeparator());
                var mAuto = new ToolStripMenuItem("开机启动");
                mAuto.CheckOnClick = true;
                mAuto.Checked = form.Cfg.AutoStart;
                mAuto.Click += delegate
                {
                    form.Cfg.AutoStart = mAuto.Checked;
                    AutoStart.Apply(mAuto.Checked);
                    form.Cfg.Save();
                };
                menu.Items.Add(mAuto);
                menu.Items.Add("退出", null, delegate
                {
                    _tray.Visible = false;
                    Application.Exit();
                });
                _tray.ContextMenuStrip = menu;
                _tray.DoubleClick += delegate { form.Show(); form.Activate(); };

                // 电量后台线程：状态机驱动，按状态决定下次间隔（充电 10s / 在线 60s / 失联 30s）
                // 插拔接收器（WM_DEVICECHANGE）、系统唤醒、手动“立即读电量”都会立刻打断等待
                var th = new Thread(delegate ()
                {
                    bool first = true;
                    while (true)
                    {
                        BatteryInfo bi = null;
                        bool present = false;
                        try { bi = Logi.Read(out present); }
                        catch { }
                        try { form.BatMon.Update(bi, present); } catch { }
                        try { form.BeginInvoke(new Action(delegate { form.RefreshBatteryUi(); })); }
                        catch { }
                        TimeSpan delay = form.BatMon.NextDelay;
                        if (first) { delay = TimeSpan.FromMilliseconds(500); first = false; }
                        try { form.BatWake.Wait(delay); }
                        catch { Thread.Sleep(delay); }
                        form.BatWake.Reset();
                    }
                });
                th.IsBackground = true;
                th.Name = "radar-battery";
                th.Start();

                // 系统唤醒后立刻读一次（休眠期间设备状态多半已变）
                try
                {
                    Microsoft.Win32.SystemEvents.PowerModeChanged += delegate (object s2, Microsoft.Win32.PowerModeChangedEventArgs e2)
                    {
                        if (e2.Mode == Microsoft.Win32.PowerModes.Resume) form.BatWake.Set();
                    };
                }
                catch { }

                Application.Run(form);
            }
        }
    }
}
