using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace LocationConsole.Setup
{
    // Only the newly allocated ROOT instance is ever bound or removed.
    internal sealed class DriverDevice : IDisposable
    {
        internal const string HardwareId = @"ROOT\SarabGnss";
        private static Guid sensorClass = new Guid("5175d334-c371-4806-b3ba-71fd53c9258d");
        private static PropertyKey infPath = new PropertyKey { Set = new Guid("a8b865dd-2e3d-4094-ad97-e593a70c75d6"), Id = 5 };
        private readonly IntPtr set;
        private DevInfo device = DevInfo.New();

        internal DriverDevice()
        {
            set = SetupDiCreateDeviceInfoList(IntPtr.Zero, IntPtr.Zero);
            if (set == new IntPtr(-1)) throw Error("SetupDiCreateDeviceInfoList");
        }

        internal bool Open(string instance)
        {
            if (SetupDiOpenDeviceInfoW(set, instance, IntPtr.Zero, 0, ref device)) return true;
            int error = Marshal.GetLastWin32Error();
            if (error == unchecked((int)0xe000020b)) return false; // ERROR_NO_SUCH_DEVINST
            throw new Win32Exception(error, "SetupDiOpenDeviceInfoW failed.");
        }

        internal void Register(string instance)
        {
            Check(SetupDiCreateDeviceInfoW(set, instance, ref sensorClass, null, IntPtr.Zero, 0, ref device), "SetupDiCreateDeviceInfoW");
            byte[] id = Encoding.Unicode.GetBytes(HardwareId + "\0\0");
            Check(SetupDiSetDeviceRegistryPropertyW(set, ref device, 1, id, id.Length), "Set hardware ID");
            Check(SetupDiCallClassInstaller(0x19, set, ref device), "Register virtual GNSS device"); // DIF_REGISTERDEVICE
        }

        internal bool Bind(string publishedInfPath)
        {
            var parameters = new InstallParams { Size = Marshal.SizeOf(typeof(InstallParams)) };
            Check(SetupDiGetDeviceInstallParamsW(set, ref device, ref parameters), "Get device install parameters");
            parameters.Flags |= 0x00010000 | 0x00800000; // DI_ENUMSINGLEINF | DI_QUIETINSTALL
            parameters.DriverPath = publishedInfPath;
            Check(SetupDiSetDeviceInstallParamsW(set, ref device, ref parameters), "Set single-INF install parameters");
            Check(SetupDiBuildDriverInfoList(set, ref device, 2), "Build compatible driver list");
            var driver = new DriverInfo { Size = Marshal.SizeOf(typeof(DriverInfo)) };
            Check(SetupDiEnumDriverInfoW(set, ref device, 2, 0, ref driver), "Find compatible virtual GNSS driver");
            bool reboot;
            Check(DiInstallDevice(IntPtr.Zero, set, ref device, ref driver, 0, out reboot), "Install virtual GNSS driver");
            if (reboot)
            {
                if (!String.Equals(BoundInf, Path.GetFileName(publishedInfPath), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Windows scheduled a restart but did not bind the bundled driver.");
                return true;
            }
            for (int attempt = 0; attempt < 32; attempt++)
            {
                uint status, problem;
                if (CM_Get_DevNode_Status(out status, out problem, device.Instance, 0) == 0 &&
                    (status & 0x408) == 0x8 && problem == 0 &&
                    String.Equals(BoundInf, Path.GetFileName(publishedInfPath), StringComparison.OrdinalIgnoreCase)) return false;
                Thread.Sleep(250);
            }
            throw new InvalidOperationException("The virtual GNSS device did not start with the bundled driver.");
        }

        internal string BoundInf { get { return GetBoundInf(set, ref device); } }
        internal bool IsSarab { get { return HasHardwareId(set, ref device); } }

        internal bool Remove()
        {
            Check(SetupDiCallClassInstaller(0x12, set, ref device), "Remove virtual GNSS device"); // DIF_REMOVE
            var parameters = new InstallParams { Size = Marshal.SizeOf(typeof(InstallParams)) };
            Check(SetupDiGetDeviceInstallParamsW(set, ref device, ref parameters), "Read device-removal restart status");
            return (parameters.Flags & 0x00000180) != 0; // DI_NEEDREBOOT | DI_NEEDRESTART
        }

        internal static void AssertNoOtherSarab(string ownInstance, string ownedInf = null)
        {
            // Include non-present devices; check every enumerator if the caller will remove a package.
            IntPtr set = SetupDiGetClassDevsW(IntPtr.Zero, ownedInf == null ? "ROOT" : null, IntPtr.Zero, 4); // DIGCF_ALLCLASSES
            if (set == new IntPtr(-1)) throw Error("Enumerate devices");
            try
            {
                var item = DevInfo.New();
                for (uint i = 0; ; i++)
                {
                    if (!SetupDiEnumDeviceInfo(set, i, ref item))
                    {
                        int error = Marshal.GetLastWin32Error();
                        if (error == 259) break; // ERROR_NO_MORE_ITEMS
                        throw new Win32Exception(error, "Enumerating devices failed.");
                    }
                    if (!HasHardwareId(set, ref item) &&
                        (ownedInf == null || !String.Equals(GetBoundInf(set, ref item), ownedInf, StringComparison.OrdinalIgnoreCase))) continue;
                    var id = new StringBuilder(200);
                    Check(SetupDiGetDeviceInstanceIdW(set, ref item, id, id.Capacity, IntPtr.Zero), "Read device instance ID");
                    if (!String.Equals(id.ToString(), ownInstance, StringComparison.OrdinalIgnoreCase))
                        throw new DriverConflictException();
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }

        private static bool HasHardwareId(IntPtr set, ref DevInfo item)
        {
            int size;
            if (!SetupDiGetDeviceRegistryPropertyW(set, ref item, 1, IntPtr.Zero, null, 0, out size))
            {
                int error = Marshal.GetLastWin32Error();
                if (error == 13) return false; // ERROR_INVALID_DATA: this device has no hardware IDs.
                if (error != 122) throw new Win32Exception(error, "Read hardware ID size failed.");
            }
            if (size == 0) return false;
            byte[] data = new byte[size];
            Check(SetupDiGetDeviceRegistryPropertyW(set, ref item, 1, IntPtr.Zero, data, data.Length, out size), "Read hardware IDs");
            return Array.Exists(Encoding.Unicode.GetString(data, 0, size).Split('\0'), id =>
                String.Equals(id, HardwareId, StringComparison.OrdinalIgnoreCase));
        }

        private static string GetBoundInf(IntPtr set, ref DevInfo item)
        {
            var value = new byte[520];
            uint type;
            int size;
            if (!SetupDiGetDevicePropertyW(set, ref item, ref infPath, out type, value, value.Length, out size, 0))
            {
                int error = Marshal.GetLastWin32Error();
                if (error == 1168) return null; // ERROR_NOT_FOUND: device not yet bound.
                throw new Win32Exception(error, "Read bound driver INF failed.");
            }
            if (type != 0x12) throw new InvalidDataException("Unexpected driver INF path property type.");
            return Encoding.Unicode.GetString(value, 0, size).TrimEnd('\0');
        }

        public void Dispose() { SetupDiDestroyDeviceInfoList(set); }
        internal static Win32Exception Error(string operation) { return new Win32Exception(Marshal.GetLastWin32Error(), operation + " failed."); }
        internal static void Check(bool result, string operation) { if (!result) throw Error(operation); }

        [StructLayout(LayoutKind.Sequential)]
        private struct DevInfo
        {
            internal int Size;
            internal Guid Class;
            internal uint Instance;
            internal UIntPtr Reserved;
            internal static DevInfo New() { return new DevInfo { Size = Marshal.SizeOf(typeof(DevInfo)) }; }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PropertyKey { internal Guid Set; internal uint Id; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct InstallParams
        {
            internal int Size;
            internal uint Flags, FlagsEx;
            internal IntPtr Parent, Handler, HandlerContext, Queue;
            internal UIntPtr ClassInstallReserved;
            internal uint Reserved;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string DriverPath;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DriverInfo
        {
            internal int Size, Type;
            internal UIntPtr Reserved;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string Description;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string Manufacturer;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string Provider;
            internal System.Runtime.InteropServices.ComTypes.FILETIME Date;
            internal ulong Version;
        }

        [DllImport("setupapi.dll", ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr SetupDiCreateDeviceInfoList(IntPtr classGuid, IntPtr hwnd);
        [DllImport("setupapi.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("setupapi.dll", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr SetupDiGetClassDevsW(IntPtr classGuid, string enumerator, IntPtr hwnd, uint flags);
        [DllImport("setupapi.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref DevInfo item);
        [DllImport("setupapi.dll", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool SetupDiCreateDeviceInfoW(IntPtr set, string id, ref Guid guid, string description, IntPtr hwnd, uint flags, ref DevInfo item);
        [DllImport("setupapi.dll", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool SetupDiOpenDeviceInfoW(IntPtr set, string id, IntPtr hwnd, uint flags, ref DevInfo item);
        [DllImport("setupapi.dll", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref DevInfo item, StringBuilder id, int size, IntPtr required);
        [DllImport("setupapi.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool SetupDiCallClassInstaller(uint function, IntPtr set, ref DevInfo item);
        [DllImport("setupapi.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool SetupDiSetDeviceRegistryPropertyW(IntPtr set, ref DevInfo item, uint property, byte[] value, int size);
        [DllImport("setupapi.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr set, ref DevInfo item, uint property, IntPtr type, byte[] value, int size, out int required);
        [DllImport("setupapi.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool SetupDiGetDevicePropertyW(IntPtr set, ref DevInfo item, ref PropertyKey property, out uint type, byte[] value, int size, out int required, uint flags);
        [DllImport("setupapi.dll", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool SetupDiGetDeviceInstallParamsW(IntPtr set, ref DevInfo item, ref InstallParams parameters);
        [DllImport("setupapi.dll", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool SetupDiSetDeviceInstallParamsW(IntPtr set, ref DevInfo item, ref InstallParams parameters);
        [DllImport("setupapi.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool SetupDiBuildDriverInfoList(IntPtr set, ref DevInfo item, uint type);
        [DllImport("setupapi.dll", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool SetupDiEnumDriverInfoW(IntPtr set, ref DevInfo item, uint type, uint index, ref DriverInfo driver);
        [DllImport("newdev.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool DiInstallDevice(IntPtr hwnd, IntPtr set, ref DevInfo item, ref DriverInfo driver, uint flags, out bool reboot);
        [DllImport("cfgmgr32.dll", ExactSpelling = true)]
        private static extern uint CM_Get_DevNode_Status(out uint status, out uint problem, uint instance, uint flags);
    }
}
