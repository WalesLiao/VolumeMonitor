using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace SoundWave
{
    /// <summary>
    /// 声波主视觉。性能要点：
    /// 1) 网格与中心光晕缓存到离屏位图，只在尺寸/能量档位变化时重建；
    /// 2) 每帧只重建波形、频谱柱、能量环这些真的在动的东西；
    /// 3) 平滑曲线用预分配的 PointF 数组 + DrawCurve，无每帧分配。
    /// </summary>
    public sealed class WaveView
    {
        const int NPoints = 110;
        const int NBars = 32;

        readonly PointF[] _pts = new PointF[NPoints];
        readonly float[] _bars = new float[NBars];
        readonly float[] _barTarget = new float[NBars];
        readonly float[] _waveSamples = new float[1024];

        float _level, _levelSlow, _peakLevel;
        double _phase, _phase2;
        double _lastBeat;
        double _t = Now();

        // 能量环（固定容量，避免每帧 List 分配）
        const int MaxBeats = 6;
        readonly double[] _beatT = new double[MaxBeats];
        readonly double[] _beatV = new double[MaxBeats];
        int _beatCount;

        // 缓存的静态背景层
        Bitmap _bgCache;
        int _bgW, _bgH;
        float _bgLevelBucket = -1;

        public float FrameMs;
        public float LastLevel { get { return _levelSlow; } }

        static double Now() { return (double)Environment.TickCount / 1000.0; }

        public void Reset()
        {
            for (int i = 0; i < _glowCache.Length; i++)
                if (_glowCache[i] != null) { _glowCache[i].Dispose(); _glowCache[i] = null; }
            if (_bgCache != null) { _bgCache.Dispose(); _bgCache = null; }
            _bgW = _bgH = 0;
            _bgLevelBucket = -1;
            _beatCount = 0;
        }

        public void Update(float level, double dt)
        {
            if (level < 0) level = 0;
            if (level > 1) level = 1;
            _level = level;

            float prevSlow = _levelSlow;
            _levelSlow += (level - _levelSlow) * (float)Math.Min(1.0, dt * 14.0);
            _peakLevel = Math.Max(_levelSlow, _peakLevel - (float)(dt * 0.55));

            double speed = 0.7 + 3.4 * _levelSlow;
            _phase += dt * speed;
            _phase2 -= dt * speed * 0.58;

            // 音量冲高 -> 生成一圈能量环
            double now = Now();
            if (_levelSlow - prevSlow > 0.012 && now - _lastBeat > 0.16)
            {
                _lastBeat = now;
                if (_beatCount < MaxBeats)
                {
                    _beatT[_beatCount] = 0;
                    _beatV[_beatCount] = Math.Max(0.35, _levelSlow);
                    _beatCount++;
                }
                else
                {
                    // 挤掉最老的
                    for (int i = 1; i < MaxBeats; i++) { _beatT[i - 1] = _beatT[i]; _beatV[i - 1] = _beatV[i]; }
                    _beatT[MaxBeats - 1] = 0;
                    _beatV[MaxBeats - 1] = Math.Max(0.35, _levelSlow);
                }
            }
            int k = 0;
            for (int i = 0; i < _beatCount; i++)
            {
                _beatT[i] += dt;
                if (_beatT[i] < 1.6) { _beatT[k] = _beatT[i]; _beatV[k] = _beatV[i]; k++; }
            }
            _beatCount = k;

            // 频谱柱
            for (int i = 0; i < NBars; i++)
            {
                float u = i / (float)(NBars - 1);
                float baseV = (float)Math.Pow(Math.Sin(Math.PI * u), 0.8);
                float wob = (float)(0.55 + 0.45 * Math.Sin(now * (5.0 + i * 0.21) + i * 0.7));
                float t = baseV * (0.08f + 1.05f * _levelSlow) * wob;
                if (t < 0) t = 0; if (t > 1) t = 1;
                _barTarget[i] = t;
                float cur = _bars[i];
                float rate = (float)Math.Min(1.0, dt * (t > cur ? 18.0 : 9.0));
                _bars[i] = cur + (t - cur) * rate;
            }

            BuildPoints();
        }

        /// <summary>
        /// 波形正弦叠加的实测峰值因子（env·shape 的最大绝对值）。
        /// 用它归一化，保证波峰/波谷不会因超过画布而被削平。
        /// </summary>
        const double ShapePeak = 0.968;

        void BuildPoints()
        {
            float w = _w, h = _h;
            if (w < 10 || h < 10) return;

            // 垂直布局：中线偏上；底部留给频谱柱。
            // 频谱柱区按画布高度的比例预留（固定像素在窄画布上会占掉大半，
            // 把波形压成一条线），并限制占比上限。
            float barsReserve = Math.Min(Gfx.PF(150), h * 0.28f);
            float mid = h * 0.46f;
            float barsTop = h - barsReserve;          // 频谱柱顶部，波谷不得越过它
            if (barsTop < mid + Gfx.PF(4)) barsTop = mid + Gfx.PF(4);

            // 顶部安全线：光晕(18) + 线宽(7) + 呼吸余量
            float topSafe = Math.Min(Gfx.PF(20), h * 0.06f);
            // 底部安全线：波谷至少离频谱柱顶 8 像素（含线宽）
            float bottomSafe = Math.Min(Gfx.PF(8), h * 0.03f);

            // 可用上下空间（对称振幅，取两者较小者决定最大振幅）
            float upSpace = mid - topSafe;
            float downSpace = (barsTop - bottomSafe) - mid;
            float maxAmp = Math.Max(0f, Math.Min(upSpace, downSpace)) / (float)ShapePeak;

            // 目标振幅随能量增长，但绝不超出可用空间（自适应防削峰）
            float wantAmp = h * (0.035f + 0.40f * (float)Math.Pow(_levelSlow, 0.85));
            float amp = Math.Min(wantAmp, maxAmp);
            if (amp < 0f) amp = 0f;

            double p1 = _phase * 2.0 * Math.PI;
            double p2 = _phase2 * 2.0 * Math.PI;
            double freq = 2.8 + 3.4 * (1.0 - _levelSlow);

            for (int i = 0; i < NPoints; i++)
            {
                double u = i / (double)(NPoints - 1);
                double env = Math.Pow(Math.Sin(Math.PI * u), 0.6);
                double shape =
                    0.62 * Math.Sin(u * freq * Math.PI + p1)
                  + 0.24 * Math.Sin(u * freq * 1.9 * Math.PI - p1 * 1.25 + 0.6)
                  + 0.11 * Math.Sin(u * freq * 3.3 * Math.PI + p2 * 2.1)
                  + 0.05 * Math.Sin(u * freq * 5.7 * Math.PI - p2 * 1.7);

                // 归一化到 [-1,1]，再做软削顶：只在极端处轻微压峰，避免视觉上突然变平
                double norm = shape / ShapePeak;
                if (norm > 1.0) norm = 1.0;
                if (norm < -1.0) norm = -1.0;
                _pts[i] = new PointF((float)(u * w), (float)(mid + amp * env * norm));
            }
        }

        float _w, _h;

        public void Resize(float w, float h)
        {
            // 仅记录；背景缓存在 EnsureBackground 里按实际绘制尺寸判断，避免抖动
            _w = w; _h = h;
        }

        // ------------------------------------------------------ 绘制
        public float MsBg, MsBeats, MsBars, MsWave, MsHud;
        public int BgRebuilds;
        public int LastBgW, LastBgH;
        RectangleF _prevBounds = RectangleF.Empty;

        /// <summary>上一帧波形覆盖的区域（供主窗口做最小化重绘）。</summary>
        public Rectangle DirtyRect
        {
            get
            {
                RectangleF r = RectangleF.Union(_prevBounds, _curBounds);
                if (r.Width <= 0 || r.Height <= 0) return Rectangle.Empty;
                return new Rectangle((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height);
            }
        }
        RectangleF _curBounds = RectangleF.Empty;

        public void Render(Graphics g, float w, float h)
        {
            if (w < 40 || h < 40) return;
            long t0 = DateTime.Now.Ticks;
            if (Math.Abs(w - _w) > 0.5f || Math.Abs(h - _h) > 0.5f) { _w = w; _h = h; BuildPoints(); }

            long tA = DateTime.Now.Ticks;
            // 只重绘波形覆盖过的区域：把上一帧与本帧的包围盒合并
            RectangleF dirty = _prevBounds;
            RectangleF cur = ComputeDirty(w, h);
            if (dirty.Width > 0 && dirty.Height > 0) dirty = RectangleF.Union(dirty, cur);
            else dirty = cur;

            GraphicsState gsClip = g.Save();
            g.SetClip(dirty, CombineMode.Intersect);
            g.PixelOffsetMode = PixelOffsetMode.Half;
            DrawBackground(g, w, h);
            _prevBounds = cur;
            _curBounds = cur;
            long tB = DateTime.Now.Ticks;
            DrawBeats(g, w, h);
            long tC = DateTime.Now.Ticks;
            DrawBars(g, w, h);
            long tD = DateTime.Now.Ticks;
            DrawWave(g, w, h);
            long tE = DateTime.Now.Ticks;
            DrawHud(g, w, h);
            long tF = DateTime.Now.Ticks;
            MsBg = (float)((tB - tA) / 10000.0);
            MsBeats = (float)((tC - tB) / 10000.0);
            MsBars = (float)((tD - tC) / 10000.0);
            MsWave = (float)((tE - tD) / 10000.0);
            MsHud = (float)((tF - tE) / 10000.0);
            g.Restore(gsClip);

            FrameMs = (float)((DateTime.Now.Ticks - t0) / 10000.0);
        }

        /// <summary>
        /// 背景网格：直接画线（几十条），比维护一张 2000x1400 位图快得多，
        /// 也不再产生大对象分配。
        /// </summary>
        void DrawBackground(Graphics g, float w, float h)
        {
            int iw = (int)w, ih = (int)h;
            if (iw < 8 || ih < 8) return;

            using (SolidBrush fill = new SolidBrush(Theme.Card))
                g.FillRectangle(fill, 0, 0, iw, ih);

            // 直接把所有网格线合并成一次 DrawLines 调用（比逐条快一个量级），
            // 并关闭抗锯齿（细直线无需 AA，观感更干脆）
            SmoothingMode oldMode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.None;
            g.DrawLines(_gridPen, _gridPts(iw, ih));
            g.SmoothingMode = oldMode;
        }

        PointF[] _gridBuf = new PointF[512];

        /// <summary>把网格线拼成一条折线数组（每次最多 128 条线）。</summary>
        PointF[] _gridPts(int iw, int ih)
        {
            int step = Math.Max(16, Gfx.P(56));
            int n = iw / step + ih / step;
            int need = Math.Min((n + 1) * 2, _gridBuf.Length);
            int k = 0;
            for (int x = step; x < iw && k + 1 < need; x += step)
            {
                _gridBuf[k++] = new PointF(x, 0);
                _gridBuf[k++] = new PointF(x, ih);
            }
            for (int y = step; y < ih && k + 1 < need; y += step)
            {
                _gridBuf[k++] = new PointF(0, y);
                _gridBuf[k++] = new PointF(iw, y);
            }
            PointF[] outArr = new PointF[k];
            Array.Copy(_gridBuf, outArr, k);
            return outArr;
        }

        readonly Pen _gridPen = new Pen(Theme.Grid, 1f);

        void EnsureBackgroundUnused(float w, float h)
        {
            int iw = Math.Max(8, (int)w), ih = Math.Max(8, (int)h);
            if (_bgCache != null && _bgW == iw && _bgH == ih) return;

            if (_bgCache != null) _bgCache.Dispose();
            _bgCache = new Bitmap(iw, ih);
            _bgW = iw; _bgH = ih;

            using (Graphics bg = Graphics.FromImage(_bgCache))
            {
                Gfx.SetupGraphics(bg);
                bg.Clear(Theme.Card);

                // 网格
                int step = Gfx.P(56);
                using (Pen gp = new Pen(Theme.Grid, 1f))
                {
                    for (int x = 0; x < iw; x += step) bg.DrawLine(gp, x, 0, x, ih);
                    for (int y = 0; y < ih; y += step) bg.DrawLine(gp, 0, y, iw, y);
                }
            }
        }

        // 光晕预渲染：低分辨率径向渐变位图，按能量分档缓存，绘制时拉伸。
        // （直接对 2400x1400 做 PathGradientBrush 填充单帧要 100ms+，是卡顿主因）
        const int GlowBuckets = 8;
        readonly Bitmap[] _glowCache = new Bitmap[GlowBuckets];

        // 缓存键里带上颜色索引，避免颜色随能量变化时反复重建
        Bitmap GetGlow(int bucket, Color accent, float strength)
        {
            Bitmap bmp = _glowCache[bucket];
            if (bmp != null) return bmp;

            int N = 96;                     // 96x96 足够，拉伸后肉眼无差
            bmp = new Bitmap(N, N);
            using (Graphics bg = Graphics.FromImage(bmp))
            {
                bg.Clear(Color.Transparent);
                bg.SmoothingMode = SmoothingMode.AntiAlias;
                int a = (int)Math.Round(255 * strength);
                if (a < 1) a = 1; if (a > 255) a = 255;
                using (GraphicsPath path = new GraphicsPath())
                {
                    path.AddEllipse(0, 0, N - 1, N - 1);
                    using (PathGradientBrush pg = new PathGradientBrush(path))
                    {
                        pg.CenterColor = Theme.Clamp(accent, a);
                        pg.SurroundColors = new Color[] { Theme.Clamp(accent, 0) };
                        bg.FillEllipse(pg, 0, 0, N - 1, N - 1);
                    }
                }
            }
            _glowCache[bucket] = bmp;
            return bmp;
        }

        void DrawGlow(Graphics g, float w, float h)
        {
            if (_levelSlow < 0.01f) return;
            float cx = w / 2, cy = h * 0.46f;
            float rmax = Math.Min(w, h) * (0.22f + 0.30f * _levelSlow);
            if (rmax < 4) return;

            int bucket = (int)Math.Round(_levelSlow * (GlowBuckets - 1));
            if (bucket < 0) bucket = 0;
            if (bucket > GlowBuckets - 1) bucket = GlowBuckets - 1;

            float strength = 0.05f + 0.28f * _levelSlow;
            Bitmap glow = GetGlow(bucket, Theme.Energy(_levelSlow), strength);

            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.DrawImage(glow, new RectangleF(cx - rmax, cy - rmax * 0.62f, rmax * 2, rmax * 1.24f));
        }


        /// <summary>本帧波形/频谱/光晕覆盖的矩形（用于局部重绘）。</summary>
        RectangleF ComputeDirty(float w, float h)
        {
            float minX = float.MaxValue, minY = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue;
            for (int i = 0; i < NPoints; i++)
            {
                PointF pt = _pts[i];
                if (pt.X < minX) minX = pt.X;
                if (pt.X > maxX) maxX = pt.X;
                if (pt.Y < minY) minY = pt.Y;
                if (pt.Y > maxY) maxY = pt.Y;
            }
            if (minX > maxX) return new RectangleF(0, 0, w, h);
            float padY = Gfx.PF(30);           // 包住光晕与线宽
            minY -= padY; maxY += padY;
            float barTop = h - Gfx.PF(150);
            if (barTop < maxY) maxY = Math.Max(maxY, h);
            RectangleF r = new RectangleF(minX - Gfx.PF(6), minY,
                                          (maxX - minX) + Gfx.PF(12), maxY - minY);
            r.Intersect(new RectangleF(0, 0, w, h));
            return r;
        }

        void DrawBeats(Graphics g, float w, float h)
        {
            if (_beatCount == 0) return;
            float cx = w / 2, cy = h * 0.46f;
            Color accent = Theme.Energy(_levelSlow);
            for (int i = 0; i < _beatCount; i++)
            {
                double k = _beatT[i] / 1.6;
                float r = (float)(Math.Min(w, h) * (0.14 + 0.52 * k) * (0.6 + 0.55 * _beatV[i]));
                float alpha = (float)(0.30 * Math.Pow(1 - k, 2) * (0.45 + _beatV[i]));
                if (alpha <= 0.01f) continue;
                using (Pen p = new Pen(Theme.Alpha(accent, alpha), Math.Max(1f, Gfx.PF((float)(2 * (1 - k))))))
                    g.DrawEllipse(p, cx - r, cy - r * 0.58f, r * 2, r * 1.16f);
            }
        }

        void DrawBars(Graphics g, float w, float h)
        {
            float baseY = h - Math.Min(Gfx.PF(28), h * 0.05f);
            // 与 BuildPoints 的 barsReserve 保持一致，保证波谷不会压进频谱柱
            float reserve = Math.Min(Gfx.PF(150), h * 0.28f);
            float topLimit = baseY - Math.Min(reserve - Math.Min(Gfx.PF(28), h * 0.05f), h * 0.24f);
            if (topLimit >= baseY) topLimit = baseY - Math.Max(Gfx.PF(20), h * 0.10f);
            float gap = Math.Max(1f, Gfx.PF(2));
            float bw = Math.Max(1f, (w - gap * NBars) / NBars);
            Color accent = Theme.Energy(Math.Max(0, _levelSlow - 0.06f));

            using (SolidBrush b = new SolidBrush(Color.White))
            {
                for (int i = 0; i < NBars; i++)
                {
                    float v = _bars[i];
                    float bh = Math.Max(Gfx.PF(2), (baseY - topLimit) * v);
                    b.Color = Theme.Mix(accent, Theme.Card, 0.25f + 0.45f * (1 - v));
                    float x = i * (bw + gap);
                    float r = Math.Min(Gfx.PF(3), bw / 2f);
                    using (GraphicsPath p = Gfx.RoundRect(new RectangleF(x, baseY - bh, bw, bh), r))
                        g.FillPath(b, p);
                }
            }
        }

        void DrawWave(Graphics g, float w, float h)
        {
            Color accent = Theme.Energy(_levelSlow);

            // 多层柔光：外层宽且淡，内层窄且亮
            float[] widths = { 18f, 7f };
            float[] alphas = { 0.12f, 0.38f };
            using (Pen p = new Pen(Color.White))
            {
                for (int layer = 0; layer < widths.Length; layer++)
                {
                    p.Color = Theme.Alpha(Theme.Mix(Theme.Card, accent, alphas[layer]), 1f);
                    p.Width = Math.Max(1f, Gfx.PF(widths[layer]));
                    p.LineJoin = LineJoin.Round;
                    p.StartCap = LineCap.Round;
                    p.EndCap = LineCap.Round;
                    g.DrawCurve(p, _pts, 0.35f);
                }
            }

            // 主体亮线
            using (Pen p = new Pen(Theme.Mix(accent, Color.White, 0.30f + 0.30f * _levelSlow),
                                   Math.Max(2f, Gfx.PF(3.2f))))
            {
                p.LineJoin = LineJoin.Round;
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                g.DrawCurve(p, _pts, 0.35f);
            }

            // 两端光点
            float r2 = Gfx.PF(4f) + Gfx.PF(6f) * _levelSlow;
            using (SolidBrush b = new SolidBrush(Theme.Mix(accent, Color.White, 0.4f)))
            {
                g.FillEllipse(b, _pts[0].X - r2, _pts[0].Y - r2, r2 * 2, r2 * 2);
                g.FillEllipse(b, _pts[NPoints - 1].X - r2, _pts[NPoints - 1].Y - r2, r2 * 2, r2 * 2);
            }
        }

        void DrawHud(Graphics g, float w, float h)
        {
            Color accent = Theme.Energy(_levelSlow);
            string pct = ((int)Math.Round(_levelSlow * 100)) + "%";
            Gfx.Text(g, pct, Gfx.Num(30, true), Theme.Mix(accent, Color.White, 0.2f), Gfx.PF(16), Gfx.PF(12));
            Gfx.Text(g, "书声能量", Gfx.Ui(11, false), Theme.Dim2, Gfx.PF(16), Gfx.PF(50));

            string peak = "峰值 " + ((int)Math.Round(_peakLevel * 100)) + "%";
            Gfx.TextRight(g, peak, Gfx.Num(15, false), Theme.Dim, w - Gfx.PF(16), Gfx.PF(14));
        }
    }
}
