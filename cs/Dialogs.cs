using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace SoundWave
{
    /// <summary>配置持久化（exe 同目录 config.ini）。</summary>
    static class Config
    {
        public static double Offset = -1;     // -1 = 尚未标定
        public static double Target = 65;
        public static double Duration = 60;
        public static int Device = -1;
        public static bool Fullscreen = true;
        public static string Note = "";

        public static void Load(string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                    string v = line.Substring(eq + 1).Trim();
                    switch (k)
                    {
                        case "offset": { double d; if (double.TryParse(v, out d)) Offset = d; break; }
                        case "target": { double d; if (double.TryParse(v, out d)) Target = d; break; }
                        case "duration": { double d; if (double.TryParse(v, out d)) Duration = d; break; }
                        case "device": { int i; if (int.TryParse(v, out i)) Device = i; break; }
                        case "fullscreen": Fullscreen = v == "1" || v.ToLowerInvariant() == "true"; break;
                    }
                }
            }
            catch (Exception) { }
        }

        public static void Save(string path)
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("# 书声琅琅 配置（删除后会自动重新标定）");
                sb.AppendLine("offset=" + (Offset.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)));
                sb.AppendLine("target=" + Target.ToString("0", System.Globalization.CultureInfo.InvariantCulture));
                sb.AppendLine("duration=" + Duration.ToString("0", System.Globalization.CultureInfo.InvariantCulture));
                sb.AppendLine("device=" + Device);
                sb.AppendLine("fullscreen=" + (Fullscreen ? "1" : "0"));
                File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
            }
            catch (Exception) { }
        }
    }

    /// <summary>对话框基类。</summary>
    abstract class DialogOverlay
    {
        public abstract void Render(Graphics g, int W, int H);
        public abstract string HitTest(float x, float y);
        public abstract void OnActivate(string key, MainForm form);
        public virtual void OnMove(float x, float y) { }

        /// <summary>按下时记录命中的控件。</summary>
        public virtual void OnDown(float x, float y)
        {
            _pressedKey = HitTest(x, y);
        }

        /// <summary>抬起且仍在同一控件上时才触发，避免误触。</summary>
        public virtual void OnUp(float x, float y)
        {
            string key = HitTest(x, y);
            if (key != null && key == _pressedKey && key != "dialog")
                ActivationRequested = key;
            _pressedKey = null;
        }

        protected string _pressedKey;

        /// <summary>由主窗口读取并执行（因为需要 MainForm 引用）。</summary>
        string _activation;
        public string ActivationRequested
        {
            get { return _activation; }
            set { _activation = value; }
        }
    }

    /// <summary>挑战成绩面板。</summary>
    sealed class ReportDialog : DialogOverlay
    {
        readonly Report _r;
        readonly int _best;
        RectangleF _close, _again, _back, _export;

        string _exportTip = "";

        public ReportDialog(Report r, int best)
        {
            _r = r;
            _best = best;
        }

        public override string HitTest(float x, float y)
        {
            if (_close.Contains(x, y)) return "close";
            if (_again.Contains(x, y)) return "again";
            if (_export.Contains(x, y)) return "export";
            return "dialog";
        }

        public override void OnActivate(string key, MainForm form)
        {
            if (key == "close") { form.CloseDialog(); return; }
            if (key == "again") { form.CloseDialog(); form.ResetTimer(); return; }
            if (key == "export")
            {
                _exportTip = HandleExport();
                form.Invalidate(true);
                return;
            }
        }

        /// <summary>
        /// 成绩页独占整个屏幕（主界面此时完全不绘制），
        /// 因此这里不用遮罩，直接铺满背景。
        /// </summary>
        public override void Render(Graphics g, int W, int H)
        {
            g.Clear(Theme.Bg);

            // 顶部标题条
            float pad = Gfx.PF(40);
            Gfx.Text(g, "挑战成绩", Gfx.Ui(30, true), Theme.Text, pad, Gfx.PF(28));
            string meta0 = "时长 " + FmtDuration(_r.Duration) + " · 目标 " + ((int)_r.Target) + " dB"
                           + " · " + DateTime.Now.ToString("HH:mm:ss");
            Gfx.Text(g, meta0, Gfx.Ui(14, false), Theme.Dim, pad, Gfx.PF(72));

            // 版权署名（右上角，弱化显示）
            Gfx.TextRight(g, "© 2026 WalesLiao（廖思親）", Gfx.Ui(11, false),
                          Theme.Dim2, W - pad, Gfx.PF(78));

            // 关闭按钮放右上角，与正文分离
            float closeW = Gfx.PF(96), closeH = Gfx.PF(38);
            Font titleFont = Gfx.Ui(30, true);
            SizeF titleSz = Gfx.Measure(g, "挑战成绩", titleFont);
            _close = new RectangleF(W - pad - closeW,
                                    Gfx.PF(28) + (titleSz.Height - closeH) / 2f,
                                    closeW, closeH);
            DrawBtn(g, _close, "关闭", false);

            // 内容卡片：占满剩余区域
            float cardY = Gfx.PF(116);
            RectangleF card = new RectangleF(pad, cardY, W - pad * 2, H - cardY - pad);
            if (card.Height < Gfx.PF(200)) card.Height = Math.Max(Gfx.PF(200), H - cardY);
            Gfx.Card(g, card, Gfx.PF(26), Theme.Card, Theme.Stroke);

            float px = card.X + Gfx.PF(40);
            float pw = card.Width - Gfx.PF(80);
            float py = card.Y + Gfx.PF(34);

            // 得分徽章 + 评价
            float badgeS = Gfx.PF(132);
            RectangleF badge = new RectangleF(px, py, badgeS, badgeS);
            DrawScoreBadge(g, badge, _r.Score, _r.Rank);

            float infoX = badge.Right + Gfx.PF(28);
            Gfx.Text(g, _r.Grade(), Gfx.Ui(34, true), Theme.LevelColor(_r.Avg), infoX, py + Gfx.PF(4));
            Gfx.Text(g, "平均 " + _r.Avg.ToString("0.0") + " dB · 峰值 " + _r.Peak.ToString("0.0") + " dB",
                     Gfx.Ui(14, false), Theme.Dim, infoX, py + Gfx.PF(48));
            Gfx.Text(g, "达标占比 " + ((int)Math.Round(_r.HitPct)) + "% · 采样 " + _r.Samples + " 帧",
                     Gfx.Ui(12, false), Theme.Dim2, infoX, py + Gfx.PF(72));
            py += badgeS + Gfx.PF(14);

            // 四个统计块：等宽独立列，不重叠
            float colW = pw / 4;
            DrawStat(g, px + colW * 0, py, colW, "平均声压", _r.Avg.ToString("0.0"), "dB", Theme.Cyan);
            DrawStat(g, px + colW * 1, py, colW, "最高峰值", _r.Peak.ToString("0.0"), "dB", Theme.Amber);
            DrawStat(g, px + colW * 2, py, colW, "平均能量", ((int)Math.Round(_r.Energy * 100)).ToString(), "%", Theme.Green);
            DrawStat(g, px + colW * 3, py, colW, "达标占比", ((int)Math.Round(_r.HitPct)).ToString(), "%", Theme.Orange);
            py += Gfx.PF(72);

            // 直方图
            Gfx.Text(g, "声压分布（柱高为时间占比，亮色为超过目标）", Gfx.Ui(12, false), Theme.Dim, px, py);
            py += Gfx.PF(20);
            float histH = card.Bottom - py - Gfx.PF(78);
            if (histH < Gfx.PF(60)) histH = Gfx.PF(60);
            DrawHistogram(g, new RectangleF(px, py, pw, histH));

            // 底部
            float footY = card.Bottom - Gfx.PF(80);
            string tip = _exportTip.Length > 0 ? _exportTip
                : "历史最高 " + _best + " 分 · 等级 " + Report.RankOf(_best);
            Gfx.Text(g, tip, Gfx.Ui(11, false),
                     _exportTip.Length > 0 ? Theme.Green : Theme.Dim2, px, footY + Gfx.PF(10));
            float againW = Gfx.PF(108);
            _again = new RectangleF(card.Right - Gfx.PF(28) - againW, footY, againW, Gfx.PF(36));
            DrawHot(g, _again, "再来一次");
            _export = new RectangleF(_again.X - Gfx.PF(12) - Gfx.PF(90), footY, Gfx.PF(90), Gfx.PF(36));
            DrawBtn(g, _export, "导出成绩", false);
        }

        /// <summary>把成绩导出为 CSV（文件名带时间戳）。</summary>
        public string HandleExport()
        {
            try
            {
                string dir = AppDomain.CurrentDomain.BaseDirectory;
                string name = "成绩_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".csv";
                string path = Path.Combine(dir, name);
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("书声琅琅 · 挑战成绩");
                sb.AppendLine("Copyright (c) 2026 WalesLiao（廖思親）· MIT License");
                sb.AppendLine("导出时间," + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                sb.AppendLine("时长(秒)," + _r.Duration.ToString("0"));
                sb.AppendLine("目标(dB)," + _r.Target.ToString("0"));
                sb.AppendLine("得分," + _r.Score);
                sb.AppendLine("等级," + _r.Rank);
                sb.AppendLine("评价," + _r.Grade());
                sb.AppendLine("平均声压(dB)," + _r.Avg.ToString("0.0"));
                sb.AppendLine("峰值(dB)," + _r.Peak.ToString("0.0"));
                sb.AppendLine("平均能量(%)," + Math.Round(_r.Energy * 100));
                sb.AppendLine("达标占比(%)," + Math.Round(_r.HitPct));
                sb.AppendLine("采样帧数," + _r.Samples);
                sb.AppendLine();
                sb.AppendLine("声压区间(dB),时间占比(%)");
                for (int i = 0; i < _r.Histogram.Length; i++)
                {
                    sb.AppendLine((30 + i * 5) + "," + Math.Round(_r.Histogram[i] * 100, 1));
                }
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
                return name;
            }
            catch (Exception ex)
            {
                return "导出失败：" + ex.Message;
            }
        }

        static string FmtDuration(double s)
        {
            int v = (int)s;
            return v >= 60 ? (v / 60) + " 分 " + (v % 60).ToString("00") + " 秒" : v + " 秒";
        }

        void DrawScoreBadge(Graphics g, RectangleF r, int score, string rank)
        {
            float side = Math.Min(r.Width, r.Height);
            RectangleF ring = new RectangleF(r.X + (r.Width - side) / 2 + Gfx.PF(8),
                                            r.Y + (r.Height - side) / 2 + Gfx.PF(8),
                                            side - Gfx.PF(16), side - Gfx.PF(16));
            float w = Math.Max(Gfx.PF(6), side * 0.07f);
            Color c = Theme.Energy(score / 100f);
            using (Pen p = new Pen(Theme.CardHi, w)) g.DrawEllipse(p, ring);
            if (score > 0)
            {
                using (Pen p = new Pen(c, w))
                {
                    p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                    g.DrawArc(p, ring, -90, 360f * score / 100f);
                }
            }
            Font f = Gfx.FitNum(g, "100", side * 0.30f, ring.Width * 0.7f, true);
            SizeF sz = Gfx.Measure(g, score.ToString(), f);
            Gfx.Text(g, score.ToString(), f, Theme.Text,
                     ring.X + ring.Width / 2 - sz.Width / 2, ring.Y + ring.Height * 0.22f);
            Gfx.TextCenter(g, "等级 " + rank, Gfx.Ui(Math.Max(11, side * 0.095f), true), c,
                           ring.X + ring.Width / 2, ring.Y + ring.Height * 0.66f);
        }

        void DrawStat(Graphics g, float x, float y, float w, string title, string value, string unit, Color c)
        {
            Gfx.Text(g, title, Gfx.Ui(12, false), Theme.Dim, x, y);
            Font vf = Gfx.Num(26, true);
            SizeF vs = Gfx.Text(g, value, vf, c, x, y + Gfx.PF(16));
            Gfx.Text(g, unit, Gfx.Ui(11, false), Theme.Dim2, x + vs.Width + Gfx.PF(4), y + Gfx.PF(30));
        }

        void DrawHistogram(Graphics g, RectangleF r)
        {
            int n = 14;
            float gap = Gfx.PF(5);
            float bw = (r.Width - gap * (n - 1)) / n;
            if (bw < 2) return;
            float peak = 0.05f;
            for (int i = 0; i < n; i++) if (_r.Histogram[i] > peak) peak = (float)_r.Histogram[i];
            float baseY = r.Bottom - Gfx.PF(22);
            float top = r.Y + Gfx.PF(6);

            using (SolidBrush b = new SolidBrush(Color.White))
            {
                for (int i = 0; i < n; i++)
                {
                    double lo = 30 + i * 5;
                    float pct = (float)_r.Histogram[i];
                    float bh = (baseY - top) * (pct / peak);
                    bool lit = lo + 2.5 >= _r.Target;
                    Color c = Theme.Energy((float)((lo + 2.5 - 30) / 65.0));
                    b.Color = lit ? c : Theme.Mix(Theme.Bg, c, 0.62f);
                    float x = r.X + i * (bw + gap);
                    float hh = Math.Max(Gfx.PF(2), bh);
                    using (GraphicsPath p = Gfx.RoundRect(
                        new RectangleF(x, baseY - hh, bw, hh), Math.Min(Gfx.PF(5), bw / 3)))
                        g.FillPath(b, p);
                    Gfx.TextCenter(g, ((int)lo).ToString(), Gfx.Num(10, false), Theme.Dim2,
                                   x + bw / 2, baseY + Gfx.PF(4));
                }
            }

            using (Pen p = new Pen(Theme.Stroke, Math.Max(1f, Gfx.S)))
                g.DrawLine(p, r.X, baseY, r.Right, baseY);
        }

        void DrawBtn(Graphics g, RectangleF r, string text, bool active)
        {
            Gfx.Card(g, r, r.Height / 2, active ? Theme.Cyan : Theme.CardHi, Theme.Stroke);
            Gfx.TextCenterMid(g, text, Gfx.Ui(12, true),
                              active ? Color.FromArgb(3, 21, 31) : Theme.Text,
                              r.X + r.Width / 2, r.Y + r.Height / 2);
        }

        void DrawHot(Graphics g, RectangleF r, string text)
        {
            Gfx.Card(g, r, r.Height / 2, Theme.Orange, Color.Empty);
            Gfx.TextCenterMid(g, text, Gfx.Ui(13, true), Color.FromArgb(35, 16, 0),
                              r.X + r.Width / 2, r.Y + r.Height / 2);
        }
    }

    /// <summary>文字输入对话框。</summary>
    sealed class InputDialog : DialogOverlay
    {
        readonly string _title;
        readonly StringBuilder _text = new StringBuilder();
        readonly MainForm _form;
        readonly Action<string> _onOk;
        RectangleF _ok, _cancel;

        public InputDialog(string title, string initial, MainForm form, Action<string> onOk)
        {
            _title = title;
            _text.Append(initial);
            _form = form;
            _onOk = onOk;
            form.KeyPress += OnKeyPress;
        }

        void OnKeyPress(object sender, KeyPressEventArgs e)
        {
            if (_form.ContainsFocus == false) { }
            if (e.KeyChar == '\r')
            {
                Accept();
                e.Handled = true;
                return;
            }
            if (e.KeyChar == '\b')
            {
                if (_text.Length > 0) _text.Remove(_text.Length - 1, 1);
                e.Handled = true;
                return;
            }
            if (char.IsDigit(e.KeyChar) || e.KeyChar == '.')
            {
                if (_text.Length < 6) _text.Append(e.KeyChar);
                e.Handled = true;
            }
        }

        void Accept()
        {
            _form.KeyPress -= OnKeyPress;
            string v = _text.ToString();
            _form.CloseDialog();
            if (_onOk != null) _onOk(v);
        }

        void Cancel()
        {
            _form.KeyPress -= OnKeyPress;
            _form.CloseDialog();
        }

        public override string HitTest(float x, float y)
        {
            if (_ok.Contains(x, y)) return "ok";
            if (_cancel.Contains(x, y)) return "cancel";
            return "dialog";
        }

        public override void OnActivate(string key, MainForm form)
        {
            if (key == "ok") Accept();
            else if (key == "cancel") Cancel();
        }

        public override void Render(Graphics g, int W, int H)
        {
            using (SolidBrush b = new SolidBrush(Color.FromArgb(210, 2, 4, 9)))
                g.FillRectangle(b, 0, 0, W, H);

            float cw = Gfx.PF(340), ch = Gfx.PF(200);
            RectangleF card = new RectangleF((W - cw) / 2, (H - ch) / 2, cw, ch);
            Gfx.Card(g, card, Gfx.PF(20), Theme.Card, Theme.Stroke);

            Gfx.TextCenter(g, _title, Gfx.Ui(15, true), Theme.Text, card.X + card.Width / 2,
                           card.Y + Gfx.PF(22));

            RectangleF box = new RectangleF(card.X + Gfx.PF(60), card.Y + Gfx.PF(62),
                                            card.Width - Gfx.PF(120), Gfx.PF(50));
            Gfx.Card(g, box, Gfx.PF(10), Theme.CardHi, Theme.Stroke);
            string show = _text.Length > 0 ? _text.ToString() : "0";
            Gfx.TextCenterMid(g, show, Gfx.Num(24, true), Theme.Text,
                              box.X + box.Width / 2, box.Y + box.Height / 2);

            float bw = Gfx.PF(84), bh = Gfx.PF(32);
            _cancel = new RectangleF(card.X + card.Width / 2 - bw - Gfx.PF(6),
                                     card.Bottom - Gfx.PF(48), bw, bh);
            _ok = new RectangleF(card.X + card.Width / 2 + Gfx.PF(6),
                                 card.Bottom - Gfx.PF(48), bw, bh);
            Gfx.Card(g, _cancel, bh / 2, Theme.CardHi, Theme.Stroke);
            Gfx.TextCenterMid(g, "取消", Gfx.Ui(12, true), Theme.Text,
                              _cancel.X + _cancel.Width / 2, _cancel.Y + _cancel.Height / 2);
            Gfx.Card(g, _ok, bh / 2, Theme.Cyan, Color.Empty);
            Gfx.TextCenterMid(g, "确定", Gfx.Ui(12, true), Color.FromArgb(3, 21, 31),
                              _ok.X + _ok.Width / 2, _ok.Y + _ok.Height / 2);
        }
    }

    /// <summary>麦克风选择对话框。</summary>
    sealed class DeviceDialog : DialogOverlay
    {
        readonly MainForm _form;
        readonly List<DeviceInfo> _devices;
        readonly List<RectangleF> _rows = new List<RectangleF>();
        RectangleF _defaultRow, _close;

        public DeviceDialog(MainForm form)
        {
            _form = form;
            _devices = AudioEngine.ListDevices();
        }

        public override void Render(Graphics g, int W, int H)
        {
            using (SolidBrush b = new SolidBrush(Color.FromArgb(210, 2, 4, 9)))
                g.FillRectangle(b, 0, 0, W, H);

            float rowH = Gfx.PF(42);
            float cw = Math.Min(Gfx.PF(480), W - Gfx.PF(80));
            float ch = Math.Min(Gfx.PF(150) + rowH * (_devices.Count + 2), H - Gfx.PF(80));
            RectangleF card = new RectangleF((W - cw) / 2, (H - ch) / 2, cw, ch);
            Gfx.Card(g, card, Gfx.PF(20), Theme.Card, Theme.Stroke);

            float px = card.X + Gfx.PF(24);
            float pw = card.Width - Gfx.PF(48);
            float py = card.Y + Gfx.PF(20);

            Gfx.Text(g, "选择音频输入设备", Gfx.Ui(16, true), Theme.Text, px, py);
            py += Gfx.PF(34);

            _rows.Clear();
            _defaultRow = new RectangleF(px, py, pw, rowH - Gfx.PF(6));
            DrawRow(g, _defaultRow, "系统默认设备（推荐）", _form.DeviceIndex < 0);
            py += rowH;

            for (int i = 0; i < _devices.Count; i++)
            {
                RectangleF r = new RectangleF(px, py, pw, rowH - Gfx.PF(6));
                _rows.Add(r);
                DrawRow(g, r, _devices[i].Name, _form.DeviceIndex == _devices[i].Index);
                py += rowH;
            }

            if (_devices.Count == 0)
            {
                Gfx.Text(g, "未发现可用录音设备，将使用演示模式", Gfx.Ui(12, false),
                         Theme.Dim2, px, py);
                py += rowH;
            }

            float bw = Gfx.PF(80), bh = Gfx.PF(30);
            _close = new RectangleF(card.X + card.Width / 2 - bw / 2, card.Bottom - Gfx.PF(46), bw, bh);
            Gfx.Card(g, _close, bh / 2, Theme.CardHi, Theme.Stroke);
            Gfx.TextCenterMid(g, "关闭", Gfx.Ui(12, true), Theme.Text,
                              _close.X + _close.Width / 2, _close.Y + _close.Height / 2);
        }

        void DrawRow(Graphics g, RectangleF r, string text, bool active)
        {
            Color fill = active ? Theme.Mix(Theme.Cyan, Theme.Bg, 0.72f) : Theme.CardHi;
            Color stroke = active ? Theme.Cyan : Theme.Stroke;
            Gfx.Card(g, r, r.Height / 2, fill, stroke);
            Font f = Gfx.Ui(12, active);
            string label = Ellipsis(g, text, f, r.Width - Gfx.PF(40));
            Gfx.TextCenterMid(g, label, f, active ? Theme.Text : Theme.Dim,
                              r.X + r.Width / 2, r.Y + r.Height / 2);
        }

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

        public override string HitTest(float x, float y)
        {
            if (_close.Contains(x, y)) return "close";
            if (_defaultRow.Contains(x, y)) return "d0";
            for (int i = 0; i < _rows.Count; i++)
                if (_rows[i].Contains(x, y)) return "d" + (i + 1);
            return "dialog";
        }

        public override void OnActivate(string key, MainForm form)
        {
            if (key == "close") { form.CloseDialog(); return; }
            if (key.StartsWith("d"))
            {
                int idx = int.Parse(key.Substring(1)) - 1;
                form.SwitchDevice(idx);
                form.CloseDialog();
            }
        }
    }
}
