using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace CodexQuotaTray
{
    internal sealed class TokenDashboardControl : Control
    {
        private static readonly Color Muted = Color.FromArgb(145, 160, 181);
        private static readonly Color Teal = Color.FromArgb(61, 215, 181);
        private static readonly Color Blue = Color.FromArgb(85, 155, 255);
        private static readonly Color Purple = Color.FromArgb(177, 137, 249);
        private static readonly Color Amber = Color.FromArgb(245, 192, 94);
        private readonly ToolTip _tooltip = new ToolTip { AutoPopDelay = 12000 };
        private TokenUsageSnapshot _session;
        private DailyTokenSnapshot _daily;
        private int _hover = -2;

        public TokenDashboardControl()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Size = new Size(338, 314);
            BackColor = Color.FromArgb(27, 30, 35);
        }

        public void UpdateSession(TokenUsageSnapshot value) { if (value != null) _session = value; _hover = -2; Invalidate(); }
        public void UpdateDaily(DailyTokenSnapshot value) { if (value != null) _daily = value; _hover = -2; Invalidate(); }

        protected override void OnPaint(PaintEventArgs args)
        {
            base.OnPaint(args);
            Graphics g = args.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            using (GraphicsPath card = Round(new RectangleF(0, 0, Width - 1, Height - 1), 12))
            using (SolidBrush fill = new SolidBrush(Color.FromArgb(33, 39, 49))) g.FillPath(fill, card);
            DrawText(g, "Token 用量", 12, 9, 150, 20, 10, Color.White, true);
            string scope = _daily == null ? "正在读取本机记录" :
                (_daily.IsLoading ? "索引 " + _daily.IndexedFiles + "/" + _daily.TotalFiles : "本机 · 最近 7 天");
            DrawText(g, scope, 145, 11, Width - 157, 18, 8, Muted, false, true);

            Metric(g, "今日记录", _daily == null ? "--" : TokenFormatting.Compact(_daily.Today), 12, Teal);
            Metric(g, "7 天合计", _daily == null ? "--" : TokenFormatting.Compact(_daily.Total), Width / 2 + 4, Blue);
            DrawText(g, "每日使用量", 12, 84, 160, 18, 8.5f, Muted);
            DrawText(g, _daily != null && _daily.IsPartial ? "部分记录 · 悬停查看" : "悬停查看完整数值", 159, 84, Width - 171, 18, 7.5f, Muted, false, true);
            DrawChart(g);

            using (Pen line = new Pen(Color.FromArgb(54, 64, 79))) g.DrawLine(line, 12, 204, Width - 12, 204);
            DrawText(g, "最近会话", 12, 214, 130, 19, 8.5f, Muted);
            DrawText(g, _session == null ? "--" : TokenFormatting.Compact(_session.Total.Total), 143, 211, Width - 155, 23, 13, Color.White, true, true);
            DrawBreakdown(g);
            string foot = _session == null ? "等待会话统计" : "最近请求 " + TokenFormatting.Compact(_session.Last == null ? null : _session.Last.Total) +
                " · " + _session.ObservedAtUtc.ToLocalTime().ToString("HH:mm:ss");
            DrawText(g, foot, 12, 292, Width - 24, 16, 7.5f, Muted);
        }

        private void Metric(Graphics g, string label, string value, int x, Color accent)
        {
            int width = Width / 2 - 20;
            using (GraphicsPath path = Round(new RectangleF(x, 35, width, 44), 7))
            using (SolidBrush brush = new SolidBrush(Color.FromArgb(41, 49, 62))) g.FillPath(brush, path);
            DrawText(g, label, x + 9, 39, width - 18, 14, 7.5f, Muted);
            DrawText(g, value, x + 9, 52, width - 18, 25, 17, accent, true);
        }

        private void DrawChart(Graphics g)
        {
            const int top = 112, bottom = 176;
            long max = 1;
            if (_daily != null) foreach (DailyTokenUsage day in _daily.Days) max = Math.Max(max, day.Total);
            using (Pen grid = new Pen(Color.FromArgb(53, 63, 78)))
            {
                grid.DashStyle = DashStyle.Dot;
                g.DrawLine(grid, 12, top, Width - 12, top);
                g.DrawLine(grid, 12, (top + bottom) / 2, Width - 12, (top + bottom) / 2);
                g.DrawLine(grid, 12, bottom, Width - 12, bottom);
            }
            for (int index = 0; index < 7; index++)
            {
                Rectangle cell = DayCell(index);
                DailyTokenUsage day = _daily != null && _daily.Days.Count > index ? _daily.Days[index] : null;
                long total = day == null ? 0 : day.Total;
                float height = total <= 0 ? 2 : Math.Max(3, (float)(total / (double)max * (bottom - top)));
                RectangleF bar = new RectangleF(cell.X + 8, bottom - height, cell.Width - 16, height);
                Color color = index == 6 ? Teal : Blue;
                if (total == 0) color = Color.FromArgb(71, 86, 105);
                using (GraphicsPath path = Round(bar, Math.Min(4, height / 2)))
                using (LinearGradientBrush brush = new LinearGradientBrush(bar,
                    color, Color.FromArgb(color.R * 2 / 3, color.G * 2 / 3, color.B * 2 / 3), 90)) g.FillPath(brush, path);
                string date = day == null ? DateTime.Now.Date.AddDays(index - 6).ToString("MM/dd") : day.Date.ToString("MM/dd");
                DrawText(g, index == 6 ? "今天" : date, cell.X, 182, cell.Width, 17, 7.5f, index == 6 ? Teal : Muted, index == 6, false, true);
                if (_hover == index)
                    DrawText(g, TokenFormatting.Compact(total), cell.X - 6, 98, cell.Width + 12, 14, 7, Color.White, false, false, true);
            }
        }

        private void DrawBreakdown(Graphics g)
        {
            TokenCounts value = _session == null ? null : _session.Total;
            long input = value == null ? 0 : value.Input ?? 0;
            long output = value == null ? 0 : value.Output ?? 0;
            long cached = value == null ? 0 : Math.Min(input, value.CachedInput ?? 0);
            long reasoning = value == null ? 0 : Math.Min(output, value.ReasoningOutput ?? 0);
            long[] segments = { input - cached, cached, output - reasoning, reasoning };
            Color[] colors = { Teal, Blue, Purple, Amber };
            double sum = (double)input + output;
            using (SolidBrush brush = new SolidBrush(Color.FromArgb(52, 63, 78))) g.FillRectangle(brush, 12, 241, Width - 24, 6);
            float x = 12;
            if (sum > 0)
            for (int i = 0; i < segments.Length; i++)
            {
                float width = (float)(segments[i] / sum * (Width - 24));
                using (SolidBrush brush = new SolidBrush(colors[i])) g.FillRectangle(brush, x, 241, width, 6);
                x += width;
            }
            Legend(g, "输入", value == null ? null : value.Input, 12, 253, Teal);
            Legend(g, "其中缓存", value == null ? null : value.CachedInput, Width / 2, 253, Blue);
            Legend(g, "输出", value == null ? null : value.Output, 12, 273, Purple);
            Legend(g, "其中推理", value == null ? null : value.ReasoningOutput, Width / 2, 273, Amber);
        }

        private void Legend(Graphics g, string label, long? value, int x, int y, Color color)
        {
            using (SolidBrush brush = new SolidBrush(color)) g.FillEllipse(brush, x, y + 5, 5, 5);
            DrawText(g, label + " " + TokenFormatting.Compact(value), x + 10, y, Width / 2 - 24, 18, 8, Muted);
        }

        private Rectangle DayCell(int index) { return new Rectangle(12 + index * (Width - 24) / 7, 103, (Width - 24) / 7, 97); }

        protected override void OnMouseMove(MouseEventArgs args)
        {
            base.OnMouseMove(args);
            int next = args.Y >= 204 ? -3 : -1;
            for (int i = 0; i < 7; i++) if (DayCell(i).Contains(args.Location)) next = i;
            if (next == _hover) return;
            _hover = next;
            string detail = "每日：本机日志记录，不是账户账单；分叉重复事件已去重。\r\n会话：缓存包含在输入中，推理包含在输出中。";
            if (next >= 0 && _daily != null && _daily.Days.Count > next)
            {
                DailyTokenUsage day = _daily.Days[next];
                detail = day.Date.ToString("yyyy-MM-dd") + "\r\nToken " + TokenFormatting.Exact(day.Total) +
                    "\r\n输入 " + TokenFormatting.Exact((day.MissingFields & 1) == 0 ? (long?)day.Input : null) +
                    "（含缓存 " + TokenFormatting.Exact((day.MissingFields & 2) == 0 ? (long?)day.CachedInput : null) + "）" +
                    "\r\n输出 " + TokenFormatting.Exact((day.MissingFields & 4) == 0 ? (long?)day.Output : null) +
                    "（含推理 " + TokenFormatting.Exact((day.MissingFields & 8) == 0 ? (long?)day.ReasoningOutput : null) + "）" +
                    (_daily.IsLoading ? "\r\n正在索引，数值尚未完整。" : "") +
                    (_daily.IsPartial ? "\r\n部分历史记录不可用，显示已识别用量。" : "");
            }
            else if (args.Y >= 204 && _session != null) detail = _session.BuildSummary();
            else if (_daily != null) detail = _daily.BuildSummary();
            _tooltip.SetToolTip(this, detail);
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs args) { base.OnMouseLeave(args); _hover = -2; Invalidate(); }
        protected override void Dispose(bool disposing) { if (disposing) _tooltip.Dispose(); base.Dispose(disposing); }

        private static GraphicsPath Round(RectangleF bounds, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float diameter = Math.Max(0.1f, radius * 2);
            path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
            path.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270, 90);
            path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static void DrawText(Graphics g, string text, float x, float y, float width, float height,
            float size, Color color, bool bold = false, bool right = false, bool center = false)
        {
            using (Font font = new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular))
            using (SolidBrush brush = new SolidBrush(color))
            using (StringFormat format = new StringFormat { Alignment = right ? StringAlignment.Far :
                (center ? StringAlignment.Center : StringAlignment.Near), LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                g.DrawString(text, font, brush, new RectangleF(x, y, width, height), format);
        }
    }
}
