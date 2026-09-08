using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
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
        private readonly List<Rectangle> _hitAreas = new List<Rectangle>();
        private readonly List<DailyTokenUsage> _periods = new List<DailyTokenUsage>();
        private TokenUsageSnapshot _session;
        private DailyTokenSnapshot _history;
        private readonly ComboBox _modelFilter;
        private bool _updatingModels;
        private int _hover = -2;
        internal int RenderedValueCount { get; private set; }
        internal string SelectedModel { get { return _modelFilter.SelectedIndex <= 0 ? null : _modelFilter.SelectedItem as string; } }
        internal DailyTokenSnapshot FilteredHistory
        {
            get
            {
                DailyTokenSnapshot selected;
                return _history != null && SelectedModel != null && _history.Models.TryGetValue(SelectedModel, out selected) ? selected : _history;
            }
        }

        public TokenDashboardControl()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Size = new Size(692, 444);
            BackColor = Color.FromArgb(27, 30, 35);
            _modelFilter = new ComboBox { Location = new Point(142, 7), Width = 218,
                DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat,
                DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 18,
                BackColor = Color.FromArgb(41, 49, 62), ForeColor = Color.White,
                Font = new Font("Microsoft YaHei UI", 8.5f) };
            _modelFilter.Items.Add("全部模型");
            _modelFilter.DrawItem += delegate(object sender, DrawItemEventArgs args)
            {
                bool selected = (args.State & DrawItemState.Selected) != 0;
                using (SolidBrush background = new SolidBrush(selected ? Color.FromArgb(54, 69, 91) : Color.FromArgb(41, 49, 62)))
                    args.Graphics.FillRectangle(background, args.Bounds);
                if (args.Index >= 0)
                    TextRenderer.DrawText(args.Graphics, _modelFilter.Items[args.Index].ToString(), _modelFilter.Font,
                        new Rectangle(args.Bounds.X + 5, args.Bounds.Y, args.Bounds.Width - 7, args.Bounds.Height),
                        Color.White, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            };
            _modelFilter.SelectedIndex = 0;
            _modelFilter.SelectedIndexChanged += delegate { if (!_updatingModels) { _hover = -2; Invalidate(); } };
            _tooltip.SetToolTip(_modelFilter, "按日志模型筛选合计与日/周图表；最近会话保持原口径。缺失模型不作猜测。");
            Controls.Add(_modelFilter);
        }
        public void UpdateSession(TokenUsageSnapshot value) { if (value != null) _session = value; _hover = -2; Invalidate(); }
        public void UpdateDaily(DailyTokenSnapshot value)
        {
            if (value != null)
            {
                _history = value;
                string selected = SelectedModel;
                string[] names = value.Models.Keys.OrderBy(name => name, StringComparer.Ordinal).ToArray();
                if (!_modelFilter.Items.Cast<string>().Skip(1).SequenceEqual(names))
                {
                    _updatingModels = true;
                    _modelFilter.Items.Clear();
                    _modelFilter.Items.Add("全部模型");
                    _modelFilter.Items.AddRange(names);
                    _modelFilter.SelectedIndex = selected == null ? 0 : Math.Max(0, _modelFilter.Items.IndexOf(selected));
                    _updatingModels = false;
                }
            }
            _hover = -2;
            Invalidate();
        }

        internal void SelectModel(string model) { _modelFilter.SelectedIndex = model == null ? 0 : _modelFilter.Items.IndexOf(model); }

        protected override void OnPaint(PaintEventArgs args)
        {
            base.OnPaint(args);
            Graphics g = args.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            using (GraphicsPath card = Round(new RectangleF(0, 0, Width - 1, Height - 1), 12))
            using (SolidBrush fill = new SolidBrush(Color.FromArgb(33, 39, 49))) g.FillPath(fill, card);
            DrawText(g, "Token 用量", 12, 8, 180, 21, 11, Color.White, true);
            string scope = _history == null ? "正在读取本机记录" : (_history.IsLoading ?
                "索引 " + _history.IndexedFiles + "/" + _history.TotalFiles :
                (_history.IsPartial ? "本机记录 · 部分历史不完整" : "本机记录 · 数值直接显示"));
            DrawText(g, scope, 372, 10, Width - 384, 18, 8.5f, Muted, false, true);
            DailyTokenSnapshot filtered = FilteredHistory;
            int metricWidth = (Width - 40) / 3;
            Metric(g, "今日记录", filtered == null ? (long?)null : filtered.Today, 12, metricWidth, Teal);
            Metric(g, "14 天合计", filtered == null ? (long?)null : filtered.Total, 20 + metricWidth, metricWidth, Blue);
            Metric(g, "3 个月合计", filtered == null ? (long?)null : filtered.ThreeMonthTotal, 28 + metricWidth * 2, metricWidth, Purple);

            DailyTokenSnapshot history = filtered ?? DailyTokenSnapshot.Empty(DateTime.UtcNow);
            int chartWidth = (Width - 40) / 2;
            DrawText(g, "近 14 天 · 每日", 12, 84, chartWidth, 20, 9, Color.White, true);
            DrawText(g, "近 3 个月 · 每周（周一至周日）", 28 + chartWidth, 84, chartWidth, 20, 9, Color.White, true);
            _hitAreas.Clear();
            _periods.Clear();
            RenderedValueCount = 0;
            DrawHistory(g, history.Days, 12, chartWidth, false);
            DrawHistory(g, history.Weeks, 28 + chartWidth, chartWidth, true);

            using (Pen line = new Pen(Color.FromArgb(54, 64, 79))) g.DrawLine(line, 12, 363, Width - 12, 363);
            DrawText(g, "最近会话（不随筛选） " + (_session == null ? "--" : Number(_session.Total.Total)),
                12, 369, Width / 2 - 12, 23, 11, Color.White, true);
            DrawText(g, "最近请求  " + (_session == null ? "--" : Number(_session.Last == null ? null : _session.Last.Total)),
                Width / 2, 371, Width / 2 - 12, 21, 9, Muted, false, true);
            DrawBreakdown(g);
            DrawText(g, "缓存含在输入中，推理含在输出中；本机记录不等于全账户账单。",
                12, 422, Width - 24, 17, 8, Muted);
        }

        private void Metric(Graphics g, string label, long? value, int x, int width, Color accent)
        {
            using (GraphicsPath path = Round(new RectangleF(x, 34, width, 44), 7))
            using (SolidBrush brush = new SolidBrush(Color.FromArgb(41, 49, 62))) g.FillPath(brush, path);
            DrawText(g, label, x + 10, 37, width - 20, 14, 8, Muted);
            DrawText(g, Number(value), x + 10, 51, width - 20, 25, 17, accent, true);
        }

        private void DrawHistory(Graphics g, IList<DailyTokenUsage> periods, int x, int width, bool weekly)
        {
            long max = 1;
            foreach (DailyTokenUsage period in periods) max = Math.Max(max, period.Total);
            int dateWidth = weekly ? 88 : 66;
            const int valueWidth = 82;
            int barX = x + dateWidth;
            int barWidth = width - dateWidth - valueWidth - 9;
            for (int index = 0; index < periods.Count; index++)
            {
                DailyTokenUsage period = periods[index];
                int y = 108 + index * 18;
                bool current = index == periods.Count - 1;
                Color accent = current ? Teal : (weekly ? Purple : Blue);
                string date = weekly ? period.Date.ToString("MM/dd") + "–" + period.EndDate.ToString("MM/dd") :
                    (current ? period.Date.ToString("MM/dd") + " 今" : period.Date.ToString("MM/dd"));
                DrawText(g, date, x, y, dateWidth - 4, 17, 8, current ? Teal : Muted, current);
                using (SolidBrush track = new SolidBrush(Color.FromArgb(44, 53, 66))) g.FillRectangle(track, barX, y + 5, barWidth, 8);
                float filled = period.Total <= 0 ? 0 : Math.Max(2, (float)(period.Total / (double)max * barWidth));
                if (filled > 0)
                using (GraphicsPath path = Round(new RectangleF(barX, y + 5, filled, 8), Math.Min(3, filled / 2)))
                using (LinearGradientBrush fill = new LinearGradientBrush(new RectangleF(barX, y + 5, Math.Max(1, filled), 8),
                    accent, Color.FromArgb(accent.R * 3 / 4, accent.G * 3 / 4, accent.B * 3 / 4), 0f)) g.FillPath(fill, path);
                // Values have their own fixed-width column; they never overlap a bar or another value.
                DrawText(g, _history == null ? "--" : Number(period.Total), x + width - valueWidth, y,
                    valueWidth, 17, 9, current ? Teal : Color.FromArgb(230, 237, 246), true, true);
                RenderedValueCount++;
                _hitAreas.Add(new Rectangle(x, y, width, 18));
                _periods.Add(period);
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
            using (SolidBrush track = new SolidBrush(Color.FromArgb(52, 63, 78))) g.FillRectangle(track, 12, 396, Width - 24, 6);
            float x = 12;
            if (sum > 0)
            for (int i = 0; i < segments.Length; i++)
            {
                float width = (float)(segments[i] / sum * (Width - 24));
                using (SolidBrush brush = new SolidBrush(colors[i])) g.FillRectangle(brush, x, 396, width, 6);
                x += width;
            }
            int column = (Width - 24) / 4;
            Legend(g, "输入", value == null ? null : value.Input, 12, column, Teal);
            Legend(g, "其中缓存", value == null ? null : value.CachedInput, 12 + column, column, Blue);
            Legend(g, "输出", value == null ? null : value.Output, 12 + column * 2, column, Purple);
            Legend(g, "其中推理", value == null ? null : value.ReasoningOutput, 12 + column * 3, column, Amber);
        }
        private void Legend(Graphics g, string label, long? value, int x, int width, Color color)
        {
            using (SolidBrush brush = new SolidBrush(color)) g.FillEllipse(brush, x, 410, 5, 5);
            DrawText(g, label + " " + Number(value), x + 10, 404, width - 14, 18, 8.5f, Muted);
        }
        protected override void OnMouseMove(MouseEventArgs args)
        {
            base.OnMouseMove(args);
            int next = args.Y >= 363 ? -3 : -1;
            for (int i = 0; i < _hitAreas.Count; i++) if (_hitAreas[i].Contains(args.Location)) next = i;
            if (next == _hover) return;
            _hover = next;
            string detail = FilteredHistory == null ? "等待本机记录" : FilteredHistory.BuildSummary();
            if (next >= 0 && _history != null)
            {
                DailyTokenUsage period = _periods[next];
                detail = (SelectedModel ?? "全部模型") + "\r\n" + period.Date.ToString("yyyy-MM-dd") + "～" + period.EndDate.ToString("yyyy-MM-dd") +
                    "\r\nToken " + TokenFormatting.Exact(period.Total) +
                    "\r\n输入 " + TokenFormatting.Exact((period.MissingFields & 1) == 0 ? (long?)period.Input : null) +
                    "（缓存 " + TokenFormatting.Exact((period.MissingFields & 2) == 0 ? (long?)period.CachedInput : null) + "）" +
                    "\r\n输出 " + TokenFormatting.Exact((period.MissingFields & 4) == 0 ? (long?)period.Output : null) +
                    "（推理 " + TokenFormatting.Exact((period.MissingFields & 8) == 0 ? (long?)period.ReasoningOutput : null) + "）";
            }
            else if (next == -3 && _session != null) detail = _session.BuildSummary();
            _tooltip.SetToolTip(this, detail);
        }
        protected override void OnMouseLeave(EventArgs args) { base.OnMouseLeave(args); _hover = -2; }
        protected override void Dispose(bool disposing) { if (disposing) _tooltip.Dispose(); base.Dispose(disposing); }
        private static string Number(long? value)
        {
            string text = TokenFormatting.Compact(value);
            return text.Length <= 11 || !value.HasValue ? text : value.Value.ToString("0.00E+0", System.Globalization.CultureInfo.InvariantCulture);
        }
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
            float size, Color color, bool bold = false, bool right = false)
        {
            using (Font font = new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular))
            using (SolidBrush brush = new SolidBrush(color))
            using (StringFormat format = new StringFormat { Alignment = right ? StringAlignment.Far : StringAlignment.Near,
                LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter })
                g.DrawString(text, font, brush, new RectangleF(x, y, width, height), format);
        }
    }
}
