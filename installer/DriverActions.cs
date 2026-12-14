using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Deployment.WindowsInstaller;
using Microsoft.Win32;

namespace LocationConsole.Setup
{
    public static class DriverActions
    {
        private const string ReceiptKey = @"SOFTWARE\LocationConsoleDriver";
        private const string ServiceKey = @"SYSTEM\CurrentControlSet\Services\SarabGnss";
        private const string ParameterKey = ServiceKey + @"\Parameters";
        private const string InstancePrefix = @"ROOT\LOCATIONCONSOLE_GNSS\";
        private const string CatalogName = "SarabGnss.cat";
        private const int ErrorInfInUseByDevices = unchecked((int)0xe000023d);
        private static readonly Regex PublishedName = new Regex(@"\Aoem[0-9]+\.inf\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex InstallFolderName = new Regex(@"\A[\p{L}\p{Nd}][\p{L}\p{Nd} ._-]{0,62}[\p{L}\p{Nd}_-]\z", RegexOptions.CultureInvariant);

        [CustomAction]
        public static ActionResult PrepareDriverTransaction(Session session)
        {
            return Run(session, () =>
            {
                string root = CheckedRoot(session.GetTargetPath("INSTALLFOLDER").TrimEnd('\\'));
                foreach (var child in new[] { "DriverDir", "SarabDataDir", "ConsoleDir", "SarabDir", "LicensesDir" })
                {
                    string name = child == "DriverDir" ? "driver" : child == "SarabDataDir" ? "SarabData" :
                        child == "ConsoleDir" ? "location-console" : child == "SarabDir" ? "sarab" : "Licenses";
                    if (!SameName(session.GetTargetPath(child).TrimEnd('\\'), Path.Combine(root, name)))
                        throw new InstallFolderException();
                }
                if (!SameName(session.GetTargetPath("SarabAppDir").TrimEnd('\\'), Path.Combine(root, "sarab", "app")))
                    throw new InstallFolderException();
                if (String.IsNullOrEmpty(session["Installed"]))
                {
                    if (Directory.Exists(root) || File.Exists(root)) throw new InstallFolderException();
                }
                else
                {
                    using (var receipt = Registry.LocalMachine.OpenSubKey(ReceiptKey))
                        if (receipt == null || !SameName((string)receipt.GetValue("InstallRoot"), root)) throw new InstallFolderException();
                }
                var data = new CustomActionData { { "Token", Guid.NewGuid().ToString("N") },
                    { "Catalog", session["LcDriverCatalog"] }, { "InstallRoot", root } };
                string serialized = data.ToString();
                foreach (string action in new[] { "InstallDriver", "UndoDriverInstall", "CommitDriverInstall",
                                                  "RemoveDriver", "UndoDriverRemoval", "CommitDriverRemoval" })
                    session[action] = serialized;
            });
        }

        [CustomAction]
        public static ActionResult InstallDriver(Session session)
        {
            return Run(session, () =>
            {
                DriverDevice.AssertNoOtherSarab(null);
                if (Exists(ReceiptKey) || Exists(ServiceKey)) throw new DriverConflictException();
                string root = CheckedRoot(session.CustomActionData["InstallRoot"]);
                string inf = SourceInf(root);
                string hash = Hash(Path.Combine(Path.GetDirectoryName(inf), CatalogName));
                if (hash != session.CustomActionData["Catalog"])
                    throw new InvalidDataException("The bundled driver catalog does not match the release build.");

                using (var receipt = Registry.LocalMachine.CreateSubKey(ReceiptKey))
                {
                    string instance = InstancePrefix + Guid.NewGuid().ToString("N").ToUpperInvariant();
                    receipt.SetValue("Instance", instance);
                    receipt.SetValue("Catalog", hash);
                    receipt.SetValue("InstallRoot", root);
                    receipt.SetValue("Installing", session.CustomActionData["Token"]);
                    string published = Stage(inf, false);
                    receipt.SetValue("Published", published);
                    VerifyPublished(published, hash);

                    // Disable output before starting the driver, including on first attach.
                    if (Exists(ServiceKey)) throw new DriverConflictException();
                    receipt.SetValue("OwnsParameters", 1, RegistryValueKind.DWord);
                    using (var parameters = Registry.LocalMachine.CreateSubKey(ParameterKey))
                        parameters.SetValue("Enabled", 0, RegistryValueKind.DWord);
                    using (var device = new DriverDevice())
                    {
                        device.Register(instance);
                        if (device.Bind(PublishedPath(published))) session.SetMode(InstallRunMode.RebootAtEnd, true);
                    }
                    using (var parameters = Registry.LocalMachine.OpenSubKey(ParameterKey))
                        if (parameters == null || !Equals(parameters.GetValue("Enabled"), 0))
                            throw new InvalidDataException("The driver did not preserve the disabled initial state.");
                    session.Log("LocationConsole: installed {0} using {1}.", instance, published);
                }
            });
        }

        [CustomAction]
        public static ActionResult CommitDriverInstall(Session session)
        {
            return Run(session, () =>
            {
                using (var receipt = RequireReceipt())
                {
                    if (!IsTransaction(session, receipt, "Installing")) throw new DriverConflictException();
                    receipt.DeleteValue("Installing");
                }
            });
        }

        [CustomAction]
        public static ActionResult UndoDriverInstall(Session session)
        {
            return Run(session, () =>
            {
                using (var receipt = Registry.LocalMachine.OpenSubKey(ReceiptKey, true))
                {
                    if (receipt == null || !IsTransaction(session, receipt, "Installing")) return;
                    DriverDevice.AssertNoOtherSarab(Instance(receipt));
                    RemoveOwnedDriver(session, receipt, true);
                    if (Equals(receipt.GetValue("OwnsParameters"), 1)) RemoveParameters();
                }
                Registry.LocalMachine.DeleteSubKey(ReceiptKey, false);
            });
        }

        [CustomAction]
        public static ActionResult RemoveDriver(Session session)
        {
            return Run(session, () =>
            {
                using (var receipt = RequireReceipt())
                {
                    if (receipt.GetValue("Installing") != null || receipt.GetValue("Removing") != null ||
                        !Equals(receipt.GetValue("OwnsParameters"), 1))
                        throw new InvalidDataException("The driver ownership record is incomplete.");
                    string instance = Instance(receipt);
                    DriverDevice.AssertNoOtherSarab(instance);
                    using (var parameters = Registry.LocalMachine.OpenSubKey(ParameterKey))
                    {
                        if (parameters != null && parameters.SubKeyCount != 0)
                            throw new DriverConflictException();
                        receipt.DeleteSubKey("RemoveBackup", false);
                        using (var backup = receipt.CreateSubKey("RemoveBackup"))
                            if (parameters != null) CopyValues(parameters, backup);
                    }
                    receipt.SetValue("Removing", session.CustomActionData["Token"]);
                    RemoveOwnedDriver(session, receipt, false);
                }
            });
        }

        [CustomAction]
        public static ActionResult UndoDriverRemoval(Session session)
        {
            return Run(session, () =>
            {
                using (var receipt = Registry.LocalMachine.OpenSubKey(ReceiptKey, true))
                {
                    if (receipt == null || !IsTransaction(session, receipt, "Removing")) return;
                    // MSI restores the application files before this action; the saved OEM name can change when restaged.
                    string instance = Instance(receipt);
                    DriverDevice.AssertNoOtherSarab(instance);
                    string inf = SourceInf(CheckedRoot(session.CustomActionData["InstallRoot"]));
                    string hash = (string)receipt.GetValue("Catalog");
                    if (Hash(Path.Combine(Path.GetDirectoryName(inf), CatalogName)) != hash)
                        throw new InvalidDataException("Cannot restore the original driver from these installation files.");
                    string published = (string)receipt.GetValue("Published");
                    using (var device = new DriverDevice())
                    {
                        bool present = device.Open(instance);
                        string bound = present ? device.BoundInf : null;
                        if (present && (!device.IsSarab || (bound != null && !SameName(bound, published))))
                            throw new DriverConflictException();
                        if (bound == null)
                        {
                            published = Stage(inf, true);
                            VerifyPublished(published, hash);
                            receipt.SetValue("Published", published);
                            using (var backup = receipt.OpenSubKey("RemoveBackup"))
                            using (var parameters = Registry.LocalMachine.CreateSubKey(ParameterKey))
                            {
                                parameters.SetValue("Enabled", 0, RegistryValueKind.DWord);
                                if (backup != null) CopyValues(backup, parameters);
                            }
                            if (!present) device.Register(instance);
                            if (device.Bind(PublishedPath(published)))
                            {
                                session.SetMode(InstallRunMode.RebootAtEnd, true);
                                session.Log("LocationConsole: restarting Windows is needed to finish restoring the virtual GNSS device.");
                            }
                        }
                    }
                    receipt.DeleteSubKey("RemoveBackup", false);
                    receipt.DeleteValue("Removing");
                }
            });
        }

        [CustomAction]
        public static ActionResult CommitDriverRemoval(Session session)
        {
            return Run(session, () =>
            {
                using (var receipt = RequireReceipt())
                {
                    if (!IsTransaction(session, receipt, "Removing")) throw new DriverConflictException();
                    DriverDevice.AssertNoOtherSarab(Instance(receipt));
                    RemoveParameters();
                    receipt.DeleteSubKey("RemoveBackup", false);
                }
                Registry.LocalMachine.DeleteSubKey(ReceiptKey);
            });
        }

        private static void RemoveOwnedDriver(Session session, RegistryKey receipt, bool rollingBackInstall)
        {
            string instance = Instance(receipt);
            string published = (string)receipt.GetValue("Published");
            string catalog = (string)receipt.GetValue("Catalog");
            bool staged = published != null && File.Exists(PublishedPath(published));
            if (staged) VerifyPublished(published, catalog);
            bool restart = false;
            using (var device = new DriverDevice())
            {
                if (device.Open(instance))
                {
                    string bound = device.BoundInf;
                    if (!device.IsSarab || (!rollingBackInstall && bound != null && (!staged || !SameName(bound, published))))
                        throw new DriverConflictException();
                    restart = device.Remove();
                }
            }
            // No force flag: Windows refuses to remove an INF still owned by another device.
            if (staged && !SetupUninstallOEMInfW(published, 0, IntPtr.Zero))
            {
                int error = Marshal.GetLastWin32Error();
                if (!restart || error != ErrorInfInUseByDevices)
                    throw new Win32Exception(error, "Remove driver package " + published + " failed.");

                // PnP can retain the removed device's binding until reboot. The package-wide
                // API is safe here only if no other device (including a non-present one) uses it.
                VerifyPublished(published, catalog);
                DriverDevice.AssertNoOtherSarab(instance, published);
                bool packageRestart;
                DriverDevice.Check(DiUninstallDriverW(IntPtr.Zero, PublishedPath(published), 0, out packageRestart),
                    "Finish removing driver package " + published);
                restart |= packageRestart;
            }
            if (restart) session.SetMode(InstallRunMode.RebootAtEnd, true);
        }

        private static void RemoveParameters()
        {
            using (var service = Registry.LocalMachine.OpenSubKey(ServiceKey, true))
            {
                if (service == null) return;
                service.DeleteSubKey("Parameters", false);
                // Do not remove any service values or unrelated subkeys Windows might have added.
                if (service.ValueCount != 0 || service.SubKeyCount != 0) return;
            }
            Registry.LocalMachine.DeleteSubKey(ServiceKey, false);
        }

        private static void CopyValues(RegistryKey source, RegistryKey target)
        {
            foreach (string name in source.GetValueNames())
                target.SetValue(name, source.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames), source.GetValueKind(name));
        }

