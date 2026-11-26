using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Reflection;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: TargetFramework(".NETFramework,Version=v4.8")]
[assembly: AssemblyProduct("虚拟定位控制台")]
[assembly: AssemblyFileVersion("1.0.0.0")]
[assembly: AssemblyInformationalVersion("1.0.0")]

namespace LocationConsole
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var form = new ConsoleForm()) Application.Run(form);
        }
    }

    internal sealed class ConsoleForm : Form
    {
        private readonly TextBox coordinates = SettingsUi.Input("目标坐标：纬度，经度"),
            altitude = SettingsUi.Input("海拔，米"), accuracy = SettingsUi.Input("水平精度，米");
        private readonly Label boot = SettingsUi.Label("正在读取启动状态…", SettingsUi.Muted, SettingsUi.TextFont(9)),
            sarabStatus = SettingsUi.Label("正在检查…", SettingsUi.Muted, SettingsUi.TextFont(12, FontStyle.Bold)),
            sarabPoint = SettingsUi.Label("—", SettingsUi.Ink, SettingsUi.NumberFont(12, FontStyle.Bold)),
            sarabDetail = SettingsUi.Label("", SettingsUi.Muted, SettingsUi.TextFont(9)),
            outputPoint = SettingsUi.Label("尚未读取", SettingsUi.Ink, SettingsUi.NumberFont(15, FontStyle.Bold)),
            outputDetail = SettingsUi.Label("", SettingsUi.Muted, SettingsUi.TextFont(9)),
            notice = SettingsUi.Label("", SettingsUi.Muted, SettingsUi.TextFont(9.5f));
        private readonly SettingsPanel bootBadge = new SettingsPanel(SettingsUi.Surface, SettingsUi.Rule);
        private readonly Button apply = SettingsUi.Button("应用位置", ButtonTone.Primary), stop = SettingsUi.Button("停用"),
            map = SettingsUi.Button("地图选点", ButtonTone.Tinted, ToolIcon.Pin),
            refresh = SettingsUi.Button("检查状态", ButtonTone.Neutral, ToolIcon.Refresh, true),
            read = SettingsUi.Button("读取 Windows 位置", ButtonTone.Tinted, ToolIcon.Locate),
            privacy = SettingsUi.Button("位置权限", ButtonTone.Neutral, ToolIcon.Settings, true);
        private readonly ToolTip tips = new ToolTip();
        private readonly Func<bool?> readTestSigning;
        private readonly Func<BackendState> readSarabStatus;
        private readonly Func<string> readSarabWriteIssue;
        private readonly Func<IWin32Window, Fix, bool, MapPicker.Choice> pickPoint;
        private readonly Func<Fix, double, double, BackendState> applySarabPosition;
        private BackendState sarabState;
        private bool busy, sarabTouched;

        internal ConsoleForm()
            : this(LocalSystem.TestSigning, Sarab.Status, Sarab.WriteIssue, MapPicker.Choose) { }

        internal ConsoleForm(Func<bool?> readTestSigning, Func<BackendState> readSarabStatus,
            Func<string> readSarabWriteIssue, Func<IWin32Window, Fix, bool, MapPicker.Choice> pickPoint,
            Func<Fix, double, double, BackendState> applySarabPosition = null)
        {
            this.readTestSigning = readTestSigning;
            this.readSarabStatus = readSarabStatus;
            this.readSarabWriteIssue = readSarabWriteIssue;
            this.pickPoint = pickPoint;
            this.applySarabPosition = applySarabPosition ?? Sarab.Apply;
            // Let WinForms scale the completed control tree from its 96-DPI layout.
            SuspendLayout();
            Text = "虚拟定位控制台";
            Font = SettingsUi.TextFont();
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(744, 450);
            MinimumSize = SizeFromClientSize(new Size(710, 424));
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = SettingsUi.Canvas;
            ForeColor = SettingsUi.Ink;

            var root = SettingsUi.Grid(2, 3);
            root.Padding = new Padding(24, 12, 24, 12);
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 56));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 44));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            Controls.Add(root);

            var headline = SettingsUi.Label("虚拟定位", SettingsUi.Ink, SettingsUi.TextFont(21, FontStyle.Bold));
            root.Controls.Add(headline, 0, 0);
            bootBadge.Dock = DockStyle.None;
            bootBadge.Anchor = AnchorStyles.Right;
            bootBadge.Size = new Size(141, 30);
            bootBadge.Padding = new Padding(6, 0, 6, 0);
            boot.TextAlign = ContentAlignment.MiddleCenter;
            bootBadge.Controls.Add(boot);
            root.Controls.Add(bootBadge, 1, 0);

            var target = SettingsUi.Section("目标位置", CoordinatePane());
            target.Margin = new Padding(0, 0, 16, 0);
            root.Controls.Add(target, 0, 1);
            var status = SettingsUi.Grid(1, 3);
            status.RowStyles.Add(new RowStyle(SizeType.Absolute, 144));
            status.RowStyles.Add(new RowStyle(SizeType.Absolute, 10));
            status.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            status.Controls.Add(SettingsUi.Section("Sarab 虚拟 GNSS", SarabPane()), 0, 0);
            status.Controls.Add(SettingsUi.Section("Windows 位置读回", ReadbackPane()), 0, 2);
            root.Controls.Add(status, 1, 1);
            notice.Name = "operationNotice";
            notice.Margin = new Padding(2, 8, 2, 0);
            root.Controls.Add(notice, 0, 2);
            root.SetColumnSpan(notice, 2);

            altitude.Text = "0";
            accuracy.Text = "5";
            coordinates.MaxLength = 120;
            tips.SetToolTip(coordinates, "例如：31.2304, 121.4737。支持英文或中文逗号。");
            tips.SetToolTip(map, "联网打开底图并选择目标坐标。");
            tips.SetToolTip(stop, "停止 Sarab 虚拟定位。");
            tips.SetToolTip(read, "独立读取 Windows 的当前位置。");
            tips.SetToolTip(refresh, "检查 Sarab 状态");
            tips.SetToolTip(privacy, "Windows 位置权限");
            privacy.AccessibleName = "Windows 位置权限";
            refresh.AccessibleName = "检查 Sarab 状态";

            apply.Click += async (s, e) => await ApplyTarget();
            stop.Click += async (s, e) => await Run("正在停用…", StopPosition);
            read.Click += async (s, e) => await Run("正在读取 Windows 位置…", ReadPosition);
            refresh.Click += async (s, e) => await CheckStatus(explainWriteBlock: true);
            map.Click += async (s, e) => await ChooseMapPoint();
            privacy.Click += (s, e) => OpenSettings("ms-settings:privacy-location");
            Shown += async (s, e) =>
            {
                await CheckStatus();
                coordinates.Select();
            };
            ResumeLayout(true);
            UpdateUi();
        }

        internal static Fix ParseCoordinates(string value)
        {
            string[] parts = Regex.Split(value.Trim(), @"\s*[,，]\s*|\s+");
            if (parts.Length != 2) throw new ArgumentException("请输入两个十进制坐标，顺序为纬度、经度。");
            return new Fix(Fix.Parse(parts[0], -90, 90, "纬度"), Fix.Parse(parts[1], -180, 180, "经度"));
        }

        private Control CoordinatePane()
        {
            var card = SettingsUi.Card(new Padding(16, 13, 16, 13));
            var panel = SettingsUi.Grid(2, 7);
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            foreach (int height in new[] { 28, 44, 26, 30, 44 }) panel.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            panel.Controls.Add(SettingsUi.Label("纬度，经度", SettingsUi.Ink), 0, 0);
            var crs = SettingsUi.Label("WGS 84", SettingsUi.Muted, SettingsUi.NumberFont(9));
            crs.TextAlign = ContentAlignment.MiddleRight;
            panel.Controls.Add(crs, 1, 0);

            var pointInputs = SettingsUi.Grid(2, 1);
            pointInputs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            pointInputs.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            pointInputs.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var pointField = SettingsUi.Field(coordinates);
            pointField.Margin = new Padding(0, 0, 8, 0);
            pointInputs.Controls.Add(pointField, 0, 0);
            map.Margin = new Padding(0);
            pointInputs.Controls.Add(map, 1, 0);
            panel.Controls.Add(pointInputs, 0, 1);
            panel.SetColumnSpan(pointInputs, 2);

            var line = new Panel { Dock = DockStyle.Bottom, Height = 1, BackColor = SettingsUi.Rule, Margin = new Padding(0), TabStop = false };
            panel.Controls.Add(line, 0, 2);
            panel.SetColumnSpan(line, 2);
            panel.Controls.Add(SettingsUi.Label("海拔（米）", SettingsUi.Ink), 0, 3);
            panel.Controls.Add(SettingsUi.Label("水平精度（米）", SettingsUi.Ink), 1, 3);
            var altField = SettingsUi.Field(altitude);
            altField.Margin = new Padding(0, 0, 8, 0);
            panel.Controls.Add(altField, 0, 4);
            panel.Controls.Add(SettingsUi.Field(accuracy), 1, 4);

            apply.MinimumSize = new Size(106, 44);
            var actions = SettingsUi.Commands(apply, stop);
            panel.Controls.Add(actions, 0, 6);
            panel.SetColumnSpan(actions, 2);
            card.Controls.Add(panel);
            return card;
        }

        private Control SarabPane()
        {
            var card = SettingsUi.Card(new Padding(14, 6, 12, 8));
            var pane = SettingsUi.Grid(2, 3);
            pane.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            pane.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            pane.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            pane.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            pane.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            sarabStatus.Name = "sarabStatus";
            pane.Controls.Add(sarabStatus, 0, 0);
            refresh.Margin = new Padding(0);
            pane.Controls.Add(refresh, 1, 0);
            pane.Controls.Add(sarabPoint, 0, 1);
            pane.SetColumnSpan(sarabPoint, 2);
            pane.Controls.Add(sarabDetail, 0, 2);
            pane.SetColumnSpan(sarabDetail, 2);
            card.Controls.Add(pane);
            return card;
        }

        private Control ReadbackPane()
        {
            var card = SettingsUi.Card(new Padding(14, 8, 12, 8));
            var pane = SettingsUi.Grid(1, 3);
            pane.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            pane.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            pane.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            pane.Controls.Add(outputPoint, 0, 0);
            outputDetail.TextAlign = ContentAlignment.TopLeft;
            pane.Controls.Add(outputDetail, 0, 1);
            pane.Controls.Add(SettingsUi.Commands(read, privacy), 0, 2);
            card.Controls.Add(pane);
            return card;
        }

        internal Task CheckStatus(bool explainWriteBlock = false)
        {
            return Run("正在检查定位状态…", RefreshState, explainWriteBlock);
        }

        private async Task RefreshState()
        {
            sarabState = null;
            bool? signing = readTestSigning();
            boot.Text = "测试签名：" + (signing == true ? "已开启" : signing == false ? "已关闭" : "未知");
            boot.ForeColor = signing == true ? SettingsUi.WarningInk : SettingsUi.Muted;
            bootBadge.Fill = signing == true ? SettingsUi.Warning : SettingsUi.Surface;
            bootBadge.Invalidate(true);
            sarabState = await Task.Run(readSarabStatus);
            if (sarabState.Enabled == false) sarabTouched = false;
            SetNotice("");
        }

        private async Task ChooseMapPoint()
        {
            if (busy) return;
            Fix start = sarabState == null ? null : sarabState.Point;
            if (!string.IsNullOrWhiteSpace(coordinates.Text))
            {
                try { start = ParseCoordinates(coordinates.Text); }
                catch (ArgumentException) { /* An unfinished manual entry is not a map center. */ }
            }
            MapPicker.Choice choice;
            bool canApply = apply.Enabled;
            try
            {
                choice = pickPoint(this, start, canApply);
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
                SetNotice("地图无法打开。可重试或手动输入坐标。", true);
                return;
            }
            if (choice == null) return;
            coordinates.Text = string.Format(CultureInfo.InvariantCulture, "{0:F6}, {1:F6}", choice.Point.Lat, choice.Point.Lon);
            string issue = sarabState == null ? "请先检查 Sarab 状态。" :
                !sarabState.Enabled.HasValue ? sarabState.Issue ?? "请先检查 Sarab 状态。" : readSarabWriteIssue();
            if (choice.Apply && canApply && issue == null)
                await ApplyTarget(choice.Point);
            else
                SetNotice(issue == null ? "坐标已填入，尚未应用。" : "坐标已填入。" + issue);
        }

        private Task ApplyTarget(Fix fix = null)
        {
            return Run("正在应用位置…", () => ApplyPosition(fix));
        }

        private async Task ApplyPosition(Fix fix)
        {
            if (fix == null)
            {
                try { fix = ParseCoordinates(coordinates.Text); }
                catch (ArgumentException) { coordinates.SelectAll(); coordinates.Focus(); throw; }
            }
            double alt = Fix.Parse(altitude.Text, -12000, 100000, "海拔");
            double acc = Fix.Parse(accuracy.Text, 0.1, 100000, "水平精度");
            ResetReadback();
            sarabTouched = true;
            sarabState = null;
            sarabState = await Task.Run(() => applySarabPosition(fix, alt, acc));
            SetNotice("虚拟位置已设置。可读取 Windows 位置核对。");
        }

        private async Task StopPosition()
        {
            ResetReadback();
            sarabState = null;
            sarabState = await Task.Run(() => Sarab.Stop());
            sarabTouched = false;
            SetNotice("虚拟定位已停用。");
        }

        private void ResetReadback()
        {
            outputPoint.Text = "尚未读取";
            outputDetail.Text = "";
        }

        private async Task ReadPosition()
        {
            ResetReadback();
            var started = DateTimeOffset.UtcNow;
            var state = sarabState;
            var result = await WindowsPosition.Read();
            outputPoint.Text = result.Point.ToString();
            outputDetail.Text = string.Format(CultureInfo.InvariantCulture, "{0}  ·  精度 {1:F1} m  ·  {2:HH:mm:ss}",
                result.Source, result.Accuracy, result.Timestamp.ToLocalTime());
            if (result.Timestamp < started.AddSeconds(-3))
                SetNotice("返回的位置数据较旧，请重新读取。", true);
            else if (state != null && state.Enabled == true && state.Point != null)
                SetNotice(string.Format(CultureInfo.InvariantCulture, "距已设置的虚拟位置 {0:N1} 米。", state.Point.DistanceTo(result.Point)));
            else SetNotice("");
        }

        private void ShowSarabState(BackendState state)
        {
            bool? enabled = state == null ? null : state.Enabled;
            sarabStatus.Text = state == null ? "状态未确认" : enabled == true ? "已开启" : enabled == false ? "已停用" : "不可用";
            sarabStatus.ForeColor = enabled == true && !SettingsUi.HighContrast ? Color.FromArgb(18, 110, 68) :
                state != null && !enabled.HasValue ? SettingsUi.ErrorInk : SettingsUi.Ink;
            sarabPoint.Text = state != null && state.Point != null ? state.Point.ToString() : "—";
            sarabDetail.Text = state == null ? "" : state.Issue ?? "";
        }

        private void UpdateUi(bool explainWriteBlock = false)
        {
            coordinates.Enabled = altitude.Enabled = accuracy.Enabled = !busy;
            map.Enabled = privacy.Enabled = read.Enabled = refresh.Enabled = !busy;
            bool stateKnown = sarabState != null && sarabState.Enabled.HasValue;
            bool canAttemptWrite = !busy && (sarabTouched || stateKnown);
            string writeIssue = canAttemptWrite ? readSarabWriteIssue() : null;
            bool writable = canAttemptWrite && writeIssue == null;
            apply.Enabled = writable && stateKnown;
            stop.Enabled = writable && (sarabTouched || (sarabState != null && sarabState.Enabled == true));
            if (!busy) ShowSarabState(sarabState);
            // The startup check stays quiet. Explain a write block only on request, when the device responds.
            if (explainWriteBlock && stateKnown && writeIssue != null)
                SetNotice(writeIssue);
        }

        private async Task Run(string activity, Func<Task> action, bool explainWriteBlock = false)
        {
            if (busy) return;
            busy = true;
            SetNotice(activity);
            UpdateUi();
            try { await action(); }
            catch (Exception ex) { SetNotice(ex.Message, true); }
            finally { busy = false; UpdateUi(explainWriteBlock); }
        }

        private void SetNotice(string text, bool error = false)
        {
            notice.ForeColor = error ? SettingsUi.ErrorInk : SettingsUi.Muted;
            notice.Text = text;
            tips.SetToolTip(notice, text);
        }

        private void OpenSettings(string uri)
        {
            try { using (Process process = Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })) { } }
            catch (Exception ex) { SetNotice("打开设置失败：" + ex.Message, true); }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing && (busy || (sarabTouched &&
                MessageBox.Show(this, "尚未确认本次应用的位置已停用。退出窗口不会停止系统定位覆盖。仍要退出？",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)))
                e.Cancel = true;
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tips.Dispose();
            base.Dispose(disposing);
        }

    }
}
