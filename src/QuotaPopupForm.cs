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
        private readonly Label _primaryTitle;
        private readonly Label _primaryValue;
        private readonly Label _secondaryTitle;
        private readonly Label _secondaryValue;
        private readonly Label _reserveTitle;
        private readonly Label _reserveValue;
        private readonly Label _extraTitle;
        private readonly Label _extraValue;
        private readonly Label _footer;
        private readonly Label _tokenScope;
        private readonly Label _tokenTotal;
        private readonly Label _tokenInput;
        private readonly Label _tokenOutput;
        private readonly ToolTip _tokenTooltip = new ToolTip();
        private readonly Label _tasksTitle;
        private readonly Label _tasksCount;
        private readonly FlowLayoutPanel _tasksPanel;
        private readonly QuotaDisplayState _localDisplay = new QuotaDisplayState();
        private DateTime _ignoreDeactivateUntilUtc;
        private bool _weeklyOnlyLayout;
        private int _taskCount;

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
            ClientSize = new Size(366, 520);
            MinimumSize = ClientSize;
            MaximumSize = ClientSize;
            KeyPreview = true;
            DoubleBuffered = true;

            _title = MakeLabel("Codex 额度", 18, 14, 180, 24, 12f, FontStyle.Bold, Color.White);
            _plan = MakeLabel("", 228, 17, 120, 21, 9f, FontStyle.Regular, Color.FromArgb(148, 159, 173));
            _plan.TextAlign = ContentAlignment.MiddleRight;
            _fiveHourLabel = MakeLabel("5h 额度", 18, 43, 105, 18, 8.5f, FontStyle.Bold, Color.FromArgb(148, 159, 173));
            _oneWeekLabel = MakeLabel("1w 额度", 130, 43, 105, 18, 8.5f, FontStyle.Bold, Color.FromArgb(148, 159, 173));
            _reserveLabel = MakeLabel("GPT reserve", 242, 43, 110, 18, 8.5f, FontStyle.Bold, Color.FromArgb(148, 159, 173));
            _fiveHourPercent = MakeLabel("--", 17, 58, 106, 46, 24f, FontStyle.Bold, Color.FromArgb(105, 113, 125));
            _oneWeekPercent = MakeLabel("--", 129, 58, 106, 46, 24f, FontStyle.Bold, Color.FromArgb(105, 113, 125));
            _reservePercent = MakeLabel("--", 241, 58, 110, 46, 24f, FontStyle.Bold, IconRenderer.ReserveForeground);

            _primaryTitle = MakeLabel("5h 额度", 18, 120, 84, 24, 9f, FontStyle.Regular, Color.FromArgb(139, 150, 165));
            _primaryValue = MakeLabel("—", 106, 120, 242, 24, 10f, FontStyle.Regular, Color.FromArgb(232, 235, 240));
            _secondaryTitle = MakeLabel("1w 额度", 18, 151, 84, 24, 9f, FontStyle.Regular, Color.FromArgb(139, 150, 165));
            _secondaryValue = MakeLabel("—", 106, 151, 242, 24, 10f, FontStyle.Regular, Color.FromArgb(232, 235, 240));
            _reserveTitle = MakeLabel("Reserve", 18, 182, 84, 24, 9f, FontStyle.Regular, Color.FromArgb(139, 150, 165));
            _reserveValue = MakeLabel("未返回", 106, 182, 242, 24, 10f, FontStyle.Regular, IconRenderer.ReserveForeground);
            _extraTitle = MakeLabel("Credits", 18, 213, 84, 24, 9f, FontStyle.Regular, Color.FromArgb(139, 150, 165));
            _extraValue = MakeLabel("—", 106, 213, 242, 24, 10f, FontStyle.Regular, Color.FromArgb(232, 235, 240));
            _extraValue.AutoEllipsis = true;
            _footer = MakeLabel("等待数据", 18, 251, 330, 20, 8.5f, FontStyle.Regular, Color.FromArgb(120, 132, 148));
            Label tokenTitle = MakeLabel("Token 统计", 18, 289, 105, 22, 10f, FontStyle.Bold, Color.White);
            _tokenScope = MakeLabel("等待本机会话记录", 122, 289, 226, 22, 8f, FontStyle.Regular, Color.FromArgb(139, 150, 165));
            _tokenScope.TextAlign = ContentAlignment.MiddleRight;
            _tokenTotal = MakeLabel("累计 -- · 最近请求 --", 18, 315, 330, 23, 10f, FontStyle.Bold, Color.FromArgb(225, 232, 242));
            _tokenInput = MakeLabel("输入 -- · 其中缓存 --", 18, 342, 330, 21, 9f, FontStyle.Regular, Color.FromArgb(180, 188, 199));
            _tokenOutput = MakeLabel("输出 -- · 其中推理 --", 18, 365, 330, 21, 9f, FontStyle.Regular, Color.FromArgb(180, 188, 199));
            Label tokenNote = MakeLabel("会话口径，非账户余额；缓存/推理已包含在总数中", 18, 391, 330, 18, 8f, FontStyle.Regular, Color.FromArgb(120, 132, 148));
            _tasksTitle = MakeLabel("正在执行的任务", 18, 424, 190, 22, 10f, FontStyle.Bold, Color.White);
            _tasksCount = MakeLabel("0 个", 224, 424, 124, 22, 8.5f, FontStyle.Regular, Color.FromArgb(139, 150, 165));
            _tasksCount.TextAlign = ContentAlignment.MiddleRight;

            _tasksPanel = new BufferedFlowLayoutPanel();
            _tasksPanel.Location = new Point(14, 452);
            _tasksPanel.Size = new Size(338, 216);
            _tasksPanel.AutoScroll = false;
            _tasksPanel.WrapContents = false;
            _tasksPanel.FlowDirection = FlowDirection.TopDown;
            _tasksPanel.BackColor = Color.FromArgb(31, 35, 41);
            _tasksPanel.Padding = new Padding(4);

            Controls.AddRange(new Control[]
            {
                _title, _plan, _fiveHourLabel, _oneWeekLabel,
                _fiveHourPercent, _oneWeekPercent,
                _reserveLabel, _reservePercent, _reserveTitle, _reserveValue,
                _primaryTitle, _primaryValue,
                _secondaryTitle, _secondaryValue, _extraTitle, _extraValue,
                _footer, tokenTitle, _tokenScope, _tokenTotal, _tokenInput, _tokenOutput, tokenNote,
                _tasksTitle, _tasksCount, _tasksPanel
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
            SetQuotaLayout(display.WeeklyOnlyPlan);
            SetHeadlineWindow(_fiveHourPercent, display.FiveHour, false);
            SetHeadlineWindow(_oneWeekPercent, display.Week, false);
            SetHeadlineWindow(_reservePercent, display.Reserve, true);
            _fiveHourLabel.Text = "5h" + CacheSuffix(display.FiveHour, now, disconnected);
            _oneWeekLabel.Text = "1w" + CacheSuffix(display.Week, now, disconnected);
            _reserveLabel.Text = "GPT reserve";
            _plan.Text = String.IsNullOrEmpty(display.PlanType)
                ? String.Empty
                : QuotaFormatting.FormatPlan(display.PlanType);

            SetWindowRow(_primaryTitle, _primaryValue, display.FiveHour, "5h", now, disconnected);
            SetWindowRow(_secondaryTitle, _secondaryValue, display.Week, "1w", now, disconnected);
            SetWindowRow(_reserveTitle, _reserveValue, display.Reserve, "Reserve", now, disconnected);

            if (snapshot.AdditionalBuckets != null && snapshot.AdditionalBuckets.Exists(
                delegate(QuotaBucketInfo bucket) { return !bucket.IsReserve; }))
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

        private void SetQuotaLayout(bool weeklyOnly)
        {
            if (_weeklyOnlyLayout == weeklyOnly) return;
            SuspendLayout();
            int shift = weeklyOnly ? -31 : 31;
            foreach (Control control in Controls)
            {
                if (control != _primaryTitle && control != _primaryValue && control.Top >= 120)
                    control.Top += shift;
            }
            _weeklyOnlyLayout = weeklyOnly;
            _fiveHourLabel.Visible = _fiveHourPercent.Visible = !weeklyOnly;
            _primaryTitle.Visible = _primaryValue.Visible = !weeklyOnly;
            _oneWeekLabel.Left = weeklyOnly ? 18 : 130;
            _oneWeekPercent.Left = weeklyOnly ? 17 : 129;
            _oneWeekPercent.Width = weeklyOnly ? 162 : 106;
            _reserveLabel.Left = weeklyOnly ? 188 : 242;
            _reservePercent.Left = weeklyOnly ? 187 : 241;
            _reservePercent.Width = weeklyOnly ? 162 : 110;
            ResizeTaskArea(_taskCount);
            ResumeLayout();
        }

        public void UpdateTokenUsage(TokenUsageSnapshot usage)
        {
            if (usage == null) return;
            _tokenScope.Text = "最近更新会话 · " + usage.ObservedAtUtc.ToLocalTime().ToString("MM-dd HH:mm:ss");
            _tokenTotal.Text = "累计 " + TokenFormatting.Compact(usage.Total.Total) +
                " · 最近请求 " + TokenFormatting.Compact(usage.Last == null ? null : usage.Last.Total);
            _tokenInput.Text = "输入 " + TokenFormatting.Compact(usage.Total.Input) +
                " · 其中缓存 " + TokenFormatting.Compact(usage.Total.CachedInput);
            _tokenOutput.Text = "输出 " + TokenFormatting.Compact(usage.Total.Output) +
                " · 其中推理 " + TokenFormatting.Compact(usage.Total.ReasoningOutput);
            string exact = usage.BuildSummary();
            foreach (Control label in new Control[] { _tokenScope, _tokenTotal, _tokenInput, _tokenOutput })
                _tokenTooltip.SetToolTip(label, exact);
        }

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
            _taskCount = count;
            ResizeTaskArea(count);
            _tasksCount.Text = count <= 1
                ? count.ToString() + " 个"
                : count.ToString() + " 个并行";

            if (count == 0)
            {
                Label empty = MakeLabel(
                    "当前没有正在执行的任务",
                    0, 0, 310, _tasksPanel.Height - 8, 9f, FontStyle.Regular,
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
            int panelHeight = taskCount <= 0 ? 112 : 8 + (taskCount * 128);
            int targetHeight = _tasksPanel.Top + panelHeight + 18;

            MinimumSize = Size.Empty;
            MaximumSize = Size.Empty;
            _tasksPanel.Height = panelHeight;
            ClientSize = new Size(366, targetHeight);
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
            Location = new Point(area.Right - Width - 12, area.Bottom - Height - 12);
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
                args.Graphics.DrawLine(separator, 18, 110, Width - 18, 110);
                if (_weeklyOnlyLayout) args.Graphics.DrawLine(separator, 178, 48, 178, 101);
                else
                {
                    args.Graphics.DrawLine(separator, 121, 48, 121, 101);
                    args.Graphics.DrawLine(separator, 233, 48, 233, 101);
                }
                int shift = _weeklyOnlyLayout ? -31 : 0;
                args.Graphics.DrawLine(separator, 18, 244 + shift, Width - 18, 244 + shift);
                args.Graphics.DrawLine(separator, 18, 280 + shift, Width - 18, 280 + shift);
                args.Graphics.DrawLine(separator, 18, 415 + shift, Width - 18, 415 + shift);
            }
        }

        private Control CreateTaskRow(CodexTaskInfo task, DateTime now)
        {
            Panel row = new Panel();
            row.Size = new Size(314, 120);
            row.Margin = new Padding(0, 0, 0, 8);
            row.BackColor = Color.FromArgb(39, 44, 51);

            Label name = MakeLabel(
                String.IsNullOrEmpty(task.Name) ? "Codex 任务" : task.Name,
                10, 5, 294, 21, 9.5f, FontStyle.Bold, Color.White);
            name.AutoEllipsis = true;

            Label detail = MakeLabel(
                String.IsNullOrEmpty(task.Detail) ? "正在执行" : task.Detail,
                10, 26, 294, 34, 8.5f, FontStyle.Regular,
                Color.FromArgb(180, 188, 199));
            detail.AutoEllipsis = true;

            Panel progressTrack = new Panel();
            progressTrack.Location = new Point(10, 65);
            progressTrack.Size = new Size(294, 5);
            progressTrack.BackColor = Color.FromArgb(67, 74, 86);

            Panel progressFill = new Panel();
            progressFill.Location = Point.Empty;
            progressFill.Size = new Size(
                Math.Max(2, (int)Math.Round(294 * Math.Max(0, Math.Min(100, task.EstimatedProgressPercent)) / 100d)),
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
                10, 73, 294, 18, 8f, FontStyle.Regular,
                Color.FromArgb(145, 158, 174));

            TokenUsageSnapshot usage = task.TokenUsage;
            Label tokens = MakeLabel(usage == null ? "Token：等待用量记录" :
                "会话 " + TokenFormatting.Compact(usage.Total.Total) + " · 最近请求 " +
                TokenFormatting.Compact(usage.Last == null ? null : usage.Last.Total) + " Token",
                10, 96, 294, 18, 8f, FontStyle.Regular, Color.FromArgb(174, 195, 216));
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

            value.Text = "剩余 " + window.PercentText;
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
                delegate(QuotaBucketInfo bucket) { return !bucket.IsReserve; });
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