        private static string Instance(RegistryKey receipt)
        {
            string instance = (string)receipt.GetValue("Instance");
            Guid suffix;
            if (instance == null || !instance.StartsWith(InstancePrefix, StringComparison.OrdinalIgnoreCase) ||
                !Guid.TryParseExact(instance.Substring(InstancePrefix.Length), "N", out suffix))
                throw new InvalidDataException("Unexpected device instance in the ownership record.");
            return instance;
        }

        private static RegistryKey RequireReceipt()
        {
            var receipt = Registry.LocalMachine.OpenSubKey(ReceiptKey, true);
            if (receipt == null) throw new InvalidDataException("The driver ownership record is missing.");
            return receipt;
        }

        private static bool Exists(string key)
        {
            using (var result = Registry.LocalMachine.OpenSubKey(key)) return result != null;
        }

        private static bool SameName(string first, string second) { return String.Equals(first, second, StringComparison.OrdinalIgnoreCase); }

        private static bool IsTransaction(Session session, RegistryKey receipt, string phase)
        {
            return Equals(receipt.GetValue(phase), session.CustomActionData["Token"]);
        }

        private static string CheckedRoot(string root)
        {
            // The app and the MSI driver actions both run elevated. Never use a user-writable tree.
            string parent = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles).TrimEnd('\\');
            if (String.IsNullOrEmpty(root) || !SameName(Path.GetFullPath(root), root) ||
                !SameName(Path.GetDirectoryName(root), parent) || !InstallFolderName.IsMatch(Path.GetFileName(root)))
                throw new InstallFolderException();
            if ((File.GetAttributes(parent) & System.IO.FileAttributes.ReparsePoint) != 0 ||
                (Directory.Exists(root) && (File.GetAttributes(root) & System.IO.FileAttributes.ReparsePoint) != 0))
                throw new InstallFolderException();
            return root;
        }

