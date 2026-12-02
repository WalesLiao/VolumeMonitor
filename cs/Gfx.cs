using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Collections.Generic;

namespace SoundWave
{
    /// <summary>绘图工具：缩放、圆角矩形、缓存字体与文字排版。</summary>
    static class Gfx
    {
        /// <summary>界面缩放（设计稿 1600x900）。</summary>
        public static float S = 1f;

        public static int P(float v)
        {
            int r = (int)Math.Round(v * S);
            return r < 1 ? 1 : r;
        }

        public static float PF(float v) { return v * S; }

        // ---------------------------------------------------------- 字体
        static readonly Dictionary<string, Font> FontCache = new Dictionary<string, Font>();
        static string _cnFamily = "Microsoft YaHei UI";
        static string _numFamily = "Bahnschrift";
        static bool _familiesReady;

        public static void InitFonts()
        {
            if (_familiesReady) return;
            _familiesReady = true;
            List<string> have = new List<string>();
            using (InstalledFontCollection col = new InstalledFontCollection())
            {
                foreach (FontFamily f in col.Families) have.Add(f.Name);
            }
            _cnFamily = Pick(have, new string[] {
                "Microsoft YaHei UI", "微软雅黑", "Microsoft YaHei", "SimHei", "Noto Sans CJK SC" }, "Microsoft Sans Serif");
            _numFamily = Pick(have, new string[] {
                "Bahnschrift", "DIN Alternate", "Segoe UI Semibold", "Segoe UI", "Arial" }, _cnFamily);
        }

        static string Pick(List<string> have, string[] candidates, string fallback)
        {
            foreach (string c in candidates)
                foreach (string h in have)
                    if (string.Equals(h, c, StringComparison.OrdinalIgnoreCase)) return h;
            return fallback;
        }

        /// <summary>按像素字号取缓存字体（size 为设计稿字号，自动乘缩放）。</summary>
        public static Font Ui(float size, bool bold)
        {
            return Get(_cnFamily, (float)Math.Round(size * S), bold ? FontStyle.Bold : FontStyle.Regular);
        }

        public static Font Num(float size, bool bold)
        {
            return Get(_numFamily, (float)Math.Round(size * S), bold ? FontStyle.Bold : FontStyle.Regular);
        }

        static Font Get(string family, float px, FontStyle style)
        {
            if (px < 1) px = 1;
            string key = family + "|" + px.ToString("0") + "|" + (int)style;
            Font f;
            if (FontCache.TryGetValue(key, out f)) return f;
            f = new Font(family, px, style, GraphicsUnit.Pixel);
            FontCache[key] = f;
            return f;
        }

        // ---------------------------------------------------------- 图形
        /// <summary>
        /// 圆角矩形路径。用整圆弧闭合（不是四段弧拼接），
        /// 避免拼接处出现 1px 缝隙造成的边缘"割裂感"。
        /// </summary>
        public static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            GraphicsPath p = new GraphicsPath();
            float d = radius * 2f;
            if (d <= 0.5f) { p.AddRectangle(r); return p; }

            // 半径不能超过短边的一半
            float max = Math.Min(r.Width, r.Height) / 2f;
            if (radius > max) radius = max;
            d = radius * 2f;
            if (d <= 0.5f) { p.AddRectangle(r); return p; }

            // 四段弧的圆心矩形：向内收 radius，边长 = 原边长 - 2*radius
            float x0 = r.X, y0 = r.Y, x1 = r.Right, y1 = r.Bottom;

            p.AddArc(x0, y0, d, d, 180, 90);                 // 左上
            p.AddArc(x1 - d, y0, d, d, 270, 90);             // 右上
            p.AddArc(x1 - d, y1 - d, d, d, 0, 90);           // 右下
            p.AddArc(x0, y1 - d, d, d, 90, 90);              // 左下
            p.CloseFigure();
            return p;
        }

        /// <summary>画圆角卡片底板。</summary>
        public static void Card(Graphics g, RectangleF r, float radius, Color fill, Color stroke)
        {
            using (GraphicsPath p = RoundRect(r, radius))
            using (SolidBrush b = new SolidBrush(fill))
                g.FillPath(b, p);

            if (stroke.A > 0)
            {
                // 描边沿路径内缩半个线宽，否则外沿会被裁掉一半，看起来发虚
                float w = Math.Max(1f, S);
                RectangleF rin = new RectangleF(r.X + w / 2f, r.Y + w / 2f,
                                                r.Width - w, r.Height - w);
                if (rin.Width > 0 && rin.Height > 0)
                {
                    using (GraphicsPath p = RoundRect(rin, Math.Max(0.5f, radius - w / 2f)))
                    using (Pen pen = new Pen(stroke, w))
                        g.DrawPath(pen, p);
                }
            }
        }

        /// <summary>带柔光的卡片（光晕用径向渐变模拟，只画一次，开销低）。</summary>
        public static void CardGlow(Graphics g, RectangleF r, float radius, Color fill, Color stroke, Color glow, float strength)
        {
            if (strength > 0.01f)
            {
                RectangleF outer = r;
                outer.Inflate(2f * S, 2f * S);
                using (GraphicsPath p = RoundRect(outer, radius + 2f * S))
                using (SolidBrush b = new SolidBrush(Theme.Mix(fill, glow, strength)))
                    g.FillPath(b, p);
            }
            Card(g, r, radius, fill, stroke);
        }

