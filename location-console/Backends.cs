using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32;
using Windows.Devices.Geolocation;
using Windows.Foundation;

namespace LocationConsole
{
    internal sealed class Fix
    {
        internal readonly double Lat, Lon;

        internal Fix(double lat, double lon)
        {
            Lat = Range(lat, -90, 90, "纬度");
            Lon = Range(lon, -180, 180, "经度");
        }

        private static double Range(double value, double min, double max, string label)
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value < min || value > max)
                throw new ArgumentException(label + "超出允许范围（" + Format(min) + " 至 " + Format(max) + "）。");
            return value;
        }

        internal static double Parse(string text, double min, double max, string label)
        {
            double value;
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                throw new ArgumentException(label + "需填写十进制数字。");
            return Range(value, min, max, label);
        }

        internal static string Format(double value) { return value.ToString("R", CultureInfo.InvariantCulture); }

        internal double DistanceTo(Fix other)
        {
            const double radians = Math.PI / 180;
            double dLat = Math.Sin((other.Lat - Lat) * radians / 2);
            double dLon = Math.Sin((other.Lon - Lon) * radians / 2);
            double h = dLat * dLat + dLon * dLon * Math.Cos(Lat * radians) * Math.Cos(other.Lat * radians);
            return 12742000 * Math.Asin(Math.Sqrt(Math.Max(0, Math.Min(1, h))));
        }

        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture, "{0:F6}°, {1:F6}°", Lat, Lon);
        }
    }

    internal sealed class BackendState
    {
        internal readonly bool? Enabled;
        internal readonly Fix Point;
        internal readonly string Issue;

        internal BackendState(bool? enabled, Fix point, string issue = null)
        {
            Enabled = enabled;
            Point = point;
            Issue = issue;
        }
    }

    internal static class Sarab
    {
        private const string ExeHash = "417F9644AFE6E3CAD0CC3DFA85350D35FEEFEF0DB5BF0AD47620AF6DD71BCD83";
        private static readonly string Exe = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\sarab\app\sarab.exe"));
        private const string Parameters = @"SYSTEM\CurrentControlSet\Services\SarabGnss\Parameters";
        private const uint DnStarted = 0x00000008, DnHasProblem = 0x00000400;

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint CM_Locate_DevNodeW(out uint node, string instanceId, uint flags);

        [DllImport("cfgmgr32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint CM_Get_DevNode_Status(out uint status, out uint problem, uint node, uint flags);

        internal static bool IsPresentSarab(object present, string[] ids)
        {
            return object.Equals(present, true) && ids != null &&
                Array.Exists(ids, id => string.Equals(id, @"ROOT\SarabGnss", StringComparison.OrdinalIgnoreCase));
        }

        internal static string DevNodeIssue(uint status, uint problem)
        {
            if ((status & DnHasProblem) != 0) return "Sarab 设备异常（代码 " + problem + "）。请查看设备管理器。";
            return (status & DnStarted) == 0 ? "Sarab 未启动。请查看设备管理器。" : null;
        }

        private static string DeviceIssue()
        {
            string issue = "未找到 Sarab 设备。请确认已安装。";
            using (var search = new ManagementObjectSearcher("SELECT HardwareID, Present, PNPDeviceID FROM Win32_PnPEntity WHERE PNPClass='Sensor'"))
            using (var devices = search.Get())
            {
                foreach (ManagementObject device in devices)
                using (device)
                {
                    if (!IsPresentSarab(device["Present"], device["HardwareID"] as string[])) continue;
                    string instanceId = device["PNPDeviceID"] as string;
                    uint node, status, problem;
                    if (string.IsNullOrEmpty(instanceId) || CM_Locate_DevNodeW(out node, instanceId, 0) != 0 ||
                        CM_Get_DevNode_Status(out status, out problem, node, 0) != 0)
                    {
                        issue = "无法读取 Sarab 设备状态。请重试。";
                        continue;
                    }
                    issue = DevNodeIssue(status, problem);
                    if (issue == null) break;
                }
            }
            return issue;
        }

        internal static BackendState Status()
        {
            string issue = DeviceIssue();
            if (issue != null) return new BackendState(null, null, issue);
            using (RegistryKey config = Registry.LocalMachine.OpenSubKey(Parameters))
            {
                object enabled = config == null ? null : config.GetValue("Enabled");
                if (!object.Equals(enabled, 0) && !object.Equals(enabled, 1))
                    return new BackendState(null, null, "无法确认虚拟定位是否开启。请重试。");
                bool active = (int)enabled == 1;
                Fix point = null;
                if (active)
                {
                    double lat, lon;
                    if (!double.TryParse(config.GetValue("Latitude") as string, NumberStyles.Float, CultureInfo.InvariantCulture, out lat) ||
                        !double.TryParse(config.GetValue("Longitude") as string, NumberStyles.Float, CultureInfo.InvariantCulture, out lon))
                        return new BackendState(true, null, "未能读取虚拟坐标。请重新应用位置。");
                    point = new Fix(lat, lon);
                }
                // A readable driver state does not imply permission to apply or stop a fix.
                return new BackendState(active, point);
            }
        }

        internal static string WriteIssue()
        {
#if INSTALLED_BUILD
            if (!File.Exists(Exe)) return "安装文件不完整，请重新安装虚拟定位控制台。";
            return LocalSystem.Admin() ? null : "请从开始菜单重新打开控制台，并允许 Windows 的管理员确认。";
#else
            if (!File.Exists(Exe)) return "找不到 Sarab 程序。请确认 sarab 文件夹与控制台文件夹并列。";
            return LocalSystem.Admin() ? null : "请重新打开控制台，并允许 Windows 的管理员确认。";
#endif
        }

        private static void Run(string arguments)
        {
            string issue = WriteIssue();
            if (issue != null) throw new InvalidOperationException(issue);
            var start = new ProcessStartInfo(Exe, arguments) {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = Environment.SystemDirectory
            };
            start.EnvironmentVariables.Remove("SARAB_NO_DRIVER");
            start.EnvironmentVariables.Remove("SARAB_MOCK_DRIVER");
            // v1.0.6 invokes system utilities by name; do not inherit a user-controlled PATH.
            start.EnvironmentVariables["PATH"] = Environment.SystemDirectory;
#if INSTALLED_BUILD
            // Each MSI owns its configuration directory under Program Files.
            start.EnvironmentVariables["SARAB_DATA_DIR"] = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\SarabData"));
#else
            start.EnvironmentVariables.Remove("SARAB_DATA_DIR");
#endif
            using (var image = File.Open(Exe, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (SHA256 hash = SHA256.Create())
            {
                if (BitConverter.ToString(hash.ComputeHash(image)).Replace("-", "") != ExeHash)
                    throw new InvalidDataException("Sarab 文件和已核对的 v1.0.6 不一致，未运行。");
                using (Process process = Process.Start(start))
                {
                    var text = process.StandardOutput.ReadToEndAsync();
                    var error = process.StandardError.ReadToEndAsync();
                    if (!process.WaitForExit(15000))
                    {
                        process.Kill();
                        throw new System.TimeoutException("Sarab 未在 15 秒内完成，请刷新检查当前状态。");
                    }
                    if (process.ExitCode != 0)
                    {
                        string message = error.Result.Trim();
                        if (message.Length == 0) message = text.Result.Trim();
                        if (message.Length > 320) message = message.Substring(0, 320) + "…";
                        throw new InvalidOperationException("Sarab 返回错误 " + process.ExitCode + "。" + message);
                    }
                }
            }
        }

        internal static BackendState Apply(Fix fix, double alt, double accuracy)
        {
            BackendState before = Status();
            if (!before.Enabled.HasValue) throw new InvalidOperationException(before.Issue);
            // Sarab v1.0.6 set already enables the driver.
            Run("set --lat " + Fix.Format(fix.Lat) + " --lon " + Fix.Format(fix.Lon) + " --alt " + Fix.Format(alt)
                + " --acc " + Fix.Format(accuracy) + " --drift false");
            BackendState state = Status();
            if (state.Enabled != true || state.Point == null || state.Point.DistanceTo(fix) > 2)
                throw new InvalidDataException("Sarab 未读回所请求的坐标。请重新检查后端。");
            return state;
        }

        internal static BackendState Stop()
        {
            Run("disable");
            BackendState state = Status();
            if (state.Enabled != false) throw new InvalidDataException("Sarab 未确认定位已停用。");
            return state;
        }
    }

    internal static class LocalSystem
    {
        internal static bool? TestSigning()
        {
            string options = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control", "SystemStartOptions", null) as string;
            if (string.IsNullOrWhiteSpace(options)) return null;
            foreach (string word in options.TrimEnd('\0').Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                if (string.Equals(word, "TESTSIGNING", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        internal static bool Admin()
        {
            using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    internal sealed class WindowsPosition
    {
        internal readonly Fix Point;
        internal readonly string Source;
        internal readonly double Accuracy;
        internal readonly DateTimeOffset Timestamp;

        private WindowsPosition(Geocoordinate coordinate)
        {
            Point = new Fix(coordinate.Point.Position.Latitude, coordinate.Point.Position.Longitude);
            Source = coordinate.PositionSource.ToString();
            Accuracy = coordinate.Accuracy;
            Timestamp = coordinate.Timestamp;
        }

        internal static async Task<WindowsPosition> Read()
        {
            var access = await Await(Geolocator.RequestAccessAsync());
            if (access != GeolocationAccessStatus.Allowed)
                throw new UnauthorizedAccessException("Windows 未授权此应用读取位置。请检查位置隐私设置。");
            var locator = new Geolocator { DesiredAccuracy = PositionAccuracy.High };
            var position = await Await(locator.GetGeopositionAsync(TimeSpan.Zero, TimeSpan.FromSeconds(10)));
            return new WindowsPosition(position.Coordinate);
        }

        private static async Task<T> Await<T>(IAsyncOperation<T> operation)
        {
            var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            operation.Completed = (finished, status) =>
            {
                if (status == AsyncStatus.Canceled) { completion.SetCanceled(); return; }
                try { completion.SetResult(finished.GetResults()); }
                catch (Exception ex) { completion.TrySetException(ex); }
            };
            try { return await completion.Task; }
            finally { operation.Close(); }
        }
    }
}