        private static string SourceInf(string root)
        {
            string inf = Path.Combine(root, "driver", "SarabGnss.inf");
            if (!File.Exists(inf))
                throw new InvalidDataException("The bundled virtual GNSS INF is missing.");
            return inf;
        }

        private static string Stage(string inf, bool allowRestore)
        {
            var published = new StringBuilder(1024);
            if (!SetupCopyOEMInfW(inf, Path.GetDirectoryName(inf), 1, 8, published, published.Capacity, IntPtr.Zero, IntPtr.Zero))
            {
                int error = Marshal.GetLastWin32Error();
                if (error != 80) throw new DriverStageException(error, Path.Combine(Path.GetDirectoryName(inf), CatalogName));
                if (!allowRestore) throw new DriverConflictException();
            }
            string result = Path.GetFileName(published.ToString());
            PublishedPath(result); // Validate before we persist any system-supplied name.
            return result;
        }

        private static string PublishedPath(string name)
        {
            if (name == null || !PublishedName.IsMatch(name)) throw new InvalidDataException("Unexpected published driver INF name.");
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", name);
        }

        private static void VerifyPublished(string name, string hash)
        {
            var storeInf = new StringBuilder(1024);
            DriverDevice.Check(SetupGetInfDriverStoreLocationW(PublishedPath(name), IntPtr.Zero, null, storeInf, storeInf.Capacity, IntPtr.Zero),
                "Locate the published driver package");
            if (!SameName(Path.GetFileName(storeInf.ToString()), "SarabGnss.inf") ||
                Hash(Path.Combine(Path.GetDirectoryName(storeInf.ToString()), CatalogName)) != hash)
                throw new DriverConflictException();
        }

