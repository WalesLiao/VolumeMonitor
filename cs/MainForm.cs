using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace SoundWave
{
    /// <summary>主窗口：全屏自绘大屏。</summary>
    public sealed class MainForm : Form
    {
        // ---------------------------------------------------- 组件
        AudioEngine _audio = new AudioEngine();
        Countdown _timer = new Countdown();
        Recorder _rec = new Recorder();
        WaveView _wave = new WaveView();

        Report _report;
        DialogOverlay _dialog;

        double _target = 65;
        int _bestScore;
        bool _fullscreen = true;

        // 性能
        Stopwatch _frameSw = Stopwatch.StartNew();
        float _fps;
        float _uiMs;
        float _paintMs;

        readonly float[] _frameTimes = new float[60];
        int _ftIdx;
        public static bool ShowStats;

        // 缓存的重绘表面
        Bitmap _surface;
        Graphics _sg;
        // 内部渲染缩放：4K 全幅位图合成太慢，按比例降分辨率后高质量放大
        float _rs = 1f;

        // 分层缓存：静态骨架（卡片底、标题、按钮）只画一次
        Bitmap _staticLayer;
        // 卡片圆角路径缓存（局部填充时按形状裁剪，避免直角填出色带）
        GraphicsPath _pLeftCard, _pLeftCard2, _pCenterCard, _pRightCard;
        int _staticW, _staticH;
        string _staticSig = "";

        // 各区块的重绘矩形（每帧只重画这些区域）

        // 交互区域
        RectangleF _btnStart, _btnReset, _btnReport, _btnFull;
        RectangleF[] _btnPresets = new RectangleF[6];
        RectangleF[] _btnTargets = new RectangleF[4];
        RectangleF _btnCustom, _btnCal, _btnMinus, _btnPlus, _btnDevice;
        RectangleF _ringRect;
        string _hoverKey;
        string _pressKey;

        static readonly int[] Presets = { 60, 120, 300, 600, 900, 1200 };
        static readonly string[] PresetText = { "1分", "2分", "5分", "10分", "15分", "20分" };
        static readonly int[] TargetOpt = { 55, 65, 75, 85 };

        // 早读/晚读场景预设
        static readonly string[][] Scenes = {
            new string[] { "早读", "60", "65" },
            new string[] { "晚读", "60", "65" },
            new string[] { "课堂", "300", "55" }
        };

        bool _firstFrame = true;

        public MainForm()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            DoubleBuffered = true;
            FormBorderStyle = FormBorderStyle.None;
            BackColor = Theme.Bg;
            Text = "书声琅琅 · 早晚读书声监测";
            KeyPreview = true;

            Size pscr = PhysicalScreen();
            Gfx.S = ComputeScale(pscr.Width, pscr.Height);
            Gfx.InitFonts();

            LoadConfig();
            InitWindow();
            InitAudio();

            Timer ui = new Timer();
            ui.Interval = 66;              // 15fps：大屏远观足够顺滑，CPU 占用低
            ui.Tick += delegate { OnUiTick(); };
            ui.Start();

            KeyDown += OnKeyDown;
            MouseMove += OnMouseMove;
            MouseDown += OnMouseDown;
            MouseUp += OnMouseUp;
            Shown += delegate
            {
                _firstFrame = false;
            };
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int GetSystemMetrics(int index);

        /// <summary>物理屏幕尺寸（DPI 感知后即真实像素）。</summary>
        static Size PhysicalScreen()
        {
            int w = GetSystemMetrics(0);
            int h = GetSystemMetrics(1);
            if (w <= 0 || h <= 0)
            {
                w = Screen.PrimaryScreen.Bounds.Width;
                h = Screen.PrimaryScreen.Bounds.Height;
            }
            return new Size(w, h);
        }

        static float ComputeScale(int w, int h)
        {
            float s = Math.Min(w / 1600f, h / 900f);
            if (s < 0.5f) s = 0.5f;
            return s;
        }

        void InitWindow()
        {
            Size scr = PhysicalScreen();
            if (_fullscreen)
            {
                FormBorderStyle = FormBorderStyle.None;
                Bounds = new Rectangle(0, 0, scr.Width, scr.Height);
            }
            else
            {
                FormBorderStyle = FormBorderStyle.Sizable;
                ClientSize = new Size(Math.Min(scr.Width - 40, (int)(1600 * Gfx.S)),
                                      Math.Min(scr.Height - 80, (int)(900 * Gfx.S)));
                StartPosition = FormStartPosition.CenterScreen;
            }
            try
            {
                string ico = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "icon.ico");
                if (!File.Exists(ico)) ico = "icon.ico";
                if (File.Exists(ico)) Icon = new Icon(ico);
            }
            catch (Exception) { }
        }

        void InitAudio()
        {
            _audio.SetAutoCalibrate(Config.Offset <= 0);
            if (Config.Offset > 0) _audio.Offset = Config.Offset;
            _audio.Open();
            if (_audio.Note.Length > 0) Config.Note = _audio.Note;
            _timer.SetDuration(Config.Duration);
            _target = Config.Target;
            _rec.Target = _target;
        }


        // ---------------------------------------------------- 配置
        static string ConfigPath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.ini"); }
        }

        void LoadConfig()
        {
            Config.Load(ConfigPath);
            _fullscreen = Config.Fullscreen;
        }

        /// <summary>
        /// 标记配置已改动，稍后延迟写盘（最多 800ms 合并一次）。
        /// 连点 ＋2/－2 时同步写盘会阻塞 UI 线程，是"显示故障"的根因。
        /// </summary>
        void SaveConfig()
        {
            _configDirty = true;
            if (_configTimer != null) return;

            _configTimer = new Timer();
            _configTimer.Interval = 800;
            _configTimer.Tick += delegate
            {
                _configTimer.Stop();
                _configTimer.Dispose();
                _configTimer = null;
                FlushConfig();
            };
            _configTimer.Start();
        }

        /// <summary>真正写盘。</summary>
        void FlushConfig()
        {
            if (!_configDirty) return;
            _configDirty = false;
            Config.Offset = _audio.Offset;
            Config.Target = _target;
            Config.Duration = _timer.Duration;
            Config.Device = _audio.DeviceIndex;
            Config.Fullscreen = _fullscreen;
            Config.Save(ConfigPath);
        }

        bool _configDirty;
        Timer _configTimer;


        // ---------------------------------------------------- 主循环
        void OnUiTick()
        {
            long t0 = Stopwatch.GetTimestamp();

            // 计时
            if (_timer.Tick()) OnFinish();

            // 采样
            if (_rec.Active && _audio.AutoCalibrated) _rec.Feed(_audio.Db);

            // 声波动画
            double dt = _frameSw.Elapsed.TotalSeconds;
            _frameSw.Restart();
            if (dt > 0.1) dt = 0.1;
            float lv = _audio.Level;
            _wave.Resize(ClientSize.Width, ClientSize.Height);
            _wave.Update(lv, dt);

            // 刷新：只让真正在变化的区域无效，大幅降低每帧绘制量
            InvalidateDynamic();

            // 统计
            _uiMs = (float)((Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency);
            float frameMs = (float)(dt * 1000.0);
            _frameTimes[_ftIdx++ % _frameTimes.Length] = frameMs;
            float sum = 0;
            for (int i = 0; i < _frameTimes.Length; i++) sum += _frameTimes[i];
            _fps = sum > 0 ? 1000f * _frameTimes.Length / sum : 0;
        }


        /// <summary>只把动态区块标记为无效（数字、声波）；右栏仅内容变化时刷新。</summary>
        void InvalidateDynamic()
        {
            int W = ClientSize.Width, H = ClientSize.Height;
            Layout L = GetLayout(W, H);
            float leftW = L.LeftW, rightW = L.RightW, pad = L.Pad;
            float top = L.Top, gap = L.Gap, bodyH = L.BodyH;
            float centerX = L.CenterX, centerW = L.CenterW;

            // 左栏第一张卡整块刷新（含大数字/评语/能量条/峰值），
            // 内缩 2px 避开卡片描边（局部刷新用纯色填充，不再贴图）
            float leftCardH = Gfx.PF(268);
            Rectangle rLeft = new Rectangle((int)pad + 2, (int)top + 2,
                                            Math.Max(4, (int)leftW - 4),
                                            Math.Max(4, (int)leftCardH - 4));
            Invalidate(rLeft);

            // 中央：与 DrawCenter 用同一套几何，保证失效区落在声波区之内
            float wpad = Gfx.PF(16);
            Rectangle waveArea = new Rectangle(
                (int)(centerX + wpad), (int)(top + Gfx.PF(36)),
                Math.Max(10, (int)(centerW - wpad * 2)),
                Math.Max(10, (int)(bodyH - Gfx.PF(50))));

            Rectangle wb = _wave.DirtyRect;   // 声波局部坐标
            Rectangle rWave;
            if (wb.Width > 0 && wb.Height > 0)
            {
                rWave = new Rectangle(waveArea.X + wb.X, waveArea.Y + wb.Y,
                                      Math.Max(10, wb.Width), Math.Max(10, wb.Height));
                rWave = Rectangle.Intersect(rWave, waveArea);
            }
            else rWave = waveArea;
            if (rWave.Width > 0 && rWave.Height > 0) Invalidate(rWave);

            // 时钟每秒变一次；右栏状态用签名判断
            if (DateTime.Now.Second != _lastClockSecond)
            {
                _lastClockSecond = DateTime.Now.Second;
                Invalidate(new Rectangle(0, 0, W, (int)top));
            }

            // 左下卡片（挑战目标 / 麦克风）：目标值、补偿值、设备、悬停都要触发刷新
            string leftSig = ((int)_target) + "|" + Math.Round(_audio.Offset)
                             + "|" + _audio.DeviceIndex + "|" + _hoverKey
                             + "|" + (_audio.AutoCalibrated ? 1 : 0);
            if (leftSig != _leftSig2)
            {
                _leftSig2 = leftSig;
                float dbCardH = Gfx.PF(268);
                int y2 = (int)(top + dbCardH + Gfx.PF(18));
                int h2 = (int)(bodyH - dbCardH - Gfx.PF(18));
                if (h2 < Gfx.PF(120)) h2 = (int)Gfx.PF(120);
                Invalidate(new Rectangle((int)pad + 2, y2, Math.Max(4, (int)leftW - 4), h2));
            }

            string sig = _timer.State + "|" + _timer.Clock() + "|" + (int)_target
                         + "|" + _rec.Count + "|" + (_report != null ? 1 : 0)
                         + "|" + (_audio.AutoCalibrated ? 1 : 0) + "|" + _hoverKey;
            if (sig != _rightSig)
            {
                _rightSig = sig;
                // 内缩 2px 避开描边
                Rectangle rInv = new Rectangle((int)(centerX + centerW + gap) + 2,
                                               (int)top + 2,
                                               Math.Max(4, (int)rightW - 4),
                                               Math.Max(4, (int)bodyH - 4));
                Invalidate(rInv);
            }
        }

        int _lastClockSecond = -1;
        bool _needsFullPaint = true;
        Bitmap _rightCache;
        string _rightSig2 = "";
        string _rightSig = "";
        string _leftSig2 = "";


        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        static extern bool BitBlt(IntPtr hdcDest, int x, int y, int w, int h,
                                  IntPtr hdcSrc, int sx, int sy, int rop);

        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        static extern bool DeleteDC(IntPtr hdc);

        [System.Runtime.InteropServices.DllImport("gdi32.dll")]
        static extern bool DeleteObject(IntPtr obj);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr GetDC(IntPtr hwnd);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

        IntPtr _memDC = IntPtr.Zero;
        IntPtr _hBitmap = IntPtr.Zero;
        IntPtr _oldBitmap = IntPtr.Zero;

        /// <summary>把 _surface 同步到离屏 GDI 位图（尺寸变化时重建）。</summary>
        void EnsureMemDc()
        {
            if (_memDC != IntPtr.Zero && _hBitmap != IntPtr.Zero &&
                _surface.Width == _memW && _surface.Height == _memH) return;

            ReleaseMemDc();
            IntPtr screen = GetDC(IntPtr.Zero);
            _memDC = CreateCompatibleDC(screen);
            ReleaseDC(IntPtr.Zero, screen);

            _hBitmap = _surface.GetHbitmap();
            _oldBitmap = SelectObject(_memDC, _hBitmap);
            _memW = _surface.Width;
            _memH = _surface.Height;
        }

        int _memW, _memH;

        void ReleaseMemDc()
        {
            if (_memDC != IntPtr.Zero)
            {
                if (_oldBitmap != IntPtr.Zero) SelectObject(_memDC, _oldBitmap);
                DeleteDC(_memDC);
                _memDC = IntPtr.Zero;
                _oldBitmap = IntPtr.Zero;
            }
            if (_hBitmap != IntPtr.Zero)
            {
                DeleteObject(_hBitmap);
                _hBitmap = IntPtr.Zero;
            }
            _memW = _memH = 0;
        }

        /// <summary>用 BitBlt 把指定区域推到屏幕（GDI+ DrawImage 在本机极慢）。</summary>
        void Present(Graphics target, Rectangle r)
        {
            IntPtr hdc = target.GetHdc();
            try
            {
                BitBlt(hdc, r.X, r.Y, r.Width, r.Height, _memDC, r.X, r.Y, 0x00CC0020);
            }
            finally
            {
                target.ReleaseHdc(hdc);
            }
        }


        /// <summary>统一的布局计算：三栏 + 边距，中央区吸收剩余宽度。</summary>
        struct Layout
        {
            public float Pad, Top, Gap, Bottom;
            public float LeftW, RightW, CenterX, CenterW, BodyH;
            public Rectangle RHeader, RLeft, RCenter, RRight;
        }

        Layout GetLayout(int W, int H)
        {
            Layout L = new Layout();
            L.Pad = Gfx.PF(22);
            L.Top = Gfx.PF(96);
            L.Gap = Gfx.PF(18);
            L.Bottom = Gfx.PF(18);
            // 左右栏按比例给宽，保证任何分辨率下都铺满
            L.LeftW = W * 0.185f;
            L.RightW = W * 0.245f;
            float minCenter = Gfx.PF(240);
            L.CenterX = L.Pad + L.LeftW + L.Gap;
            L.CenterW = W - L.Pad * 2 - L.LeftW - L.RightW - L.Gap * 2;
            if (L.CenterW < minCenter)
            {
                L.CenterW = minCenter;
                L.LeftW = (W - L.Pad * 2 - L.Gap * 2 - minCenter) * 0.43f;
                L.RightW = (W - L.Pad * 2 - L.Gap * 2 - minCenter) * 0.57f;
                L.CenterX = L.Pad + L.LeftW + L.Gap;
            }
            L.BodyH = H - L.Top - L.Bottom;

            L.RHeader = new Rectangle(0, 0, W, (int)L.Top);
            L.RLeft = new Rectangle((int)L.Pad, (int)L.Top, (int)L.LeftW, (int)L.BodyH);
            L.RCenter = new Rectangle((int)L.CenterX, (int)L.Top, (int)L.CenterW, (int)L.BodyH);
            L.RRight = new Rectangle((int)(L.CenterX + L.CenterW + L.Gap), (int)L.Top,
                                     (int)L.RightW, (int)L.BodyH);
            return L;
        }


        // ---------------------------------------------------- 绘制
        protected override void OnPaint(PaintEventArgs e)
        {
            int cw = ClientSize.Width, ch = ClientSize.Height;
            if (cw < 8 || ch < 8 || e.Graphics == null) return;

            // 1:1 渲染，不做整屏缩放（缩放合成是 4K 下最大的开销）
            _rs = 1f;
            if (_surface == null || _surface.Width != cw || _surface.Height != ch)
            {
                if (_sg != null) { _sg.Dispose(); _sg = null; }
                if (_surface != null) { _surface.Dispose(); _surface = null; }
                _surface = new Bitmap(cw, ch);
                _sg = Graphics.FromImage(_surface);
                _wave.Reset();
                _needsFullPaint = true;
                _staticSig = "";
                _rightSig = "";
                if (_staticLayer != null) { _staticLayer.Dispose(); _staticLayer = null; }
                DisposeCardPaths();
            }
            if (_sg == null) return;

            long pt0 = Stopwatch.GetTimestamp();

            Rectangle clip = e.ClipRectangle;
            bool full = _needsFullPaint || (clip.Width >= cw - 2 && clip.Height >= ch - 2);
            if (full) _needsFullPaint = false;
            _sg.ResetTransform();
            Gfx.SetupGraphics(_sg);
            if (full) Render(_sg, cw, ch);
            else RenderRegion(_sg, cw, ch, clip);

            Gfx.SetupGraphics(e.Graphics);
            // 整幅 3840x2160 拷贝约 33MB，是局部刷新的主要开销；
            // 非全量刷新时只把失效矩形贴到屏幕。
            Rectangle dst = Rectangle.Intersect(clip, new Rectangle(0, 0, cw, ch));
            if (full || dst.Width <= 0 || dst.Height <= 0)
                e.Graphics.DrawImageUnscaled(_surface, 0, 0);
            else
                e.Graphics.DrawImage(_surface, dst, dst, GraphicsUnit.Pixel);
            _paintMs = (float)((Stopwatch.GetTimestamp() - pt0) * 1000.0 / Stopwatch.Frequency);
        }

        void Render(Graphics g, int W, int H)
        {

            Layout L = GetLayout(W, H);
            float leftW = L.LeftW, rightW = L.RightW, pad = L.Pad;
            float top = L.Top, gap = L.Gap, bodyH = L.BodyH;
            float centerX = L.CenterX, centerW = L.CenterW;

            // 有对话框（成绩页/输入框/设备选择）时，主界面完全不绘制：
            // 单开一页，杜绝层叠遮挡与残影。
            if (_dialog != null)
            {
                g.Clear(Theme.Bg);
                _dialog.Render(g, W, H);
                if (ShowStats) DrawStats(g, W, H);
                return;
            }

            EnsureStaticLayer(W, H, L);

            // 静态骨架（背景 + 卡片底板）整幅贴上
            if (_staticLayer != null)
            {
                System.Drawing.Drawing2D.GraphicsState gs = g.Save();
                g.ResetTransform();
                g.DrawImageUnscaled(_staticLayer, 0, 0);
                g.Restore(gs);
            }
            else
            {
                g.Clear(Theme.Bg);
            }

            DrawHeader(g, pad, W);
            DrawLeft(g, pad, top, leftW, bodyH);
            DrawCenter(g, centerX, top, centerW, bodyH);
            DrawRight(g, centerX + centerW + gap, top, rightW, bodyH);

            if (ShowStats) DrawStats(g, W, H);
        }



        /// <summary>按裁剪区只重绘受影响区块（4K 下把每帧开销降到 ~15ms）。</summary>
        /// <summary>
        /// 局部刷新：整幅重画一次内容，但用 SetClip 把输出限制在失效区域内。
        /// （GDI+ 会自动裁掉区域外的绘制，既保证内容正确，又只拷贝变化像素。）
        /// </summary>
        void RenderRegion(Graphics g, int W, int H, Rectangle clip)
        {
            if (_dialog != null) { Render(g, W, H); return; }
            Layout L = GetLayout(W, H);
            EnsureStaticLayer(W, H, L);

            // ---- 先铺底，否则新旧内容会叠加成重影 ----
            // 头部含背景网格，从静态层取（每秒最多一次，开销可接受）
            if (clip.IntersectsWith(L.RHeader) && _staticLayer != null)
            {
                Rectangle r = Rectangle.Intersect(clip, L.RHeader);
                if (r.Width > 0 && r.Height > 0)
                    g.DrawImage(_staticLayer, r, r, GraphicsUnit.Pixel);
            }

            // 卡片区域是不透明纯色，按圆角形状裁剪后填充
            // （直接用矩形填会在圆角处留下直角色带，就是"边缘割裂感"的来源）
            Rectangle inner = waveAreaRect(L);
            FillCard(g, clip, L.RLeft, _pLeftCard);

            // 左下第二张卡（挑战目标 / 麦克风）
            float dbCardH2 = Gfx.PF(268);
            Rectangle leftCard2 = new Rectangle(
                (int)L.Pad, (int)(L.Top + dbCardH2 + Gfx.PF(18)),
                (int)L.LeftW,
                (int)Math.Max(Gfx.PF(120), L.BodyH - dbCardH2 - Gfx.PF(18)));
            FillCard(g, clip, leftCard2, _pLeftCard2);

            if (!inner.Contains(clip)) FillCard(g, clip, L.RCenter, _pCenterCard);
            FillCard(g, clip, L.RRight, _pRightCard);

            // 只重画与 clip 相交的区块（右栏内容变化少，多数帧可跳过）
            if (clip.IntersectsWith(L.RHeader))
                WithClip(g, clip, delegate { DrawHeader(g, L.Pad, W); });
            if (clip.IntersectsWith(L.RLeft))
                WithClip(g, clip, delegate { DrawLeft(g, L.Pad, L.Top, L.LeftW, L.BodyH); });
            if (clip.IntersectsWith(L.RCenter))
                WithClip(g, clip, delegate { DrawCenter(g, L.CenterX, L.Top, L.CenterW, L.BodyH); });
            if (clip.IntersectsWith(L.RRight))
                WithClip(g, clip, delegate { DrawRight(g, L.CenterX + L.CenterW + L.Gap, L.Top, L.RightW, L.BodyH); });
        }

        /// <summary>在 clip 与卡片圆角形状的交集内填入卡片底色。</summary>
        void FillCard(Graphics g, Rectangle clip, Rectangle area, GraphicsPath shape)
        {
            if (shape == null || !clip.IntersectsWith(area)) return;
            GraphicsState gs = g.Save();
            g.SetClip(clip, CombineMode.Intersect);
            g.SetClip(shape, CombineMode.Intersect);
            using (SolidBrush b = new SolidBrush(Theme.Card))
                g.FillRectangle(b, clip);
            g.Restore(gs);
        }

        /// <summary>声波绘制区域（与 DrawCenter 完全一致），供失效/裁剪判断共用。</summary>
        Rectangle waveAreaRect(Layout L)
        {
            float pad = Gfx.PF(16);
            return new Rectangle(
                (int)(L.CenterX + pad), (int)(L.Top + Gfx.PF(36)),
                Math.Max(10, (int)(L.CenterW - pad * 2)),
                Math.Max(10, (int)(L.BodyH - Gfx.PF(50))));
        }

        void WithClip(Graphics g, Rectangle clip, Action draw)
        {
            GraphicsState gs = g.Save();
            g.SetClip(clip, CombineMode.Intersect);
            draw();
            g.Restore(gs);
        }

        /// <summary>静态骨架：背景网格 + 三张卡片底板（尺寸/缩放变化时才重建）。</summary>
        void EnsureStaticLayer(int W, int H, Layout L)
        {
            float pad = L.Pad, leftW = L.LeftW, rightW = L.RightW, top = L.Top;
            float gap = L.Gap, bodyH = L.BodyH, centerX = L.CenterX, centerW = L.CenterW;
            string sig = W + "x" + H + "|" + _rs.ToString("0.000");
            if (_staticLayer != null && sig == _staticSig) return;

            if (_staticLayer != null) _staticLayer.Dispose();
            int bw = Math.Max(8, (int)Math.Round(W * _rs));
            int bh = Math.Max(8, (int)Math.Round(H * _rs));
            _staticLayer = new Bitmap(bw, bh);
            _staticSig = sig;

            using (Graphics g = Graphics.FromImage(_staticLayer))
            {
                g.ScaleTransform(_rs, _rs);
                Gfx.SetupGraphics(g);
                g.Clear(Theme.Bg);

                int step = Gfx.P(64);
                using (Pen gp = new Pen(Color.FromArgb(9, 13, 23), 1f))
                {
                    for (int x = 0; x < W; x += step) g.DrawLine(gp, x, 0, x, H);
                    for (int y = 0; y < H; y += step) g.DrawLine(gp, 0, y, W, y);
                }

                Gfx.Card(g, new RectangleF(pad, top, leftW, bodyH),
                         Gfx.PF(24), Theme.Card, Theme.Stroke);
                Gfx.Card(g, new RectangleF(centerX, top, centerW, bodyH),
                         Gfx.PF(26), Theme.Card, Theme.Stroke);
                Gfx.Card(g, new RectangleF(centerX + centerW + gap, top, rightW, bodyH),
                         Gfx.PF(24), Theme.Card, Theme.Stroke);

                float dbCardH = Gfx.PF(268);
                float y2 = top + dbCardH + Gfx.PF(18);
                float h2 = bodyH - dbCardH - Gfx.PF(18);
                if (h2 < Gfx.PF(120)) h2 = Gfx.PF(120);
                Gfx.Card(g, new RectangleF(pad, y2, leftW, h2),
                         Gfx.PF(22), Theme.Card, Theme.Stroke);
            }

            BuildCardPaths(L);
        }

        /// <summary>预生成四张卡片的圆角路径（用于局部填充裁剪）。</summary>
        void BuildCardPaths(Layout L)
        {
            DisposeCardPaths();
            float dbCardH = Gfx.PF(268);
            float y2 = L.Top + dbCardH + Gfx.PF(18);
            float h2 = L.BodyH - dbCardH - Gfx.PF(18);
            if (h2 < Gfx.PF(120)) h2 = Gfx.PF(120);

            _pLeftCard = Gfx.RoundRect(new RectangleF(L.Pad, L.Top, L.LeftW, dbCardH), Gfx.PF(24));
            _pLeftCard2 = Gfx.RoundRect(new RectangleF(L.Pad, y2, L.LeftW, h2), Gfx.PF(22));
            _pCenterCard = Gfx.RoundRect(new RectangleF(L.CenterX, L.Top, L.CenterW, L.BodyH), Gfx.PF(26));
            _pRightCard = Gfx.RoundRect(
                new RectangleF(L.CenterX + L.CenterW + L.Gap, L.Top, L.RightW, L.BodyH), Gfx.PF(24));
        }

        void DisposeCardPaths()
        {
            if (_pLeftCard != null) { _pLeftCard.Dispose(); _pLeftCard = null; }
            if (_pLeftCard2 != null) { _pLeftCard2.Dispose(); _pLeftCard2 = null; }
            if (_pCenterCard != null) { _pCenterCard.Dispose(); _pCenterCard = null; }
            if (_pRightCard != null) { _pRightCard.Dispose(); _pRightCard = null; }
        }

        // ---------------------------------------------------- 顶部
        void DrawHeader(Graphics g, float pad, int W)
        {
            float y = Gfx.PF(16);

            // 标志
            using (GraphicsPath p1 = Gfx.RoundRect(new RectangleF(pad, y + Gfx.PF(4), Gfx.PF(9), Gfx.PF(18)), Gfx.PF(4)))
            using (SolidBrush b = new SolidBrush(Theme.Cyan)) g.FillPath(b, p1);
            using (GraphicsPath p2 = Gfx.RoundRect(new RectangleF(pad, y + Gfx.PF(21), Gfx.PF(9), Gfx.PF(17)), Gfx.PF(4)))
            using (SolidBrush b = new SolidBrush(Theme.Orange)) g.FillPath(b, p2);

            float tx = pad + Gfx.PF(20);
            SizeF titleSz = Gfx.Text(g, "书声琅琅 · 早晚读书声监测", Gfx.Ui(28, true), Theme.Text, tx, y);

            string sub = _audio.IsDemo ? "演示模式（模拟书声）· " + _audio.Status : _audio.Status;
            SizeF subSz = Gfx.Text(g, sub, Gfx.Ui(13, false), Theme.Dim, tx, y + Gfx.PF(38));

            // 版权署名（紧跟设备状态之后，弱化显示，不抢占视觉焦点）
            Gfx.Text(g, "　© 2026 WalesLiao（廖思親）",
                     Gfx.Ui(11, false), Theme.Dim2,
                     tx + subSz.Width + Gfx.PF(6), y + Gfx.PF(40));

            // 右上：时间 + 状态 + 全屏按钮
            float rightX = W - pad;
            float btnW = Gfx.PF(100), btnH = Gfx.PF(34);
            _btnFull = new RectangleF(rightX - btnW, y + Gfx.PF(6), btnW, btnH);
            DrawPill(g, _btnFull, "退出全屏", _hoverKey == "full", false, true, 13);

            float badgeW = Gfx.PF(186), badgeH = Gfx.PF(34);
            float badgeX = _btnFull.X - Gfx.PF(12) - badgeW;
            RectangleF badge = new RectangleF(badgeX, y + Gfx.PF(6), badgeW, badgeH);
            DrawBadge(g, badge, _audio.IsDemo);

            // 时钟（右对齐，避免与标题重叠）
            string timeText = DateTime.Now.ToString("HH:mm:ss");
            Font timeFont = Gfx.Num(32, true);
            SizeF tsz = Gfx.Measure(g, timeText, timeFont);
            float clockRight = badgeX - Gfx.PF(18);
            Gfx.Text(g, timeText, timeFont, Theme.Text, clockRight - tsz.Width, y);

            string dateText = DateTime.Now.ToString("yyyy-MM-dd") + "  " + WeekdayCN(DateTime.Now);
            Gfx.TextRight(g, dateText, Gfx.Ui(12, false), Theme.Dim, clockRight, y + Gfx.PF(40));
        }

        static string WeekdayCN(DateTime d)
        {
            string[] w = { "周日", "周一", "周二", "周三", "周四", "周五", "周六" };
            return w[(int)d.DayOfWeek];
        }

        void DrawBadge(Graphics g, RectangleF r, bool demo)
        {
            Color c = demo ? Theme.Amber : Theme.Green;
            string text = demo ? "演示模式" : "麦克风已连接";
            using (GraphicsPath p = Gfx.RoundRect(r, r.Height / 2))
            using (SolidBrush b = new SolidBrush(Theme.Mix(c, Theme.Bg, 0.86f)))
                g.FillPath(b, p);
            using (GraphicsPath p = Gfx.RoundRect(r, r.Height / 2))
            using (Pen pen = new Pen(Theme.Mix(c, Theme.Bg, 0.62f), Math.Max(1f, Gfx.S)))
                g.DrawPath(pen, p);
            float d = Gfx.PF(5);
            using (SolidBrush b = new SolidBrush(c))
                g.FillEllipse(b, r.X + Gfx.PF(14), r.Y + r.Height / 2 - d, d * 2, d * 2);
            Gfx.TextCenterMid(g, text, Gfx.Ui(12, true), Theme.Mix(c, Color.White, 0.3f),
                              r.X + r.Width / 2 + Gfx.PF(8), r.Y + r.Height / 2);
        }

        // ---------------------------------------------------- 左栏
        void DrawLeft(Graphics g, float x, float y, float w, float h)
        {
            float dbCardH = Gfx.PF(268);
            RectangleF card = new RectangleF(x, y, w, dbCardH);

            double db = _audio.Db;
            Color accent = Theme.LevelColor(db);
            float energy = Theme.EnergyOf(db);
            // 底板已在静态层画好；这里只叠一层随音量变化的柔光
            DrawCardGlowOverlay(g, card, Gfx.PF(24), accent, 0.10f + 0.40f * energy);

            float px = card.X + Gfx.PF(20);
            float pw = card.Width - Gfx.PF(40);
            float py = card.Y + Gfx.PF(18);

            Gfx.Text(g, "当前声压级", Gfx.Ui(14, false), Theme.Dim, px, py);
            py += Gfx.PF(24);

            bool calibrating = !_audio.IsDemo && !_audio.AutoCalibrated;
            string big = calibrating ? "--" : ((int)Math.Round(db)).ToString();
            Color bigColor = calibrating ? Theme.Dim : accent;

            // 大数字：固定区域，字号按宽度自适应，绝不溢出
            float numAreaH = Gfx.PF(84);
            Font numFont = Gfx.FitFixed(g, "888", 78, pw * 0.62f, true);
            SizeF nsz = Gfx.Measure(g, big, numFont);
            Gfx.Text(g, big, numFont, bigColor, px, py + (numAreaH - nsz.Height) / 2);

            // 单位固定在数字右侧的独立列，避免叠字
            float unitX = px + nsz.Width + Gfx.PF(10);
            Gfx.Text(g, "dB", Gfx.Ui(17, true), Theme.Dim, unitX, py + Gfx.PF(18));
            Gfx.Text(g, "实时", Gfx.Ui(11, false), Theme.Dim2, unitX, py + Gfx.PF(44));
            py += numAreaH + Gfx.PF(4);

            string praise = calibrating ? "正在校准环境底噪…" : Theme.PraiseText(db);
            Gfx.Text(g, praise, Gfx.Ui(17, true), calibrating ? Theme.Dim : accent, px, py);
            py += Gfx.PF(30);

            // 能量条
            DrawEnergyBar(g, new RectangleF(px, py, pw, Gfx.PF(56)), energy, Theme.EnergyOf(_audio.PeakDb));
            py += Gfx.PF(64);

            // 峰值
            string peak = _audio.PeakDb > 0 ? ((int)Math.Round(_audio.PeakDb)).ToString() : "--";
            Gfx.Text(g, "峰值", Gfx.Ui(12, false), Theme.Dim, px, py);
            Gfx.Text(g, peak, Gfx.Num(24, true), Theme.Amber, px, py + Gfx.PF(16));
            Gfx.Text(g, "dB", Gfx.Ui(11, false), Theme.Dim2, px + Gfx.PF(46), py + Gfx.PF(26));

            // ---- 第二张卡：目标 / 校准 ----
            float y2 = y + dbCardH + Gfx.PF(18);
            float h2 = h - dbCardH - Gfx.PF(18);
            if (h2 < Gfx.PF(120)) h2 = Gfx.PF(120);
            RectangleF card2 = new RectangleF(x, y2, w, h2);
            // 底板已在静态层绘制

            float cx2 = card2.X + Gfx.PF(16);
            float cw2 = card2.Width - Gfx.PF(32);
            float cy2 = card2.Y + Gfx.PF(14);

            Gfx.Text(g, "挑战目标", Gfx.Ui(14, true), Theme.Text, cx2, cy2);
            Gfx.TextRight(g, ((int)_target) + " dB", Gfx.Num(14, true), Theme.Orange, cx2 + cw2, cy2);
            cy2 += Gfx.PF(26);

            // 目标分段
            float segGap = Gfx.PF(5);
            float segW = (cw2 - segGap * 3) / 4;
            for (int i = 0; i < 4; i++)
            {
                RectangleF r = new RectangleF(cx2 + i * (segW + segGap), cy2, segW, Gfx.PF(30));
                _btnTargets[i] = r;
                bool on = Math.Abs(_target - TargetOpt[i]) < 0.5;
                DrawPill(g, r, TargetOpt[i].ToString(), _hoverKey == "t" + i, on, false, 12);
            }
            cy2 += Gfx.PF(38);

            Gfx.Text(g, "超过目标线越久，得分越高", Gfx.Ui(10, false), Theme.Dim2, cx2, cy2);
            cy2 += Gfx.PF(22);

            using (Pen p = new Pen(Theme.Stroke, Math.Max(1f, Gfx.S)))
                g.DrawLine(p, cx2, cy2, cx2 + cw2, cy2);
            cy2 += Gfx.PF(10);

            Gfx.Text(g, "麦克风", Gfx.Ui(13, true), Theme.Text, cx2, cy2);
            Gfx.TextRight(g, FormatOffset(_audio.Offset), Gfx.Num(12, true), Theme.Cyan, cx2 + cw2, cy2 + Gfx.PF(2));
            cy2 += Gfx.PF(22);

            float bw = (cw2 - Gfx.PF(6) * 3) / 4;
            _btnCal = new RectangleF(cx2, cy2, bw, Gfx.PF(28));
            _btnMinus = new RectangleF(cx2 + bw + Gfx.PF(6), cy2, bw, Gfx.PF(28));
            _btnPlus = new RectangleF(cx2 + (bw + Gfx.PF(6)) * 2, cy2, bw, Gfx.PF(28));
            _btnDevice = new RectangleF(cx2 + (bw + Gfx.PF(6)) * 3, cy2, bw, Gfx.PF(28));
            DrawPill(g, _btnCal, "校准", _hoverKey == "cal", false, false, 11);
            DrawPill(g, _btnMinus, "－2", _hoverKey == "minus", false, false, 11);
            DrawPill(g, _btnPlus, "＋2", _hoverKey == "plus", false, false, 11);
            DrawPill(g, _btnDevice, "切换", _hoverKey == "dev", false, false, 11);
            cy2 += Gfx.PF(34);

            // 状态说明：单行省略，绝不换行叠字
            string info = "输入 " + _audio.LastDbfs.ToString("0") + " dBFS";
            Gfx.Text(g, info, Gfx.Ui(10, false), Theme.Dim2, cx2, cy2);
            cy2 += Gfx.PF(15);
            if (_audio.Note.Length > 0)
            {
                string note = Ellipsis(g, _audio.Note, Gfx.Ui(10, false), cw2);
                Gfx.Text(g, note, Gfx.Ui(10, false), Theme.Dim2, cx2, cy2);
            }
        }


        /// <summary>卡片内侧柔光：低成本的一圈半透明描边，替代整卡重绘。</summary>
        static void DrawCardGlowOverlay(Graphics g, RectangleF r, float radius, Color glow, float strength)
        {
            if (strength <= 0.02f) return;
            RectangleF inner = r;
            inner.Inflate(-Gfx.PF(1), -Gfx.PF(1));
            using (GraphicsPath p = Gfx.RoundRect(inner, radius))
            using (Pen pen = new Pen(Theme.Mix(Theme.Card, glow, strength * 1.4f), Math.Max(2f, Gfx.PF(2))))
            {
                g.DrawPath(pen, p);
            }
        }

        static string FormatOffset(double v)
        {
            return (v >= 0 ? "+" : "") + ((int)Math.Round(v)).ToString() + " dB";
        }

        /// <summary>按可用宽度截断文字并加省略号（避免换行叠字）。</summary>
        static string Ellipsis(Graphics g, string text, Font f, float maxW)
        {
            if (Gfx.Measure(g, text, f).Width <= maxW) return text;
            for (int n = text.Length - 1; n > 0; n--)
            {
                string s = text.Substring(0, n) + "…";
                if (Gfx.Measure(g, s, f).Width <= maxW) return s;
            }
            return "";
        }

        void DrawEnergyBar(Graphics g, RectangleF r, float value, float peak)
        {
            float barH = Gfx.PF(10);
            RectangleF track = new RectangleF(r.X, r.Y + Gfx.PF(6), r.Width, barH);
            using (GraphicsPath p = Gfx.RoundRect(track, barH / 2))
            using (SolidBrush b = new SolidBrush(Theme.CardHi))
                g.FillPath(b, p);

            if (value > 0.004f)
            {
                float vx = track.X + track.Width * value;
                // 渐变填充用 LinearGradientBrush 一次画完
                RectangleF fill = new RectangleF(track.X, track.Y, Math.Max(barH, vx - track.X), barH);
                using (GraphicsPath p = Gfx.RoundRect(fill, barH / 2))
                {
                    using (LinearGradientBrush lb = new LinearGradientBrush(
                        new RectangleF(track.X - 1, track.Y, track.Width + 2, barH),
                        Theme.Energy(0.02f), Theme.Energy(1f), LinearGradientMode.Horizontal))
                    {
                        g.FillPath(lb, p);
                    }
                }
                float rr = barH * 0.75f;
                using (SolidBrush b = new SolidBrush(Theme.Mix(Theme.Energy(value), Color.White, 0.55f)))
                    g.FillEllipse(b, vx - rr, track.Y + barH / 2 - rr, rr * 2, rr * 2);
            }

            // 目标线
            float tx = track.X + track.Width * Theme.EnergyOf(_target);
            using (Pen p = new Pen(Theme.Text, Math.Max(2f, Gfx.PF(2))))
                g.DrawLine(p, tx, track.Y - Gfx.PF(3), tx, track.Y + barH + Gfx.PF(3));
            Gfx.TextCenter(g, "目标", Gfx.Ui(10, false), Theme.Dim, tx, track.Y - Gfx.PF(15));

            // 刻度
            for (int i = 0; i <= 100; i += 20)
            {
                float sx = track.X + track.Width * i / 100f;
                using (Pen p = new Pen(Theme.Dim2, Math.Max(1f, Gfx.S)))
                    g.DrawLine(p, sx, track.Y + barH + Gfx.PF(5), sx, track.Y + barH + Gfx.PF(9));
                Gfx.TextCenter(g, i.ToString(), Gfx.Num(12, false), Theme.Dim2, sx, track.Y + barH + Gfx.PF(11));
            }
        }

        // ---------------------------------------------------- 中栏
        void DrawCenter(Graphics g, float x, float y, float w, float h)
        {
            RectangleF card = new RectangleF(x, y, w, h);
            // 底板已在静态层绘制

            float pad = Gfx.PF(16);
            float cx = card.X + pad;
            float cw = card.Width - pad * 2;

            Gfx.Text(g, "环境声波", Gfx.Ui(15, true), Theme.Text, cx, card.Y + Gfx.PF(12));

            double db = _audio.Db;
            bool calibrating = !_audio.IsDemo && !_audio.AutoCalibrated;
            string state = calibrating ? "校准中"
                : Theme.LevelText(db) + " · " + ((int)Math.Round(_audio.Level * 100)) + "%";
            Gfx.TextRight(g, state, Gfx.Ui(12, true), calibrating ? Theme.Dim : Theme.LevelColor(db),
                          cx + cw, card.Y + Gfx.PF(14));

            // 声波区域：把画面裁剪在卡片内
            RectangleF waveRect = new RectangleF(cx, card.Y + Gfx.PF(36), cw, card.Height - Gfx.PF(50));
            if (waveRect.Height < Gfx.PF(60)) return;

            GraphicsState st = g.Save();
            using (GraphicsPath clip = Gfx.RoundRect(
                new RectangleF(card.X + Gfx.PF(6), card.Y + Gfx.PF(34),
                               card.Width - Gfx.PF(12), card.Height - Gfx.PF(40)), Gfx.PF(18)))
                g.SetClip(clip);

            g.TranslateTransform(waveRect.X, waveRect.Y);
            _wave.Render(g, waveRect.Width, waveRect.Height);
            g.TranslateTransform(-waveRect.X, -waveRect.Y);

            g.Restore(st);          // 必须还原，否则后面的右栏会被裁掉
        }

        // ---------------------------------------------------- 右栏
        void DrawRight(Graphics g, float x, float y, float w, float h)
        {
            RectangleF card = new RectangleF(x, y, w, h);
            // 底板已在静态层绘制

            float px = card.X + Gfx.PF(16);
            float pw = card.Width - Gfx.PF(32);
            float py = card.Y + Gfx.PF(14);

            Gfx.Text(g, "定时挑战", Gfx.Ui(16, true), Theme.Text, px, py);
            string stText = StateText(_timer.State);
            Gfx.TextRight(g, stText, Gfx.Ui(12, true), StateColor(_timer.State), px + pw, py + Gfx.PF(3));
            py += Gfx.PF(30);

            // 圆环
            float ringSize = Math.Min(pw, Gfx.PF(200));
            float rx = card.X + (card.Width - ringSize) / 2;
            _ringRect = new RectangleF(rx, py, ringSize, ringSize);
            DrawRing(g, _ringRect);
            py += ringSize + Gfx.PF(10);

            // 预设
            float gap = Gfx.PF(5);
            float bw = (pw - gap * 2) / 3;
            for (int i = 0; i < 6; i++)
            {
                float bx = px + (i % 3) * (bw + gap);
                float by = py + (i / 3) * (Gfx.PF(32) + gap);
                RectangleF r = new RectangleF(bx, by, bw, Gfx.PF(32));
                _btnPresets[i] = r;
                bool on = Math.Abs(_timer.Duration - Presets[i]) < 0.5;
                DrawPill(g, r, PresetText[i], _hoverKey == "p" + i, on, false, 12);
            }
            py += Gfx.PF(32) * 2 + gap + Gfx.PF(8);

            _btnCustom = new RectangleF(px, py, pw, Gfx.PF(32));
            DrawPill(g, _btnCustom, CustomLabel(), _hoverKey == "custom", false, false, 12);
            py += Gfx.PF(32) + Gfx.PF(12);

            // 开始/暂停
            _btnStart = new RectangleF(px, py, pw, Gfx.PF(46));
            string startText = _timer.State == "running" ? "暂停" :
                               _timer.State == "paused" ? "继续" :
                               _timer.State == "done" ? "再来一次" : "开始挑战";
            DrawPill(g, _btnStart, startText, _hoverKey == "start",
                     false, false, 17, _timer.State == "running" ? PillStyle.Danger : PillStyle.Hot);
            py += Gfx.PF(46) + Gfx.PF(8);

            float halfW = (pw - Gfx.PF(8)) / 2;
            _btnReset = new RectangleF(px, py, halfW, Gfx.PF(32));
            _btnReport = new RectangleF(px + halfW + Gfx.PF(8), py, halfW, Gfx.PF(32));
            DrawPill(g, _btnReset, "重置", _hoverKey == "reset", false, false, 12);
            DrawPill(g, _btnReport, "查看成绩", _hoverKey == "report", false,
                     _report != null, 12, PillStyle.Ghost, _report == null);
            py += Gfx.PF(32) + Gfx.PF(14);

            // 实时统计
            DrawLiveStats(g, px, py, pw);
        }

        string CustomLabel()
        {
            int secs = (int)Math.Round(_timer.Duration);
            string tail = secs % 60 == 0 ? (secs / 60) + " 分" : (secs / 60) + " 分 " + (secs % 60).ToString("00") + " 秒";
            return "自定义时长…  当前 " + tail;
        }

        static string StateText(string s)
        {
            switch (s)
            {
                case "running": return "挑战中";
                case "paused": return "已暂停";
                case "done": return "挑战结束";
                default: return "待机";
            }
        }

        static Color StateColor(string s)
        {
            switch (s)
            {
                case "running": return Theme.Orange;
                case "paused": return Theme.Amber;
                case "done": return Theme.Green;
                default: return Theme.Cyan;
            }
        }

        void DrawRing(Graphics g, RectangleF r)
        {
            float side = Math.Min(r.Width, r.Height);
            float pad = side * 0.06f;
            RectangleF ring = new RectangleF(r.X + (r.Width - side) / 2 + pad,
                                            r.Y + (r.Height - side) / 2 + pad,
                                            side - pad * 2, side - pad * 2);
            float width = Math.Max(Gfx.PF(6), side * 0.05f);

            // 轨道
            using (Pen p = new Pen(Theme.CardHi, width))
                g.DrawEllipse(p, ring);

            // 刻度
            float ccx = ring.X + ring.Width / 2, ccy = ring.Y + ring.Height / 2;
            float rOut = ring.Width / 2 - width / 2 - Gfx.PF(5);
            using (Pen tick = new Pen(Theme.Stroke, Math.Max(1f, Gfx.S)))
            {
                for (int i = 0; i < 60; i++)
                {
                    double a = -Math.PI / 2 + i * Math.PI / 30;
                    bool major = i % 5 == 0;
                    float rIn = rOut - (major ? Gfx.PF(9) : Gfx.PF(4));
                    tick.Color = major ? Theme.Dim2 : Theme.Stroke;
                    g.DrawLine(tick,
                        (float)(ccx + rIn * Math.Cos(a)), (float)(ccy + rIn * Math.Sin(a)),
                        (float)(ccx + rOut * Math.Cos(a)), (float)(ccy + rOut * Math.Sin(a)));
                }
            }

            // 进度弧
            float prog = _timer.Progress;
            Color arcColor = StateColor(_timer.State);
            if (prog > 0.002f)
            {
                using (Pen glow = new Pen(Theme.Alpha(arcColor, 0.35f), width + Gfx.PF(9)))
                using (Pen p = new Pen(arcColor, width))
                {
                    glow.StartCap = LineCap.Round; glow.EndCap = LineCap.Round;
                    p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                    g.DrawArc(glow, ring, -90, 360 * prog);
                    g.DrawArc(p, ring, -90, 360 * prog);
                }
                // 端点小球
                double ea = (-90 + 360 * prog) * Math.PI / 180.0;
                float er = ring.Width / 2;
                float ex = (float)(ccx + er * Math.Cos(ea));
                float ey = (float)(ccy + er * Math.Sin(ea));
                float pr = Math.Max(3f, width * 0.45f);
                using (SolidBrush b = new SolidBrush(arcColor))
                    g.FillEllipse(b, ex - pr, ey - pr, pr * 2, pr * 2);
            }

            // 中央时间：自适应字号，绝不超出圆环
            // 用最宽的样板 "88:88" 定字号并锁定，避免 1/9 数字宽度差导致字号跳动
            string clock = _timer.Clock();
            Font timeFont = Gfx.FitFixed(g, "88:88", side * 0.225f, ring.Width * 0.66f, true);
            SizeF csz = Gfx.Measure(g, clock, timeFont);
            Gfx.Text(g, clock, timeFont, Theme.Text, ccx - csz.Width / 2, ccy - csz.Height * 0.62f);

            string cap = StateText(_timer.State);
            if (_timer.State == "idle") cap = "准备开始";
            Gfx.TextCenter(g, cap, Gfx.Ui(Math.Max(11, side * 0.058f), false),
                           Theme.Dim, ccx, ccy + side * 0.20f);
        }

        void DrawLiveStats(Graphics g, float x, float y, float w)
        {
            float colW = w / 2;

            Gfx.Text(g, "实时得分", Gfx.Ui(12, false), Theme.Dim, x, y);
            int score = _rec.Count > 0 ? _rec.LiveScore : 0;
            Gfx.Text(g, score.ToString(), Gfx.Num(26, true),
                     _rec.Count > 0 ? Theme.Energy(score / 100f) : Theme.Dim, x, y + Gfx.PF(16));
            Gfx.Text(g, "分", Gfx.Ui(11, false), Theme.Dim2,
                     x + Gfx.Measure(g, score.ToString(), Gfx.Num(26, true)).Width + Gfx.PF(4),
                     y + Gfx.PF(30));

            float x2 = x + colW;
            Gfx.Text(g, "达标占比", Gfx.Ui(12, false), Theme.Dim, x2, y);
            string hit = _rec.Count > 0 ? ((int)Math.Round(_rec.HitPct)).ToString() : "--";
            Gfx.Text(g, hit, Gfx.Num(26, true), _rec.Count > 0 ? Theme.Green : Theme.Dim, x2, y + Gfx.PF(16));
            Gfx.Text(g, "%", Gfx.Ui(11, false), Theme.Dim2,
                     x2 + Gfx.Measure(g, hit, Gfx.Num(26, true)).Width + Gfx.PF(4), y + Gfx.PF(30));

            y += Gfx.PF(52);
            if (_rec.Count > 0)
            {
                string line = "本次平均 " + _rec.LiveAvg.ToString("0.0") + " dB · 连续达标 " + _rec.BestStreak + " 帧";
                Font f = Gfx.Ui(11, false);
                Gfx.Text(g, Ellipsis(g, line, f, w), f, Theme.Dim2, x, y);
            }
        }

        // ---------------------------------------------------- 药丸按钮
        enum PillStyle { Ghost, Hot, Danger, Primary, Accent }

        void DrawPill(Graphics g, RectangleF r, string text, bool hover, bool active,
                      bool disabled, float fontSize)
        {
            DrawPill(g, r, text, hover, active, disabled, fontSize,
                     active ? PillStyle.Primary : PillStyle.Ghost, false);
        }

        void DrawPill(Graphics g, RectangleF r, string text, bool hover, bool active,
                      bool disabled, float fontSize, PillStyle style)
        {
            DrawPill(g, r, text, hover, active, disabled, fontSize, style, false);
        }

        void DrawPill(Graphics g, RectangleF r, string text, bool hover, bool active,
                      bool disabled, float fontSize, PillStyle style, bool forceDisable)
        {
            if (forceDisable) disabled = true;
            Color fill, fg;
            switch (style)
            {
                case PillStyle.Hot: fill = Theme.Orange; fg = Color.FromArgb(35, 16, 0); break;
                case PillStyle.Danger: fill = Theme.Red; fg = Color.FromArgb(36, 5, 16); break;
                case PillStyle.Primary: fill = Theme.Cyan; fg = Color.FromArgb(3, 21, 31); break;
                case PillStyle.Accent: fill = Theme.Green; fg = Color.FromArgb(3, 32, 26); break;
                default: fill = active ? Theme.Cyan : Theme.CardHi; fg = active ? Color.FromArgb(3, 21, 31) : Theme.Text; break;
            }
            if (style == PillStyle.Ghost && active) { fill = Theme.Cyan; fg = Color.FromArgb(3, 21, 31); }
            if (hover && !disabled) fill = Theme.Mix(fill, Color.White, 0.14f);
            if (disabled) { fill = Theme.Mix(fill, Theme.Bg, 0.6f); fg = Theme.Dim2; }

            using (GraphicsPath p = Gfx.RoundRect(r, r.Height / 2))
            {
                using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
                if (style == PillStyle.Ghost && !active)
                {
                    using (Pen pen = new Pen(Theme.Stroke, Math.Max(1f, Gfx.S)))
                        g.DrawPath(pen, p);
                }
            }
            Gfx.TextCenterMid(g, text, Gfx.Ui(fontSize, true), fg, r.X + r.Width / 2, r.Y + r.Height / 2);
        }


        // ---------------------------------------------------- 统计
        void DrawStats(Graphics g, int W, int H)
        {
            string line = string.Format("FPS {0:0} | paint {1:0.0}ms | bg {2:0.0} bars {3:0.0} wave {4:0.0} hud {5:0.0} | db {6:0}",
                _fps, _paintMs, _wave.MsBg, _wave.MsBars, _wave.MsWave, _wave.MsHud, _audio.Db);
            Font f = Gfx.Num(13, false);
            SizeF sz = Gfx.Measure(g, line, f);
            RectangleF box = new RectangleF(W - sz.Width - Gfx.PF(24), H - sz.Height - Gfx.PF(16),
                                            sz.Width + Gfx.PF(12), sz.Height + Gfx.PF(6));
            using (SolidBrush b = new SolidBrush(Color.FromArgb(180, 0, 0, 0)))
                g.FillRectangle(b, box);
            Gfx.Text(g, line, f, Theme.Green, box.X + Gfx.PF(6), box.Y + Gfx.PF(3));
        }

        // ---------------------------------------------------- 交互
        void OnMouseMove(object sender, MouseEventArgs e)
        {
            string key = HitTest(e.X, e.Y);
            if (key != _hoverKey)
            {
                _hoverKey = key;
                Cursor = key != null ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
            if (_dialog != null) _dialog.OnMove(e.X, e.Y);
        }

        void OnMouseDown(object sender, MouseEventArgs e)
        {
            _pressKey = HitTest(e.X, e.Y);
            if (_dialog != null) { _dialog.OnDown(e.X, e.Y); return; }
        }

        void OnMouseUp(object sender, MouseEventArgs e)
        {
            if (_dialog != null)
            {
                _dialog.OnUp(e.X, e.Y);
                string req = _dialog.ActivationRequested;
                if (req != null)
                {
                    _dialog.ActivationRequested = null;
                    _dialog.OnActivate(req, this);
                }
                return;
            }
            string key = HitTest(e.X, e.Y);
            if (key != null && key == _pressKey) Activate(key);
            _pressKey = null;
        }

        string HitTest(float x, float y)
        {
            if (_dialog != null) { string k = _dialog.HitTest(x, y); return k; }
            if (_btnFull.Contains(x, y)) return "full";
            if (_btnStart.Contains(x, y)) return "start";
            if (_btnReset.Contains(x, y)) return "reset";
            if (_btnReport.Contains(x, y)) return "report";
            if (_btnCustom.Contains(x, y)) return "custom";
            if (_btnCal.Contains(x, y)) return "cal";
            if (_btnMinus.Contains(x, y)) return "minus";
            if (_btnPlus.Contains(x, y)) return "plus";
            if (_btnDevice.Contains(x, y)) return "dev";
            int h = FindRect(_btnPresets, x, y);
            if (h >= 0) return "p" + h;
            int t = FindRect(_btnTargets, x, y);
            if (t >= 0) return "t" + t;
            return null;
        }

        static int FindRect(RectangleF[] arr, float x, float y)
        {
            for (int i = 0; i < arr.Length; i++)
                if (arr[i].Contains(x, y)) return i;
            return -1;
        }

        void Activate(string key)
        {
            if (_dialog != null)
            {
                _dialog.OnActivate(key, this);
                return;
            }
            if (key == "full") { ToggleFullscreen(); return; }
            if (key == "start") { ToggleRun(); return; }
            if (key == "reset") { ResetTimer(); return; }
            if (key == "report") { ShowReport(); return; }
            if (key == "custom") { ShowCustomDuration(); return; }
            if (key == "cal") { Calibrate(); return; }
            if (key == "minus") { SetOffset(_audio.Offset - 2); return; }
            if (key == "plus") { SetOffset(_audio.Offset + 2); return; }
            if (key == "dev") { ShowDeviceDialog(); return; }
            if (key.StartsWith("p")) { int i = int.Parse(key.Substring(1)); SetDuration(Presets[i]); return; }
            if (key.StartsWith("t")) { int i = int.Parse(key.Substring(1)); SetTarget(TargetOpt[i]); return; }
        }

        void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.F11) { ToggleFullscreen(); return; }
            if (e.KeyCode == Keys.Escape)
            {
                if (_dialog != null) { CloseDialog(); return; }
                if (_fullscreen) { ToggleFullscreen(); return; }
                Close(); return;
            }
            if (e.KeyCode == Keys.Space) { ToggleRun(); return; }
            if (e.KeyCode == Keys.R) { ResetTimer(); return; }
            if (e.KeyCode == Keys.F12) { ShowStats = !ShowStats; return; }
        }

        // ---------------------------------------------------- 操作
        void ToggleFullscreen()
        {
            _fullscreen = !_fullscreen;
            if (_fullscreen)
            {
                FormBorderStyle = FormBorderStyle.None;
                Size sc = PhysicalScreen();
                Bounds = new Rectangle(0, 0, sc.Width, sc.Height);
            }
            else
            {
                FormBorderStyle = FormBorderStyle.Sizable;
                Size sc2 = PhysicalScreen();
                ClientSize = new Size(Math.Min(sc2.Width - 40, (int)(1280 * Gfx.S)),
                                      Math.Min(sc2.Height - 80, (int)(760 * Gfx.S)));
                StartPosition = FormStartPosition.CenterScreen;
            }
            _wave.Reset();
            SaveConfig();
        }

        void SetDuration(int seconds)
        {
            if (_timer.State == "running") return;
            _timer.SetDuration(seconds);
            _report = null;
            SaveConfig();
        }

        void SetTarget(double db)
        {
            _target = db;
            _rec.Target = db;
            SaveConfig();
        }

        void SetOffset(double value)
        {
            // 收紧到合理区间：过大的补偿会把安静环境误判成很吵
            if (value < OFFSET_MIN) value = OFFSET_MIN;
            if (value > OFFSET_MAX) value = OFFSET_MAX;
            _audio.Offset = value;
            SaveConfig();
        }

        const double OFFSET_MIN = 60.0;
        const double OFFSET_MAX = 130.0;

        void Calibrate()
        {
            double dbfs = _audio.LastDbfs;
            if (dbfs > -92)
            {
                SetOffset(45.0 - dbfs);
                _audio.SetAutoCalibrate(false);
                _audio.Offset = _audio.Offset;
            }
        }

        void ToggleRun()
        {
            if (_timer.State == "running")
            {
                _timer.Pause();
                _rec.Stop();
            }
            else if (_timer.State == "paused")
            {
                _timer.Resume();
                _rec.Active = true;
            }
            else
            {
                CloseDialog();
                _timer.Start();
                _rec.Target = _target;
                _rec.Start();
                _report = null;
            }
        }

        public void ResetTimer()
        {
            _timer.Reset();
            _rec.Reset();
            _rec.Target = _target;
            _report = null;
            CloseDialog();
        }

        void OnFinish()
        {
            _rec.Stop();
            _report = _rec.Build(_timer.Duration);
            if (_report.Score > _bestScore) _bestScore = _report.Score;
            ShowReport();
        }

        void ShowReport()
        {
            if (_report == null) return;
            _dialog = new ReportDialog(_report, _bestScore);
            _needsFullPaint = true;
            Invalidate();
        }

        void ShowCustomDuration()
        {
            if (_timer.State == "running") return;
            _dialog = new InputDialog("设置挑战时长（分钟）",
                ((int)Math.Round(_timer.Duration / 60.0)).ToString(), this,
                delegate (string v)
                {
                    double minutes;
                    if (double.TryParse(v, out minutes) && minutes > 0)
                    {
                        int secs = (int)Math.Max(5, Math.Min(3600, minutes * 60));
                        SetDuration(secs);
                    }
                });
        }

        void ShowDeviceDialog()
        {
            _dialog = new DeviceDialog(this);
        }

        // ------------------------------------------------ 供对话框调用
        public int DeviceIndex { get { return _audio.DeviceIndex; } }

        public void SwitchDevice(int index)
        {
            _audio.Close();
            _audio = new AudioEngine();
            _audio.DeviceIndex = index;
            _audio.SetAutoCalibrate(Config.Offset <= 0);
            if (Config.Offset > 0) _audio.Offset = Config.Offset;
            _audio.Open();
            Config.Device = index;
            Config.Note = _audio.Note;
            SaveConfig();
        }

        public void CloseDialog()
        {
            _dialog = null;
            _needsFullPaint = true;
            if (_rightCache != null) { _rightCache.Dispose(); _rightCache = null; }
            Invalidate();
        }

        public Countdown Timer { get { return _timer; } }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            FlushConfig();
            _audio.Close();
            _audio.Dispose();
            if (_sg != null) _sg.Dispose();
            if (_surface != null) _surface.Dispose();
            _wave.Reset();
            base.OnFormClosing(e);
        }
    }
}