        // ---------------------------------------------------------- 文字
        static readonly StringFormat Fmt = MakeFmt();

        static StringFormat MakeFmt()
        {
            // GenericDefault 会保留字形前后留白，贴边时不会切到笔画；
            // 去掉 NoClip，让超界部分被正常裁掉而不是画到卡片外。
            StringFormat f = new StringFormat(StringFormat.GenericDefault);
            f.FormatFlags |= StringFormatFlags.NoWrap;
            f.Trimming = StringTrimming.None;
            return f;
        }

        // 文字尺寸缓存：同一文本+字体每帧只测一次（MeasureString 很贵）
        static readonly System.Collections.Generic.Dictionary<string, SizeF> SizeCache
            = new System.Collections.Generic.Dictionary<string, SizeF>();
        static readonly System.Collections.Generic.Dictionary<string, SizeF> FmtSizeCache
            = new System.Collections.Generic.Dictionary<string, SizeF>();
        const int SizeCacheLimit = 4000;

        static string Key(string text, Font f)
        {
            return text + "\u0001" + f.SizeInPoints.ToString("0.0") + f.Style + f.FontFamily.Name;
        }

        /// <summary>按 GenericDefault 排版测量（带缓存）。</summary>
        public static SizeF Measure(Graphics g, string text, Font f)
        {
            if (string.IsNullOrEmpty(text)) return SizeF.Empty;
            string k = Key(text, f);
            SizeF sz;
            if (FmtSizeCache.TryGetValue(k, out sz)) return sz;
            sz = g.MeasureString(text, f, PointF.Empty, Fmt);
            if (FmtSizeCache.Count > SizeCacheLimit) FmtSizeCache.Clear();
            FmtSizeCache[k] = sz;
            return sz;
        }

        /// <summary>以左上角为基准绘制文字。</summary>
        public static SizeF Text(Graphics g, string text, Font f, Color c, float x, float y)
        {
            if (string.IsNullOrEmpty(text)) return SizeF.Empty;
            using (SolidBrush b = new SolidBrush(c))
            {
                SizeF sz = g.MeasureString(text, f, PointF.Empty, Fmt);
                g.DrawString(text, f, b, x, y, Fmt);
                return sz;
            }
        }

        /// <summary>在给定区域内绘制文字，超出部分安全裁剪（用于贴边文字）。</summary>
        public static void TextIn(Graphics g, string text, Font f, Color c,
                                  float x, float y, float maxW, float maxH)
        {
            if (string.IsNullOrEmpty(text)) return;
            GraphicsState gs = g.Save();
            g.SetClip(new RectangleF(x, y, Math.Max(1, maxW), Math.Max(1, maxH)));
            Text(g, text, f, c, x, y);
            g.Restore(gs);
        }

        public static SizeF TextAt(Graphics g, string text, Font f, Color c, float x, float y)
        {
            return Text(g, text, f, c, x, y);
        }

        /// <summary>以右上角为基准绘制文字。</summary>
        public static void TextRight(Graphics g, string text, Font f, Color c, float right, float y)
        {
            if (string.IsNullOrEmpty(text)) return;
            SizeF sz = Measure(g, text, f);
            Text(g, text, f, c, right - sz.Width, y);
        }

        /// <summary>以水平中心为基准绘制文字。</summary>
        public static void TextCenter(Graphics g, string text, Font f, Color c, float cx, float y)
        {
            if (string.IsNullOrEmpty(text)) return;
            SizeF sz = Measure(g, text, f);
            Text(g, text, f, c, cx - sz.Width / 2f, y);
        }

        /// <summary>垂直居中的水平中心文字。</summary>
        public static void TextCenterMid(Graphics g, string text, Font f, Color c, float cx, float cy)
        {
            if (string.IsNullOrEmpty(text)) return;
            SizeF sz = Measure(g, text, f);
            Text(g, text, f, c, cx - sz.Width / 2f, cy - sz.Height / 2f);
        }

        /// <summary>
        /// 自动缩小字号直到能放进 maxWidth，避免文字撑破容器或相互重叠。
        /// </summary>
        public static Font FitNum(Graphics g, string text, float startSize, float maxWidth, bool bold)
        {
            float size = startSize;
            while (size > 8f)
            {
                Font f = Num(size, bold);
                if (Measure(g, text, f).Width <= maxWidth) return f;
                size -= Math.Max(1f, size * 0.06f);
            }
            return Num(8f, bold);
        }


        /// <summary>
        /// 用固定样板文本决定字号（样板选最宽的字形，如 "88:88"）。
        /// 这样数字变化时字号稳定，不会忽大忽小。
        /// </summary>
        public static Font FitFixed(Graphics g, string widestSample, float startSize,
                                    float maxWidth, bool bold)
        {
            float size = startSize;
            while (size > 8f)
            {
                Font f = Num(size, bold);
                if (Measure(g, widestSample, f).Width <= maxWidth) return f;
                size -= Math.Max(1f, size * 0.06f);
            }
            return Num(8f, bold);
        }

        public static void SetupGraphics(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            // HighQuality 像素偏移在 4K 下开销很大，Half 已足够清晰
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.CompositingQuality = CompositingQuality.HighSpeed;
        }
    }
}