        private static string Hash(string path)
        {
            using (var bytes = File.OpenRead(path))
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
        }

        private static ActionResult Run(Session session, Action action)
        {
            try { action(); return ActionResult.Success; }
            catch (Exception error)
            {
                session.Log("LocationConsole driver action error: {0}", error);
                using (var record = new Record(0))
                {
                    record.FormatString = error is InstallFolderException || error is DriverStageException
                        ? error.Message : error is DriverConflictException
                        ? "检测到已有的安装文件，或与现有 Sarab 设备、驱动或配置冲突。为保留现有内容，未继续。"
                        : "无法完成虚拟 GNSS 驱动操作。请确认这台电脑允许安装此驱动；如仍失败，请保留安装日志。";
                    session.Message(InstallMessage.Error, record);
                }
                return ActionResult.Failure;
            }
        }

        [DllImport("setupapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupCopyOEMInfW(string inf, string source, uint media, uint flags, StringBuilder result, int size, IntPtr required, IntPtr name);
        [DllImport("setupapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupGetInfDriverStoreLocationW(string inf, IntPtr platform, string locale, StringBuilder result, int size, IntPtr required);
        [DllImport("setupapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupUninstallOEMInfW(string name, uint flags, IntPtr reserved);
        [DllImport("newdev.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool DiUninstallDriverW(IntPtr hwnd, string inf, uint flags, out bool restart);
    }

    internal sealed class DriverStageException : Win32Exception
    {
        internal DriverStageException(int error, string catalog) : base(error, Describe(error, catalog)) { }

        private static string Describe(int error, string catalog)
        {
            string message = String.Format("Windows 无法将虚拟 GNSS 驱动加入驱动程序存储 (0x{0:X8})。", error);
            switch (unchecked((uint)error))
            {
                case 0x800B0109: // CERT_E_UNTRUSTEDROOT
                    return message + "系统不信任驱动签名的根证书。请向发布者获取 Windows 信任的正式签名驱动版。";
                case 0x800B0101: // CERT_E_EXPIRED
                    return message + "签名证书不在有效期内。请核对系统日期并向发布者获取更新版本。";
                case 0x80096010: // TRUST_E_BAD_DIGEST
                case 0x800B0100: // TRUST_E_NOSIGNATURE
                    return message + "驱动签名缺失或文件与签名不符。请重新获取完整的正式签名版。";
            }

            // SetupAPI may wrap the trust error. Only add evidence after Windows rejects
            // staging. A local certificate lookup never grants or denies installation.
            if (UntrustedSelfSignedCatalog(catalog))
                message += "检测到本机未信任的自签名驱动证书。请向发布者获取正式签名版。";
            return message + @"请查看 %windir%\INF\setupapi.dev.log 中 SarabGnss.inf 对应的错误。";
        }

        private static bool UntrustedSelfSignedCatalog(string catalog)
        {
            try
            {
                using (var signer = X509Certificate.CreateFromSignedFile(catalog))
                using (var certificate = new X509Certificate2(signer))
                using (var roots = new X509Store(StoreName.Root, StoreLocation.LocalMachine))
                {
                    if (signer.Subject != signer.Issuer) return false;
                    roots.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
                    return !roots.Certificates.Contains(certificate);
                }
            }
            catch (CryptographicException) { return false; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }

    internal sealed class DriverConflictException : InvalidOperationException
    {
        internal DriverConflictException() : base("An existing Sarab installation or changed device is not owned by this MSI.") { }
    }

    internal sealed class InstallFolderException : InvalidOperationException
    {
        internal InstallFolderException() : base("请选择 Program Files 下尚未使用的子文件夹，例如默认安装位置。") { }
    }
}
