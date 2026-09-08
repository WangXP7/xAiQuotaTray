using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CodexQuotaTray
{
    internal sealed class QuotaPopupForm : Form
    {
        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HTCAPTION = 0x2;

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr handle, int message, int wParam, int lParam);

        private readonly Label _title;
        private readonly Label _plan;
        private readonly Label _fiveHourLabel;
        private readonly Label _oneWeekLabel;
        private readonly Label _fiveHourPercent;
        private readonly Label _oneWeekPercent;
        private readonly Label _reserveLabel;
        private readonly Label _reservePercent;
        private readonly Label _primaryValue;
        private readonly Label _secondaryValue;
        private readonly Label _reserveValue;
        private readonly Label _sparkTitle, _sparkValue, _sparkWeekTitle, _sparkWeekValue;
        private readonly Label _extraTitle;
        private readonly Label _extraValue;
        private readonly Label _footer;
        private readonly TokenDashboardControl _tokenDashboard;
        private readonly ToolTip _tokenTooltip = new ToolTip();
        private readonly Label _tasksTitle;
        private readonly Label _tasksCount;
        private readonly FlowLayoutPanel _tasksPanel;
        private readonly QuotaDisplayState _localDisplay = new QuotaDisplayState();
        private DateTime _ignoreDeactivateUntilUtc;

        public bool Pinned { get; private set; }

        public QuotaPopupForm()
        {
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = Color.FromArgb(27, 30, 35);
            ForeColor = Color.White;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            Text = "Codex 额度";
            ClientSize = new Size(720, 700);
            MinimumSize = ClientSize;
            MaximumSize = ClientSize;
            KeyPreview = true;
            DoubleBuffered = true;

            _title = MakeLabel("Codex 额度", 18, 14, 300, 26, 13f, FontStyle.Bold, Color.White);
            _plan = MakeLabel("", 570, 17, 132, 22, 9f, FontStyle.Regular, Color.FromArgb(148, 159, 173));
            _plan.TextAlign = ContentAlignment.MiddleRight;
            _fiveHourLabel = MakeLabel("5h 通用", 18, 45, 214, 20, 9f, FontStyle.Bold, Color.FromArgb(148, 159, 173));
            _fiveHourLabel.Width = 154;
            _oneWeekLabel = MakeLabel("1w 通用", 184, 45, 154, 20, 9f, FontStyle.Bold, Color.FromArgb(148, 159, 173));
            _reserveLabel = MakeLabel("GPT reserve", 350, 45, 154, 20, 9f, FontStyle.Bold, Color.FromArgb(148, 159, 173));
            _fiveHourPercent = MakeLabel("--", 17, 64, 154, 50, 30f, FontStyle.Bold, Color.FromArgb(105, 113, 125));
            _oneWeekPercent = MakeLabel("--", 183, 64, 154, 50, 30f, FontStyle.Bold, Color.FromArgb(105, 113, 125));
            _reservePercent = MakeLabel("--", 349, 64, 154, 50, 30f, FontStyle.Bold, IconRenderer.ReserveForeground);
            _primaryValue = MakeLabel("未返回", 18, 115, 154, 22, 8.5f, FontStyle.Regular, Color.FromArgb(180, 188, 199));
            _secondaryValue = MakeLabel("未返回", 184, 115, 154, 22, 8.5f, FontStyle.Regular, Color.FromArgb(180, 188, 199));
            _reserveValue = MakeLabel("未返回", 350, 115, 154, 22, 8.5f, FontStyle.Regular, IconRenderer.ReserveForeground);
            _sparkTitle = MakeLabel("Spark 5h · 独立", 522, 45, 180, 20, 9f, FontStyle.Bold, Color.FromArgb(118, 177, 250));
            _sparkValue = MakeLabel("未返回", 522, 65, 180, 22, 8.5f, FontStyle.Regular, Color.FromArgb(180, 204, 235));
            _sparkWeekTitle = MakeLabel("Spark 1w · 独立", 522, 94, 180, 20, 9f, FontStyle.Bold, Color.FromArgb(118, 177, 250));
            _sparkWeekValue = MakeLabel("未返回", 522, 114, 180, 22, 8.5f, FontStyle.Regular, Color.FromArgb(180, 204, 235));
            _extraTitle = MakeLabel("Credits", 18, 152, 152, 23, 9f, FontStyle.Regular, Color.FromArgb(139, 150, 165));
            _extraValue = MakeLabel("—", 176, 152, 526, 23, 9f, FontStyle.Regular, Color.FromArgb(232, 235, 240));
            _extraValue.AutoEllipsis = true;
            _footer = MakeLabel("等待数据", 18, 183, 684, 20, 8.5f, FontStyle.Regular, Color.FromArgb(120, 132, 148));
            _tokenDashboard = new TokenDashboardControl { Location = new Point(14, 214) };
            _tasksTitle = MakeLabel("正在执行的任务", 18, 668, 400, 22, 10f, FontStyle.Bold, Color.White);
            _tasksCount = MakeLabel("0 个", 578, 668, 124, 22, 8.5f, FontStyle.Regular, Color.FromArgb(139, 150, 165));
            _tasksCount.TextAlign = ContentAlignment.MiddleRight;
            _tasksPanel = new BufferedFlowLayoutPanel();
            _tasksPanel.Location = new Point(14, 696);
            _tasksPanel.Size = new Size(692, 216);
            _tasksPanel.AutoScroll = false;
            _tasksPanel.WrapContents = true;
            _tasksPanel.FlowDirection = FlowDirection.LeftToRight;
            _tasksPanel.BackColor = Color.FromArgb(31, 35, 41);
            _tasksPanel.Padding = new Padding(4);
            Controls.AddRange(new Control[]
            {
                _title, _plan, _fiveHourLabel, _oneWeekLabel, _fiveHourPercent, _oneWeekPercent,
                _reserveLabel, _reservePercent, _primaryValue, _secondaryValue, _reserveValue,
                _sparkTitle, _sparkValue, _sparkWeekTitle, _sparkWeekValue, _extraTitle, _extraValue,
                _footer, _tokenDashboard, _tasksTitle, _tasksCount, _tasksPanel
            });
            UpdateTasks(new List<CodexTaskInfo>());

            _title.MouseDown += BeginDrag;
            MouseDown += BeginDrag;
            Deactivate += delegate
            {
                if (!Pinned && DateTime.UtcNow >= _ignoreDeactivateUntilUtc)
                {
                    Hide();
                }
            };
            KeyDown += delegate(object sender, KeyEventArgs args)
            {
                if (args.KeyCode == Keys.Escape && !Pinned)
                {
                    Hide();
                }
            };
        }

        protected override CreateParams CreateParams
        {
            get
            {
                const int CS_DROPSHADOW = 0x00020000;
                CreateParams parameters = base.CreateParams;
                parameters.ClassStyle |= CS_DROPSHADOW;
                return parameters;
            }
        }

        public void SetPinned(bool pinned)
        {
            Pinned = pinned;
            if (pinned && !Visible)
            {
                ShowNearTaskbar();
            }
        }

        public void UpdateSnapshot(QuotaSnapshot snapshot)
        {
            _localDisplay.Update(snapshot);
            UpdateSnapshot(snapshot, _localDisplay, false);
        }

        public void UpdateSnapshot(QuotaSnapshot snapshot, QuotaDisplayState display, bool disconnected)
        {
            if (snapshot == null)
            {
                return;
            }

            DateTime now = DateTime.UtcNow;
            SetHeadlineWindow(_fiveHourPercent, display.FiveHour, false);
            SetHeadlineWindow(_oneWeekPercent, display.Week, false);
            SetHeadlineWindow(_reservePercent, display.Reserve, true);
            _fiveHourLabel.Text = "5h 通用" + CacheSuffix(display.FiveHour, now, disconnected);
            _oneWeekLabel.Text = "1w 通用" + CacheSuffix(display.Week, now, disconnected);
            _reserveLabel.Text = "GPT reserve" + CacheSuffix(display.Reserve, now, disconnected);
            _plan.Text = String.IsNullOrEmpty(display.PlanType)
                ? String.Empty
                : QuotaFormatting.FormatPlan(display.PlanType);

            _primaryValue.Text = ResetText(display.FiveHour);
            _secondaryValue.Text = ResetText(display.Week);
            _reserveValue.Text = ResetText(display.Reserve);
            SetWindowRow(_sparkTitle, _sparkValue, display.SparkFiveHour, "Spark 5h · 独立", now, disconnected);
            SetWindowRow(_sparkWeekTitle, _sparkWeekValue, display.SparkWeek, "Spark 1w · 独立", now, disconnected);

            if (snapshot.AdditionalBuckets != null && snapshot.AdditionalBuckets.Exists(
                delegate(QuotaBucketInfo bucket) { return !bucket.IsReserve && !bucket.IsSpark; }))
            {
                _extraTitle.Text = "其它额度";
                _extraValue.Text = FormatAdditionalBuckets(snapshot);
            }
            else if (snapshot.IndividualLimit != null)
            {
                _extraTitle.Text = "个人限额";
                _extraValue.Text = "剩余 " + snapshot.IndividualLimit.RemainingPercent.ToString() + "%";
            }
            else if (snapshot.ResetCreditCount.HasValue && snapshot.ResetCreditCount.Value > 0)
            {
                _extraTitle.Text = "额度重置";
                _extraValue.Text = snapshot.ResetCreditCount.Value.ToString() + " 次可用";
            }
            else
            {
                _extraTitle.Text = "Credits";
                _extraValue.Text = snapshot.CreditsUnlimited
                    ? "无限"
                    : (String.IsNullOrEmpty(snapshot.CreditBalance) ? "—" : snapshot.CreditBalance);
            }

            string freshness = disconnected ? " · 断线缓存" :
                (snapshot.IsFallback ? " · 缓存" : (snapshot.IsOlderThan(TimeSpan.FromMinutes(10)) ? " · 数据较旧" : String.Empty));
            _footer.Text = snapshot.SourceName + " · " + snapshot.FetchedAtUtc.ToLocalTime().ToString("HH:mm:ss") + freshness;
            Invalidate();
        }

        private static string ResetText(QuotaDisplayValue value)
        {
            if (value == null) return "窗口未返回";
            return value.ResetLocalTime.HasValue ? QuotaFormatting.FormatReset(value.ResetLocalTime) : "重置时间未返回";
        }

        public void UpdateTokenUsage(TokenUsageSnapshot usage)
        {
            _tokenDashboard.UpdateSession(usage);
        }

        public void UpdateDailyTokens(DailyTokenSnapshot usage) { _tokenDashboard.UpdateDaily(usage); }

        public void UpdateTasks(IList<CodexTaskInfo> tasks)
        {
            _tasksPanel.SuspendLayout();
            while (_tasksPanel.Controls.Count > 0)
            {
                Control control = _tasksPanel.Controls[0];
                foreach (Control child in control.Controls) _tokenTooltip.SetToolTip(child, null);
                _tasksPanel.Controls.RemoveAt(0);
                control.Dispose();
            }

            int count = tasks == null ? 0 : tasks.Count;
            ResizeTaskArea(count);
            _tasksCount.Text = count <= 1
                ? count.ToString() + " 个"
                : count.ToString() + " 个并行";

            if (count == 0)
            {
                Label empty = MakeLabel(
                    "当前没有正在执行的任务",
                    0, 0, _tasksPanel.Width - 8, _tasksPanel.Height - 8, 9f, FontStyle.Regular,
                    Color.FromArgb(120, 132, 148));
                empty.TextAlign = ContentAlignment.MiddleCenter;
                empty.Margin = new Padding(0);
                _tasksPanel.Controls.Add(empty);
            }
            else
            {
                DateTime now = DateTime.UtcNow;
                foreach (CodexTaskInfo task in tasks)
                {
                    _tasksPanel.Controls.Add(CreateTaskRow(task, now));
                }
            }

            _tasksPanel.ResumeLayout();
        }

        private void ResizeTaskArea(int taskCount)
        {
            int oldRight = Right;
            int oldBottom = Bottom;
            int panelHeight = taskCount <= 0 ? 80 : 8 + (((taskCount + 1) / 2) * 128);
            int targetHeight = _tasksPanel.Top + panelHeight + 18;

            MinimumSize = Size.Empty;
            MaximumSize = Size.Empty;
            _tasksPanel.Height = panelHeight;
            ClientSize = new Size(720, targetHeight);
            MinimumSize = ClientSize;
            MaximumSize = ClientSize;

            if (Visible)
            {
                Screen screen = Screen.FromRectangle(new Rectangle(Location, Size));
                Rectangle area = screen.WorkingArea;
                int left = Math.Max(area.Left, Math.Min(oldRight - Width, area.Right - Width));
                int top = Math.Max(area.Top, Math.Min(oldBottom - Height, area.Bottom - Height));
                Location = new Point(left, top);
            }
        }

        public void ShowNearTaskbar()
        {
            _ignoreDeactivateUntilUtc = DateTime.UtcNow.AddSeconds(1);
            Screen screen = Screen.FromPoint(Cursor.Position);
            Rectangle area = screen.WorkingArea;
            Location = new Point(Math.Max(area.Left, area.Right - Width - 12), Math.Max(area.Top, area.Bottom - Height - 12));
            if (!Visible)
            {
                Show();
            }
            else
            {
                BringToFront();
            }

            Activate();
        }

        protected override void OnPaint(PaintEventArgs args)
        {
            base.OnPaint(args);
            using (Pen border = new Pen(Color.FromArgb(70, 101, 113, 128)))
            using (Pen separator = new Pen(Color.FromArgb(45, 255, 255, 255)))
            {
                args.Graphics.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
                args.Graphics.DrawLine(separator, 174, 46, 174, 136);
                args.Graphics.DrawLine(separator, 340, 46, 340, 136);
                args.Graphics.DrawLine(separator, 510, 46, 510, 136);
                args.Graphics.DrawLine(separator, 18, 144, Width - 18, 144);
                args.Graphics.DrawLine(separator, 18, 177, Width - 18, 177);
                args.Graphics.DrawLine(separator, 18, 208, Width - 18, 208);
                args.Graphics.DrawLine(separator, 18, 661, Width - 18, 661);
            }
        }

        private Control CreateTaskRow(CodexTaskInfo task, DateTime now)
        {
            Panel row = new Panel();
            row.Size = new Size(334, 120);
            row.Margin = new Padding(0, 0, 8, 8);
            row.BackColor = Color.FromArgb(39, 44, 51);

            Label name = MakeLabel(
                String.IsNullOrEmpty(task.Name) ? "Codex 任务" : task.Name,
                10, 5, 314, 21, 9.5f, FontStyle.Bold, Color.White);
            name.AutoEllipsis = true;

            Label detail = MakeLabel(
                String.IsNullOrEmpty(task.Detail) ? "正在执行" : task.Detail,
                10, 26, 314, 34, 8.5f, FontStyle.Regular,
                Color.FromArgb(180, 188, 199));
            detail.AutoEllipsis = true;

            Panel progressTrack = new Panel();
            progressTrack.Location = new Point(10, 65);
            progressTrack.Size = new Size(314, 5);
            progressTrack.BackColor = Color.FromArgb(67, 74, 86);

            Panel progressFill = new Panel();
            progressFill.Location = Point.Empty;
            progressFill.Size = new Size(
                Math.Max(2, (int)Math.Round(314 * Math.Max(0, Math.Min(100, task.EstimatedProgressPercent)) / 100d)),
                5);
            progressFill.BackColor = Color.FromArgb(31, 154, 112);
            progressTrack.Controls.Add(progressFill);

            TimeSpan elapsed = now > task.StartedAtUtc
                ? now - task.StartedAtUtc
                : TimeSpan.Zero;
            Label timing = MakeLabel(
                "已执行 " + FormatDuration(elapsed) +
                " · 估算 " + task.EstimatedProgressPercent.ToString() + "%" +
                " · 预计还需 " + FormatDuration(task.EstimatedRemaining),
                10, 73, 314, 18, 8f, FontStyle.Regular,
                Color.FromArgb(145, 158, 174));

            TokenUsageSnapshot usage = task.TokenUsage;
            Label tokens = MakeLabel(usage == null ? "Token：等待用量记录" :
                "会话 " + TokenFormatting.Compact(usage.Total.Total) + " · 最近请求 " +
                TokenFormatting.Compact(usage.Last == null ? null : usage.Last.Total) + " Token",
                10, 96, 314, 18, 8f, FontStyle.Regular, Color.FromArgb(174, 195, 216));
            if (usage != null) _tokenTooltip.SetToolTip(tokens, usage.BuildSummary());
            row.Controls.AddRange(new Control[] { name, detail, progressTrack, timing, tokens });
            return row;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _tokenTooltip.Dispose();
            base.Dispose(disposing);
        }

        private static string FormatDuration(TimeSpan duration)
        {
            if (duration.TotalHours >= 1)
            {
                return ((int)duration.TotalHours).ToString() + "时" +
                    duration.Minutes.ToString() + "分";
            }

            if (duration.TotalMinutes >= 1)
            {
                return ((int)duration.TotalMinutes).ToString() + "分" +
                    duration.Seconds.ToString() + "秒";
            }

            return Math.Max(0, duration.Seconds).ToString() + "秒";
        }

        private static Label MakeLabel(
            string text,
            int left,
            int top,
            int width,
            int height,
            float size,
            FontStyle style,
            Color color)
        {
            Label label = new Label();
            label.AutoSize = false;
            label.Text = text;
            label.Location = new Point(left, top);
            label.Size = new Size(width, height);
            label.Font = new Font("Segoe UI", size, style, GraphicsUnit.Point);
            label.ForeColor = color;
            label.BackColor = Color.Transparent;
            label.TextAlign = ContentAlignment.MiddleLeft;
            return label;
        }

        private static void SetWindowRow(Label title, Label value, QuotaDisplayValue window,
            string fallbackTitle, DateTime now, bool disconnected)
        {
            title.Text = fallbackTitle + CacheSuffix(window, now, disconnected);
            if (window == null)
            {
                value.Text = "未返回";
                return;
            }

            value.Text = window.PercentText;
            if (window.ResetLocalTime.HasValue)
            {
                value.Text += " · " + QuotaFormatting.FormatReset(window.ResetLocalTime);
            }
        }

        private static void SetHeadlineWindow(
            Label value,
            QuotaDisplayValue window,
            bool reserve)
        {
            value.Text = window == null ? "--" : window.PercentText;
            value.ForeColor = reserve ? IconRenderer.ReserveForeground :
                IconRenderer.GetColor(window == null ? null : window.Remaining, window != null && window.Unlimited);
        }

        private static string CacheSuffix(QuotaDisplayValue value, DateTime now, bool disconnected)
        {
            return value != null && (disconnected || value.IsCached(now)) ? " · 缓存" : String.Empty;
        }

        private static string FormatAdditionalBuckets(QuotaSnapshot snapshot)
        {
            string text = String.Empty;
            List<QuotaBucketInfo> buckets = snapshot.AdditionalBuckets.FindAll(
                delegate(QuotaBucketInfo bucket) { return !bucket.IsReserve && !bucket.IsSpark; });
            int count = Math.Min(2, buckets.Count);
            for (int index = 0; index < count; index++)
            {
                QuotaBucketInfo bucket = buckets[index];
                if (index > 0) text += " / ";
                text += bucket.DisplayName + " ";
                if (bucket.IsUnlimited)
                {
                    text += "∞";
                }
                else if (bucket.DisplayRemainingPercent.HasValue)
                {
                    text += bucket.DisplayRemainingPercent.Value.ToString() + "%";
                }
                else
                {
                    text += "—";
                }
            }

            if (buckets.Count > count)
            {
                text += " …";
            }

            return text;
        }

        private void BeginDrag(object sender, MouseEventArgs args)
        {
            if (args.Button == MouseButtons.Left)
            {
                ReleaseCapture();
                SendMessage(Handle, WM_NCLBUTTONDOWN, HTCAPTION, 0);
            }
        }

        private sealed class BufferedFlowLayoutPanel : FlowLayoutPanel
        {
            public BufferedFlowLayoutPanel()
            {
                DoubleBuffered = true;
                ResizeRedraw = true;
            }
        }
    }
}
