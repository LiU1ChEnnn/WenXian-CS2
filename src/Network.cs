using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace WenXian
{
    // No scan, profile enumeration, SSID or BSSID access. All requests are per WLAN client.
    internal sealed class Wireless : IDisposable
    {
        [DllImport("wlanapi.dll")] static extern uint WlanOpenHandle(uint version, IntPtr reserved, out uint negotiated, out IntPtr handle);
        [DllImport("wlanapi.dll")] static extern uint WlanCloseHandle(IntPtr client, IntPtr reserved);
        [DllImport("wlanapi.dll")] static extern uint WlanSetInterface(IntPtr client, ref Guid id, int opcode, int length, ref int value, IntPtr reserved);
        [DllImport("wlanapi.dll")] static extern uint WlanQueryInterface(IntPtr client, ref Guid id, int opcode, IntPtr reserved, out int size, out IntPtr data, out int type);
        [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr data);

        const int BackgroundScan = 2, MediaStreaming = 3, RealTimeQuality = 19;
        IntPtr handle;
        public Guid Adapter;
        public bool ScansPaused, Streaming;
        public bool Active { get { return ScansPaused || Streaming; } }
        public uint ScanError, StreamError;
        public string Mode { get { return ScansPaused ? (Streaming ? "游戏模式" : "暂停扫描") : (Streaming ? "实时传输" : "常规"); } }

        bool Open()
        {
            if (handle != IntPtr.Zero) return true;
            uint version;
            return WlanOpenHandle(2, IntPtr.Zero, out version, out handle) == 0;
        }
        uint Read(int op, Action<IntPtr,int> parse)
        {
            if (!Open()) return 1062;
            IntPtr p;
            int len, type;
            var code = WlanQueryInterface(handle, ref Adapter, op, IntPtr.Zero, out len, out p, out type);
            if (code == 0)
            {
                try { if (p != IntPtr.Zero) parse(p, len); }
                finally { if (p != IntPtr.Zero) WlanFreeMemory(p); }
            }
            return code;
        }
        public void Quality(Link info)
        {
            Adapter = info.Id;
            Read(RealTimeQuality, (p, len) => {
                if (len < 24) return;
                int q = Marshal.ReadInt32(p, 4);
                if (q >= 0 && q <= 100) info.Signal = q;
                if (len >= 40 && Marshal.ReadInt32(p, 20) >= 1)
                {
                    int f = Marshal.ReadInt32(p, 28);
                    if (f > 100000) f /= 1000;
                    if (f >= 5925 && f <= 7125) info.Band = "6 GHz";
                    else if (f >= 4900 && f < 5925) info.Band = "5 GHz";
                    else if (f >= 2400 && f < 2500) info.Band = "2.4 GHz";
                }
            });
        }
        int Check(int op)
        {
            int result = -1;
            Read(op, (p, len) => { if (len >= 4) result = Marshal.ReadInt32(p) == 0 ? 0 : 1; });
            return result;
        }
        uint Set(int op, int value)
        {
            return WlanSetInterface(handle, ref Adapter, op, 4, ref value, IntPtr.Zero);
        }
        uint Request(int op, int value)
        {
            // Request on our own handle, even when another client already holds the same setting.
            uint err = Set(op, value);
            if (err != 0) return err;
            var actual = Check(op);
            if (actual != value)
            {
                Set(op, 1 - value);
                return 13;
            }
            return 0;
        }
        public void Start(Guid id)
        {
            Stop();
            Adapter = id;
            ScanError = StreamError = 1062;
            if (id == Guid.Empty || !Open()) return;
            StreamError = Request(MediaStreaming, 1);
            Streaming = StreamError == 0;
            ScanError = Request(BackgroundScan, 0);
            ScansPaused = ScanError == 0;
            if (!Active) Stop();
        }
        public bool StillActive()
        {
            return Active && (!ScansPaused || Check(BackgroundScan) == 0) && (!Streaming || Check(MediaStreaming) == 1);
        }
        public void Stop()
        {
            if (handle != IntPtr.Zero)
            {
                if (ScansPaused) Set(BackgroundScan, 1);
                if (Streaming) Set(MediaStreaming, 0);
                WlanCloseHandle(handle, IntPtr.Zero);
                handle = IntPtr.Zero;
            }
            Streaming = ScansPaused = false;
        }
        public void Dispose() { Stop(); }
    }

    internal sealed class Link
    {
        public string Gateway = "", Via = "", Band = "";
        public Guid Id;
        public bool Wifi, Tunnel, Game;
        public int Signal = -1;
        public NetworkInterface Nic;
        public string Display { get { return Wifi ? (Band.Length > 0 ? Band : "Wi-Fi") : (Nic == null ? "未连接" : "有线网络"); } }
        public string Route { get { return Tunnel ? Via : (Via.Length == 0 ? "路由未知" : (Wifi ? "Wi-Fi" : "有线网络")); } }
        public string Key { get { return Id + "|" + Gateway + "|" + Via; } }
    }
    internal sealed class Sample
    {
        public DateTime Time;
        public int Target, Edge = -2, Wan = -2;
        public double Down = -1, Up = -1;
        public Link Link;
        public bool Refreshed;
    }

    internal sealed class Sampler
    {
        public static readonly string[] Destinations = { "223.5.5.5", "119.29.29.29" };
        [DllImport("iphlpapi.dll")] static extern uint GetBestInterface(uint address, out int index);
        static int InterfaceFor(string ip)
        {
            int index;
            return GetBestInterface(BitConverter.ToUInt32(IPAddress.Parse(ip).GetAddressBytes(), 0), out index) == 0 ? index : -1;
        }
        public static Link Detect(int target)
        {
            var result = new Link();
            int best = InterfaceFor(Destinations[target]);
            int rank = -1;
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                try
                {
                    var prop = nic.GetIPProperties();
                    int index = prop.GetIPv4Properties().Index;
                    if (index == best) result.Via = nic.Name;
                    bool wifi = nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
                    if (!wifi && nic.NetworkInterfaceType != NetworkInterfaceType.Ethernet &&
                        nic.NetworkInterfaceType != NetworkInterfaceType.GigabitEthernet) continue;
                    var gw = prop.GatewayAddresses.Select(x => x.Address).FirstOrDefault(x =>
                        x.AddressFamily == AddressFamily.InterNetwork && !x.Equals(IPAddress.Any));
                    if (gw == null) continue;
                    int score = (index == best ? 100 : 0) + (InterfaceFor(gw.ToString()) == index ? 10 : 0) + (wifi ? 1 : 2);
                    if (score <= rank) continue;
                    rank = score;
                    result.Nic = nic;
                    result.Wifi = wifi;
                    Guid.TryParse(nic.Id, out result.Id);
                    result.Gateway = gw.ToString();
                }
                catch (NetworkInformationException) { }
                catch (NotSupportedException) { }
            }
            result.Tunnel = result.Via.Length != 0 && (result.Nic == null || result.Via != result.Nic.Name);
            if (result.Wifi)
            {
                try { using (var wlan = new Wireless()) wlan.Quality(result); }
                catch (DllNotFoundException) { }
            }
            var processes = Process.GetProcessesByName("cs2");
            result.Game = processes.Length > 0;
            foreach (var p in processes) p.Dispose();
            return result;
        }
        // -1 denotes no echo reply, -2 denotes unsupported, disconnected or local errors.
        static async Task<int> Probe(string ip)
        {
            if (String.IsNullOrEmpty(ip)) return -2;
            try
            {
                using (var ping = new Ping())
                {
                    var reply = await ping.SendPingAsync(IPAddress.Parse(ip), 880).ConfigureAwait(false);
                    return reply.Status == IPStatus.Success ? (int)reply.RoundtripTime : -1;
                }
            }
            catch (PingException) { return -2; }
            catch (InvalidOperationException) { return -2; }
            catch (System.Security.SecurityException) { return -2; }
        }
        long rx = -1, tx = -1;
        double lastAt;
        Guid previous;
        public async Task<Sample> Get(Link info, int target)
        {
            var s = new Sample { Link = info, Time = DateTime.Now, Target = target };
            if (info.Nic == null && info.Via == "") return s;
            if (info.Nic != null)
            {
                try
                {
                    var counts = info.Nic.GetIPStatistics();
                    double now = (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
                    double elapsed = now - lastAt;
                    if (previous == info.Id && rx >= 0 && elapsed > 0.05 && elapsed < 4)
                    {
                        s.Down = Math.Max(0, counts.BytesReceived - rx) / elapsed / 1000000;
                        s.Up = Math.Max(0, counts.BytesSent - tx) / elapsed / 1000000;
                    }
                    previous = info.Id;
                    lastAt = now;
                    rx = counts.BytesReceived;
                    tx = counts.BytesSent;
                }
                catch (NetworkInformationException) { rx = -1; }
            }
            var pair = await Task.WhenAll(Probe(info.Gateway), Probe(Destinations[target])).ConfigureAwait(false);
            s.Edge = pair[0]; s.Wan = pair[1];
            return s;
        }
        public volatile int Target;
        public async Task Run(Action<Sample> send, CancellationToken cancel)
        {
            int tick = 0, dest = -1;
            Link info = null;
            while (!cancel.IsCancellationRequested)
            {
                var clock = Stopwatch.StartNew();
                try
                {
                    int next = Target;
                    bool refresh = tick++ % 5 == 0 || dest != next || info == null;
                    if (refresh) { info = Detect(next); dest = next; }
                    var s = await Get(info, dest).ConfigureAwait(false);
                    s.Refreshed = refresh;
                    if (!cancel.IsCancellationRequested) send(s);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine(ex.Message);
                    info = null;
                    if (!cancel.IsCancellationRequested)
                        send(new Sample { Time = DateTime.Now, Link = new Link(), Target = Target, Refreshed = true });
                }
                int wait = (int)Math.Max(20, 1000 - clock.ElapsedMilliseconds);
                await Task.Delay(wait, cancel).ConfigureAwait(false);
            }
        }
    }
}
