// Program.cs — 配置 / 入口 / 单实例唤出 / 电量后台线程（无托盘图标，退出走面板底部“关闭”）
using System;
using System.Collections.Generic;
using System.Globalization;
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
        public bool ShowTaskbar = false;
        public string Nic = null;
        public int RefreshMs = 1000;
        public float UiScale = 0f;      // 0=自动，1/1.25/1.5/2=手动倍率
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
                        case "show_taskbar": c.ShowTaskbar = B(v, c.ShowTaskbar); break;
                        case "nic": c.Nic = string.IsNullOrEmpty(v) ? null : v; break;
                        case "refresh_ms": c.RefreshMs = I(v, c.RefreshMs); break;
                        case "ui_scale": c.UiScale = F(v, c.UiScale); break;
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
        static float F(string s, float d)
        {
            float r;
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out r) ? r : d;
        }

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
                lines.Add("show_taskbar=" + ShowTaskbar);
                lines.Add("nic=" + (Nic ?? ""));
                lines.Add("refresh_ms=" + RefreshMs);
                lines.Add("ui_scale=" + UiScale.ToString("0.##", CultureInfo.InvariantCulture));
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
        // 单实例互斥名 / 二次启动唤醒事件名
        const string MutexName = "RadarNG_SingleInstance_7A3F";
        const string WakeName = "RadarNG_Wake_7A3F";

        [DllImport("shcore.dll")]
        static extern int SetProcessDpiAwareness(int value);
        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main(string[] args)
        {
            // 提权采集器角色：不参与单实例互斥，不开窗口
            if (args.Length >= 3 && args[0] == "--netmon")
            {
                int parent;
                if (int.TryParse(args[2], out parent)) NetMon.Run(args[1], parent);
                return;
            }

            bool created;
            using (var mutex = new Mutex(true, MutexName, out created))
            {
                if (!created)
                {
                    // 已经在跑：把那个窗口叫出来（没有托盘图标，不能静默退出，
                    // 否则用户会以为程序坏了或者自己消失了）
                    try
                    {
                        EventWaitHandle ev;
                        if (EventWaitHandle.TryOpenExisting(WakeName, out ev))
                        {
                            ev.Set();
                            ev.Dispose();
                        }
                    }
                    catch { }
                    return;
                }

                try { SetProcessDpiAwareness(2); }
                catch { try { SetProcessDPIAware(); } catch { } }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                Fonts.Load();

                // 开机自启对齐（路径被移动过时自动修正）
                var cfg0 = AppCfg.Load();
                UiScale.Factor = UiScale.Resolve(cfg0.UiScale);
                AutoStart.Sync(cfg0.AutoStart);

                var form = new BarForm();

                // 第二个实例（用户又双击了 exe）会 Set 这个事件，我们把窗口叫到前面
                var wake = new EventWaitHandle(false, EventResetMode.AutoReset, WakeName);
                var thWake = new Thread(delegate ()
                {
                    while (true)
                    {
                        try { wake.WaitOne(); } catch { break; }
                        try { form.BeginInvoke(new Action(delegate { form.WakeUp(); })); }
                        catch { }
                    }
                });
                thWake.IsBackground = true;
                thWake.Name = "radar-wake";
                thWake.Start();

                // 电量后台线程：状态机驱动，按状态决定下次间隔（充电 10s / 在线 60s / 失联 30s）
                // 插拔接收器（WM_DEVICECHANGE）和系统唤醒都会立刻打断等待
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
