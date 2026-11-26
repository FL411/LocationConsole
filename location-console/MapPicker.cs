using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Cache;
using System.Windows.Forms;
using GMap.NET;
using GMap.NET.MapProviders;
using GMap.NET.Projections;
using GMap.NET.WindowsForms;
using GMap.NET.WindowsForms.Markers;

namespace LocationConsole
{
    internal sealed class MapPicker : Form
    {
        private const double MapLatitude = 85.05112878;
        private readonly GMapControl map = new GMapControl();
        private readonly GMapOverlay pins = new GMapOverlay("selection") { IsHitTestVisible = false };
        private readonly Label selection = SettingsUi.Label("尚未选点", SettingsUi.Ink, SettingsUi.NumberFont(13, FontStyle.Bold));
        private readonly Button fill = SettingsUi.Button("仅填入", ButtonTone.Tinted);
        private readonly Button apply = SettingsUi.Button("应用此位置", ButtonTone.Primary);
        private readonly bool canApply;
        private readonly ToolTip tips = new ToolTip();
        private GMapMarker marker;
        internal Fix Point { get; private set; }

        internal sealed class Choice
        {
            internal readonly Fix Point;
            internal readonly bool Apply;

            internal Choice(Fix point, bool apply) { Point = point; Apply = apply; }
        }

        internal static Choice Choose(IWin32Window owner, Fix start, bool canApply)
        {
            using (var picker = new MapPicker(start, OpenStreetMapTiles.Instance, canApply))
                return picker.Result(picker.ShowDialog(owner));
        }

        internal Choice Result(DialogResult result)
        {
            if (Point == null) return null;
            if (result == DialogResult.OK) return new Choice(Point, false);
            return result == DialogResult.Yes && canApply ? new Choice(Point, true) : null;
        }

        internal MapPicker(Fix start, GMapProvider provider, bool canApply)
        {
            this.canApply = canApply;
            SuspendLayout();
            Text = "地图选点";
            Font = SettingsUi.TextFont();
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(744, 448);
            MinimumSize = SizeFromClientSize(new Size(610, 380));
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            BackColor = SettingsUi.Canvas;
            ForeColor = SettingsUi.Ink;

            var layout = SettingsUi.Grid(1, 4);
            layout.Padding = new Padding(20, 10, 20, 14);
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
            Controls.Add(layout);

            var plus = ZoomButton("放大", ToolIcon.Plus, 1);
            var minus = ZoomButton("缩小", ToolIcon.Minus, -1);
            var center = SettingsUi.Button("选地图中心", ButtonTone.Tinted, ToolIcon.Locate);
            center.Click += (s, e) => SelectPoint(map.Position);
            var retry = SettingsUi.Button("重载底图", ButtonTone.Neutral, ToolIcon.Refresh, true);
            retry.Margin = new Padding(0);
            retry.Click += (s, e) => map.ReloadMap();
            var tools = SettingsUi.Commands(plus, minus, center, retry);
            tools.Dock = DockStyle.None;
            tools.Anchor = AnchorStyles.Right;
            tools.AutoSize = true;
            tools.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            var header = SettingsUi.Grid(2, 1);
            header.Margin = new Padding(0, 0, 0, 6);
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            header.Controls.Add(SettingsUi.Label("地图选点", SettingsUi.Ink, SettingsUi.TextFont(17, FontStyle.Bold)), 0, 0);
            header.Controls.Add(tools, 1, 0);
            layout.Controls.Add(header, 0, 0);

            // Use the HTTP cache for freshness, not GMap's independent, unbounded disk cache.
            GMaps.Instance.Mode = AccessMode.ServerOnly;
            GMaps.Instance.UseMemoryCache = false;
            map.Dock = DockStyle.Fill;
            map.Margin = new Padding(0);
            map.AccessibleName = "OpenStreetMap 地图";
            map.AccessibleDescription = "左键选点，拖动平移，滚轮缩放。也可使用方向键和选地图中心按钮。";
            map.MinZoom = 3;
            map.MaxZoom = 19;
            map.ShowCenter = true;
            map.CanDragMap = true;
            map.DragButton = MouseButtons.Left;
            map.EmptyTileText = "底图未载入";
            map.EmptyTileColor = SettingsUi.Well;
            map.MapProvider = provider;
            map.Overlays.Add(pins);
            bool onMap = start != null && Math.Abs(start.Lat) <= MapLatitude;
            map.Position = onMap ? new PointLatLng(start.Lat, start.Lon) : new PointLatLng(30.6577, 104.0743);
            map.Zoom = onMap ? 15 : 11;
            map.OnMapClick += (point, e) => { if (e.Button == MouseButtons.Left) SelectPoint(point); };
            map.PreviewKeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right || e.KeyCode == Keys.Up || e.KeyCode == Keys.Down)
                    e.IsInputKey = true;
            };
            map.KeyDown += PanWithKeyboard;
            var frame = SettingsUi.Card(new Padding(4));
            frame.Controls.Add(map);
            frame.TrackFocus(map);
            layout.Controls.Add(frame, 0, 1);

