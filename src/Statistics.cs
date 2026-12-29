using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace WenXian
{
    internal sealed class Stats
    {
        public int Sent, Lost, Valid, Current = -2, Median = -1, High = -1, Peak = -1;
        public double Jitter = -1;
        public double Loss { get { return Sent > 0 ? 100.0 * Lost / Sent : -1; } }
        public static string Ms(int n) { return n < 0 ? "—" : n.ToString(); }
        public static string One(double n) { return n < 0 ? "—" : n.ToString("0.#", CultureInfo.InvariantCulture); }
        public Stats(IEnumerable<int> input)
        {
            var valid = new List<int>();
            int prev = -2, pairs = 0;
            double diff = 0;
            foreach (int v in input)
            {
                if (v >= -1) Sent++;
                if (v == -1) Lost++;
                if (v >= 0)
                {
                    valid.Add(v);
                    if (prev >= 0) { pairs++; diff += Math.Abs(v - prev); }
                }
                Current = prev = v;
            }
            if (pairs > 0) Jitter = diff / pairs;
            if (valid.Count == 0) return;
            valid.Sort();
            Valid = valid.Count;
            Median = (int)Math.Round((valid[(Valid - 1) / 2] + (double)valid[Valid/2]) / 2, MidpointRounding.AwayFromZero);
            High = valid[(int)Math.Ceiling(Valid * .95) - 1];
            Peak = valid.Last();
        }
    }

    internal sealed class Advice
    {
        public string Heading, Detail, Color;
        public Advice(string title, string detail, string color)
        {
            Heading = title; Detail = detail; Color = color;
        }
        public static Advice Evaluate(IList<Sample> points, Stats local, Stats wan)
        {
            const string neutral = "#7EB6FF", warn = "#FFBA6B", good = "#51E3BC";
            if (points.Count == 0) return new Advice("正在连接", "正在识别网关和外网参考线路。", neutral);
            Link net = points.Last().Link;
            if (net.Nic == null && net.Via.Length == 0) return new Advice("未找到网络", "请先连接校园网并完成认证。恢复连接后会自动继续。", warn);
            if (points.Count < 8) return new Advice("正在采样", "开局前先观察一分钟。晚高峰时，可以对比网关和外网的延迟变化。", neutral);
            if (wan.Valid == 0 && local.Valid == 0)
                return new Advice("两个参考点都没有响应", "确认校园网已认证。网络也可能限制了 Ping，无法据此计算游戏丢包。", warn);
            if (wan.Valid == 0) return new Advice("外网参考点未响应", "可在「对局调校」切换参考点。若游戏正常，可能只是线路限制了 Ping。", warn);
            if (net.Wifi && net.Signal >= 0 && net.Signal < 55)
                return new Advice("Wi-Fi 信号偏弱", "靠近接入点或改用网线。需要走动时请关闭游戏模式，让电脑正常切换热点。", warn);
            bool busy = points.Skip(Math.Max(0, points.Count - 10)).Count(p => p.Up >= 0.5 || p.Down >= 2) >= 3;
            bool edgeBad = local.High >= 32 || local.Jitter >= 12 || local.Lost >= 2;
            bool wanBad = wan.High >= 85 || wan.Jitter >= 16 || wan.Lost >= 2 || wan.High - wan.Median >= 30;
            int overlap = points.Count(p => (p.Edge >= 30 || p.Edge == -1) && (p.Wan >= Math.Max(38, wan.Median + 18) || p.Wan == -1));
            if (busy && (wanBad || edgeBad))
                return new Advice("本机流量较高，延迟也在波动", "先暂停 Steam 下载和网盘同步，再观察一分钟。可在「对局调校」查看网络占用。", warn);
            if (overlap >= 2 && (edgeBad || overlap >= Math.Ceiling(points.Count * .03)))
                return new Advice("网关和外网同时波动", net.Wifi ? "优先试网线。晚高峰可和室友错开下载，在同一位置复测，看看共享网络是否拥堵。" : "本机到校园网关也有波动。暂停下载，换个时段复测，或把记录交给校园网运维。", warn);
            if (wanBad && local.Valid == 0) return new Advice("外网不稳，网关无响应", "网关可能不响应 Ping，暂时无法定位波动从哪一段开始。请同时看游戏内遥测。", warn);
            if (wanBad && !edgeBad)
                return new Advice("网关较稳，外网延迟偏高或波动", net.Tunnel ?
                    "参考流量经过 " + net.Via + "。在非对局时对比不同线路，并用 CS2 遥测核实游戏延迟。" :
                    "可能与校园网出口或远端线路有关。优先选延迟较低的节点，再对照 CS2 遥测。", warn);
            if (wanBad) return new Advice("外网延迟有波动", "同一时段换另一个参考点复测。若游戏内也频繁出现网络异常，可试 1 个数据包缓冲。", warn);
            if (local.Valid == 0) return new Advice("外网较稳，网关未响应", "有些网关会限制 Ping。游戏内实际延迟请看 CS2 遥测。", neutral);
            if (edgeBad) return new Advice("网关响应波动，外网相对平稳", "网关可能降低了 Ping 的响应优先级。先观察 CS2 遥测是否也有异常。", neutral);
            if (wan.Lost > 0 || local.Lost > 0) return new Advice("出现零星未响应", "继续观察，个别 Ping 未响应不能直接等同于游戏丢包。", neutral);
            return new Advice("当前参考线路平稳", "若仍有瞬移，查看 CS2 的网络质量和帧时间。帧时间突增时，也要检查电脑负载。", good);
        }
    }

    internal sealed class History
    {
        public const int Limit = 50;
        public static readonly string[] Platforms = { "完美世界", "5E", "国服官匹", "国际服" };
        public static readonly string[] Columns = { "开始时间", "平台", "模式", "参考地址", "参考线路", "样本数", "外网中位数(ms)", "外网P95(ms)", "抖动(ms)", "外网未响应(%)", "网关P95(ms)", "网关未响应(%)" };
        public List<string[]> Rows = new List<string[]>();
        public int Platform, Target;
        public bool Auto;
        public string LastTrial;
        readonly string path;
        public History(string path)
        {
            this.path = path;
            if (path == null || !File.Exists(path)) return;
            try
            {
                var lines = File.ReadAllLines(path, Encoding.UTF8);
                if (lines.Length == 0) return;
                string[] options = lines[0].Split('\t');
                if (options.Length >= 3)
                {
                    int v;
                    if (int.TryParse(options[0], out v) && v >= 0 && v < Platforms.Length) Platform = v;
                    if (int.TryParse(options[1], out v) && v >= 0 && v < Sampler.Destinations.Length) Target = v;
                    Auto = options[2] == "1";
                    if (options.Length == 4) LastTrial = options[3];
                }
                Rows.AddRange(lines.Skip(1).Select(x => x.Split('\t')).Where(r => r.Length == Columns.Length).Take(Limit));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        public bool Write()
        {
            if (path == null) return true;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var lines = new List<string> { Platform + "\t" + Target + "\t" + (Auto ? "1" : "0") + "\t" + LastTrial };
                lines.AddRange(Rows.Select(r => String.Join("\t", r)));
                File.WriteAllLines(path + ".tmp", lines, Encoding.UTF8);
                if (File.Exists(path)) File.Replace(path + ".tmp", path, null); else File.Move(path + ".tmp", path);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
        public static string[] Summarize(List<Sample> samples, int platform, string mode)
        {
            var w = new Stats(samples.Select(x => x.Wan));
            var g = new Stats(samples.Select(x => x.Edge));
            var first = samples[0];
            var route = first.Link.Route.Replace("\t"," ").Replace("\r"," ").Replace("\n"," ");
            return new [] { first.Time.ToString("yyyy-MM-dd HH:mm:ss"), Platforms[platform], mode,
                Sampler.Destinations[first.Target], route, samples.Count.ToString(), Stats.Ms(w.Median),
                Stats.Ms(w.High), Stats.One(w.Jitter), Stats.One(w.Loss), Stats.Ms(g.High), Stats.One(g.Loss) };
        }
        public void Insert(string[] row)
        {
            Rows.Insert(0, row);
            if (Rows.Count > Limit) Rows.RemoveRange(Limit, Rows.Count - Limit);
        }
        static string CsvCell(string s)
        {
            var t = s.TrimStart();
            if (t.Length > 0 && "=+-@".IndexOf(t[0]) >= 0) s = "'" + s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }
        public static void Export(string file, IEnumerable<string[]> rows)
        {
            using (var output = new StreamWriter(file, false, new UTF8Encoding(true)))
            {
                output.WriteLine(String.Join(",", Columns.Select(CsvCell)));
                foreach (var row in rows) output.WriteLine(String.Join(",", row.Select(CsvCell)));
            }
        }
    }
}
