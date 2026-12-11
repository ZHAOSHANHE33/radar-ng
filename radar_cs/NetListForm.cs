// NetListForm.cs — 双击流量槽打开的“按进程看网速”列表窗口
// 数据来自提权的 --netmon 子进程（ETW 采集），经命名管道每 500ms 推一次增量。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Radar
{
    internal class NetListForm : LayeredForm
    {
        const float BASE_W = 520f, BASE_H = 400f;
        const float TITLE_H = 38f, HEAD_H = 28f, FOOT_H = 28f, ROW_H = 24f;
        static readonly float[] COLW = { 148f, 82f, 82f, 94f, 94f };
        static readonly string[] COLS = { "进程", "下载", "上传", "累计下载", "累计上传" };

        class Row
        {
            public int Pid;
            public string Name;
            public Image Icon;
            public long D, U, DT, UT;
        }

        readonly BarForm _owner;
        readonly Theme _t;
        readonly System.Windows.Forms.Timer _timer = new System.Windows.Forms.Timer();
        readonly object _lock = new object();

        NamedPipeClientStream _client;
        Thread _reader;
        Process _collector;
        string _status = "正在连接";

        readonly Dictionary<int, long> _curD = new Dictionary<int, long>();
        readonly Dictionary<int, long> _curU = new Dictionary<int, long>();
        readonly Dictionary<int, long> _totD = new Dictionary<int, long>();
        readonly Dictionary<int, long> _totU = new Dictionary<int, long>();
        readonly Dictionary<int, string> _names = new Dictionary<int, string>();
        readonly Dictionary<int, Image> _icons = new Dictionary<int, Image>();
        readonly List<Row> _rows = new List<Row>();
        readonly List<RectangleF> _colR = new List<RectangleF>();

        int _sort = 1;
        bool _desc = true;
        int _scroll;
        int _hover = -1;
        bool _showSys;
        RectangleF _closeR, _sysR;

        public NetListForm(BarForm owner, Theme t)
        {
            _owner = owner;
            _t = t;
            Text = "进程网速";
            TopMost = owner.Cfg.AlwaysOnTop;
            _timer.Interval = 1000;
            _timer.Tick += delegate { Tick(); };
        }

        public void ShowAt(Point near)
        {
            EnsureSize(BASE_W, BASE_H, 0, 0);
            var wa = Screen.FromPoint(near).WorkingArea;
            int x = Math.Min(near.X, wa.Right - Width);
            int y = Math.Min(near.Y, wa.Bottom - Height);
            if (x < wa.Left) x = wa.Left;
            if (y < wa.Top) y = wa.Top;
            Location = new Point(x, y);
            Show();
            Render();
            _timer.Start();
            StartCollector();
        }

        static string FmtTotal(long b)
        {
            if (b < 1024L) return b.ToString() + " B";
            if (b < 1048576L) return (b / 1024.0).ToString("0.#") + " KB";
            if (b < 1073741824L) return (b / 1048576.0).ToString("0.##") + " MB";
            return (b / 1073741824.0).ToString("0.##") + " GB";
        }

        static bool IsSystem(int pid, string name)
        {
            if (pid <= 4) return true;
            string n = (name ?? "").ToLowerInvariant();
            return n == "system" || n == "idle" || n == "dwm" || n == "csrss" ||
                   n == "svchost" || n == "services" || n == "lsass" || n == "wininit" ||
                   n == "winlogon" || n == "registry" || n == "smss" || n == "fontdrvhost";
        }

        string NameOf(int pid)
        {
            string n;
            if (_names.TryGetValue(pid, out n)) return n;
            try
            {
                var p = Process.GetProcessById(pid);
                n = p.ProcessName;
                try
                {
                    string path = p.MainModule.FileName;
                    var ic = Icon.ExtractAssociatedIcon(path);
                    if (ic != null) { _icons[pid] = ic.ToBitmap(); ic.Dispose(); }
                }
                catch { }
            }
            catch { n = "进程 " + pid; }
            _names[pid] = n;
            return n;
        }

        void StartCollector()
        {
            string pipe = "RadarNGNet_" + Guid.NewGuid().ToString("N").Substring(0, 12);
            try
            {
                var psi = new ProcessStartInfo(Application.ExecutablePath);
                psi.Arguments = "--netmon " + pipe + " " + Process.GetCurrentProcess().Id;
                psi.Verb = "runas";                 // 只在这里弹一次 UAC，主程序始终不提权
                psi.UseShellExecute = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                _collector = Process.Start(psi);
                _status = "正在连接";
            }
            catch
            {
                _status = "已取消";                // 子集字体里没有“提权”二字，用“已取消”
                Render();
                return;
            }

            var th = new Thread(delegate ()
            {
                try
                {
                    _client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut);
                    _client.Connect(60000);   // UAC 弹窗可能要等一会儿
                    var br = new StreamReader(_client, Encoding.UTF8);
                    string line;
                    while ((line = br.ReadLine()) != null)
                    {
                        if (line.Length == 0) continue;
                        if (line.StartsWith("ERR|"))
                        {
                            SetStatus(line.Substring(4));
                            continue;
                        }
                        if (line == "KEEPALIVE") continue;
                        string[] p = line.Split('|');
                        if (p.Length < 5) continue;
                        int pid; long du, dd, tu, td;
                        if (!int.TryParse(p[0], out pid)) continue;
                        if (!long.TryParse(p[1], out du)) continue;
                        if (!long.TryParse(p[2], out dd)) continue;
                        if (!long.TryParse(p[3], out tu)) continue;
                        if (!long.TryParse(p[4], out td)) continue;
                        lock (_lock)
                        {
                            long v;
                            _curU.TryGetValue(pid, out v); _curU[pid] = v + du;
                            _curD.TryGetValue(pid, out v); _curD[pid] = v + dd;
                            _totU[pid] = tu; _totD[pid] = td;
                        }
                    }
                    SetStatus("采集器已断开");
                }
                catch { SetStatus("采集器已断开"); }
            });
            th.IsBackground = true;
            th.Start();
            _reader = th;
        }

        void SetStatus(string s)
        {
            _status = s;
            try { BeginInvoke(new Action(Render)); } catch { }
        }

        void Tick()
        {
            lock (_lock)
            {
                _rows.Clear();
                foreach (var kv in _totD)
                {
                    int pid = kv.Key;
                    long d, u, td, tu;
                    _curD.TryGetValue(pid, out d);
                    _curU.TryGetValue(pid, out u);
                    _totD.TryGetValue(pid, out td);
                    _totU.TryGetValue(pid, out tu);
                    _curD[pid] = 0;
                    _curU[pid] = 0;
                    string name = NameOf(pid);
                    if (!_showSys && IsSystem(pid, name)) continue;
                    Image ic;
                    _icons.TryGetValue(pid, out ic);
                    _rows.Add(new Row { Pid = pid, Name = name, Icon = ic, D = d, U = u, DT = td, UT = tu });
                }

                _rows.Sort(delegate (Row a, Row b)
                {
                    int c;
                    switch (_sort)
                    {
                        case 0: c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); break;
                        case 1: c = a.D.CompareTo(b.D); break;
                        case 2: c = a.U.CompareTo(b.U); break;
                        case 3: c = a.DT.CompareTo(b.DT); break;
                        default: c = a.UT.CompareTo(b.UT); break;
                    }
                    return _desc ? -c : c;
                });
            }
            Render();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _timer.Stop();
            try { if (_client != null && _client.IsConnected) { _client.WriteByte((byte)'X'); _client.Flush(); } } catch { }
            try { if (_client != null) _client.Dispose(); } catch { }
            foreach (var kv in _icons) { try { kv.Value.Dispose(); } catch { } }
            base.OnFormClosed(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            int vis = (int)Math.Floor((BASE_H - TITLE_H - HEAD_H - FOOT_H) / ROW_H);
            int max = Math.Max(0, _rows.Count - vis);
            _scroll += e.Delta > 0 ? -2 : 2;
            if (_scroll < 0) _scroll = 0;
            if (_scroll > max) _scroll = max;
            Render();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            float s = S;
            int row = -1;
            float top = (TITLE_H + HEAD_H) * s;
            if (e.Y >= top)
                row = (int)Math.Floor((e.Y - top) / (ROW_H * s)) + _scroll;
            if (row != _hover && row >= 0 && row < _rows.Count)
            {
                _hover = row;
                Render();
            }
            else if (row < 0 && _hover != -1) { _hover = -1; Render(); }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;
            if (_closeR.Contains(e.X, e.Y)) { Close(); return; }
            if (_sysR.Contains(e.X, e.Y)) { _showSys = !_showSys; Tick(); return; }
            for (int i = 0; i < _colR.Count; i++)
            {
                if (_colR[i].Contains(e.X, e.Y))
                {
                    if (_sort == i) _desc = !_desc;
                    else { _sort = i; _desc = i != 0; }
                    Tick();
                    return;
                }
            }
        }

        void Render()
        {
            if (Canvas == null) EnsureSize(BASE_W, BASE_H, 0, 0);
            float s = S;
            using (var g = Graphics.FromImage(Canvas))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                var card = new RectangleF(0, 0, Canvas.Width, Canvas.Height);
                Dw.SoftShadow(g, card, 14f * s, 4, 2.2f * s, Color.FromArgb(70, 45, 85, 145));
                Dw.Card(g, card, _t, 14f * s);

                var fTitle = Fonts.Get(12f * s, true);
                var fHead = Fonts.Get(10f * s);
                var fCell = Fonts.Get(10.5f * s);

                float pad = 10f * s;
                Dw.Text(g, "进程网速", fTitle, _t.Title,
                    new RectangleF(pad, 0, 120f * s, TITLE_H * s),
                    StringAlignment.Near, StringAlignment.Center);
                Dw.Text(g, _status, fHead, _t.Sub,
                    new RectangleF(96f * s, 0, 220f * s, TITLE_H * s),
                    StringAlignment.Near, StringAlignment.Center);

                _closeR = new RectangleF(Canvas.Width - 38f * s, 8f * s, 28f * s, 22f * s);
                using (var p = Dw.Pill(_closeR))
                using (var br = new SolidBrush(Color.FromArgb(40, _t.Sub.R, _t.Sub.G, _t.Sub.B)))
                    g.FillPath(br, p);
                Dw.Text(g, "退出", fHead, _t.Sub, _closeR,
                    StringAlignment.Center, StringAlignment.Center);

                // 列头
                _colR.Clear();
                float cx = pad;
                for (int i = 0; i < COLW.Length; i++)
                {
                    var r = new RectangleF(cx, TITLE_H * s, COLW[i] * s, HEAD_H * s);
                    _colR.Add(r);
                    string label = COLS[i] + (_sort == i ? (_desc ? " ↓" : " ↑") : "");
                    Dw.Text(g, label, fHead, _t.Sub, r,
                        i == 0 ? StringAlignment.Near : StringAlignment.Center,
                        StringAlignment.Center);
                    cx += COLW[i] * s;
                }
                using (var pen = new Pen(_t.Line, 1f))
                    g.DrawLine(pen, pad, (TITLE_H + HEAD_H) * s, Canvas.Width - pad, (TITLE_H + HEAD_H) * s);

                // 数据行
                int visRows = (int)Math.Floor((BASE_H - TITLE_H - HEAD_H - FOOT_H) / ROW_H);
                float top = (TITLE_H + HEAD_H) * s;
                for (int k = 0; k < visRows && k + _scroll < _rows.Count; k++)
                {
                    Row row = _rows[k + _scroll];
                    var rr = new RectangleF(pad, top + k * ROW_H * s, (BASE_W - 2 * 10f) * s, ROW_H * s);
                    if (k + _scroll == _hover)
                        using (var br = new SolidBrush(Color.FromArgb(28, _t.Sub.R, _t.Sub.G, _t.Sub.B)))
                            g.FillRectangle(br, rr);

                    float tx = rr.Left;
                    if (row.Icon != null)
                    {
                        try { g.DrawImage(row.Icon, tx, rr.Top + 4f * s, 16f * s, 16f * s); } catch { }
                    }
                    Dw.Text(g, row.Name, fCell, _t.Title,
                        new RectangleF(tx + 20f * s, rr.Top, 126f * s, rr.Height),
                        StringAlignment.Near, StringAlignment.Center);
                    tx += COLW[0] * s;

                    string[] vals =
                    {
                        NetStat.Fmt(row.D), NetStat.Fmt(row.U),
                        FmtTotal(row.DT), FmtTotal(row.UT)
                    };
                    for (int i = 1; i < COLW.Length; i++)
                    {
                        Dw.Text(g, vals[i - 1], fCell, i == 1 ? _t.Title : _t.Sub,
                            new RectangleF(tx, rr.Top, COLW[i] * s, rr.Height),
                            StringAlignment.Center, StringAlignment.Center);
                        tx += COLW[i] * s;
                    }
                }
                if (_rows.Count == 0)
                    Dw.Text(g, "暂无数据", fCell, _t.Sub,
                        new RectangleF(pad, top, 480f * s, 120f * s),
                        StringAlignment.Center, StringAlignment.Center);

                // 底部：显示系统进程
                float fy = Canvas.Height - FOOT_H * s;
                using (var pen = new Pen(_t.Line, 1f))
                    g.DrawLine(pen, pad, fy, Canvas.Width - pad, fy);
                _sysR = new RectangleF(pad, fy + 5f * s, 13f * s, 13f * s);
                using (var pen = new Pen(_t.Sub, 1f))
                    g.DrawRectangle(pen, _sysR.Left, _sysR.Top, _sysR.Width, _sysR.Height);
                if (_showSys)
                    using (var br = new SolidBrush(_t.Accent0))
                        g.FillRectangle(br, _sysR.Left + 3f, _sysR.Top + 3f, _sysR.Width - 6f, _sysR.Height - 6f);
                Dw.Text(g, "显示系统进程", fHead, _t.Title,
                    new RectangleF(pad + 19f * s, fy, 130f * s, FOOT_H * s),
                    StringAlignment.Near, StringAlignment.Center);
                Dw.Text(g, "点流量段可再开", fHead, _t.Sub,
                    new RectangleF(180f * s, fy, 300f * s, FOOT_H * s),
                    StringAlignment.Near, StringAlignment.Center);
                Push();
            }
        }
    }
}
