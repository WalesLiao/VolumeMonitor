using System;
using System.Drawing;

namespace SoundWave
{
    /// <summary>配色与声浪分级（与上一版视觉一致）。</summary>
    static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(5, 8, 15);
        public static readonly Color BgSoft = Color.FromArgb(3, 6, 12);
        public static readonly Color Card = Color.FromArgb(10, 17, 32);
        public static readonly Color CardHi = Color.FromArgb(16, 26, 48);
        public static readonly Color Stroke = Color.FromArgb(27, 39, 64);
        public static readonly Color Grid = Color.FromArgb(17, 28, 49);
        public static readonly Color Text = Color.FromArgb(233, 241, 255);
        public static readonly Color Dim = Color.FromArgb(109, 125, 154);
        public static readonly Color Dim2 = Color.FromArgb(72, 86, 109);

        public static readonly Color Cyan = Color.FromArgb(60, 198, 245);
        public static readonly Color Green = Color.FromArgb(46, 230, 168);
        public static readonly Color Amber = Color.FromArgb(247, 201, 72);
        public static readonly Color Orange = Color.FromArgb(251, 146, 60);
        public static readonly Color Red = Color.FromArgb(255, 92, 138);

        // 能量渐变：灰蓝 -> 青 -> 绿 -> 琥珀 -> 橙 -> 红
        static readonly float[] Stops = { 0f, 0.25f, 0.5f, 0.72f, 0.88f, 1f };
        static readonly Color[] StopColors;

        static Theme()
        {
            StopColors = new Color[] {
                Color.FromArgb(58, 74, 99), Cyan, Green, Amber, Orange, Red
            };
        }

        public static Color Clamp(Color c, int a)
        {
            if (a < 0) a = 0; if (a > 255) a = 255;
            return Color.FromArgb(a, c.R, c.G, c.B);
        }

        public static Color Mix(Color a, Color b, float t)
        {
            if (t <= 0f) return a;
            if (t >= 1f) return b;
            return Color.FromArgb(
                (int)Math.Round(a.R + (b.R - a.R) * t),
                (int)Math.Round(a.G + (b.G - a.G) * t),
                (int)Math.Round(a.B + (b.B - a.B) * t));
        }

        public static Color Alpha(Color c, float alpha)
        {
            return Clamp(c, (int)Math.Round(255 * alpha));
        }

        /// <summary>能量 0..1 对应的渐变色。</summary>
        public static Color Energy(float t)
        {
            if (t <= 0f) return StopColors[0];
            if (t >= 1f) return StopColors[StopColors.Length - 1];
            for (int i = 0; i < Stops.Length - 1; i++)
            {
                if (t <= Stops[i + 1])
                {
                    float k = (t - Stops[i]) / (Stops[i + 1] - Stops[i]);
                    return Mix(StopColors[i], StopColors[i + 1], k);
                }
            }
            return StopColors[StopColors.Length - 1];
        }

        // 声浪分级
        static readonly float[] LevelLo = { 0f, 35f, 45f, 55f, 65f, 75f, 85f };
        static readonly string[] LevelName = { "几乎无声", "轻声细语", "渐入佳境", "声浪涌起", "气势十足", "全场沸腾", "震耳欲聋" };
        static readonly string[] LevelPraise = {
            "书声还没起来", "有点小声，再响亮点", "渐入佳境，继续",
            "书声琅琅，很棒", "气势十足，继续冲", "全场沸腾，太燃了", "震耳欲聋！"
        };

        /// <summary>按声压级返回等级索引 0..6。</summary>
        public static int LevelIndex(double db)
        {
            for (int i = LevelLo.Length - 1; i >= 0; i--)
            {
                if (db >= LevelLo[i]) return i;
            }
            return 0;
        }

        public static string LevelText(double db) { return LevelName[LevelIndex(db)]; }
        public static string PraiseText(double db) { return LevelPraise[LevelIndex(db)]; }
        public static Color LevelColor(double db) { return Energy((float)Math.Min(1.0, Math.Max(0.0, (db - 30.0) / 65.0))); }

        /// <summary>dB -> 能量 0..1（35~90 dB 对应 0~1）。</summary>
        public static float EnergyOf(double db)
        {
            double t = (db - 35.0) / 55.0;
            if (t < 0) t = 0; if (t > 1) t = 1;
            return (float)t;
        }
    }
}