            var credit = new LinkLabel { Text = "© OpenStreetMap contributors", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight,
                Margin = new Padding(0), Font = SettingsUi.NumberFont(9), LinkBehavior = LinkBehavior.AlwaysUnderline,
                LinkColor = SettingsUi.HighContrast ? SystemColors.HotTrack : SettingsUi.Muted };
            credit.LinkClicked += (s, e) =>
            {
                try
                {
                    using (var browser = Process.Start(new ProcessStartInfo("https://www.openstreetmap.org/copyright") { UseShellExecute = true })) { }
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "无法打开地图署名页面：" + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            };
            layout.Controls.Add(credit, 0, 2);

            var footer = SettingsUi.Grid(4, 1);
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var position = SettingsUi.Grid(1, 2);
            position.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));
            position.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            position.Margin = new Padding(2, 5, 12, 5);
            position.Controls.Add(SettingsUi.Label("选中坐标  ·  WGS 84", SettingsUi.Muted, SettingsUi.TextFont(9)), 0, 0);
            position.Controls.Add(selection, 0, 1);
            footer.Controls.Add(position, 0, 0);
            var cancel = SettingsUi.Button("取消");
            cancel.Anchor = AnchorStyles.None;
            cancel.DialogResult = DialogResult.Cancel;
            footer.Controls.Add(cancel, 1, 0);
            fill.Enabled = apply.Enabled = false;
            fill.DialogResult = DialogResult.OK;
            fill.Anchor = AnchorStyles.None;
            footer.Controls.Add(fill, 2, 0);
            apply.DialogResult = DialogResult.Yes;
            apply.Anchor = AnchorStyles.None;
            apply.MinimumSize = new Size(106, 44);
            apply.Margin = new Padding(0);
            footer.Controls.Add(apply, 3, 0);
            layout.Controls.Add(footer, 0, 3);
            AcceptButton = fill;
            CancelButton = cancel;
            tips.SetToolTip(map, map.AccessibleDescription);
            tips.SetToolTip(retry, "重载底图");
            ResumeLayout(true);
        }

        private Button ZoomButton(string name, ToolIcon icon, int step)
        {
            var button = SettingsUi.Button(name, ButtonTone.Neutral, icon, true);
            tips.SetToolTip(button, name);
            button.Click += (s, e) => map.Zoom = Math.Max(map.MinZoom, Math.Min(map.MaxZoom, map.Zoom + step));
            return button;
        }

        private void PanWithKeyboard(object sender, KeyEventArgs e)
        {
            int dx = e.KeyCode == Keys.Left ? -64 : e.KeyCode == Keys.Right ? 64 : 0;
            int dy = e.KeyCode == Keys.Up ? -64 : e.KeyCode == Keys.Down ? 64 : 0;
            if (dx == 0 && dy == 0) return;
            map.Position = map.FromLocalToLatLng(map.Width / 2 + dx, map.Height / 2 + dy);
            e.Handled = true;
        }

        private void SelectPoint(PointLatLng point)
        {
            Point = new Fix(point.Lat, point.Lng);
            Mark(point);
            selection.Text = Point.ToString();
            fill.Enabled = true;
            apply.Enabled = canApply;
        }

        private void Mark(PointLatLng point)
        {
            if (marker == null)
            {
                marker = new GMarkerGoogle(point, GMarkerGoogleType.blue);
                pins.Markers.Add(marker);
            }
            else marker.Position = point;
            map.Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tips.Dispose();
            base.Dispose(disposing);
        }
    }

    internal sealed class OpenStreetMapTiles : GMapProvider
    {
        internal static readonly OpenStreetMapTiles Instance = new OpenStreetMapTiles();
        private readonly GMapProvider[] layers;

        private OpenStreetMapTiles()
        {
            layers = new GMapProvider[] { this };
            MaxZoom = 19;
        }

        public override Guid Id { get { return new Guid("efa80be0-ce24-4f40-aba8-9acabcf5ac14"); } }
        public override string Name { get { return "OpenStreetMap standard"; } }
        public override GMapProvider[] Overlays { get { return layers; } }
        public override PureProjection Projection { get { return MercatorProjection.Instance; } }

        internal static HttpWebRequest TileRequest(GPoint point, int zoom)
        {
            string uri = string.Format(CultureInfo.InvariantCulture,
                "https://tile.openstreetmap.org/{0}/{1}/{2}.png", zoom, point.X, point.Y);
            var request = (HttpWebRequest)WebRequest.Create(uri);
            request.UserAgent = "LocationConsole/0.1 (Windows map picker)";
            request.AllowAutoRedirect = false;
            request.CachePolicy = new HttpRequestCachePolicy(HttpRequestCacheLevel.Default);
            request.Timeout = 8000;
            request.ReadWriteTimeout = 5000;
            return request;
        }

        public override PureImage GetTileImage(GPoint pos, int zoom)
        {
            using (var response = (HttpWebResponse)TileRequest(pos, zoom).GetResponse())
            using (var stream = response.GetResponseStream())
            using (var data = new MemoryStream())
            {
                const int limit = 1024 * 1024;
                if (response.StatusCode != HttpStatusCode.OK || !string.Equals(response.ContentType, "image/png", StringComparison.OrdinalIgnoreCase) ||
                    response.ContentLength > limit) throw new InvalidDataException("地图服务没有返回有效瓦片。");
                var buffer = new byte[8192];
                for (int n; (n = stream.Read(buffer, 0, buffer.Length)) != 0; )
                {
                    if (data.Length + n > limit) throw new InvalidDataException("地图瓦片过大。");
                    data.Write(buffer, 0, n);
                }
                PureImage tile = GMapImageProxy.Instance.FromArray(data.ToArray());
                if (tile == null) throw new InvalidDataException("无法解码地图瓦片。");
                return tile;
            }
        }
    }
}
