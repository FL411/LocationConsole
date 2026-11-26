using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net.Cache;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using GMap.NET;
using GMap.NET.MapProviders;
using GMap.NET.Projections;
using GMap.NET.WindowsForms;

namespace LocationConsole
{
    internal static class ContractChecks
    {
        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                bool layout96 = args.Contains("--layout-96");
                bool noWindows = args.Contains("--no-windows");
                if (layout96) Force96Dpi();
                CheckCoordinates();
                CheckSarabDevice();
                CheckTileRequest();
                CheckDesktop(() =>
                {
                    CheckStatusNotices();
                    var fixture = new MapFixture();
                    CheckMapChoices(fixture);
                    CheckMapApply();
                    if (noWindows) return;
                    CheckSarabForm(args[0], layout96);
                    CheckMapPicker(args[0], layout96, fixture);
                    if (args.Contains("--read-map")) CheckLiveTile();
                    if (args.Contains("--read-location")) CheckLiveLocation();
                });
                Console.WriteLine(noWindows ? "PASS: coordinate, device, tile request, status notice, and map apply checks; no windows shown." :
                    "PASS: coordinates, Sarab readiness and notices, map selection, and desktop layout.");
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        private static T Reject<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T ex) { return ex; }
            throw new Exception("Expected rejection: " + typeof(T).Name);
        }

        private static void CheckCoordinates()
        {
            Fix fix = ConsoleForm.ParseCoordinates("  12.25， -34.5  ");
            Require(fix.Lat == 12.25 && fix.Lon == -34.5, "Latitude/longitude order or formatting is wrong");
            Require(fix.DistanceTo(ConsoleForm.ParseCoordinates("12.25 -34.5")) == 0, "Whitespace separator");
            Require(new Fix(0, 179.99999).DistanceTo(new Fix(0, -179.99999)) < 3, "Distance across the anti-meridian");
            foreach (string value in new[] { "", "1", "1,2,3", "90.0001,0", "0,-181", "NaN,1", "0,Infinity", "1e999,0" })
                Reject<ArgumentException>(() => ConsoleForm.ParseCoordinates(value));
        }

        private static void CheckSarabDevice()
        {
            Require(Sarab.IsPresentSarab(true, new[] { @"root\sarabgnss" }), "Present Sarab hardware ID was not recognized");
            Require(!Sarab.IsPresentSarab(false, new[] { @"ROOT\SarabGnss" }) && !Sarab.IsPresentSarab(true, null) &&
                !Sarab.IsPresentSarab(true, new[] { @"ROOT\SarabGnssOther" }), "Absent or unrelated devices must not count as Sarab");
            Require(Sarab.DevNodeIssue(0x00000008, 0) == null, "A started device without a problem was marked unavailable");
            Require(Sarab.DevNodeIssue(0, 0) != null, "A device that has not started was marked ready");
            Require(Sarab.DevNodeIssue(0x00000408, 52).Contains("52"), "A Windows device problem must take precedence over the started flag");
        }

        private static void CheckTileRequest()
        {
            var request = OpenStreetMapTiles.TileRequest(new GPoint(1, 2), 3);
            Require(request.RequestUri.AbsoluteUri == "https://tile.openstreetmap.org/3/1/2.png" &&
                !request.AllowAutoRedirect && request.UserAgent.StartsWith("LocationConsole/", StringComparison.Ordinal) &&
                request.CachePolicy.Level == RequestCacheLevel.Default, "Tile requests must use the fixed HTTPS source, native identification and HTTP caching");
        }

        private static void CheckDesktop(Action checks)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var loop = new ApplicationContext())
            using (var start = new System.Windows.Forms.Timer { Interval = 1 })
            {
                // Keep async continuations on the UI thread while WaitUntil pumps messages.
                Exception failure = null;
                start.Tick += (s, e) =>
                {
                    start.Stop();
                    try { checks(); }
                    catch (Exception ex) { failure = ex; }
                    finally { loop.ExitThread(); }
                };
                start.Start();
                Application.Run(loop);
                if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
            }
        }

        private static void CheckLiveLocation()
        {
            Task<WindowsPosition> read = WindowsPosition.Read();
            WaitUntil(() => read.IsCompleted, "Windows location read did not complete", 22);
            WindowsPosition result = read.GetAwaiter().GetResult();
            Require(result.Point != null && !string.IsNullOrEmpty(result.Source) && result.Accuracy >= 0, "Incomplete Windows position");
            var device = Sarab.Status();
            string comparison = device.Enabled == true && device.Point != null ?
                "; delta=" + Fix.Format(Math.Round(device.Point.DistanceTo(result.Point), 1)) + " m" : "";
            Console.WriteLine("PASS: Windows location read; source=" + result.Source + comparison + "; coordinates not printed.");
        }

        private static void CheckLiveTile()
        {
            // One neutral, low-zoom tile; automated pan and zoom below use a local fixture.
            using (var tile = OpenStreetMapTiles.Instance.GetTileImage(new GPoint(1, 1), 2))
                Require(tile != null, "OpenStreetMap tile did not decode");
            Console.WriteLine("PASS: one live OpenStreetMap tile over HTTPS (no configured coordinates transmitted).");
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
        private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr value);

        private static void Force96Dpi()
        {
            Require(SetThreadDpiAwarenessContext(new IntPtr(-1)) != IntPtr.Zero, "Cannot set DPI context for 96 DPI layout tests");
        }

        private static void CheckStatusNotices()
        {
            const string blocked = "请以管理员身份重新打开控制台。";
            string writeIssue = blocked;
            var device = new BackendState(true, new Fix(12.25, -34.5));
            using (var form = new ConsoleForm(() => false, () => device, () => writeIssue, (owner, start, canApply) => null))
            {
                var labels = Children(form).OfType<Label>().ToArray();
                var notice = labels.Single(label => label.Name == "operationNotice");
                var apply = Children(form).OfType<Button>().Single(button => button.Text == "应用位置");
                Action<bool> check = requested =>
                {
                    Task task = form.CheckStatus(requested);
                    WaitUntil(() => task.IsCompleted, "Status check did not complete", 8);
                    task.GetAwaiter().GetResult();
                };
                check(false);
                Require(!form.Visible && notice.Text.Length == 0 && !apply.Enabled &&
                    labels.Any(label => label.Name == "sarabStatus" && label.Text == "已开启") &&
                    labels.All(label => !label.Text.Contains("驱动正常") && !label.Text.Contains("管理员")),
                    "Read-only startup must show the location state without routine diagnostics");
                check(true);
                Require(notice.Text == blocked && !apply.Enabled, "An explicit status check must explain the write restriction");
                writeIssue = null;
                check(true);
                Require(notice.Text.Length == 0 && apply.Enabled, "A ready, writable state does not need a notice");
                writeIssue = blocked;
                string issue = Sarab.DevNodeIssue(0x00000408, 52);
                device = new BackendState(null, null, issue);
                check(true);
                Require(notice.Text.Length == 0 && !apply.Enabled && labels.Any(label => label.Text == issue),
                    "A device issue must replace routine status text and take precedence over write guidance");
            }
        }

        private static void CheckMapChoices(MapFixture fixture)
        {
            var target = new Fix(1.25, -12.5);
            foreach (bool canApply in new[] { true, false })
            using (var picker = new MapPicker(target, fixture, canApply))
            {
                var buttons = Children(picker).OfType<Button>().ToArray();
                var fill = buttons.Single(b => b.Text == "仅填入");
                var apply = buttons.Single(b => b.Text == "应用此位置");
                Require(!fill.Enabled && !apply.Enabled && picker.Result(apply.DialogResult) == null,
                    "A point must be selected before either command is available");
                var center = buttons.Single(b => b.Text == "选地图中心");
                typeof(Button).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(center, new object[] { EventArgs.Empty });
                var filled = picker.Result(fill.DialogResult);
                var applied = picker.Result(apply.DialogResult);
                Require(fill.Enabled && apply.Enabled == canApply && filled != null && !filled.Apply &&
                    filled.Point.DistanceTo(target) == 0 && (canApply ? applied != null && applied.Apply &&
                    applied.Point == filled.Point : applied == null) && picker.AcceptButton == fill &&
                    picker.Result(DialogResult.Cancel) == null && !picker.Visible,
                    "Map commands must preserve permission, coordinates, and cancel and default behavior");
            }
        }

        private static void CheckMapApply()
        {
            var target = new Fix(1.23456789, -12.3456789);
            Fix applied = null;
            string writeIssue = null;
            bool allowedInPicker = false;
            int writes = 0;
            double appliedAltitude = 0, appliedAccuracy = 0;
            MapPicker.Choice choice = null;
            using (var form = new ConsoleForm(() => false, () => new BackendState(false, null), () => writeIssue,
                (owner, start, canApply) => { allowedInPicker = canApply; return choice; }, (fix, alt, acc) =>
                {
                    writes++;
                    applied = fix;
                    appliedAltitude = alt;
                    appliedAccuracy = acc;
                    return new BackendState(true, fix);
                }))
            {
                Task status = form.CheckStatus();
                WaitUntil(() => status.IsCompleted, "Status check did not complete", 8);
                status.GetAwaiter().GetResult();
                var map = Children(form).OfType<Button>().Single(button => button.Text == "地图选点");
                var notice = (Label)form.Controls.Find("operationNotice", true).Single();
                var inputs = Children(form).OfType<TextBox>().ToArray();
                var coordinates = inputs.Single(input => input.AccessibleName.StartsWith("目标坐标", StringComparison.Ordinal));
                var altitude = inputs.Single(input => input.AccessibleName.StartsWith("海拔", StringComparison.Ordinal));
                var accuracy = inputs.Single(input => input.AccessibleName.StartsWith("水平精度", StringComparison.Ordinal));
                var click = typeof(Button).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic);
                Action choose = () => click.Invoke(map, new object[] { EventArgs.Empty });
                coordinates.Text = "12.25, -34.5";
                altitude.Text = "120";
                accuracy.Text = "9.5";
                choose();
                Require(writes == 0 && coordinates.Text == "12.25, -34.5", "Cancel must not edit or write coordinates");

                choice = new MapPicker.Choice(target, false);
                choose();
                Require(allowedInPicker && writes == 0 && coordinates.Text == "1.234568, -12.345679" &&
                    notice.Text.Contains("尚未应用"), "Fill-only must copy the coordinates without writing the driver");

                choice = new MapPicker.Choice(target, true);
                writeIssue = "请以管理员身份重新打开控制台。";
                status = form.CheckStatus();
                WaitUntil(() => status.IsCompleted, "Read-only status check did not complete", 8);
                status.GetAwaiter().GetResult();
                choose();
                Require(!allowedInPicker && writes == 0 && notice.Text.Contains(writeIssue),
                    "Map confirmation must not bypass the write restriction");

                writeIssue = null;
                status = form.CheckStatus();
                WaitUntil(() => status.IsCompleted, "Writable status check did not complete", 8);
                status.GetAwaiter().GetResult();
                accuracy.Text = "0";
                choose();
                Require(writes == 0 && notice.Text.Contains("水平精度"), "Map apply must validate the current parameters");
                accuracy.Text = "9.5";
                choose();
                WaitUntil(() => notice.Text.Contains("虚拟位置已设置"), "Confirming a map point did not apply the selected coordinates", 8);
                Require(allowedInPicker && writes == 1 && applied != null && applied.DistanceTo(target) == 0 &&
                    appliedAltitude == 120 && appliedAccuracy == 9.5 && !form.Visible,
                    "Map apply must send the selected coordinates and current parameters exactly once");
            }
        }

        private static void CheckSarabForm(string output, bool require96Dpi)
        {
            bool? testSigning = false;
            string writeIssue = null;
            var device = new BackendState(false, null);
            Fix openedAt = null, picked = new Fix(1.23456789, -12.3456789);
            bool mapError = false;
            using (var form = new ConsoleForm(() => testSigning, () => device, () => writeIssue, (owner, start, canApply) =>
            {
                openedAt = start;
                if (mapError) throw new IOException("fixture");
                return picked == null ? null : new MapPicker.Choice(picked, false);
            }) { ShowInTaskbar = false, Opacity = 0 })
            {
                form.Show();
                if (require96Dpi) Require96Dpi(form, "Sarab form");
                var buttons = Children(form).OfType<Button>().ToArray();
                var apply = buttons.Single(b => b.Text == "应用位置");
                var stop = buttons.Single(b => b.Text == "停用");
                var refresh = buttons.Single(b => b.Text == "检查状态");
                var map = buttons.Single(b => b.Text == "地图选点");
                var labels = Children(form).OfType<Label>().ToArray();
                var notice = (Label)form.Controls.Find("operationNotice", true).Single();
                var inputs = Children(form).OfType<TextBox>().ToArray();
                var coordinates = inputs.Single(input => input.AccessibleName.StartsWith("目标坐标", StringComparison.Ordinal));
                WaitUntil(() => refresh.Enabled, "Sarab test form did not initialize", 8);
                Require(labels.Any(label => label.Text == "测试签名：已关闭") && apply.Enabled && !stop.Enabled,
                    "A ready Sarab device must allow Apply with Test Signing off");
                Require(inputs.Length == 3 && inputs.All(input => input.Visible) && !Children(form).OfType<TabControl>().Any(),
                    "The Sarab form must have only location inputs and no backend selector");
                CheckLayout(form);
                form.Size = form.MinimumSize;
                coordinates.Text = "12.25，-34.5";
                map.PerformClick();
                Require(openedAt != null && openedAt.DistanceTo(new Fix(12.25, -34.5)) == 0 &&
                    coordinates.Text == "1.234568, -12.345679" && inputs.Any(input => input.Text == "0") &&
                    inputs.Any(input => input.Text == "5") && !stop.Enabled && notice.Text.Contains("尚未应用"),
                    "Map confirmation must only fill latitude and longitude, not apply or alter altitude/accuracy");
                CheckLayout(form);
                Capture(form, Path.Combine(output, "sarab-window-" + form.CurrentAutoScaleDimensions.Width + "dpi.png"));
                picked = null;
                map.PerformClick();
                Require(coordinates.Text == "1.234568, -12.345679", "Cancel must keep the previous input");
                mapError = true;
                map.PerformClick();
                Require(coordinates.Text == "1.234568, -12.345679" && notice.Text.Contains("手动输入") && apply.Enabled,
                    "Map failure must not disable manual application");

                testSigning = null;
                device = new BackendState(true, new Fix(12.25, -34.5));
                refresh.PerformClick();
                WaitUntil(() => refresh.Enabled && labels.Any(label => label.Text == "测试签名：未知"),
                    "Unknown Test Signing refresh did not finish", 8);
                Require(apply.Enabled && stop.Enabled, "Unknown Test Signing must not block a started Sarab device");

                writeIssue = "请以管理员身份重新打开控制台。";
                refresh.PerformClick();
                WaitUntil(() => refresh.Enabled, "Read-only refresh did not finish", 8);
                Require(!apply.Enabled && !stop.Enabled && notice.Text == writeIssue,
                    "Sarab writes must still require permission, with help available on demand");
                CheckLayout(form);

                testSigning = true;
                writeIssue = null;
                foreach (string issue in new[] { "未找到 Sarab 设备。请确认已安装。", Sarab.DevNodeIssue(0x00000400, 52) })
                {
                    device = new BackendState(null, null, issue);
                    refresh.PerformClick();
                    WaitUntil(() => refresh.Enabled, "Unavailable-device refresh did not finish", 8);
                    Require(!apply.Enabled && !stop.Enabled && labels.Any(label => label.Text.Contains(issue)),
                        "An unavailable Sarab device must stay blocked and show its diagnostic even with Test Signing on");
                    CheckLayout(form);
                }
                Console.WriteLine("PASS: Sarab form at " + form.CurrentAutoScaleDimensions.Width + " DPI; map fill, cancel and failure (fixtures, no driver writes).");
                form.Close();
            }
        }

        private sealed class MapFixture : GMapProvider
        {
            private readonly byte[] bytes;
            internal int Loads;
            internal MapFixture()
            {
                using (var bitmap = new Bitmap(256, 256))
                using (var g = Graphics.FromImage(bitmap))
                using (var stream = new MemoryStream())
                {
                    g.Clear(Color.FromArgb(224, 235, 214));
                    g.DrawLine(Pens.LightSteelBlue, 0, 80, 256, 205);
                    g.DrawLine(Pens.White, 0, 160, 256, 160);
                    g.DrawLine(Pens.White, 140, 0, 140, 256);
                    bitmap.Save(stream, ImageFormat.Png);
                    bytes = stream.ToArray();
                }
            }

            public override Guid Id { get { return new Guid("e496d1cc-fce1-4136-8507-e65cde4ec716"); } }
            public override string Name { get { return "Smoke-test tiles"; } }
            public override GMapProvider[] Overlays { get { return new GMapProvider[] { this }; } }
            public override PureProjection Projection { get { return MercatorProjection.Instance; } }
            public override PureImage GetTileImage(GPoint pos, int zoom)
            {
                var tile = GMapImageProxy.Instance.FromArray(bytes);
                Interlocked.Increment(ref Loads);
                return tile;
            }
        }

        private static void Require96Dpi(Form form, string name)
        {
            SizeF scale = form.CurrentAutoScaleDimensions;
            Require(form.DeviceDpi == 96 && scale.Width == 96 && scale.Height == 96,
                name + " must run at actual 96 DPI under --layout-96 (DeviceDpi=" + form.DeviceDpi +
                ", CurrentAutoScaleDimensions=" + scale + ").");
        }

        private static void ClickMap(GMapControl map, int x, int y)
        {
            // GMap.NET 2.1.7 raises OnMapClick from OnMouseClick only when OnMouseDown
            // has populated Core.MouseDown. WinForms raises MouseDown, Click/MouseClick,
            // then MouseUp. Native messages do not synthesize Click reliably while the
            // test form is transparent, so invoke those protected handlers in that order.
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var down = typeof(GMapControl).GetMethod("OnMouseDown", flags);
            var click = typeof(GMapControl).GetMethod("OnMouseClick", flags);
            var up = typeof(GMapControl).GetMethod("OnMouseUp", flags);
            Require(down != null && click != null && up != null, "GMap.NET 2.1.7 mouse handlers were not found");
            down.Invoke(map, new object[] { new MouseEventArgs(MouseButtons.Left, 1, x, y, 0) });
            click.Invoke(map, new object[] { new MouseEventArgs(MouseButtons.Left, 1, x, y, 0) });
            up.Invoke(map, new object[] { new MouseEventArgs(MouseButtons.Left, 1, x, y, 0) });
            Application.DoEvents();
        }

        private static void CheckMapPicker(string output, bool require96Dpi, MapFixture fixture)
        {
            int initialLoads = Volatile.Read(ref fixture.Loads);
            var start = new Fix(48.8584, 2.2945);
            using (var picker = new MapPicker(start, fixture, true) { Opacity = 0 })
            {
                picker.Show();
                if (require96Dpi) Require96Dpi(picker, "Map picker");
                var map = Children(picker).OfType<GMapControl>().Single();
                var buttons = Children(picker).OfType<Button>().ToArray();
                var fill = buttons.Single(b => b.Text == "仅填入");
                var apply = buttons.Single(b => b.Text == "应用此位置");
                WaitUntil(() => Volatile.Read(ref fixture.Loads) > initialLoads, "The native map did not render fixture tiles", 8);
                Require(map.Position.Lat == start.Lat && map.Position.Lng == start.Lon && !fill.Enabled && !apply.Enabled && picker.Point == null,
                    "Picker must start at the supplied camera coordinates without committing them");
                double zoom = map.Zoom;
                buttons.Single(b => b.AccessibleName == "放大").PerformClick();
                Require(map.Zoom == zoom + 1, "Zoom in must increment the level");
                buttons.Single(b => b.AccessibleName == "缩小").PerformClick();
                Require(map.Zoom == zoom, "Zoom out must restore the level");
                buttons.Single(b => b.Text == "选地图中心").PerformClick();
                Require(fill.Enabled && apply.Enabled && picker.Point.DistanceTo(start) < 1, "Center selection must match map center");

                int x = map.Width / 2 + 65, y = map.Height / 2 - 37;
                PointLatLng expected = map.FromLocalToLatLng(x, y);
                ClickMap(map, x, y);
                Require(picker.Point.DistanceTo(new Fix(expected.Lat, expected.Lng)) == 0 && picker.Point.DistanceTo(start) > 20,
                    "Map click must select the clicked WGS84 point rather than the map center");
                var filled = picker.Result(fill.DialogResult);
                var applied = picker.Result(apply.DialogResult);
                Require(filled != null && !filled.Apply && filled.Point == picker.Point && applied != null && applied.Apply &&
                    applied.Point == picker.Point && picker.AcceptButton == fill && picker.Result(DialogResult.Cancel) == null,
                    "Picker actions must distinguish fill, apply and cancel; Enter defaults to fill");
                CheckLayout(picker);
                picker.Size = picker.MinimumSize;
                CheckLayout(picker);
                Capture(picker, Path.Combine(output, "map-picker-" + picker.CurrentAutoScaleDimensions.Width + "dpi.png"));
                picker.Close();
            }
        }

        private static void CheckLayout(Form form)
        {
            form.PerformLayout();
            Application.DoEvents();

            foreach (Control control in Children(form).Where(c => c.Visible &&
                (c is Button || c is TextBox || (c is Label && c.Text.Length != 0))))
            {
                string name = control.AccessibleName ?? (control.Name.Length > 0 ? control.Name : control.GetType().Name + " #" + control.TabIndex);
                var bounds = control.Parent.RectangleToScreen(control.Bounds);
                for (Control parent = control.Parent; parent != null; parent = parent.Parent)
                {
                    var clip = parent.RectangleToScreen(parent.ClientRectangle);
                    Require(clip.Contains(bounds), string.Format("{0} {1} is clipped by {2} {3} at window size {4} (minimum {5}).",
                        name, bounds, parent.GetType().Name, clip, form.Size, form.MinimumSize));
                }

                var input = control as TextBox;
                var preferred = input != null ? new Size(1, input.PreferredHeight) :
                    control.GetPreferredSize(control is Label ? new Size(control.Width, 0) : Size.Empty);
                Require(control.Height >= preferred.Height && control.Width >= preferred.Width,
                    name + " does not fit its layout cell (" + control.Size + " vs " + preferred + ")");
            }
        }

        private static void WaitUntil(Func<bool> condition, string message, int seconds)
        {
            var watch = Stopwatch.StartNew();
            do
            {
                Application.DoEvents();
                if (condition()) return;
                Thread.Sleep(20);
            } while (watch.Elapsed < TimeSpan.FromSeconds(seconds));
            throw new TimeoutException(message);
        }

        private static IEnumerable<Control> Children(Control parent)
        {
            foreach (Control control in parent.Controls)
            {
                yield return control;
                foreach (Control nested in Children(control)) yield return nested;
            }
        }

        private static void Capture(Form form, string path)
        {
            form.PerformLayout();
            Application.DoEvents();
            using (var image = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                image.Save(path);
            }
        }
    }
}
