// 罗技 HID++ 电量读取 + 状态机。
// 从 radar_cs/Core.cs 原样抽取，逻辑保持一致（含 Solaar 曲线、充电计时估算、Col02 接口优选、诊断日志）。
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace BatteryOverlay
{
    internal class BatteryInfo
    {
        public int? Percent;
        public int? Voltage;
        public bool Charging;
        public bool Full;
        public string Name;
        public string Source;
    }

    internal static class HidNat
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct SP_DEVICE_INTERFACE_DATA
        {
            public int cbSize;
            public Guid InterfaceClassGuid;
            public int Flags;
            public IntPtr Reserved;
        }
        [StructLayout(LayoutKind.Sequential)]
        public struct HIDD_ATTRIBUTES
        {
            public int Size;
            public ushort VendorID, ProductID, VersionNumber;
        }
        [StructLayout(LayoutKind.Sequential)]
        public struct HIDP_CAPS
        {
            public ushort Usage, UsagePage;
            public ushort InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes;
            public ushort NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices;
            public ushort NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices;
            public ushort NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
        }
        [StructLayout(LayoutKind.Sequential)]
        public struct OVERLAPPED
        {
            public IntPtr Internal, InternalHigh;
            public int Offset, OffsetHigh;
            public IntPtr hEvent;
        }

        [DllImport("hid.dll")] public static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll")] public static extern bool HidD_GetAttributes(IntPtr h, ref HIDD_ATTRIBUTES a);
        [DllImport("hid.dll")] public static extern bool HidD_SetNumInputBuffers(IntPtr h, int n);
        [DllImport("hid.dll")] public static extern bool HidD_GetPreparsedData(IntPtr h, ref IntPtr data);
        [DllImport("hid.dll")] public static extern bool HidD_FreePreparsedData(IntPtr data);
        [DllImport("hid.dll")] public static extern int HidP_GetCaps(IntPtr data, ref HIDP_CAPS caps);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr enumerator, IntPtr parent, int flags);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr info, ref Guid g, int idx, ref SP_DEVICE_INTERFACE_DATA data);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int needed, IntPtr info);
        [DllImport("setupapi.dll")] public static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool WriteFile(IntPtr h, byte[] buf, int n, out int written, ref OVERLAPPED ov);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool ReadFile(IntPtr h, byte[] buf, int n, out int read, ref OVERLAPPED ov);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr CreateEvent(IntPtr sa, bool manualReset, bool initialState, string name);
        [DllImport("kernel32.dll")] public static extern uint WaitForSingleObject(IntPtr h, uint milliseconds);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetOverlappedResult(IntPtr h, ref OVERLAPPED ov, out int transferred, bool wait);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CancelIoEx(IntPtr h, IntPtr ov);
    }

    internal static class Logi
    {
        const ushort LOGI_VID = 0x046D;
        const byte SW_ID = 0x0B;
        const byte REPORT_LONG = 0x11;
        const ushort F_NAME = 0x0005;
        const ushort F_BATTERY_STATUS = 0x1000;
        const ushort F_BATTERY_VOLTAGE = 0x1001;
        const ushort F_UNIFIED_BATTERY = 0x1004;

        static readonly int[][] Curve =
        {
            new[] { 3500, 0 }, new[] { 3579, 2 }, new[] { 3646, 5 }, new[] { 3671, 10 },
            new[] { 3717, 20 }, new[] { 3751, 30 }, new[] { 3778, 40 }, new[] { 3811, 50 },
            new[] { 3859, 60 }, new[] { 3922, 70 }, new[] { 3989, 80 }, new[] { 4067, 90 },
            new[] { 4186, 100 },
        };

        static void Diag(string s)
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RadarNG");
                Directory.CreateDirectory(dir);
                string f = Path.Combine(dir, "battery.log");
                var fi = new FileInfo(f);
                if (fi.Exists && fi.Length > 120000) File.WriteAllText(f, "");
                File.AppendAllText(f, DateTime.Now.ToString("MM-dd HH:mm:ss") + " [overlay] " + s + Environment.NewLine);
            }
            catch { }
        }

        static int VoltageToPercent(int mv)
        {
            if (mv <= Curve[0][0]) return 0;
            if (mv >= Curve[Curve.Length - 1][0]) return 100;
            for (int i = 0; i < Curve.Length - 1; i++)
            {
                int v0 = Curve[i][0], p0 = Curve[i][1];
                int v1 = Curve[i + 1][0], p1 = Curve[i + 1][1];
                if (mv >= v0 && mv <= v1)
                    return (int)Math.Round(p0 + (p1 - p0) * (mv - v0) / (double)(v1 - v0));
            }
            return 0;
        }

        static List<string> FindLogiPaths()
        {
            var paths = new List<string>();
            Guid hidGuid;
            HidNat.HidD_GetHidGuid(out hidGuid);
            IntPtr set = HidNat.SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, 0x12);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return paths;
            try
            {
                var did = new HidNat.SP_DEVICE_INTERFACE_DATA();
                did.cbSize = Marshal.SizeOf(typeof(HidNat.SP_DEVICE_INTERFACE_DATA));
                for (int i = 0; ; i++)
                {
                    if (!HidNat.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, i, ref did)) break;
                    int need = 0;
                    HidNat.SetupDiGetDeviceInterfaceDetail(set, ref did, IntPtr.Zero, 0, out need, IntPtr.Zero);
                    if (need <= 0) continue;
                    IntPtr buf = Marshal.AllocHGlobal(need);
                    try
                    {
                        Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                        if (!HidNat.SetupDiGetDeviceInterfaceDetail(set, ref did, buf, need, out need, IntPtr.Zero)) continue;
                        string path = Marshal.PtrToStringUni(new IntPtr(buf.ToInt64() + 4));
                        if (!string.IsNullOrEmpty(path)) paths.Add(path);
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            finally { HidNat.SetupDiDestroyDeviceInfoList(set); }

            var logi = new List<string>();
            foreach (var p in paths)
            {
                IntPtr h = HidNat.CreateFile(p, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (h == IntPtr.Zero || h == new IntPtr(-1)) continue;
                try
                {
                    var attr = new HidNat.HIDD_ATTRIBUTES();
                    attr.Size = Marshal.SizeOf(typeof(HidNat.HIDD_ATTRIBUTES));
                    if (!HidNat.HidD_GetAttributes(h, ref attr) || attr.VendorID != LOGI_VID) continue;
                    if (attr.ProductID == 0xC232) continue;
                    bool vendor = false;
                    IntPtr pp = IntPtr.Zero;
                    try
                    {
                        if (HidNat.HidD_GetPreparsedData(h, ref pp))
                        {
                            var caps = new HidNat.HIDP_CAPS();
                            vendor = HidNat.HidP_GetCaps(pp, ref caps) == 0 && caps.UsagePage == 0xFF00;
                        }
                    }
                    catch { }
                    finally { if (pp != IntPtr.Zero) HidNat.HidD_FreePreparsedData(pp); }
                    if (vendor || attr.ProductID == 0xC08D || attr.ProductID == 0xC08F ||
                        attr.ProductID == 0xC081 || attr.ProductID == 0xC07F || attr.ProductID == 0xC24A)
                        logi.Add(p);
                }
                finally { HidNat.CloseHandle(h); }
            }
            logi.Sort(delegate (string a, string b)
            {
                bool a2 = a.IndexOf("Col02", StringComparison.OrdinalIgnoreCase) >= 0;
                bool b2 = b.IndexOf("Col02", StringComparison.OrdinalIgnoreCase) >= 0;
                return b2.CompareTo(a2);
            });
            return logi;
        }

        static IntPtr Open(string path)
        {
            IntPtr h = HidNat.CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
            if (h == IntPtr.Zero || h == new IntPtr(-1)) return IntPtr.Zero;
            HidNat.HidD_SetNumInputBuffers(h, 64);
            return h;
        }

        static bool Io(IntPtr h, byte[] buf, int len, bool write, int timeoutMs, out int done)
        {
            done = 0;
            IntPtr ev = HidNat.CreateEvent(IntPtr.Zero, true, false, null);
            if (ev == IntPtr.Zero) return false;
            var ov = new HidNat.OVERLAPPED(); ov.hEvent = ev;
            bool ok = write
                ? HidNat.WriteFile(h, buf, len, out done, ref ov)
                : HidNat.ReadFile(h, buf, len, out done, ref ov);
            if (!ok && Marshal.GetLastWin32Error() == 997)
            {
                if (HidNat.WaitForSingleObject(ev, (uint)timeoutMs) == 0x80)
                {
                    HidNat.CancelIoEx(h, IntPtr.Zero);
                    HidNat.CloseHandle(ev);
                    return false;
                }
                ok = HidNat.GetOverlappedResult(h, ref ov, out done, false);
            }
            HidNat.CloseHandle(ev);
            return ok;
        }

        static byte[] Request(IntPtr h, byte devIdx, byte featIdx, byte func, byte[] pars, int timeoutMs = 900)
        {
            var rep = new byte[20];
            rep[0] = 0x11;
            rep[1] = devIdx;
            rep[2] = featIdx;
            rep[3] = (byte)(((func & 0x0F) << 4) | (SW_ID & 0x0F));
            if (pars != null)
                for (int i = 0; i < pars.Length && i < 16; i++) rep[4 + i] = pars[i];
            int n;
            if (!Io(h, rep, rep.Length, true, timeoutMs, out n)) return null;
            var buf = new byte[20];
            if (!Io(h, buf, buf.Length, false, timeoutMs, out n) || n < 5) return null;
            if (buf[2] == 0xFF) return null;
            if (buf[1] != devIdx || buf[3] != rep[3]) return null;
            return buf;
        }

        static int? FeatureIndex(IntPtr h, byte devIdx, ushort featureId)
        {
            var r = Request(h, devIdx, 0x00, 0, new[] { (byte)(featureId >> 8), (byte)(featureId & 0xFF) });
            if (r == null || r[4] == 0) return null;
            return r[4];
        }

        static string DeviceName(IntPtr h, byte devIdx)
        {
            int? idx = FeatureIndex(h, devIdx, F_NAME);
            if (idx == null) return null;
            var r = Request(h, devIdx, (byte)idx.Value, 1, null);
            if (r == null || (r[3] & 0x80) != 0) return null;
            var sb = new StringBuilder();
            for (int i = 4; i < 20; i++) { if (r[i] == 0) break; sb.Append((char)r[i]); }
            string s = sb.ToString().Trim();
            return s.Length > 0 ? s : null;
        }

        static BatteryInfo ReadIndex(IntPtr h, byte devIdx)
        {
            Func<int, bool> chargingByStatus = st => st == 1 || st == 2 || st == 4;
            int? fi = FeatureIndex(h, devIdx, 0x1004);
            if (fi != null)
            {
                var r = Request(h, devIdx, (byte)fi.Value, 1, null);
                if (r != null && r[4] <= 100)
                {
                    int pct = r[4];
                    int st = r.Length >= 7 ? r[6] : 0;
                    if (pct == 0 && r.Length >= 6)
                    {
                        if (r[5] == 1) pct = 10; else if (r[5] == 2) pct = 30;
                        else if (r[5] == 4) pct = 75; else if (r[5] == 8) pct = 100;
                    }
                    return new BatteryInfo { Percent = pct, Charging = chargingByStatus(st), Name = DeviceName(h, devIdx), Source = "0x1004" };
                }
            }
            fi = FeatureIndex(h, devIdx, 0x1000);
            if (fi != null)
            {
                var r = Request(h, devIdx, (byte)fi.Value, 0, null);
                if (r != null && r[4] <= 100)
                {
                    int st = r.Length >= 7 ? r[6] : 0;
                    int pct = r[4] == 0 && st == 3 ? 100 : r[4];
                    return new BatteryInfo { Percent = pct, Charging = chargingByStatus(st), Name = DeviceName(h, devIdx), Source = "0x1000" };
                }
            }
            fi = FeatureIndex(h, devIdx, F_BATTERY_VOLTAGE);
            if (fi != null)
            {
                var r = Request(h, devIdx, (byte)fi.Value, 0, null, 1500);
                if (r != null && r.Length >= 7)
                {
                    int mv = (r[4] << 8) | r[5];
                    int flags = r[6];
                    if (mv > 2500 && mv < 5000)
                    {
                        int pct = VoltageToPercent(mv);
                        bool ext = (flags & 0x80) != 0;
                        int chg = flags & 0x07;
                        return new BatteryInfo
                        {
                            Percent = pct,
                            Voltage = mv,
                            Charging = ext && chg == 0,
                            Full = ext && chg == 1,
                            Name = DeviceName(h, devIdx),
                            Source = (flags & 0x20) != 0 ? "0x1001严重低电" : "0x1001估算"
                        };
                    }
                }
            }
            return null;
        }

        public static BatteryInfo Read(out bool logiPresent)
        {
            logiPresent = false;
            List<string> paths;
            try { paths = FindLogiPaths(); } catch { return null; }
            if (paths.Count == 0) return null;
            logiPresent = true;
            foreach (var path in paths)
            {
                IntPtr h = Open(path);
                if (h == IntPtr.Zero) continue;
                try
                {
                    byte[] idxs = { 0x01, 0x02, 0x03, 0xFF, 0x00, 0x04, 0x05, 0x06 };
                    foreach (byte di in idxs)
                    {
                        BatteryInfo bi = null;
                        try { bi = ReadIndex(h, di); } catch { }
                        if (bi != null) return bi;
                    }
                }
                catch { }
                finally { HidNat.CloseHandle(h); }
            }
            return null;
        }
    }

    internal enum BatState { NoReceiver, Online, Charging, Sleeping, Off }

    internal class BatteryMonitor
    {
        public BatState State = BatState.NoReceiver;
        public int? Percent;
        public int? LastPercent;
        public bool Charging;
        public string Name;
        public string Source;
        public DateTime? LastOkAt;
        public TimeSpan OffAfter = TimeSpan.FromMinutes(5);
        public TimeSpan ChargingInterval = TimeSpan.FromSeconds(10);
        public TimeSpan OnlineInterval = TimeSpan.FromSeconds(60);
        public TimeSpan RetryInterval = TimeSpan.FromSeconds(30);

        DateTime _firstFail = DateTime.MinValue;
        int? _chargeFromPct;
        DateTime _chargeFromAt;
        const double ChargeRatePerHour = 40.0;

        public bool HasValue { get { return LastPercent != null; } }

        public TimeSpan NextDelay
        {
            get
            {
                if (State == BatState.Charging) return ChargingInterval;
                if (State == BatState.Online) return OnlineInterval;
                return RetryInterval;
            }
        }

        public void Update(BatteryInfo bi, bool logiPresent)
        {
            var now = DateTime.Now;
            if (bi != null && bi.Percent != null)
            {
                bool wasCharging = Charging;
                Charging = bi.Charging;
                if (!string.IsNullOrEmpty(bi.Name)) Name = bi.Name;
                Source = bi.Source;
                LastOkAt = now;
                _firstFail = DateTime.MinValue;

                int shown;
                if (bi.Full)
                {
                    shown = 100;
                    _chargeFromPct = null;
                }
                else if (bi.Charging)
                {
                    if (!wasCharging)
                    {
                        _chargeFromPct = LastPercent ?? 0;
                        _chargeFromAt = now;
                    }
                    if (_chargeFromPct == null) { _chargeFromPct = 0; _chargeFromAt = now; }
                    double hours = Math.Max(0, (now - _chargeFromAt).TotalHours);
                    shown = (int)Math.Round(_chargeFromPct.Value + hours * ChargeRatePerHour);
                    if (shown > 99) shown = 99;
                    if (shown < _chargeFromPct.Value) shown = _chargeFromPct.Value;
                }
                else
                {
                    shown = bi.Percent.Value;
                    _chargeFromPct = null;
                }
                LastPercent = shown;
                Percent = shown;
                State = Charging ? BatState.Charging : BatState.Online;
                return;
            }
            Charging = false;
            if (!logiPresent) { State = BatState.NoReceiver; _firstFail = DateTime.MinValue; return; }
            if (_firstFail == DateTime.MinValue) _firstFail = now;
            bool off = LastOkAt == null || (now - _firstFail) >= OffAfter;
            State = off ? BatState.Off : BatState.Sleeping;
            Percent = LastPercent;
        }
    }
}
