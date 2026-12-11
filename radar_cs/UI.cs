// UI.cs — 分层窗口基类 / 悬浮条 / 设置面板（全部 GDI+ 自绘）
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace Radar
{
    // ==================== 每像素透明的分层窗口 ====================
    internal class LayeredForm : Form
    {
        protected Bitmap Canvas;
        protected byte GlobalAlpha = 255;

        public LayeredForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            SetStyle(ControlStyles.Opaque, true);
            SetStyle(ControlStyles.OptimizedDoubleBuffer, false);
            BackColor = Color.Black;
        }

        // DPI 缩放之外再乘界面倍率：4K@100% 时 DPI 仍是 96，需要额外放大
        protected float S { get { return DeviceDpi / 96f * UiScale.Factor; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00080000;   // WS_EX_LAYERED
                // 默认当工具窗（不进 Alt+Tab / 任务栏）；勾了“在任务栏显示”换回普通窗，
                // 否则一旦窗口跑到屏幕外就只能去任务管理器杀进程。
                if (ShowInTaskbar) cp.ExStyle |= 0x00040000;   // WS_EX_APPWINDOW
                else cp.ExStyle |= 0x00000080;                 // WS_EX_TOOLWINDOW
                return cp;
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnPaint(PaintEventArgs e) { }

        protected void NewCanvas(int w, int h)
        {
            if (w <= 0 || h <= 0) return;
            if (Canvas == null || Canvas.Width != w || Canvas.Height != h)
            {
                if (Canvas != null) Canvas.Dispose();
                Canvas = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                ClientSize = new Size(w, h);
            }
        }

        protected void EnsureSize(float baseW, float baseH, float padX, float padY)
        {
            NewCanvas((int)Math.Round((baseW + padX) * S),
                      (int)Math.Round((baseH + padY) * S));
        }

        protected void Push()
        {
            if (Canvas == null || !IsHandleCreated) return;

            IntPtr screenDc = Nat.GetDC(IntPtr.Zero);
            IntPtr memDc = Nat.CreateCompatibleDC(screenDc);
            IntPtr hBmp = Canvas.GetHbitmap(Color.FromArgb(0));
            IntPtr old = Nat.SelectObject(memDc, hBmp);
            try
            {
                var size = new Nat.SIZE(Canvas.Width, Canvas.Height);
                var src = new Nat.POINT(0, 0);
                var dst = new Nat.POINT(Left, Top);
                var blend = new Nat.BLENDFUNCTION
                {
                    BlendOp = 0, BlendFlags = 0,
                    SourceConstantAlpha = GlobalAlpha, AlphaFormat = 1
                };
                Nat.UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc,
                    ref src, 0, ref blend, 2 /*ULW_ALPHA*/);
            }
            finally
            {
                Nat.SelectObject(memDc, old);
                Nat.DeleteObject(hBmp);
                Nat.DeleteDC(memDc);
                Nat.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (Canvas == null) NewCanvas(Width, Height);
        }
    }

    // ==================== 点击反馈气泡 ====================
    /// <summary>
    /// 白色圆角气泡 + 朝下（或朝上）小三角，尖角对准被点的槽位。
    /// 独立分层窗口 + WS_EX_NOACTIVATE：弹出不抢焦点，不进任务栏/Alt+Tab。
    /// 复用同一个实例，连点只换文案与位置，动画重新计时。
    /// </summary>
    internal class ToastForm : LayeredForm
    {
        const int IN_MS = 90, HOLD_MS = 1700, OUT_MS = 240;

        string _l1 = "", _l2 = "";
        float _ptrX, _bodyH, _ptrH, _s = 1f;
        bool _ptrUp;                 // true = 气泡在条下方，三角朝上
        Theme _t;
        int _phase;                  // 0 淡入 / 1 停留 / 2 淡出 / 3 已隐藏
        DateTime _t0;
        readonly Timer _anim = new Timer();

        public ToastForm()
        {
            TopMost = true;
            _anim.Interval = 16;
            _anim.Tick += delegate { AnimTick(); };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x08000000;      // WS_EX_NOACTIVATE
                return cp;
            }
        }

        /// <summary>
        /// anchorX：三角尖的屏幕 x；barTop/barBottom：悬浮条卡片的屏幕上下边（不含阴影外的区域）。
        /// </summary>
        public void Popup(string l1, string l2, Theme t, float s, int anchorX,
                          int barTop, int barBottom, Rectangle scr)
        {
            _s = s; _t = t; _l1 = l1; _l2 = l2;
            _bodyH = 48f * s;
            _ptrH = 7f * s;

            SizeF m1, m2;
            using (var bmp = new Bitmap(4, 4))
            using (var gg = Graphics.FromImage(bmp))
            {
                gg.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                m1 = Dw.Measure(gg, l1, Fonts.Get(12.5f * s, true));
                m2 = Dw.Measure(gg, l2, Fonts.Get(9.5f * s));
            }
            float cw = Math.Max(m1.Width, m2.Width) + 28f * s;
            if (cw < 88f * s) cw = 88f * s;

            int w = (int)Math.Ceiling(cw);
            int h = (int)Math.Ceiling(_bodyH + _ptrH);

            bool first = !Visible || _phase >= 3;
            int gap = (int)Math.Round(6f * s);

            int top = barTop - gap - h;
            _ptrUp = false;
            if (top < scr.Top + gap) { top = barBottom + gap; _ptrUp = true; }

            int left = anchorX - w / 2;
            int minL = scr.Left + gap, maxL = scr.Right - gap - w;
            if (left < minL) left = minL;
            if (left > maxL) left = maxL;

            _ptrX = anchorX - left;
            float lim = 13f * s;
            if (_ptrX < lim) _ptrX = lim;
            if (_ptrX > w - lim) _ptrX = w - lim;

            NewCanvas(w, h);
            Location = new Point(left, top);
            if (!Visible) Show();          // 必须先建句柄，Push() 才会真正推送
            Render();

            _phase = first ? 0 : 1;
            _t0 = DateTime.Now;
            GlobalAlpha = first ? (byte)150 : (byte)255;
            Push();
            _anim.Stop();
            _anim.Start();
        }

        void AnimTick()
        {
            double ms = (DateTime.Now - _t0).TotalMilliseconds;
            if (_phase == 0)
            {
                double k = Math.Min(1.0, ms / IN_MS);
                GlobalAlpha = (byte)(150 + 105 * k);
                Push();
                if (k >= 1.0) { _phase = 1; _t0 = DateTime.Now; GlobalAlpha = 255; }
            }
            else if (_phase == 1)
            {
                if (ms >= HOLD_MS) { _phase = 2; _t0 = DateTime.Now; }
            }
            else if (_phase == 2)
            {
                double k = Math.Min(1.0, ms / OUT_MS);
                GlobalAlpha = (byte)(255 * (1.0 - k));
                Push();
                if (k >= 1.0)
                {
                    _phase = 3;
                    _anim.Stop();
                    Hide();
                    GlobalAlpha = 255;
                }
            }
        }

        /// <summary>DrawString 默认按格式串排版、右侧会多算一点留白，居中会偏左；这里用 Typographic 精确居中。</summary>
        void CenterText(Graphics g, string str, Font f, Color c, RectangleF r)
        {
            using (var sf = new StringFormat(StringFormat.GenericTypographic))
            using (var br = new SolidBrush(c))
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                sf.FormatFlags |= StringFormatFlags.NoWrap;
                g.DrawString(str, f, br, r, sf);
            }
        }

        void Render()
        {
            if (Canvas == null) return;
            float s = _s;
            using (var g = Graphics.FromImage(Canvas))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                var body = _ptrUp
                    ? new RectangleF(0, _ptrH, Canvas.Width, _bodyH)
                    : new RectangleF(0, 0, Canvas.Width, _bodyH);

                Color fill = _t.Dark ? Color.FromArgb(253, 37, 44, 56) : Color.FromArgb(253, 255, 255, 255);
                Color line = _t.Dark ? Color.FromArgb(110, 255, 255, 255) : Color.FromArgb(255, 220, 228, 240);

                using (var p = Dw.RoundRect(body, 9f * s))
                using (var br = new SolidBrush(fill))
                    g.FillPath(br, p);
                using (var p = Dw.RoundRect(body, 9f * s))
                using (var pen = new Pen(line, 1f))
                    g.DrawPath(pen, p);

                float baseY = _ptrUp ? body.Top + 0.5f : body.Bottom - 0.5f;
                float tipY = _ptrUp ? body.Top - _ptrH : body.Bottom + _ptrH;
                var tri = new PointF[]
                {
                    new PointF(_ptrX - 6.5f * s, baseY),
                    new PointF(_ptrX + 6.5f * s, baseY),
                    new PointF(_ptrX, tipY),
                };
                using (var br = new SolidBrush(fill))
                    g.FillPolygon(br, tri);
                using (var pen = new Pen(line, 1f))
                {
                    g.DrawLine(pen, tri[0], tri[2]);
                    g.DrawLine(pen, tri[2], tri[1]);
                }

                var f1 = Fonts.Get(12.5f * s, true);
                var f2 = Fonts.Get(9.5f * s);
                CenterText(g, _l1, f1, _t.Title,
                    new RectangleF(body.Left, body.Top + 6f * s, body.Width, 18f * s));
                CenterText(g, _l2, f2, _t.Sub,
                    new RectangleF(body.Left, body.Top + 24f * s, body.Width, 13f * s));
            }
        }
    }

    // ==================== 悬浮条 ====================
    internal class BarForm : LayeredForm
    {
        // 96 DPI 基准尺寸（宽度由内容动态计算）
        const float CARD_H = 42f;
        const float PAD_L = 9f, PAD_R = 7f;
        const float SEG_GAP = 7f;              // 竖线两侧留白
        const float RING_D = 30f;              // 电量环直径（精修版更轻量）
        const float SHADOW_L = 7f, SHADOW_T = 6f, SHADOW_R = 7f, SHADOW_B = 9f;

        float _cardW = 200f;                   // 实际卡片宽度（设备像素）
        float _slotCpu, _slotMem, _slotNet;    // 各区块固定槽宽（设备像素）

        public AppCfg Cfg;
        public Theme T;
        string _nicCfg;        // 已生效的网卡配置，避免每次重绘都重扫网卡列表
        readonly NetStat _net = new NetStat();
        readonly Timer _timer = new Timer();
        readonly ToolTip _tip = new ToolTip();

        // 电量状态机（在线 / 充电 / 休眠 / 关闭 / 无接收器）
        readonly BatteryMonitor _batMon = new BatteryMonitor();
        public BatteryMonitor BatMon { get { return _batMon; } }
        /// <summary>插拔接收器 / 系统唤醒时置位，让电量线程立刻读一次。</summary>
        public readonly System.Threading.ManualResetEventSlim BatWake =
            new System.Threading.ManualResetEventSlim(false);

        float _cpu, _mem;
        double _memUsed, _memTotal;
        Point _drag;
        bool _dragging;

        ToastForm _toast;                      // 点击反馈气泡（复用同一个窗口，不抢焦点）

        // 可点击区域
        RectangleF _hitCpu, _hitMem, _hitNet;
        bool _hitCpuOn, _hitMemOn, _hitNetOn;
        NetListForm _netForm;                  // 双击流量段打开的进程网速列表

        // 贴边收起
        const float STRIP_W = 8f;              // 收起后露出的宽度
        bool _collapsed, _docked, _dockLeftD;
        Rectangle _dockScr;
        int _outTicks;
        readonly Timer _hover = new Timer();

        public BarForm()
        {
            Cfg = AppCfg.Load();
            T = Theme.Get(Cfg.Theme);
            Text = "雷达";
            TopMost = Cfg.AlwaysOnTop;
            ShowInTaskbar = Cfg.ShowTaskbar;
            if (Cfg.ShowTaskbar) { try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { } }

            if (!string.IsNullOrEmpty(Cfg.Nic)) _net.NicName = Cfg.Nic;
            else _net.AutoPick();

            _timer.Interval = Math.Max(400, Cfg.RefreshMs);
            _timer.Tick += delegate
            {
                Sample();
                Render();
            };
            _timer.Start();

            _hover.Interval = 150;
            _hover.Tick += delegate { HoverTick(); };
            _hover.Start();

            Sample();
        }

        // ---------------- 贴边收起 ----------------
        float ComputeCardW()
        {
            using (var bmp = new Bitmap(8, 8))
            using (var g = Graphics.FromImage(bmp))
            {
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                MeasureSlots(g, S);
            }
            return _cardW;
        }

        void TryDock()
        {
            if (_dragging) return;
            if (!Cfg.EdgeCollapse) { UnDock(); return; }
            var scr = Screen.FromControl(this).Bounds;
            int margin = (int)Math.Round(14 * S);
            if (Left - scr.Left <= margin) { _docked = true; _dockLeftD = true; _dockScr = scr; SetDockOpen(false); }
            else if (scr.Right - (Left + Width) <= margin) { _docked = true; _dockLeftD = false; _dockScr = scr; SetDockOpen(false); }
            else UnDock();
        }

        void UnDock()
        {
            if (!_docked) return;
            _docked = false;
            _collapsed = false;
            _outTicks = 0;
            float padX = SHADOW_L * S;
            float cardW = ComputeCardW();
            NewCanvas((int)Math.Round(cardW + (SHADOW_L + SHADOW_R) * S),
                      (int)Math.Round((CARD_H + SHADOW_T + SHADOW_B) * S));
            if (_dockLeftD) Location = new Point((int)Math.Round(_dockScr.Left - padX), Top);
            else Location = new Point((int)Math.Round(_dockScr.Right - cardW - padX), Top);
            Render();
        }

        /// <summary>贴边态：open=true 展开整条，false 只露一条细边。</summary>
        void SetDockOpen(bool open)
        {
            if (!_docked) return;
            float padX = SHADOW_L * S;
            float content = open ? ComputeCardW() : STRIP_W * S;
            _collapsed = !open;
            _outTicks = 0;
            NewCanvas((int)Math.Round(content + padX + SHADOW_R * S),
                      (int)Math.Round((CARD_H + SHADOW_T + SHADOW_B) * S));
            int x = _dockLeftD
                ? (int)Math.Round(_dockScr.Left - padX)
                : (int)Math.Round(_dockScr.Right - content - padX);
            Location = new Point(x, Top);
            Render();
        }

        /// <summary>悬停轮询：贴边时鼠标进入即展开，移出约 0.45s 后收起。</summary>
        void HoverTick()
        {
            if (_dragging) return;
            if (!_docked)
            {
                if (Cfg.EdgeCollapse) TryDock();
                return;
            }
            var cp = PointToClient(Cursor.Position);
            bool inside = cp.X >= 0 && cp.X < Width && cp.Y >= 0 && cp.Y < Height;
            if (_collapsed)
            {
                if (inside) { SetDockOpen(true); }
            }
            else if (!inside)
            {
                if (++_outTicks >= 3) SetDockOpen(false);
            }
            else _outTicks = 0;
        }

        void ApplySize()
        {
            float cardW = ComputeCardW();
            NewCanvas((int)Math.Round(cardW + (SHADOW_L + SHADOW_R) * S),
                      (int)Math.Round((CARD_H + SHADOW_T + SHADOW_B) * S));
            GlobalAlpha = (byte)Math.Max(60, Math.Min(255, Cfg.Opacity * 255 / 100));
        }

        static float SepW(float s) { return (SEG_GAP * 2f + 1f) * s; }

        /// <summary>按当前显示的区块计算固定槽宽与总宽，避免数值位数变化导致布局抖动。</summary>
        void MeasureSlots(Graphics g, float s)
        {
            var fTag = Fonts.Get(10.5f * s);
            var fVal = Fonts.Get(18f * s, true);
            var fNet = Fonts.Get(10.5f * s);

            float dotSpan = 10f * s;                                   // 圆点 + 间隙
            float valMax = Dw.Measure(g, "100%", fVal).Width;

            _slotCpu = Math.Max(Dw.Measure(g, "CPU", fTag).Width + dotSpan, valMax) + 1f * s;
            _slotMem = Math.Max(Dw.Measure(g, "内存", fTag).Width + dotSpan, valMax) + 1f * s;

            float netMax = 0f;
            string[] samples = { "↓ 88.88 M/s", "↓ 8.88 M/s", "↓ 888 K/s" };
            foreach (string t in samples)
                netMax = Math.Max(netMax, Dw.Measure(g, t, fNet).Width);
            _slotNet = netMax + 1f * s;

            float sep = SepW(s);
            float w = PAD_L * s;
            bool any = false;
            if (Cfg.ShowCpu) { w += _slotCpu; any = true; }
            if (Cfg.ShowMem) { if (any) w += sep; w += _slotMem; any = true; }
            if (Cfg.ShowNet) { if (any) w += sep; w += _slotNet; any = true; }
            if (Cfg.ShowBattery) { if (any) w += sep; w += RING_D * s; any = true; }
            if (!any) w += 40f * s;
            w += PAD_R * s;
            _cardW = (float)Math.Round(w);
        }

        /// <summary>把当前 Cfg 立刻应用到悬浮条。面板里所有开关都是即时生效，没有“完成”按钮。</summary>
        public void Reload()
        {
            T = Theme.Get(Cfg.Theme);
            TopMost = Cfg.AlwaysOnTop;
            _timer.Interval = Math.Max(400, Cfg.RefreshMs);

            string want = string.IsNullOrEmpty(Cfg.Nic) ? "自动" : Cfg.Nic;
            if (_nicCfg != want)
            {
                _nicCfg = want;
                _net.NicName = want;
                if (want == "自动") _net.AutoPick();
            }

            if (ShowInTaskbar != Cfg.ShowTaskbar) SetTaskbar(Cfg.ShowTaskbar);

            ApplySize();
            if (_docked) SetDockOpen(!_collapsed);        // 宽度变了，贴边态要重算
            if (!Cfg.EdgeCollapse) UnDock(); else TryDock();
            Render(); Push();
        }

        void Sample()
        {
            _cpu = SysMon.CpuPercent();
            _mem = SysMon.MemPercent(out _memUsed, out _memTotal);
            _net.Sample();
        }

        bool _opsBusy;                 // CPU / 内存操作在后台线程跑，避免卡住绘制

        /// <summary>点 CPU 段：把高占用进程降一档优先级，结果用气泡报出来。采样要 350ms，放后台线程。</summary>
        public void TriggerCpu()
        {
            if (_collapsed || _opsBusy) return;
            _opsBusy = true;
            ShowToast(true, "正在降载中", "正在采样高占用进程");

            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                int freed = 0, n = 0;
                try
                {
                    List<string> det;
                    n = Ops.LowerCpu(out freed, out det);
                }
                catch { }
                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        _opsBusy = false;
                        _tip.SetToolTip(this, "已降低 " + n + " 个高占用进程优先级（约 " + freed + "%）");
                        Sample();
                        Render();
                        if (n == 0) ShowToast(true, "暂无可降载的进程", "当前占用都不高");
                        else if (freed >= 1) ShowToast(true, "已降载 " + n + " 个进程", "预计 CPU 占用 -" + freed + "%");
                        else ShowToast(true, "已降载 " + n + " 个进程", "优先级已设为低");
                    }));
                }
                catch { }
            });
        }

        /// <summary>点内存段：清理各进程工作集，气泡显示真实释放量。全程后台线程。</summary>
        public void TriggerMem()
        {
            if (_collapsed || _opsBusy) return;
            _opsBusy = true;
            ShowToast(false, "正在释放内存", "正在清理进程工作集");

            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                long freed = 0;
                int n = 0;
                try { n = Ops.ReleaseMemory(out freed); }
                catch { }
                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        _opsBusy = false;
                        _tip.SetToolTip(this, "已清理 " + n + " 个进程工作集，释放约 " + (freed / 1048576) + " MB");
                        Sample();
                        Render();

                        double mb = freed / 1048576.0;
                        string amt = mb >= 1024.0
                            ? (mb / 1024.0).ToString("0.0") + " GB"
                            : mb.ToString("0.0") + " MB";

                        if (freed >= 512 * 1024) ShowToast(false, "释放 " + amt, "清理 " + n + " 个进程的工作集");
                        else ShowToast(false, "暂无可释放的内存", "已清理 " + n + " 个进程");
                    }));
                }
                catch { }
            });
        }

        /// <summary>弹气泡：三角尖对准被点槽位中心，条上方放不下就翻到下方。</summary>
        void ShowToast(bool cpuSide, string l1, string l2)
        {
            var hit = cpuSide ? _hitCpu : _hitMem;
            if (hit.Width <= 1f || !IsHandleCreated) return;

            if (_toast == null || _toast.IsDisposed) _toast = new ToastForm();

            var scr = Screen.FromControl(this).Bounds;
            int ax = Left + (int)Math.Round(hit.X + hit.Width / 2f);
            int cardTop = Top + (int)Math.Round(hit.Top);
            int cardBottom = Top + (int)Math.Round(hit.Bottom);
            _toast.Popup(l1, l2, T, S, ax, cardTop, cardBottom, scr);
        }

        // ---------------- 绘制 ----------------
        void Render()
        {
            if (Canvas == null) ApplySize();
            using (var g = Graphics.FromImage(Canvas))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);
                if (_collapsed) DrawCollapsed(g);
                else DrawAll(g);
            }
            Push();
        }

        /// <summary>收起态：只画一条贴在屏幕边缘的细竖条。</summary>
        void DrawCollapsed(Graphics g)
        {
            float s = S;
            var pill = new RectangleF(SHADOW_L * s, SHADOW_T * s, STRIP_W * s, CARD_H * s);
            float radius = 4.5f * s;
            Dw.SoftShadow(g, pill, radius, 4, 1.4f * s, Color.FromArgb(80, 45, 85, 145));
            using (var path = Dw.Squircle(pill, radius))
            using (var lg = new LinearGradientBrush(
                new PointF(pill.Left, pill.Top), new PointF(pill.Left, pill.Bottom),
                T.Accent0, T.Accent1))
                g.FillPath(lg, path);
        }

        void DrawAll(Graphics g)
        {
            float s = S;
            MeasureSlots(g, s);

            var card = new RectangleF(SHADOW_L * s, SHADOW_T * s, _cardW, CARD_H * s);
            float radius = 14f * s;

            Dw.SoftShadow(g, card, radius, 4, 2.2f * s, Color.FromArgb(70, 45, 85, 145));
            Dw.Card(g, card, T, radius);

            float cy = card.Top + card.Height / 2f;
            float x = card.Left + PAD_L * s;
            float sep = SepW(s);
            bool any = false;

            var fTag = Fonts.Get(10.5f * s);
            var fVal = Fonts.Get(18f * s, true);

            // --- CPU ---
            if (Cfg.ShowCpu)
            {
                string val = ((int)Math.Round(_cpu)) + "%";
                DrawMetric(g, x, cy, "CPU", val, T.Cpu0, T.Cpu1, T.Title, _slotCpu, fTag, fVal);
                _hitCpu = new RectangleF(x, card.Top, _slotCpu, card.Height);
                _hitCpuOn = true;
                x += _slotCpu; any = true;
            }
            else _hitCpuOn = false;

            // --- 内存 ---
            if (Cfg.ShowMem)
            {
                if (any) { DrawVLine(g, x + SEG_GAP * s, cy, s); x += sep; }
                string val = ((int)Math.Round(_mem)) + "%";
                DrawMetric(g, x, cy, "内存", val, T.Mem0, T.Mem1, T.Title, _slotMem, fTag, fVal);
                _hitMem = new RectangleF(x, card.Top, _slotMem, card.Height);
                _hitMemOn = true;
                x += _slotMem; any = true;
            }
            else _hitMemOn = false;

            // --- 流量 ---
            if (Cfg.ShowNet)
            {
                if (any) { DrawVLine(g, x + SEG_GAP * s, cy, s); x += sep; }
                _hitNet = new RectangleF(x, card.Top, _slotNet, card.Height);
                _hitNetOn = true;
                var f = Fonts.Get(10.5f * s);
                string upS = "↑ " + NetStat.Fmt(_net.UpBytes);
                string dnS = "↓ " + NetStat.Fmt(_net.DownBytes);
                float lh = 14.5f * s;
                float top = cy - lh;

                Dw.Text(g, upS, f, T.Sub, new RectangleF(x, top, _slotNet, lh),
                    StringAlignment.Center, StringAlignment.Center);
                Dw.Text(g, dnS, f, T.Title, new RectangleF(x, top + lh, _slotNet, lh),
                    StringAlignment.Center, StringAlignment.Center);

                x += _slotNet; any = true;
            }
            else _hitNetOn = false;

            // --- 电量环 ---
            if (Cfg.ShowBattery)
            {
                if (any) { DrawVLine(g, x + SEG_GAP * s, cy, s); x += sep; }
                float d = RING_D * s;
                var ring = new RectangleF(x, cy - d / 2f, d, d);
                DrawRing(g, ring, s);
            }
        }

        /// <summary>绘制一栏指标：圆点 + 标签为整体居中，数值在槽内居中。</summary>
        void DrawMetric(Graphics g, float x, float cy, string tag, string val,
            Color c0, Color c1, Color valColor, float w, Font fTag, Font fVal)
        {
            float s = S;
            float lh = 14f * s;
            float vh = 25f * s;
            float totalH = lh + vh;
            float top = cy - totalH / 2f + 0.5f;

            // 圆点 + 标签整体居中
            float d = 6f * s;
            float gap = 4f * s;
            float tagW = Dw.Measure(g, tag, fTag).Width;
            float groupW = d + gap + tagW;
            float gx = x + (w - groupW) / 2f;
            if (gx < x) gx = x;

            var dotR = new RectangleF(gx, top + (lh - d) / 2f, d, d);
            using (var lg = new LinearGradientBrush(
                new PointF(dotR.Left, dotR.Top), new PointF(dotR.Right, dotR.Bottom), c0, c1))
                g.FillEllipse(lg, dotR);

            Dw.Text(g, tag, fTag, T.Sub, new RectangleF(gx + d + gap, top, tagW + 6f * s, lh),
                StringAlignment.Near, StringAlignment.Center);

            // 数值居中（超宽时缩字号，避免溢出槽位）
            float vw = Dw.Measure(g, val, fVal).Width;
            Font use = vw > w ? Fonts.Get(15f * s, true) : fVal;
            Dw.Text(g, val, use, valColor, new RectangleF(x, top + lh - 3f * s, w, vh),
                StringAlignment.Center, StringAlignment.Center);
        }

        void DrawVLine(Graphics g, float x, float cy, float s)
        {
            using (var pen = new Pen(Color.FromArgb(150, T.Line), 1f))
                g.DrawLine(pen, x, cy - 12f * s, x, cy + 12f * s);
        }

        /// <summary>闪电图标（矢量多边形，避免依赖 emoji 字体）。</summary>
        void DrawBolt(Graphics g, float cx, float cy, float h, Color c)
        {
            float u = h / 11f;
            var pts = new[]
            {
                new PointF(cx + 1.6f * u, cy - 5.5f * u),
                new PointF(cx - 2.2f * u, cy + 0.7f * u),
                new PointF(cx + 0.5f * u, cy + 0.7f * u),
                new PointF(cx - 1.2f * u, cy + 5.5f * u),
                new PointF(cx + 2.9f * u, cy - 1.1f * u),
                new PointF(cx + 0.2f * u, cy - 1.1f * u),
            };
            using (var br = new SolidBrush(c))
                g.FillPolygon(br, pts);
        }

        void DrawRing(Graphics g, RectangleF r, float s)
        {
            float w = 2.5f * s;
            var arcR = new RectangleF(r.Left + w / 2, r.Top + w / 2, r.Width - w, r.Height - w);

            var st = _batMon.State;
            int? pct = _batMon.Percent;

            // 底环
            using (var pen = new Pen(T.Dark ? Color.FromArgb(90, 110, 130, 160) : Color.FromArgb(255, 216, 226, 239), w))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawArc(pen, arcR, 0, 360);
            }

            Color ring, txt;

            switch (st)
            {
                case BatState.Charging:
                    ring = ColorTranslator.FromHtml("#31c76a");
                    txt = ColorTranslator.FromHtml("#1f9d55");
                    break;
                case BatState.Online:
                    if (pct != null && pct.Value <= 15) { ring = ColorTranslator.FromHtml("#ff5d5d"); txt = ColorTranslator.FromHtml("#c0392b"); }
                    else if (pct != null && pct.Value <= 30) { ring = ColorTranslator.FromHtml("#ffae1a"); txt = T.Title; }
                    else { ring = ColorTranslator.FromHtml("#31c76a"); txt = T.Title; }
                    break;
                case BatState.Sleeping:      // 休眠：虚线圈 + 淡显最后读数
                    ring = T.Dark ? Color.FromArgb(150, 130, 150, 175) : Color.FromArgb(210, 160, 175, 195);
                    txt = Color.FromArgb(120, T.Title);
                    break;
                case BatState.Off:           // 关闭 / 超出范围：极淡实环 + “--”
                    ring = T.Dark ? Color.FromArgb(90, 120, 140, 165) : Color.FromArgb(170, 201, 210, 222);
                    txt = Color.FromArgb(150, T.Sub);
                    break;
                default:                     // 无接收器
                    ring = Color.FromArgb(200, 194, 204, 218);
                    txt = T.Sub;
                    break;
            }

            if (st == BatState.Sleeping)
            {
                using (var pen = new Pen(ring, w))
                {
                    pen.DashStyle = DashStyle.Dash;
                    pen.DashPattern = new[] { 1.4f, 1.1f };
                    g.DrawArc(pen, arcR, 0, 360);
                }
            }
            else if (st != BatState.Off && st != BatState.NoReceiver && pct != null && pct.Value > 0)
            {
                using (var pen = new Pen(ring, w))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    g.DrawArc(pen, arcR, -90, 360f * Math.Min(pct.Value, 100) / 100f);
                }
            }

            // 环内文字
            if (pct == null)
            {
                Dw.Text(g, "--", Fonts.Get(10.5f * s, true), txt, r,
                    StringAlignment.Center, StringAlignment.Center);
                return;
            }

            string t = pct.Value.ToString();
            if (st == BatState.Charging)
            {
                // 充电：百分比 + 闪电并排
                var f1 = Fonts.Get((t.Length >= 3 ? 9f : 10f) * s, true);
                float tw = Dw.Measure(g, t, f1).Width;
                float bh = 11.5f * s, bw = 5f * s, gap = 1.1f * s;
                float total = tw + gap + bw;
                float x0 = r.Left + (r.Width - total) / 2f;
                Dw.Text(g, t, f1, txt, new RectangleF(x0 - 1f * s, r.Top, tw + 2f * s, r.Height),
                    StringAlignment.Center, StringAlignment.Center);
                DrawBolt(g, x0 + tw + gap + bw / 2f, r.Top + r.Height / 2f, bh, txt);
            }
            else
            {
                var f2 = Fonts.Get((st == BatState.Sleeping ? 10.5f : 11.5f) * s, true);
                Dw.Text(g, t, f2, txt, r, StringAlignment.Center, StringAlignment.Center);
            }
        }

        // ---------------- 交互 ----------------
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                if (_collapsed) { SetDockOpen(true); _drag = e.Location; _dragging = false; return; }
                _drag = e.Location;
                _dragging = false;
            }
        }


        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (e.Button == MouseButtons.Left && !_dragging)
            {
                if (Math.Abs(e.X - _drag.X) > 2 || Math.Abs(e.Y - _drag.Y) > 2) _dragging = true;
            }
            if (_dragging)
            {
                var p = PointToScreen(e.Location);
                Location = new Point(p.X - _drag.X, p.Y - _drag.Y);
                Push();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_dragging) { _dragging = false; SavePos(); TryDock(); return; }
            if (_collapsed) return;

            if (e.Button == MouseButtons.Left)
            {
                if (_hitCpuOn && _hitCpu.Contains(e.X, e.Y)) { TriggerCpu(); return; }
                if (_hitMemOn && _hitMem.Contains(e.X, e.Y)) { TriggerMem(); return; }
            }
        }

        void SavePos()
        {
            Cfg.X = Left;
            Cfg.Y = Top;
            Cfg.Save();
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button != MouseButtons.Left) return;
            if (_hitNetOn && _hitNet.Contains(e.X, e.Y)) { OpenNetList(); return; }
            TriggerCpu();
        }

        /// <summary>双击流量段：打开进程网速列表；已打开则拉到前台。</summary>
        void OpenNetList()
        {
            if (_netForm != null && !_netForm.IsDisposed)
            {
                try { _netForm.Activate(); } catch { }
                return;
            }
            _netForm = new NetListForm(this, T);
            _netForm.ShowAt(new Point(Left + Width - 20, Top + 20));
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            Cfg.Opacity += e.Delta > 0 ? 4 : -4;
            if (Cfg.Opacity > 100) Cfg.Opacity = 100;
            if (Cfg.Opacity < 35) Cfg.Opacity = 35;
            GlobalAlpha = (byte)Math.Max(60, Math.Min(255, Cfg.Opacity * 255 / 100));
            Render();
            Cfg.Save();
        }

        SettingsForm _dlg;

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button == MouseButtons.Right)
            {
                if (_dlg == null || _dlg.IsDisposed) _dlg = new SettingsForm(Cfg, this);
                var p = PointToScreen(new Point(Width - 10, Height - 6));
                _dlg.ShowAt(p);
            }
        }

        /// <summary>状态机在后台线程更新，UI 侧只负责重绘与提示。</summary>
        public void RefreshBatteryUi()
        {
            Render();
            _tip.SetToolTip(this, _batMon.Tip);
        }

        /// <summary>插拔接收器 / 设备开关机 → 立刻刷新一次。</summary>
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == 0x0219) BatWake.Set();                   // WM_DEVICECHANGE
            if (m.Msg == 0x02E0)                                  // WM_DPICHANGED
            {
                try { BeginInvoke(new Action(Relayout)); } catch { }
            }
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            Relayout();
        }

        /// <summary>DPI 变了（拖到另一块屏 / 改缩放）：S 变了，尺寸、槽宽、贴边位置全部要重算。</summary>
        void Relayout()
        {
            ApplySize();
            if (_docked) SetDockOpen(!_collapsed);
            Render();
            Push();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ApplySize();
            if (Cfg.X >= 0 && Cfg.Y >= 0) Location = new Point(Cfg.X, Cfg.Y);
            else
            {
                var wa = Screen.PrimaryScreen.WorkingArea;
                Location = new Point(wa.Right - Width - 40, wa.Top + 40);
            }
            if (!IsOnScreen()) ResetPosition();   // 拔了外接屏 / 改过分辨率
            Render();
            TryDock();
        }

        /// <summary>窗口是否还有足够面积落在某个屏幕的工作区内。</summary>
        public bool IsOnScreen()
        {
            var r = new Rectangle(Location, Size);
            foreach (var sc in Screen.AllScreens)
            {
                var x = Rectangle.Intersect(r, sc.WorkingArea);
                if (x.Width >= 40 && x.Height >= 20) return true;
            }
            return false;
        }

        /// <summary>把窗口挪回主屏右上角（面板里的“重置位置”、窗口丢失时用）。</summary>
        public void ResetPosition()
        {
            var wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - 40, wa.Top + 40);
            Cfg.X = Left; Cfg.Y = Top;
            try { Cfg.Save(); } catch { }
            Render(); Push();
        }

        /// <summary>勾选“在任务栏显示”时切换窗口样式（工具窗 <-> 普通窗）。</summary>
        public void SetTaskbar(bool on)
        {
            try
            {
                ShowInTaskbar = on;
                if (on) { try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { } }
                TopMost = Cfg.AlwaysOnTop;
                Render(); Push();
            }
            catch { }
        }

        /// <summary>第二个实例被启动时（用户又双击了 exe），把已有窗口叫出来。</summary>
        public void WakeUp()
        {
            if (!Visible) Show();
            if (_collapsed) SetDockOpen(true);
            if (!IsOnScreen()) ResetPosition();
            TopMost = Cfg.AlwaysOnTop;
            Activate();
            BringToFront();
            Render(); Push();
        }
    }

    // ==================== 设置面板 ====================
    internal class SettingsForm : LayeredForm
    {
        const float CARD_W = 234f, CARD_H = 448f;

        readonly AppCfg _cfg;
        readonly BarForm _owner;
        Theme _t;

        struct Hit
        {
            public RectangleF R;
            public Action A;
        }
        readonly List<Hit> _hits = new List<Hit>();

        string[] _nics;
        bool _dirty;
        bool _busy;            // 正在把配置应用到悬浮条，期间别因为失焦把自己关掉
        RectangleF _sliderTrack;
        bool _sliderDragging;

        public SettingsForm(AppCfg cfg, BarForm owner)
        {
            _cfg = cfg;
            _owner = owner;
            _t = Theme.Get(cfg.Theme);
            TopMost = true;
            _nics = NetStat.ListNics();
        }

        public void ShowAt(Point screenPt)
        {
            // 先建句柄，DeviceDpi 才是所在屏幕的真实 DPI（否则按 96 算，面板会偏小）
            if (!IsHandleCreated) CreateHandle();
            EnsureSize(CARD_W, CARD_H, 16f, 16f);
            var wa = Screen.FromPoint(screenPt).WorkingArea;
            int x = screenPt.X - Width;
            int y = screenPt.Y - Height;
            if (x < wa.Left) x = wa.Left;
            if (y < wa.Top) y = wa.Top;
            if (x + Width > wa.Right) x = wa.Right - Width;
            if (y + Height > wa.Bottom) y = wa.Bottom - Height;
            Location = new Point(x, y);
            Show();
            Render();
            Activate();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (_busy) return;          // 改配置时悬浮条会短暂抢焦点，别跟着把面板关掉
            if (!IsDisposed) Close();
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            if (_dirty)
            {
                try { _cfg.Save(); } catch { }
                _owner.Reload();
            }
        }

        void Sec(Graphics g, float x, float y, float w, float h)
        {
            // 精修版：不再绘制分组卡片，只用细分割线保持连续面板。
            float s = S;
            using (var pen = new Pen(_t.Dark ? Color.FromArgb(70, 255, 255, 255) : Color.FromArgb(90, 216, 226, 239), 1f))
                g.DrawLine(pen, x + 2f * s, y + h, x + w - 2f * s, y + h);
        }

        // 开关样式参照软媒雷达：43×23 实心胶囊 + 19px 白球，颜色取样一致
        const float TG_W = 43f, TG_H = 23f;
        const float TG_GAP = 5f;               // 行间距（胶囊之间）

        void Toggle(Graphics g, float x, float y, bool on, Action act)
        {
            float s = S;
            var r = new RectangleF(x, y, TG_W * s, TG_H * s);

            Color track = on ? ColorTranslator.FromHtml("#2D97DE")
                             : ColorTranslator.FromHtml("#A9A9A9");
            using (var p = Dw.Pill(r))
            using (var br = new SolidBrush(track))
                g.FillPath(br, p);

            float d = 19f * s, inset = 2f * s;
            float kx = on ? r.Right - inset - d : r.Left + inset;
            var kn = new RectangleF(kx, r.Top + inset, d, d);

            // 球外围一圈极淡的暗边（原图球与轨道之间有 1px 过渡）
            using (var sh = new SolidBrush(Color.FromArgb(30, 0, 0, 0)))
                g.FillEllipse(sh, kn.X - 1f * s, kn.Y - 1f * s, d + 2f * s, d + 2f * s);
            using (var br = new SolidBrush(Color.White))
                g.FillEllipse(br, kn);

            var hit = r;
            hit.Inflate(4f * s, 5f * s);
            _hits.Add(new Hit { R = hit, A = act });
        }

        void Render()
        {
            if (Canvas == null) EnsureSize(CARD_W, CARD_H, 16f, 16f);
            _hits.Clear();
            _t = Theme.Get(_cfg.Theme);

            using (var g = Graphics.FromImage(Canvas))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);
                Draw(g);
            }
            Push();
        }

        void Draw(Graphics g)
        {
            float s = S;
            float ox = 8f * s, oy = 8f * s;
            var card = new RectangleF(ox, oy, CARD_W * s, CARD_H * s);
            float radius = 16f * s;

            Dw.SoftShadow(g, card, radius, 4, 2.2f * s, Color.FromArgb(65, 45, 85, 145));
            Dw.Card(g, card, _t, radius);

            float x = card.Left + 12f * s;
            float w = card.Width - 24f * s;
            float y = card.Top + 11f * s;

            var fTitle = Fonts.Get(13f * s);
            var fSub = Fonts.Get(12f * s);
            var fSmall = Fonts.Get(11.5f * s);

            // ---- 分组1：开关 ----
            float pitch = (TG_H + TG_GAP) * s;
            float h1 = (6f + TG_H * 4f + TG_GAP * 3f + 6f) * s;   // 4 行开关 + 上下留白
            Sec(g, x, y, w, h1);
            float ry = y + 6f * s;
            float tgX = x + w - 11f * s - TG_W * s;
            float lbW = w - 70f * s;

            Dw.Text(g, "始终置顶显示", fTitle, _t.Title,
                new RectangleF(x + 11f * s, ry, lbW, TG_H * s),
                StringAlignment.Near, StringAlignment.Center);
            Toggle(g, tgX, ry, _cfg.AlwaysOnTop, delegate
            {
                _cfg.AlwaysOnTop = !_cfg.AlwaysOnTop; Commit(); Render();
            });
            ry += pitch;
            Dw.Text(g, "贴边时收起", fTitle, _t.Title,
                new RectangleF(x + 11f * s, ry, lbW, TG_H * s),
                StringAlignment.Near, StringAlignment.Center);
            Toggle(g, tgX, ry, _cfg.EdgeCollapse, delegate
            {
                _cfg.EdgeCollapse = !_cfg.EdgeCollapse; Commit(); Render();
            });
            ry += pitch;
            Dw.Text(g, "开机自动启动", fTitle, _t.Title,
                new RectangleF(x + 11f * s, ry, lbW, TG_H * s),
                StringAlignment.Near, StringAlignment.Center);
            Toggle(g, tgX, ry, _cfg.AutoStart, delegate
            {
                _cfg.AutoStart = !_cfg.AutoStart;
                // 写注册表失败时回滚，开关保持关闭状态
                if (AutoStart.Apply(_cfg.AutoStart)) Commit();
                else _cfg.AutoStart = !_cfg.AutoStart;   // 写注册表失败则回滚
                Render();
            });
            ry += pitch;
            Dw.Text(g, "在任务栏显示", fTitle, _t.Title,
                new RectangleF(x + 11f * s, ry, lbW, TG_H * s),
                StringAlignment.Near, StringAlignment.Center);
            Toggle(g, tgX, ry, _cfg.ShowTaskbar, delegate
            {
                _cfg.ShowTaskbar = !_cfg.ShowTaskbar;
                Commit();
                Render();
            });
            y += h1 + 7f * s;

            // ---- 分组2：配色 ----
            float h2 = 54f * s;
            Sec(g, x, y, w, h2);
            Dw.Text(g, "悬浮条配色", fSub, _t.Sub,
                new RectangleF(x + 11f * s, y + 5f * s, w - 22f * s, 15f * s),
                StringAlignment.Near, StringAlignment.Center);
            float dx = x + 11f * s;
            float dy = y + 24f * s;
            for (int i = 0; i < Theme.All.Length; i++)
            {
                var th = Theme.All[i];
                var cr = new RectangleF(dx, dy, 21f * s, 21f * s);
                using (var lg = new LinearGradientBrush(
                    new PointF(cr.Left, cr.Top), new PointF(cr.Right, cr.Bottom), th.Accent0, th.Accent1))
                    g.FillEllipse(lg, cr);
                if (i == _cfg.Theme)
                {
                    using (var pen = new Pen(Color.White, 2f * s))
                        g.DrawEllipse(pen, cr.Left - 0.5f, cr.Top - 0.5f, cr.Width + 1, cr.Height + 1);
                    using (var pen = new Pen(Color.FromArgb(70, th.Accent0), 1.2f * s))
                        g.DrawEllipse(pen, cr.Left - 2.5f * s, cr.Top - 2.5f * s,
                            cr.Width + 5f * s, cr.Height + 5f * s);
                }
                int idx = i;
                _hits.Add(new Hit
                {
                    R = new RectangleF(cr.Left - 3f * s, cr.Top - 3f * s,
                                       cr.Width + 6f * s, cr.Height + 6f * s),
                    A = delegate { _cfg.Theme = idx; Commit(); Render(); }
                });
                dx += 27f * s;
            }
            y += h2 + 7f * s;

            // ---- 分组3：网卡 + 透明度 + 界面大小 ----
            float h3 = 100f * s;
            Sec(g, x, y, w, h3);
            Dw.Text(g, "流量网卡", fSub, _t.Sub,
                new RectangleF(x + 11f * s, y + 5f * s, w - 22f * s, 15f * s),
                StringAlignment.Near, StringAlignment.Center);

            string cur = string.IsNullOrEmpty(_cfg.Nic) ? "自动选择" : _cfg.Nic;
            var nr = new RectangleF(x + 11f * s, y + 21f * s, w - 22f * s, 23f * s);
            using (var p = Dw.Squircle(nr, 8f * s))
            using (var br = new SolidBrush(_t.Dark
                ? Color.FromArgb(30, 255, 255, 255)
                : Color.FromArgb(190, 255, 255, 255)))
                g.FillPath(br, p);
            Dw.Text(g, cur, fSmall, _t.Title,
                new RectangleF(nr.Left + 8f * s, nr.Top, nr.Width - 24f * s, nr.Height),
                StringAlignment.Near, StringAlignment.Center);
            Dw.Text(g, "▾", fSmall, _t.Sub,
                new RectangleF(nr.Right - 18f * s, nr.Top, 14f * s, nr.Height),
                StringAlignment.Center, StringAlignment.Center);
            _hits.Add(new Hit
            {
                R = nr,
                A = delegate
                {
                    var list = new List<string>();
                    list.Add(null);
                    foreach (var n in _nics) list.Add(n);
                    int ci = 0;
                    for (int i = 0; i < list.Count; i++)
                        if ((_cfg.Nic ?? null) == list[i]) { ci = i; break; }
                    ci = (ci + 1) % list.Count;
                    _cfg.Nic = list[ci];
                    Commit(); Render();
                }
            });

            Dw.Text(g, "透明度  " + _cfg.Opacity + "%", fSub, _t.Sub,
                new RectangleF(x + 11f * s, y + 48f * s, w - 22f * s, 14f * s),
                StringAlignment.Near, StringAlignment.Center);

            var trackR = new RectangleF(x + 11f * s, y + 64f * s, w - 22f * s, 4f * s);
            using (var br = new SolidBrush(Color.FromArgb(90, 140, 165, 205)))
            using (var p = Dw.Squircle(trackR, 2f * s))
                g.FillPath(br, p);

            float frac = (_cfg.Opacity - 35) / 65f;
            if (frac < 0) frac = 0;
            if (frac > 1) frac = 1;
            var fillR = new RectangleF(trackR.Left, trackR.Top, trackR.Width * frac, trackR.Height);
            using (var lg = new LinearGradientBrush(
                new PointF(fillR.Left, fillR.Top), new PointF(fillR.Right, fillR.Bottom),
                _t.Accent0, _t.Accent1))
            using (var p = Dw.Squircle(fillR, 2f * s))
                g.FillPath(lg, p);

            var knob = new RectangleF(trackR.Left + trackR.Width * frac - 6.5f * s,
                trackR.Top - 4.5f * s, 13f * s, 13f * s);
            using (var br = new SolidBrush(Color.White))
                g.FillEllipse(br, knob);

            _sliderTrack = new RectangleF(trackR.Left, trackR.Top - 10f * s, trackR.Width, 24f * s);

            // 界面大小：自动 / 100% / 125% / 150% / 200%，点一下循环
            Dw.Text(g, "界面大小  " + UiScale.Label(_cfg.UiScale), fSub, _t.Sub,
                new RectangleF(x + 11f * s, y + 79f * s, w - 22f * s, 15f * s),
                StringAlignment.Near, StringAlignment.Center);
            _hits.Add(new Hit
            {
                R = new RectangleF(x + 11f * s, y + 77f * s, w - 22f * s, 19f * s),
                A = delegate
                {
                    _cfg.UiScale = UiScale.Cycle(_cfg.UiScale);
                    UiScale.Factor = UiScale.Resolve(_cfg.UiScale);
                    EnsureSize(CARD_W, CARD_H, 16f, 16f);
                    Commit(); Render();
                }
            });
            y += h3 + 7f * s;

            // ---- 分组4：显示项目（2×2）----
            float h4 = 80f * s;
            Sec(g, x, y, w, h4);
            Dw.Text(g, "显示项目", fSub, _t.Sub,
                new RectangleF(x + 11f * s, y + 4f * s, w - 22f * s, 14f * s),
                StringAlignment.Near, StringAlignment.Center);
            var rpR = new RectangleF(x + w - 11f * s - 54f * s, y + 4f * s, 54f * s, 14f * s);
            Dw.Text(g, "重置位置", fSmall, _t.Accent0, rpR,
                StringAlignment.Far, StringAlignment.Center);
            _hits.Add(new Hit { R = rpR, A = delegate { _owner.ResetPosition(); } });

            string[] labels = { "CPU", "内存", "流量", "电量" };
            Func<bool>[] getters =
            {
                delegate { return _cfg.ShowCpu; },
                delegate { return _cfg.ShowMem; },
                delegate { return _cfg.ShowNet; },
                delegate { return _cfg.ShowBattery; }
            };
            float cw = (w - 22f * s) / 2f;
            for (int i = 0; i < 4; i++)
            {
                float cx0 = x + 11f * s + (i % 2) * cw;
                float cy0 = y + 21f * s + (i / 2) * pitch;
                int k = i;
                Toggle(g, cx0, cy0, getters[i](), delegate
                {
                    switch (k)
                    {
                        case 0: _cfg.ShowCpu = !_cfg.ShowCpu; break;
                        case 1: _cfg.ShowMem = !_cfg.ShowMem; break;
                        case 2: _cfg.ShowNet = !_cfg.ShowNet; break;
                        case 3: _cfg.ShowBattery = !_cfg.ShowBattery; break;
                    }
                    Commit(); Render();
                });
                Dw.Text(g, labels[i], fSmall, _t.Title,
                    new RectangleF(cx0 + (TG_W + 7f) * s, cy0, cw - (TG_W + 7f) * s, TG_H * s),
                    StringAlignment.Near, StringAlignment.Center);
            }
            y += h4 + 9f * s;

            // ---- 关闭（退出程序）----
            // 所有开关都是即时生效，所以不再需要“完成”，只留一个按钮，样式与原来的完成按钮完全一致
            var br2 = new RectangleF(x, y, w, 32f * s);
            using (var lg = new LinearGradientBrush(
                new PointF(br2.Left, br2.Top), new PointF(br2.Right, br2.Bottom),
                _t.Accent0, _t.Accent1))
            using (var p = Dw.Pill(br2))
                g.FillPath(lg, p);
            Dw.Text(g, "关闭", Fonts.Get(13f * s, true), Color.White, br2,
                StringAlignment.Center, StringAlignment.Center);
            _hits.Add(new Hit { R = br2, A = delegate { Quit(); } });
        }

        /// <summary>改动立即落盘并应用到悬浮条（面板没有“完成”，关掉面板 ≠ 丢掉改动）。</summary>
        void Commit()
        {
            try { _cfg.Save(); } catch { }
            _dirty = false;
            _busy = true;
            try { _owner.Reload(); } catch { } finally { _busy = false; }
            // 切“在任务栏显示”时悬浮条会重建窗口并抢焦点，应用完把面板拉回前台
            try { Activate(); BringToFront(); } catch { }
        }

        void Quit()
        {
            try { if (_dirty) { _cfg.Save(); } } catch { }
            Application.Exit();
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            EnsureSize(CARD_W, CARD_H, 16f, 16f);
            Render();
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == 0x02E0)      // WM_DPICHANGED
            {
                try { BeginInvoke(new Action(delegate { EnsureSize(CARD_W, CARD_H, 16f, 16f); Render(); })); }
                catch { }
            }
        }

        void SetOpacityFromX(float x)
        {
            if (_sliderTrack.Width <= 0) return;
            float f = (x - _sliderTrack.Left) / _sliderTrack.Width;
            if (f < 0) f = 0;
            if (f > 1) f = 1;
            _cfg.Opacity = 35 + (int)Math.Round(f * 65f);
            _dirty = true;
            _busy = true;                 // 拖动时实时改悬浮条透明度，松手才落盘
            try { _owner.Reload(); } catch { } finally { _busy = false; }
            Render();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (_sliderTrack.Contains(e.X, e.Y))
            {
                _sliderDragging = true;
                SetOpacityFromX(e.X);
                return;
            }
            for (int i = _hits.Count - 1; i >= 0; i--)
            {
                if (_hits[i].R.Contains(e.X, e.Y)) { _hits[i].A(); return; }
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_sliderDragging) SetOpacityFromX(e.X);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left && _sliderDragging)
            {
                _sliderDragging = false;
                try { _cfg.Save(); _dirty = false; } catch { }
            }
        }
    }
}
