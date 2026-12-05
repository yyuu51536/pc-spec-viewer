// PCスペックビューア - Windows PC のスペック / ストレージ / バッテリーを 1 画面で表示
// ビルド: build.ps1 を実行 (Windows 標準の .NET Framework csc.exe を使用)
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace PCInfo
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            try { Native.SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += (s, e) => MessageBox.Show(e.Exception.ToString(), "エラー");
            Application.Run(new MainForm());
        }
    }

    // ------------------------------------------------------------------ Native
    static class Native
    {
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();

        [StructLayout(LayoutKind.Sequential)]
        public struct FILETIME
        {
            public uint Low; public uint High;
            public ulong Value { get { return ((ulong)High << 32) | Low; } }
        }
        [DllImport("kernel32.dll")]
        public static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);

        [StructLayout(LayoutKind.Sequential)]
        public class MEMORYSTATUSEX
        {
            public uint dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            public uint dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile,
                         ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }
        [DllImport("kernel32.dll")] public static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX m);
        [DllImport("kernel32.dll")] public static extern ulong GetTickCount64();
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        public struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
            public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
            public int dmFields, dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
            public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency,
                       dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2,
                       dmPanningWidth, dmPanningHeight;
        }
        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        public static extern bool EnumDisplaySettings(string name, int mode, ref DEVMODE dm);
    }

    // ------------------------------------------------------------------ Data
    class MemModule { public string Slot, Maker, Part, Type; public long Size; public int Speed; }
    class GpuInfo { public string Name, Driver; public long Vram; public int W, H, Hz; }
    class DiskInfo { public string Name, Bus, Media, Health; public long Size; public int Number = -1; public List<char> Letters = new List<char>(); }
    class DriveLite { public char Letter; public string Label, Format, Type; public long Total, Free; }
    class NetLite { public string Name, Kind, Ipv4, Mac; public long SpeedMbps; }
    class ScreenLite { public int W, H, Hz; public bool Primary; }

    class StaticInfo
    {
        public string OsCaption = "", OsDisplayVersion = "", OsBuild = "", OsArch = "", Manufacturer = "", Model = "",
                      Board = "", Bios = "", CpuName = "", CpuSocket = "";
        public DateTime? OsInstall;
        public bool IsMobile;
        public int CpuCores, CpuThreads, CpuMaxMHz, CpuL2KB, CpuL3KB, CpuCount, MemSlots;
        public long InstalledMem;
        public List<MemModule> Modules = new List<MemModule>();
        public List<GpuInfo> Gpus = new List<GpuInfo>();
        public List<DiskInfo> Disks = new List<DiskInfo>();
        public List<ScreenLite> Screens = new List<ScreenLite>();
        // battery (static part)
        public bool HasBattery;
        public string BatName = "", BatMaker = "", BatChem = "";
        public long DesignCap, FullCap;
        public int Cycle = -1;
    }

    class SlowInfo
    {
        public List<DriveLite> Drives = new List<DriveLite>();
        public List<NetLite> Nets = new List<NetLite>();
        public long ChargeRate, DischargeRate, Voltage, RemainCap;
        public bool BatStatusOk;
    }

    // ------------------------------------------------------------------ Collector
    static class Collector
    {
        static List<ManagementObject> Q(string scope, string query)
        {
            var list = new List<ManagementObject>();
            try
            {
                using (var s = new ManagementObjectSearcher(scope, query))
                    foreach (ManagementObject o in s.Get()) list.Add(o);
            }
            catch { }
            return list;
        }
        static List<ManagementObject> Q(string query) { return Q(@"root\cimv2", query); }
        static string S(ManagementObject o, string p)
        {
            try { var v = o[p]; return v == null ? "" : v.ToString().Trim(); } catch { return ""; }
        }
        static long L(ManagementObject o, string p)
        {
            try { var v = o[p]; return v == null ? 0 : Convert.ToInt64(v); } catch { return 0; }
        }
        static string Join(params string[] parts)
        {
            return string.Join(" ", parts.Where(x => !string.IsNullOrWhiteSpace(x)).ToArray());
        }

        public static StaticInfo GatherStatic()
        {
            var st = new StaticInfo();

            foreach (var o in Q("SELECT Caption,Version,BuildNumber,OSArchitecture,InstallDate FROM Win32_OperatingSystem"))
            {
                st.OsCaption = S(o, "Caption");
                st.OsArch = S(o, "OSArchitecture");
                st.OsBuild = S(o, "Version");
                try { st.OsInstall = ManagementDateTimeConverter.ToDateTime(S(o, "InstallDate")); } catch { }
            }
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (k != null)
                    {
                        st.OsDisplayVersion = Convert.ToString(k.GetValue("DisplayVersion") ?? "");
                        var build = Convert.ToString(k.GetValue("CurrentBuild") ?? "");
                        var ubr = k.GetValue("UBR");
                        if (build != "") st.OsBuild = build + (ubr != null ? "." + ubr : "");
                    }
                }
            }
            catch { }

            foreach (var o in Q("SELECT Manufacturer,Model,PCSystemType FROM Win32_ComputerSystem"))
            {
                st.Manufacturer = S(o, "Manufacturer");
                st.Model = S(o, "Model");
                st.IsMobile = L(o, "PCSystemType") == 2;
            }
            foreach (var o in Q("SELECT Manufacturer,Product FROM Win32_BaseBoard"))
                st.Board = Join(S(o, "Manufacturer"), S(o, "Product"));
            foreach (var o in Q("SELECT SMBIOSBIOSVersion,ReleaseDate,Manufacturer FROM Win32_BIOS"))
            {
                string d = "";
                try { d = ManagementDateTimeConverter.ToDateTime(S(o, "ReleaseDate")).ToString("yyyy/MM/dd"); } catch { }
                st.Bios = Join(S(o, "Manufacturer"), S(o, "SMBIOSBIOSVersion")) + (d != "" ? "  (" + d + ")" : "");
            }

            var cpus = Q("SELECT Name,NumberOfCores,NumberOfLogicalProcessors,MaxClockSpeed,L2CacheSize,L3CacheSize,SocketDesignation FROM Win32_Processor");
            st.CpuCount = cpus.Count;
            foreach (var o in cpus)
            {
                if (st.CpuName == "") st.CpuName = System.Text.RegularExpressions.Regex.Replace(S(o, "Name"), @"\s+", " ");
                st.CpuCores += (int)L(o, "NumberOfCores");
                st.CpuThreads += (int)L(o, "NumberOfLogicalProcessors");
                st.CpuMaxMHz = Math.Max(st.CpuMaxMHz, (int)L(o, "MaxClockSpeed"));
                st.CpuL2KB += (int)L(o, "L2CacheSize");
                st.CpuL3KB += (int)L(o, "L3CacheSize");
                st.CpuSocket = S(o, "SocketDesignation");
            }

            foreach (var o in Q("SELECT Capacity,Speed,ConfiguredClockSpeed,Manufacturer,PartNumber,SMBIOSMemoryType,MemoryType,DeviceLocator FROM Win32_PhysicalMemory"))
            {
                var m = new MemModule();
                m.Size = L(o, "Capacity");
                m.Speed = (int)L(o, "ConfiguredClockSpeed");
                if (m.Speed == 0) m.Speed = (int)L(o, "Speed");
                m.Maker = S(o, "Manufacturer");
                m.Part = S(o, "PartNumber");
                m.Slot = S(o, "DeviceLocator");
                m.Type = MemType((int)L(o, "SMBIOSMemoryType"));
                if (m.Type == "") m.Type = MemType((int)L(o, "MemoryType"));
                st.InstalledMem += m.Size;
                st.Modules.Add(m);
            }
            foreach (var o in Q("SELECT MemoryDevices FROM Win32_PhysicalMemoryArray"))
                st.MemSlots += (int)L(o, "MemoryDevices");

            var vram = ReadVramFromRegistry();
            foreach (var o in Q("SELECT Name,AdapterRAM,DriverVersion,CurrentHorizontalResolution,CurrentVerticalResolution,CurrentRefreshRate FROM Win32_VideoController"))
            {
                var g = new GpuInfo();
                g.Name = S(o, "Name");
                g.Driver = S(o, "DriverVersion");
                g.Vram = L(o, "AdapterRAM");
                long rv;
                if (vram.TryGetValue(g.Name, out rv) && rv > g.Vram) g.Vram = rv;
                g.W = (int)L(o, "CurrentHorizontalResolution");
                g.H = (int)L(o, "CurrentVerticalResolution");
                g.Hz = (int)L(o, "CurrentRefreshRate");
                st.Gpus.Add(g);
            }

            foreach (var scr in Screen.AllScreens)
            {
                var sl = new ScreenLite { W = scr.Bounds.Width, H = scr.Bounds.Height, Primary = scr.Primary };
                try
                {
                    var dm = new Native.DEVMODE();
                    dm.dmSize = (short)Marshal.SizeOf(typeof(Native.DEVMODE));
                    if (Native.EnumDisplaySettings(scr.DeviceName, -1, ref dm))
                    {
                        sl.W = dm.dmPelsWidth; sl.H = dm.dmPelsHeight; sl.Hz = dm.dmDisplayFrequency;
                    }
                }
                catch { }
                st.Screens.Add(sl);
            }

            // Physical disks (Storage namespace gives SSD/HDD + bus type)
            const string storage = @"root\Microsoft\Windows\Storage";
            foreach (var o in Q(storage, "SELECT DeviceId,FriendlyName,MediaType,BusType,Size,HealthStatus FROM MSFT_PhysicalDisk"))
            {
                var d = new DiskInfo();
                int n; if (int.TryParse(S(o, "DeviceId"), out n)) d.Number = n;
                d.Name = S(o, "FriendlyName");
                d.Size = L(o, "Size");
                d.Bus = BusType((int)L(o, "BusType"));
                d.Media = MediaType((int)L(o, "MediaType"));
                long h = L(o, "HealthStatus");
                d.Health = h == 0 ? "正常" : h == 1 ? "警告" : h == 2 ? "異常" : "不明";
                st.Disks.Add(d);
            }
            if (st.Disks.Count == 0)
            {
                foreach (var o in Q("SELECT Index,Model,Size,InterfaceType FROM Win32_DiskDrive"))
                {
                    st.Disks.Add(new DiskInfo { Number = (int)L(o, "Index"), Name = S(o, "Model"), Size = L(o, "Size"), Bus = S(o, "InterfaceType"), Media = "", Health = "" });
                }
            }
            foreach (var o in Q(storage, "SELECT DiskNumber,DriveLetter FROM MSFT_Partition"))
            {
                string dl = S(o, "DriveLetter");
                if (dl.Length == 0 || !char.IsLetter(dl[0])) continue;
                int num = (int)L(o, "DiskNumber");
                var disk = st.Disks.FirstOrDefault(x => x.Number == num);
                if (disk != null) disk.Letters.Add(char.ToUpper(dl[0]));
            }
            st.Disks = st.Disks.OrderBy(x => x.Number).ToList();

            // Battery (static)
            var bats = Q("SELECT Name,Chemistry,DesignCapacity,FullChargeCapacity FROM Win32_Battery");
            var ps = SystemInformation.PowerStatus;
            st.HasBattery = bats.Count > 0 ||
                ((ps.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) == 0 && ps.BatteryChargeStatus != BatteryChargeStatus.Unknown);
            if (st.HasBattery)
            {
                foreach (var o in bats)
                {
                    if (st.BatName == "") st.BatName = S(o, "Name");
                    st.BatChem = Chemistry((int)L(o, "Chemistry"));
                    st.DesignCap += L(o, "DesignCapacity");
                    st.FullCap += L(o, "FullChargeCapacity");
                }
                long design = 0, full = 0;
                foreach (var o in Q(@"root\wmi", "SELECT DesignedCapacity,ManufactureName,DeviceName FROM BatteryStaticData"))
                {
                    design += L(o, "DesignedCapacity");
                    if (st.BatMaker == "") st.BatMaker = S(o, "ManufactureName");
                    var dn = S(o, "DeviceName"); if (dn != "") st.BatName = dn;
                }
                foreach (var o in Q(@"root\wmi", "SELECT FullChargedCapacity FROM BatteryFullChargedCapacity"))
                    full += L(o, "FullChargedCapacity");
                if (design > 0) st.DesignCap = design;
                if (full > 0) st.FullCap = full;
                foreach (var o in Q(@"root\wmi", "SELECT CycleCount FROM BatteryCycleCount"))
                {
                    long c = L(o, "CycleCount");
                    if (c > 0) st.Cycle = Math.Max(st.Cycle, (int)c);
                }
            }
            return st;
        }

        public static SlowInfo GatherSlow(bool hasBattery)
        {
            var sl = new SlowInfo();
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (!d.IsReady) continue;
                    sl.Drives.Add(new DriveLite
                    {
                        Letter = char.ToUpper(d.Name[0]),
                        Label = d.VolumeLabel,
                        Format = d.DriveFormat,
                        Type = DriveTypeName(d.DriveType),
                        Total = d.TotalSize,
                        Free = d.TotalFreeSpace
                    });
                }
                catch { }
            }
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    var n = new NetLite();
                    n.Name = ni.Description;
                    n.Kind = ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi"
                           : ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet ? "有線 / 仮想 LAN"
                           : ni.NetworkInterfaceType.ToString();
                    n.SpeedMbps = ni.Speed > 0 ? ni.Speed / 1000000 : 0;
                    var mac = ni.GetPhysicalAddress().GetAddressBytes();
                    n.Mac = string.Join("-", mac.Select(b => b.ToString("X2")).ToArray());
                    n.Ipv4 = string.Join(", ", ni.GetIPProperties().UnicastAddresses
                        .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                        .Select(a => a.Address.ToString()).ToArray());
                    sl.Nets.Add(n);
                }
            }
            catch { }
            if (hasBattery)
            {
                foreach (var o in Q(@"root\wmi", "SELECT ChargeRate,DischargeRate,Voltage,RemainingCapacity FROM BatteryStatus"))
                {
                    sl.BatStatusOk = true;
                    sl.ChargeRate += L(o, "ChargeRate");
                    sl.DischargeRate += L(o, "DischargeRate");
                    sl.Voltage = Math.Max(sl.Voltage, L(o, "Voltage"));
                    sl.RemainCap += L(o, "RemainingCapacity");
                }
            }
            return sl;
        }

        static Dictionary<string, long> ReadVramFromRegistry()
        {
            var dict = new Dictionary<string, long>();
            try
            {
                using (var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
                {
                    if (cls == null) return dict;
                    foreach (var sub in cls.GetSubKeyNames())
                    {
                        try
                        {
                            using (var k = cls.OpenSubKey(sub))
                            {
                                if (k == null) continue;
                                var desc = Convert.ToString(k.GetValue("DriverDesc") ?? "");
                                if (desc == "") continue;
                                long size = ToLong(k.GetValue("HardwareInformation.qwMemorySize"));
                                if (size <= 0) size = ToLong(k.GetValue("HardwareInformation.MemorySize"));
                                if (size > 0 && (!dict.ContainsKey(desc) || dict[desc] < size)) dict[desc] = size;
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return dict;
        }
        static long ToLong(object v)
        {
            if (v == null) return 0;
            if (v is long) return (long)v;
            if (v is int) return (long)(uint)(int)v;
            var b = v as byte[];
            if (b != null)
            {
                if (b.Length >= 8) return BitConverter.ToInt64(b, 0);
                if (b.Length >= 4) return BitConverter.ToUInt32(b, 0);
            }
            return 0;
        }

        static string MemType(int t)
        {
            switch (t)
            {
                case 20: return "DDR"; case 21: return "DDR2"; case 24: return "DDR3"; case 26: return "DDR4";
                case 27: return "LPDDR"; case 28: return "LPDDR2"; case 29: return "LPDDR3"; case 30: return "LPDDR4";
                case 34: return "DDR5"; case 35: return "LPDDR5";
                default: return "";
            }
        }
        static string BusType(int t)
        {
            switch (t)
            {
                case 1: return "SCSI"; case 2: return "ATAPI"; case 3: return "ATA"; case 7: return "USB";
                case 8: return "RAID"; case 9: return "iSCSI"; case 10: return "SAS"; case 11: return "SATA";
                case 12: return "SD"; case 13: return "MMC"; case 15: return "仮想"; case 16: return "記憶域"; case 17: return "NVMe";
                default: return "";
            }
        }
        static string MediaType(int t) { return t == 3 ? "HDD" : t == 4 ? "SSD" : t == 5 ? "SCM" : ""; }
        static string Chemistry(int c)
        {
            switch (c)
            {
                case 3: return "鉛蓄電池"; case 4: return "ニッカド"; case 5: return "ニッケル水素";
                case 6: return "リチウムイオン"; case 7: return "亜鉛空気"; case 8: return "リチウムポリマー";
                default: return "";
            }
        }
        static string DriveTypeName(DriveType t)
        {
            switch (t)
            {
                case DriveType.Fixed: return "ローカル"; case DriveType.Removable: return "リムーバブル";
                case DriveType.Network: return "ネットワーク"; case DriveType.CDRom: return "光学ドライブ";
                case DriveType.Ram: return "RAM ディスク"; default: return "";
            }
        }
    }

    // ------------------------------------------------------------------ Card model
    enum RowKind { KV, Section, Note }
    class Row
    {
        public RowKind Kind; public string Key = "", Value = "";
        public double Bar = -1; public Color BarColor; public Color ValueColor = Color.Empty;
    }
    class Card
    {
        public string Title, Badge = "";
        public List<Row> Rows = new List<Row>();
        public Card(string t) { Title = t; }
        public void KV(string k, string v) { if (!string.IsNullOrWhiteSpace(v)) Rows.Add(new Row { Kind = RowKind.KV, Key = k, Value = v }); }
        public void KV(string k, string v, Color c) { if (!string.IsNullOrWhiteSpace(v)) Rows.Add(new Row { Kind = RowKind.KV, Key = k, Value = v, ValueColor = c }); }
        public void Bar(string k, string v, double pct, Color c) { Rows.Add(new Row { Kind = RowKind.KV, Key = k, Value = v, Bar = pct, BarColor = c }); }
        public void Section(string t, string sub) { Rows.Add(new Row { Kind = RowKind.Section, Key = t, Value = sub ?? "" }); }
        public void Note(string t) { Rows.Add(new Row { Kind = RowKind.Note, Value = t }); }
    }

    static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(24, 26, 31);
        public static readonly Color Card = Color.FromArgb(34, 37, 44);
        public static readonly Color CardHover = Color.FromArgb(44, 48, 57);
        public static readonly Color Border = Color.FromArgb(50, 54, 63);
        public static readonly Color Line = Color.FromArgb(46, 50, 58);
        public static readonly Color Text = Color.FromArgb(232, 234, 237);
        public static readonly Color Sub = Color.FromArgb(150, 157, 168);
        public static readonly Color Accent = Color.FromArgb(76, 154, 255);
        public static readonly Color Green = Color.FromArgb(62, 207, 142);
        public static readonly Color Yellow = Color.FromArgb(245, 185, 74);
        public static readonly Color Red = Color.FromArgb(255, 92, 108);
        public static readonly Color Track = Color.FromArgb(52, 56, 66);

        public static Color Usage(double pct) { return pct < 75 ? Accent : pct < 90 ? Yellow : Red; }
        public static Color Level(double pct) { return pct > 50 ? Green : pct > 20 ? Yellow : Red; }
    }

    static class Fmt
    {
        public static string Bytes(double b)
        {
            if (b <= 0) return "-";
            string[] u = { "B", "KB", "MB", "GB", "TB", "PB" };
            int i = 0;
            while (b >= 1024 && i < u.Length - 1) { b /= 1024; i++; }
            return (b >= 100 || i == 0 ? b.ToString("0") : b.ToString("0.0")) + " " + u[i];
        }
        public static string Span(TimeSpan t)
        {
            if (t.TotalDays >= 1) return string.Format("{0}日 {1}時間 {2}分", (int)t.TotalDays, t.Hours, t.Minutes);
            if (t.TotalHours >= 1) return string.Format("{0}時間 {1}分", t.Hours, t.Minutes);
            return string.Format("{0}分", Math.Max(0, t.Minutes));
        }
    }

    // ------------------------------------------------------------------ Canvas (owner drawn cards)
    class Canvas : ScrollableControl
    {
        List<Card> cards = new List<Card>();
        List<KeyValuePair<Card, Rectangle>> placed = new List<KeyValuePair<Card, Rectangle>>();
        public string Placeholder = "情報を取得しています…";
        bool wasEmpty = true;
        readonly float sc;
        public Font FKey, FVal, FTitle, FSec;
        const TextFormatFlags WB = TextFormatFlags.WordBreak | TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl;

        public Canvas(string family)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            AutoScroll = true;
            BackColor = Theme.Bg;
            using (var g = CreateGraphics()) sc = g.DpiX / 96f;
            FKey = new Font(family, 9.5f);
            FVal = new Font(family, 9.5f);
            FSec = new Font(family, 9.75f, FontStyle.Bold);
            FTitle = new Font(family, 11.5f, FontStyle.Bold);
        }
        public int S(float v) { return (int)Math.Round(v * sc); }

        public void SetCards(List<Card> c) { cards = c; Relayout(); Invalidate(); }
        public List<Card> Cards { get { return cards; } }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Relayout(); Invalidate(); }
        protected override void OnScroll(ScrollEventArgs se) { base.OnScroll(se); Invalidate(); }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); if (FindForm() != null && FindForm().ContainsFocus) Focus(); }

        void Relayout()
        {
            placed.Clear();
            if (cards.Count == 0 || ClientSize.Width <= 0) return;
            int pad = S(16), gap = S(14);
            int w = ClientSize.Width;
            int cols = w >= S(1260) ? 3 : w >= S(800) ? 2 : 1;
            int colW = (w - pad * 2 - gap * (cols - 1)) / cols;
            var colH = new int[cols];
            for (int i = 0; i < cols; i++) colH[i] = S(4);
            using (var g = CreateGraphics())
            {
                foreach (var c in cards)
                {
                    int h = RenderCard(g, c, new Rectangle(0, 0, colW, 0), false);
                    int best = 0;
                    for (int i = 1; i < cols; i++) if (colH[i] < colH[best] - S(20)) best = i;
                    var r = new Rectangle(pad + best * (colW + gap), colH[best], colW, h);
                    placed.Add(new KeyValuePair<Card, Rectangle>(c, r));
                    colH[best] += h + gap;
                }
            }
            var size = new Size(0, colH.Max() + pad);
            if (AutoScrollMinSize != size)
            {
                int keep = wasEmpty ? 0 : -AutoScrollPosition.Y;
                AutoScrollMinSize = size;
                AutoScrollPosition = new Point(0, keep);
            }
            wasEmpty = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (cards.Count == 0)
            {
                TextRenderer.DrawText(g, Placeholder, FTitle, ClientRectangle, Theme.Sub, Theme.Bg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                return;
            }
            int dy = AutoScrollPosition.Y;
            foreach (var p in placed)
            {
                var r = p.Value; r.Offset(0, dy);
                if (r.Bottom < e.ClipRectangle.Top || r.Top > e.ClipRectangle.Bottom) continue;
                RenderCard(g, p.Key, r, true);
            }
        }

        int TextH(Graphics g, string s, Font f, int w)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            return TextRenderer.MeasureText(g, s, f, new Size(Math.Max(10, w), int.MaxValue), WB).Height;
        }
        void Txt(Graphics g, string s, Font f, Rectangle r, Color c)
        {
            TextRenderer.DrawText(g, s, f, r, c, Theme.Card, WB);
        }

        // measure (draw=false) or draw (draw=true); returns height
        int RenderCard(Graphics g, Card c, Rectangle r, bool draw)
        {
            if (draw)
            {
                using (var path = Round(r, S(10)))
                using (var b = new SolidBrush(Theme.Card))
                using (var pen = new Pen(Theme.Border))
                {
                    g.FillPath(b, path);
                    g.DrawPath(pen, path);
                }
            }
            int x = r.X + S(18), inner = r.Width - S(36);
            int keyW = Math.Min(S(140), (int)(inner * 0.38));
            int y = r.Y + S(14);

            int th = TextH(g, c.Title, FTitle, inner - S(12));
            if (draw)
            {
                using (var b = new SolidBrush(Theme.Accent))
                using (var path = Round(new Rectangle(x, y + S(2), S(4), th - S(4)), S(2)))
                    g.FillPath(b, path);
                Txt(g, c.Title, FTitle, new Rectangle(x + S(12), y, inner - S(12), th), Theme.Text);
                if (c.Badge != "")
                    TextRenderer.DrawText(g, c.Badge, FKey, new Rectangle(x, y, inner, th), Theme.Sub, Theme.Card,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            }
            y += th + S(10);

            bool first = true;
            foreach (var row in c.Rows)
            {
                switch (row.Kind)
                {
                    case RowKind.Section:
                        {
                            y += first ? S(2) : S(10);
                            if (draw && !first)
                                using (var pen = new Pen(Theme.Line)) g.DrawLine(pen, x, y - S(5), x + inner, y - S(5));
                            int kh = TextH(g, row.Key, FSec, inner);
                            if (draw) Txt(g, row.Key, FSec, new Rectangle(x, y, inner, kh), Theme.Text);
                            y += kh;
                            if (row.Value != "")
                            {
                                y += S(2);
                                int vh = TextH(g, row.Value, FKey, inner);
                                if (draw) Txt(g, row.Value, FKey, new Rectangle(x, y, inner, vh), Theme.Sub);
                                y += vh;
                            }
                            y += S(6);
                            break;
                        }
                    case RowKind.Note:
                        {
                            int h = TextH(g, row.Value, FKey, inner);
                            if (draw) Txt(g, row.Value, FKey, new Rectangle(x, y, inner, h), Theme.Sub);
                            y += h + S(8);
                            break;
                        }
                    default:
                        {
                            int kh = TextH(g, row.Key, FKey, keyW - S(8));
                            int vh = TextH(g, row.Value, FVal, inner - keyW);
                            int lh = Math.Max(kh, vh);
                            if (draw)
                            {
                                Txt(g, row.Key, FKey, new Rectangle(x, y, keyW - S(8), lh), Theme.Sub);
                                Txt(g, row.Value, FVal, new Rectangle(x + keyW, y, inner - keyW, lh),
                                    row.ValueColor.IsEmpty ? Theme.Text : row.ValueColor);
                            }
                            y += lh;
                            if (row.Bar >= 0)
                            {
                                y += S(5);
                                if (draw) DrawBar(g, new Rectangle(x, y, inner, S(6)), row.Bar, row.BarColor);
                                y += S(7);
                            }
                            y += S(7);
                            break;
                        }
                }
                first = false;
            }
            y += S(8);
            return y - r.Y;
        }

        void DrawBar(Graphics g, Rectangle r, double pct, Color c)
        {
            using (var b = new SolidBrush(Theme.Track))
            using (var p = Round(r, r.Height / 2)) g.FillPath(b, p);
            int w = (int)(r.Width * Math.Max(0, Math.Min(100, pct)) / 100.0);
            if (w >= r.Height)
                using (var b = new SolidBrush(c))
                using (var p = Round(new Rectangle(r.X, r.Y, w, r.Height), r.Height / 2)) g.FillPath(b, p);
            else if (w > 0)
                using (var b = new SolidBrush(c)) g.FillEllipse(b, r.X, r.Y, r.Height, r.Height);
        }

        static GraphicsPath Round(Rectangle r, int rad)
        {
            var p = new GraphicsPath();
            int d = Math.Max(1, Math.Min(rad * 2, Math.Min(r.Width, r.Height)));
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    // ------------------------------------------------------------------ Main form
    class MainForm : Form
    {
        Canvas canvas;
        Label lblName, lblSub, lblTime;
        Button btnRefresh, btnCopy;
        Panel header;
        StaticInfo st;
        SlowInfo slow;
        System.Windows.Forms.Timer timer;
        int tick;
        volatile bool slowBusy;
        ulong lastIdle, lastTotal;
        double cpuPct = -1;
        Native.MEMORYSTATUSEX mem = new Native.MEMORYSTATUSEX();

        public MainForm()
        {
            string fam = PickFont();
            Text = "PCスペックビューア";
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = new Font(fam, 9.5f);
            StartPosition = FormStartPosition.CenterScreen;

            canvas = new Canvas(fam) { Dock = DockStyle.Fill };
            Func<float, int> S = canvas.S;
            ClientSize = new Size(S(1240), S(860));
            MinimumSize = new Size(S(480), S(400));

            header = new Panel { Dock = DockStyle.Top, Height = S(82), BackColor = Theme.Bg };
            lblName = new Label { AutoSize = true, Font = new Font(fam, 18f, FontStyle.Bold), ForeColor = Theme.Text, Location = new Point(S(18), S(12)), Text = Environment.MachineName };
            lblSub = new Label { AutoSize = true, ForeColor = Theme.Sub, Location = new Point(S(20), S(52)), Text = "" };
            lblTime = new Label { AutoSize = true, ForeColor = Theme.Sub, Text = "" };
            btnRefresh = MakeButton("再取得");
            btnCopy = MakeButton("レポートをコピー");
            header.Controls.AddRange(new Control[] { lblName, lblSub, lblTime, btnRefresh, btnCopy });
            header.Resize += (s, e) => LayoutHeader();

            Controls.Add(canvas);
            Controls.Add(header);

            btnRefresh.Click += (s, e) => LoadStatic();
            btnCopy.Click += (s, e) => CopyReport();

            timer = new System.Windows.Forms.Timer { Interval = 1000 };
            timer.Tick += (s, e) => OnTick();
            SampleCpu();
            Shown += (s, e) => { LayoutHeader(); LoadStatic(); timer.Start(); canvas.Focus(); };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { int on = 1; Native.DwmSetWindowAttribute(Handle, 20, ref on, 4); } catch { }
        }

        static string PickFont()
        {
            foreach (var n in new[] { "Yu Gothic UI", "Meiryo UI", "Segoe UI" })
                using (var f = new Font(n, 10)) if (f.Name == n) return n;
            return SystemFonts.MessageBoxFont.Name;
        }

        Button MakeButton(string text)
        {
            var b = new Button
            {
                Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = Theme.Card, ForeColor = Theme.Text,
                Padding = new Padding(canvas.S(10), canvas.S(3), canvas.S(10), canvas.S(3)), Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderColor = Theme.Border;
            b.FlatAppearance.MouseOverBackColor = Theme.CardHover;
            b.FlatAppearance.MouseDownBackColor = Theme.Border;
            return b;
        }

        void LayoutHeader()
        {
            int right = header.ClientSize.Width - canvas.S(18);
            btnCopy.Location = new Point(right - btnCopy.Width, canvas.S(16));
            btnRefresh.Location = new Point(btnCopy.Left - canvas.S(8) - btnRefresh.Width, canvas.S(16));
            lblTime.Location = new Point(right - lblTime.Width, btnCopy.Bottom + canvas.S(6));
        }

        void LoadStatic()
        {
            btnRefresh.Enabled = false;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                StaticInfo s; SlowInfo sl;
                try { s = Collector.GatherStatic(); } catch { s = new StaticInfo(); }
                try { sl = Collector.GatherSlow(s.HasBattery); } catch { sl = new SlowInfo(); }
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        st = s; slow = sl;
                        lblSub.Text = string.Join("   |   ", new[] {
                            (st.Manufacturer + " " + st.Model).Trim(),
                            (st.OsCaption + " " + st.OsDisplayVersion).Trim() }.Where(x => x != "").ToArray());
                        btnRefresh.Enabled = true;
                        Rebuild();
                    }));
                }
                catch { }
            });
        }

        void OnTick()
        {
            tick++;
            SampleCpu();
            if (st == null) return;
            if (tick % 5 == 0 && !slowBusy)
            {
                slowBusy = true;
                bool hb = st.HasBattery;
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    SlowInfo sl;
                    try { sl = Collector.GatherSlow(hb); } catch { sl = null; }
                    try { BeginInvoke((Action)(() => { if (sl != null) slow = sl; slowBusy = false; Rebuild(); })); } catch { slowBusy = false; }
                });
            }
            Rebuild();
        }

        void SampleCpu()
        {
            Native.FILETIME i, k, u;
            if (!Native.GetSystemTimes(out i, out k, out u)) return;
            ulong idle = i.Value, total = k.Value + u.Value;
            if (lastTotal > 0 && total > lastTotal)
                cpuPct = Math.Max(0, Math.Min(100, 100.0 * (1.0 - (double)(idle - lastIdle) / (total - lastTotal))));
            lastIdle = idle; lastTotal = total;
        }

        void Rebuild()
        {
            if (st == null) return;
            Native.GlobalMemoryStatusEx(mem);
            canvas.SetCards(BuildCards());
            lblTime.Text = "最終更新 " + DateTime.Now.ToString("HH:mm:ss");
            LayoutHeader();
        }

        List<Card> BuildCards()
        {
            var list = new List<Card>();

            // --- System
            var sys = new Card("システム");
            sys.KV("PC 名", Environment.MachineName);
            sys.KV("メーカー / モデル", (st.Manufacturer + " " + st.Model).Trim());
            sys.KV("種類", st.IsMobile ? "ノート PC / モバイル" : "デスクトップ");
            sys.KV("OS", (st.OsCaption + " " + st.OsDisplayVersion).Trim());
            sys.KV("ビルド", st.OsBuild + (st.OsArch != "" ? "  (" + st.OsArch + ")" : ""));
            sys.KV("マザーボード", st.Board);
            sys.KV("BIOS", st.Bios);
            if (st.OsInstall.HasValue) sys.KV("OS インストール日", st.OsInstall.Value.ToString("yyyy/MM/dd"));
            sys.KV("稼働時間", Fmt.Span(TimeSpan.FromMilliseconds(Native.GetTickCount64())));
            list.Add(sys);

            // --- CPU
            var cpu = new Card("CPU");
            cpu.KV("名称", st.CpuName + (st.CpuCount > 1 ? "  × " + st.CpuCount : ""));
            cpu.KV("コア / スレッド", string.Format("{0} コア / {1} スレッド", st.CpuCores, st.CpuThreads));
            if (st.CpuMaxMHz > 0) cpu.KV("基本クロック", (st.CpuMaxMHz / 1000.0).ToString("0.00") + " GHz");
            var cache = new List<string>();
            if (st.CpuL2KB > 0) cache.Add("L2 " + Fmt.Bytes(st.CpuL2KB * 1024.0));
            if (st.CpuL3KB > 0) cache.Add("L3 " + Fmt.Bytes(st.CpuL3KB * 1024.0));
            cpu.KV("キャッシュ", string.Join(" / ", cache.ToArray()));
            cpu.KV("ソケット", st.CpuSocket);
            if (cpuPct >= 0) cpu.Bar("使用率", cpuPct.ToString("0") + " %", cpuPct, Theme.Usage(cpuPct));
            list.Add(cpu);

            // --- Memory
            var m = new Card("メモリ");
            double total = mem.ullTotalPhys, used = mem.ullTotalPhys - mem.ullAvailPhys;
            double memPct = total > 0 ? used * 100 / total : 0;
            m.KV("搭載容量", (st.InstalledMem > 0 ? Fmt.Bytes(st.InstalledMem) + "  (使用可能 " + Fmt.Bytes(total) + ")" : Fmt.Bytes(total)));
            m.Bar("使用中", string.Format("{0} / {1}  ({2:0} %)", Fmt.Bytes(used), Fmt.Bytes(total), memPct), memPct, Theme.Usage(memPct));
            m.KV("コミット済み", Fmt.Bytes(mem.ullTotalPageFile - mem.ullAvailPageFile) + " / " + Fmt.Bytes(mem.ullTotalPageFile));
            var first = st.Modules.FirstOrDefault();
            if (first != null)
                m.KV("種類 / 速度", (first.Type + (first.Speed > 0 ? "  " + first.Speed + " MT/s" : "")).Trim());
            if (st.MemSlots > 0) m.KV("スロット", string.Format("{0} / {1} 使用", st.Modules.Count, st.MemSlots));
            if (st.Modules.Count > 0)
            {
                m.Section("モジュール", "");
                foreach (var mm in st.Modules)
                    m.KV(mm.Slot == "" ? "-" : mm.Slot, string.Join("  ", new[] { Fmt.Bytes(mm.Size), mm.Maker, mm.Part }.Where(x => !string.IsNullOrWhiteSpace(x) && x != "Unknown").ToArray()));
            }
            list.Add(m);

            // --- Storage
            var sto = new Card("ストレージ");
            var drives = slow != null ? slow.Drives : new List<DriveLite>();
            long allTotal = 0, allFree = 0;
            var shown = new HashSet<char>();
            foreach (var d in st.Disks)
            {
                var tags = new[] { d.Bus, d.Media, Fmt.Bytes(d.Size), d.Health != "" ? "状態: " + d.Health : "" }.Where(x => !string.IsNullOrEmpty(x)).ToArray();
                sto.Section(d.Name, string.Join("  ·  ", tags));
                foreach (var letter in d.Letters.OrderBy(x => x))
                {
                    var dr = drives.FirstOrDefault(x => x.Letter == letter);
                    if (dr == null) continue;
                    AddDrive(sto, dr); shown.Add(letter);
                    allTotal += dr.Total; allFree += dr.Free;
                }
                if (d.Health == "警告" || d.Health == "異常")
                    sto.KV("注意", "ディスクの健康状態に問題がある可能性があります", Theme.Red);
            }
            var others = drives.Where(x => !shown.Contains(x.Letter)).ToList();
            if (others.Count > 0)
            {
                sto.Section(st.Disks.Count > 0 ? "その他のドライブ" : "ドライブ", "");
                foreach (var dr in others)
                {
                    AddDrive(sto, dr);
                    if (dr.Type == "ローカル" || st.Disks.Count == 0) { allTotal += dr.Total; allFree += dr.Free; }
                }
            }
            if (allTotal > 0) sto.Badge = "空き " + Fmt.Bytes(allFree) + " / " + Fmt.Bytes(allTotal);
            list.Add(sto);

            // --- Battery
            var bat = new Card("バッテリー");
            var ps = SystemInformation.PowerStatus;
            if (!st.HasBattery)
            {
                bat.Note("このPCにはバッテリーが搭載されていません。");
                bat.KV("電源", ps.PowerLineStatus == PowerLineStatus.Online ? "AC 電源" : "不明");
            }
            else
            {
                double pct = ps.BatteryLifePercent * 100;
                bat.Badge = pct.ToString("0") + " %";
                bat.Bar("残量", pct.ToString("0") + " %", pct, Theme.Level(pct));
                bool charging = (ps.BatteryChargeStatus & BatteryChargeStatus.Charging) != 0;
                bool online = ps.PowerLineStatus == PowerLineStatus.Online;
                string state = charging ? "充電中" : online ? (pct >= 99 ? "満充電 (AC 接続)" : "AC 接続 (充電停止中)") : "バッテリー駆動中";
                bat.KV("状態", state, charging ? Theme.Green : online ? Theme.Text : Theme.Yellow);
                if (!online && ps.BatteryLifeRemaining > 0)
                    bat.KV("残り時間 (推定)", Fmt.Span(TimeSpan.FromSeconds(ps.BatteryLifeRemaining)));
                if (slow != null && slow.BatStatusOk)
                {
                    if (charging && slow.ChargeRate > 0) bat.KV("充電電力", (slow.ChargeRate / 1000.0).ToString("0.0") + " W");
                    if (!online && slow.DischargeRate > 0) bat.KV("消費電力", (slow.DischargeRate / 1000.0).ToString("0.0") + " W");
                    if (slow.Voltage > 0) bat.KV("電圧", (slow.Voltage / 1000.0).ToString("0.00") + " V");
                    if (slow.RemainCap > 0) bat.KV("残容量", slow.RemainCap.ToString("N0") + " mWh");
                }
                bat.Section("健康状態", "");
                if (st.DesignCap > 0) bat.KV("設計容量", st.DesignCap.ToString("N0") + " mWh");
                if (st.FullCap > 0) bat.KV("満充電容量", st.FullCap.ToString("N0") + " mWh");
                if (st.DesignCap > 0 && st.FullCap > 0)
                {
                    double h = st.FullCap * 100.0 / st.DesignCap;
                    bat.Bar("健康度", h.ToString("0.0") + " %  (劣化 " + Math.Max(0, 100 - h).ToString("0.0") + " %)", Math.Min(100, h), Theme.Level(h));
                }
                else bat.Note("容量情報を取得できませんでした (管理者として実行すると取得できる場合があります)。");
                if (st.Cycle > 0) bat.KV("充放電サイクル", st.Cycle + " 回");
                bat.KV("名称", st.BatName);
                bat.KV("メーカー", st.BatMaker);
                bat.KV("種類", st.BatChem);
            }
            list.Add(bat);

            // --- GPU / Display
            var gpu = new Card("グラフィックス / ディスプレイ");
            foreach (var g in st.Gpus)
            {
                gpu.Section(g.Name, "");
                if (g.Vram > 0) gpu.KV("ビデオメモリ", Fmt.Bytes(g.Vram));
                gpu.KV("ドライバー", g.Driver);
                if (g.W > 0) gpu.KV("出力中", string.Format("{0} × {1}{2}", g.W, g.H, g.Hz > 1 ? "  @ " + g.Hz + " Hz" : ""));
            }
            if (st.Screens.Count > 0)
            {
                gpu.Section("ディスプレイ (" + st.Screens.Count + " 台)", "");
                int idx = 1;
                foreach (var s in st.Screens)
                    gpu.KV("画面 " + (idx++), string.Format("{0} × {1}{2}{3}", s.W, s.H, s.Hz > 1 ? "  @ " + s.Hz + " Hz" : "", s.Primary ? "  (メイン)" : ""));
            }
            list.Add(gpu);

            // --- Network
            var net = new Card("ネットワーク");
            if (slow == null || slow.Nets.Count == 0) net.Note("接続中のネットワークアダプターはありません。");
            else
                foreach (var n in slow.Nets)
                {
                    net.Section(n.Name, n.Kind + (n.SpeedMbps > 0 ? "  ·  " + (n.SpeedMbps >= 1000 ? (n.SpeedMbps / 1000.0).ToString("0.#") + " Gbps" : n.SpeedMbps + " Mbps") : ""));
                    net.KV("IPv4", n.Ipv4);
                    net.KV("MAC", n.Mac);
                }
            list.Add(net);

            return list;
        }

        void AddDrive(Card c, DriveLite d)
        {
            double usedPct = d.Total > 0 ? (d.Total - d.Free) * 100.0 / d.Total : 0;
            string key = d.Letter + ":" + (string.IsNullOrEmpty(d.Label) ? "" : " " + d.Label);
            string val = string.Format("{0} 空き / {1}  ({2:0} % 使用){3}", Fmt.Bytes(d.Free), Fmt.Bytes(d.Total), usedPct,
                string.IsNullOrEmpty(d.Format) ? "" : "  " + d.Format);
            c.Bar(key, val, usedPct, Theme.Usage(usedPct));
        }

        void CopyReport()
        {
            if (canvas.Cards.Count == 0) return;
            var sb = new StringBuilder();
            sb.AppendLine("PC スペックレポート  " + DateTime.Now.ToString("yyyy/MM/dd HH:mm"));
            sb.AppendLine();
            foreach (var c in canvas.Cards)
            {
                sb.AppendLine("■ " + c.Title + (c.Badge != "" ? "  (" + c.Badge + ")" : ""));
                foreach (var r in c.Rows)
                {
                    if (r.Kind == RowKind.Section) sb.AppendLine("  [" + r.Key + "]" + (r.Value != "" ? "  " + r.Value : ""));
                    else if (r.Kind == RowKind.Note) sb.AppendLine("  " + r.Value);
                    else sb.AppendLine("  " + r.Key + ": " + r.Value);
                }
                sb.AppendLine();
            }
            try
            {
                Clipboard.SetText(sb.ToString());
                btnCopy.Text = "コピーしました ✓";
                var t = new System.Windows.Forms.Timer { Interval = 1500 };
                t.Tick += (s, e) => { btnCopy.Text = "レポートをコピー"; t.Dispose(); LayoutHeader(); };
                t.Start();
                LayoutHeader();
            }
            catch (Exception ex) { MessageBox.Show("コピーに失敗しました: " + ex.Message); }
        }
    }
}
