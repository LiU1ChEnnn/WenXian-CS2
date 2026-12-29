using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace WenXian
{
    internal class App
    {
        [STAThread]
        public static void Main()
        {
            bool first;
            using (var mutex = new Mutex(true, @"Local\WenXianCS2_4F135BE2", out first))
            {
                if (!first) { MessageBox.Show("稳线已在运行，请从任务栏打开。","稳线"); return; }
                try
                {
                    var application = new Application();
                    string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WenXianCS2", "records.tsv");
                    using (var desk = new Desk(new History(path), true))
                        application.Run(desk.Root);
                }
                catch (Exception e)
                {
                    MessageBox.Show("未能正常运行，已停止本次监测。\n" + e.GetBaseException().Message, "稳线");
                }
            }
        }
    }

    internal sealed class Desk : IDisposable
    {
        public readonly Window Root;
        readonly History history;
        readonly Wireless mode = new Wireless();
        readonly CancellationTokenSource stop = new CancellationTokenSource();
        readonly Sampler sampler = new Sampler();
        readonly List<Sample> samples = new List<Sample>();
        readonly DispatcherTimer toastTimer = new DispatcherTimer();
        readonly Plot plot = new Plot();
        readonly Dictionary<string, Brush> colors = new Dictionary<string, Brush>();
        readonly bool run;
        Link link = new Link();
        Trial trial;
        string defaultSummary;
        bool started, closed, autoStarted, skipGame, failure, writeFailed;
        int span = 60, page;
        DateTime ignoreBefore = DateTime.MinValue;
        const string mint = "#51E3BC", muted = "#93A2B9", warn = "#FFBA6B", clear = "#00000000";
        static readonly string[] suggestions = {
            "先看平台提供的区服和延迟信息，再进服用遥测确认。晚高峰若能选节点，优先选连续多次测试都稳定的线路。",
            "在 5E 可选的节点里比较延迟和波动。进服后开启遥测，检查瞬移时是否有丢包或抖动。",
            "在游戏设置中逐步调低「最大可接受匹配延迟」，例如先试 60 ms。匹配太慢时适当调高。",
            "匹配延迟上限可先试 100 ms，按所在地区和排队时间调整。国内参考点无法反映跨境线路，请优先观察游戏遥测。"
        };

        public Desk(History state, bool run)
        {
            this.run = run;
            history = state;
            sampler.Target = history.Target;
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))
                Root = (Window)XamlReader.Load(stream);
            double fit = Math.Min(1, Math.Min((SystemParameters.WorkArea.Width - 12) / 1020.0,
                (SystemParameters.WorkArea.Height - 12) / 710.0));
            if (fit < 1) { Root.Width = 1020 * fit; Root.Height = 710 * fit; }
            C<Grid>("PlotHost").Children.Add(plot);
            C<Border>("TitleArea").MouseLeftButtonDown += (s,e) => { if(e.ButtonState == MouseButtonState.Pressed) Root.DragMove(); };
            Click("Close", Root.Close);
            Click("Minimize", () => Root.WindowState = WindowState.Minimized);
            Root.StateChanged += (s,e) => { if (!closed && Root.WindowState == WindowState.Normal) Update(); };
            Root.Closing += (s,e) => Dispose();
            Root.Loaded += (s,e) => { if (run && !started) Begin(); };
            toastTimer.Interval = TimeSpan.FromSeconds(3.5);
            toastTimer.Tick += (s,e) => { Visible("Toast",false); toastTimer.Stop(); };
            for (int i=0; i<3; i++) { int tab = i; Click("Nav"+i, () => Navigate(tab)); }
            for (int i=0; i<4; i++) { int n = i; Click("P"+i, () => Platform(n)); }
            for (int i=0; i<2; i++) { int n = i; Click("D"+i, () => Destination(n)); }
            Click("Range0", () => SetRange(60));
            Click("Range1", () => SetRange(300));
            Click("Adjust", () => Navigate(1));
            defaultSummary = C<TextBlock>("Summary").Text;
            Click("Compare", () => {
                if (trial != null) { EndComparison("对比已停止，已恢复常规模式。"); return; }
                if (!link.Wifi || mode.Active || !run) return;
                Finish();
                trial = new Trial();
                SetComparisonControls();
                Navigate(0);
                Toast("将交替测试 4 轮。请保持位置和网络负载稳定，结束后自动恢复常规模式。");
            });
            Click("Mode", () => {
                if (mode.Active)
                {
                    skipGame = link.Game;
                    Disable();
                    Toast("已释放本工具的 Wi-Fi 请求，本段按常规模式监测。");
                }
                else
                {
                    skipGame = false;
                    Enable(false);
                }
            });
            C<CheckBox>("Auto").IsChecked = history.Auto;
            C<CheckBox>("Auto").Click += (s,e) =>
            {
                history.Auto = C<CheckBox>("Auto").IsChecked == true;
                skipGame = failure = false;
                Persist();
                if (history.Auto)
                {
                    if (link.Game && mode.Active) autoStarted = true;
                    else if (link.Game && link.Wifi) Enable(true);
                    else Toast("保持工具运行，检测到 CS2 和 Wi-Fi 时自动开启，游戏退出时自动恢复。");
                }
                else
                {
                    if (autoStarted) Disable();
                    Toast("已关闭随 CS2 启停。");
                }
            };
            Click("Save", () => {
                if (samples.Count < 10) { Toast("请先收集至少 10 次采样。"); return; }
                Finish();
                Toast(writeFailed ? "本地保存失败。可在「监测记录」导出本次结果。" : "本段已保存，可在「监测记录」查看。");
                Update();
            });
            Click("Export", Export);
            Click("Clear", ClearData);
            Click("Steam", () => Launch("steam://open/downloads"));
            Click("Resmon", () => Launch(Path.Combine(Environment.SystemDirectory, "resmon.exe")));
            const string hud = "cl_hud_telemetry_ping_show {0}; cl_hud_telemetry_net_misdelivery_show {0}; cl_hud_telemetry_frametime_show {0}";
            CopyButton("ShowTelemetry", String.Format(hud,2));
            CopyButton("ResetTelemetry", String.Format(hud,1));
            CopyButton("Buffer1","cl_net_buffer_ticks 1");
            CopyButton("Buffer0","cl_net_buffer_ticks 0");
            C<Grid>("TableHead").Children.Add(Line(new [] {"开始时间","平台","模式","采样","中位数","P95","抖动","未响应","网关 P95"},true));
            Pickers();
            SetRange(60);
            Navigate(0);
            RenderMode();
        }
        public T C<T>(string name) where T:FrameworkElement { return (T)Root.FindName(name); }
        void Visible(string name,bool visible) { C<FrameworkElement>(name).Visibility = visible ? Visibility.Visible : Visibility.Collapsed; }
        void Click(string name,Action action) { C<Button>(name).Click += (s,e)=>action(); }
        Brush Ink(string color)
        {
            Brush b;
            if (!colors.TryGetValue(color,out b))
            {
                b = (Brush)new BrushConverter().ConvertFromString(color); b.Freeze(); colors[color] = b;
            }
            return b;
        }
        void Label(string key,string text,string color = null)
        {
            var t = C<TextBlock>(key);
            t.Text = text;
            if (color != null) t.Foreground = Ink(color);
        }
        void Toast(string text)
        {
            if (closed) return;
            Label("ToastText",text);
            Visible("Toast",true);
            toastTimer.Stop();
            toastTimer.Start();
        }
        void Launch(string path)
        {
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Exception) { Toast("未能打开。请手动进入 Steam 下载页或 Windows 资源监视器。"); }
        }
        void CopyButton(string name,string command)
        {
            C<Button>(name).ToolTip = command;
            Click(name, () => {
                try { Clipboard.SetText(command); Toast("命令已复制。在 CS2 控制台粘贴并按回车执行。"); }
                catch (Exception) { Toast("剪贴板暂时不可用，请稍后再试。"); }
            });
        }
        void Navigate(int n)
        {
            page = n;
            Visible("Live", n==0); Visible("Tune", n==1); Visible("Records", n==2);
            for (int i=0; i<3; i++)
            {
                C<Button>("Nav"+i).Foreground = Ink(n==i ? mint : muted);
                Visible("Tab"+i,n==i);
            }
            if (n==2) Populate();
            Update();
        }
        void ToggleButton(string name, bool on)
        {
            C<Button>(name).Foreground = Ink(on ? mint : muted);
            C<Button>(name).Background = Ink(on ? "#20423F" : clear);
        }
        void Pickers()
        {
            for (int i=0; i<4; i++) ToggleButton("P"+i,i == history.Platform);
            for (int i=0; i<2; i++)
            {
                ToggleButton("D"+i,i == history.Target);
                if (i!=history.Target) C<Button>("D"+i).Background = Ink("#212D40");
            }
            Label("PlatformTitle", History.Platforms[history.Platform] + "   ·   选服建议");
            Label("PlatformAdvice",suggestions[history.Platform]);
        }
        void Platform(int n)
        {
            if (history.Platform == n) return;
            Finish();
            history.Platform = n; Persist();
            Pickers(); Update();
            Toast("已切换记录标签和选服建议，游戏线路保持不变。");
        }
        void Destination(int n)
        {
            if (history.Target == n) return;
            Finish();
            sampler.Target = history.Target = n;
            Persist();
            Pickers();
            Label("RouteDetail","正在读取线路…");
            Toast("已切换外网参考点，重新开始采样。");
        }
        void SetRange(int seconds)
        {
            span = seconds;
            ToggleButton("Range0",span==60);
            ToggleButton("Range1",span==300);
            Update();
        }
        void Begin()
        {
            started = true;
            var token = stop.Token;
            Task.Run(() => sampler.Run(s => {
                if (!token.IsCancellationRequested)
                    Root.Dispatcher.BeginInvoke(new Action(() => Accept(s)), DispatcherPriority.Background);
            }, token),token);
        }
        void SetComparisonControls()
        {
            bool free = trial == null;
            for (int i=0; i<4; i++) C<Button>("P"+i).IsEnabled = free;
            for (int i=0; i<2; i++) C<Button>("D"+i).IsEnabled = free;
            C<CheckBox>("Auto").IsEnabled = free;
            C<Button>("Compare").Content = free ? "2 分钟对比" : "停止对比";
            RenderMode();
        }
        void EndComparison(string message)
        {
            var result = trial;
            trial = null;
            Disable();
            SetComparisonControls();
            if (result != null && result.Complete)
            {
                history.LastTrial = DateTime.Now.ToString("MM-dd HH:mm") + "  " + History.Platforms[history.Platform] + "   " + result.Summary();
                Persist();
                Navigate(2);
            }
            Toast(message);
        }
        void CompareStep(Sample s)
        {
            if (!trial.Add(s)) return;
            if (trial.Complete) { EndComparison("对比完成，已恢复常规模式。结果只反映本次参考线路。"); return; }
            if (!trial.Boost) { Disable(); return; }
            Enable(false);
            if (!mode.Active || (trial.Mode != null && mode.Mode != trial.Mode))
            {
                EndComparison("两轮使用的 Wi-Fi 设置无法保持一致，已停止对比。");
                return;
            }
            trial.Mode = mode.Mode;
        }

        public void Accept(Sample s)
        {
            if (closed || s.Target != history.Target || s.Time < ignoreBefore) return;
            bool changed = link.Key != s.Link.Key;
            bool gap = samples.Count > 0 && (s.Time - samples.Last().Time).TotalSeconds > 12;
            if (trial!=null && (changed || gap || (!link.Game && s.Link.Game && history.Auto)))
                EndComparison("游戏或网络状态改变，已停止本次对比。");
            if (changed || gap || samples.Count >= 14400)
            {
                Finish();
                ignoreBefore = DateTime.MinValue;
            }
            if (s.Refreshed || changed || gap)
            {
                if (link.Id != s.Link.Id || !s.Link.Game) { skipGame = false; failure = false; }
                link = s.Link;
                if (mode.Active && (!link.Wifi || mode.Adapter != link.Id || !mode.StillActive() || (autoStarted && !link.Game)))
                {
                    if (trial!=null) EndComparison("无线连接状态改变，已停止对比。");
                    else Disable();
                    Toast("连接或游戏状态有变化，已结束本次 Wi-Fi 优化。");
                }
                if (run && trial==null && link.Game && link.Wifi && history.Auto && !skipGame && !failure && !mode.Active) Enable(true);
                RenderMode();
                Label("GameState",link.Game ? "CS2 运行中" : "CS2 未运行",link.Game ? mint : muted);
                C<System.Windows.Shapes.Ellipse>("GameLamp").Fill = Ink(link.Game ? mint : "#728299");
                Label("RouteDetail","参考流量经 " + link.Route);
                Label("RouteAdvice",link.Tunnel ?
                    "检测到参考点经过其他网络接口。游戏可能走不同线路。请在非对局时对比线路，避免中途切换导致掉线。" :
                    "仅探测公共参考点。校园网可能限制 Ping 或降低其优先级，请用游戏内遥测确认真实体验。");
            }
            if (s.Time >= ignoreBefore)
            {
                samples.Add(s);
                if (trial!=null) CompareStep(s);
            }
            Update();
        }
        void Enable(bool automatic)
        {
            if (!link.Wifi || !run) return;
            string previousMode = mode.Mode;
            mode.Start(link.Id);
            if (mode.Active)
            {
                Finish(previousMode);
                autoStarted = automatic || (history.Auto && link.Game);
                failure = false;
                Toast(mode.Streaming && mode.ScansPaused ? "已启用两项 Wi-Fi 设置，结束模式或退出工具即可恢复。" : "已启用网卡支持的项目，另一项未生效。");
            }
            else
            {
                failure = true;
                Toast("系统未接受 Wi-Fi 请求。请确认无线网卡已连接并允许这些设置。");
            }
            RenderMode();
            Update();
        }
        void Disable()
        {
            Finish();
            mode.Stop();
            failure = autoStarted = false;
            RenderMode();
            Update();
        }
        void RenderMode()
        {
            bool active = mode.Active, wifi = link.Wifi;
            var button = C<Button>("Mode");
            button.IsEnabled = trial==null && (wifi || active);
            C<Button>("Compare").IsEnabled = trial!=null || (wifi && !active);
            button.Background = Ink(active ? "#23423F" : mint);
            button.Foreground = Ink(active ? mint : "#062C24");
            C<System.Windows.Shapes.Path>("Bolt").Fill = button.Foreground;
            Label("ModeText",active ? "结束游戏模式" : (wifi ? "开启游戏模式" : "等待 Wi-Fi 连接"));
            Label("ModeState", active ? (mode.ScansPaused && mode.Streaming ? "已开启" : "部分开启") : (failure ? "未生效" : "未开启"),
                active ? mint : (failure ? warn : muted));
            string off = !wifi ? "不可用" : "未启用";
            Label("Scan",mode.ScansPaused ? "已暂停" : (failure || active ? "未生效 · "+mode.ScanError : off), mode.ScansPaused ? mint : muted);
            Label("Stream",mode.Streaming ? "已请求" : (failure || active ? "未生效 · "+mode.StreamError : off), mode.Streaming ? mint : muted);
            Label("ModeHint", !wifi ? "有线网络无需开启 Wi-Fi 模式。" :
                (active ? "移动位置前请关闭，退出工具自动恢复。" : "适合固定位置，退出工具自动恢复。"));
        }

        static string Speed(double rate)
        {
            if (rate < 0) return "— KB/s";
            if (rate < 1) return Math.Round(rate * 1000).ToString() + " KB/s";
            return rate.ToString("0.##") + " MB/s";
        }
        void Update()
        {
            if (closed || Root.WindowState == WindowState.Minimized) return;
            var last = samples.LastOrDefault();
            var elapsed = last==null ? TimeSpan.Zero : last.Time-samples[0].Time;
            Label("Elapsed",elapsed.ToString(elapsed.TotalHours >= 1 ? @"hh\:mm\:ss" : @"mm\:ss"));
            C<Button>("Save").IsEnabled = samples.Count>=10 && trial==null;
            if (trial!=null) Label("ModeHint",trial.Progress,mint);
            else C<TextBlock>("ModeHint").Foreground=Ink(muted);
            if (page != 0) return;
            var visible = last == null ? new List<Sample>() : samples.Skip(Math.Max(0,samples.Count-span))
                .Where(p => (last.Time-p.Time).TotalSeconds <= span).ToList();
            var wan = new Stats(visible.Select(p => p.Wan));
            var edge = new Stats(visible.Select(p => p.Edge));
            Label("Ping",Stats.Ms(wan.Current));
            Label("PingNote",wan.Current == -1 ? "本次探测未响应" : "中位 " + Stats.Ms(wan.Median) + "   ·   P95 " + Stats.Ms(wan.High) + " ms");
            Label("Jitter",Stats.One(wan.Jitter));
            Label("JitterNote","最高延迟  " + Stats.Ms(wan.Peak) + " ms");
            Label("Loss",Stats.One(wan.Loss));
            Label("LossNote",wan.Lost + " 次未响应  /  " + wan.Sent + " 次");
            Label("Edge",Stats.Ms(edge.Current));
            Label("WifiNote",link.Display + (link.Signal >= 0 ? "   ·   信号 " + link.Signal + "%" : (edge.Current == -1 ? "   ·   未响应" : "")));
            Label("Download",Speed(last==null ? -1 : last.Down));
            Label("Upload",Speed(last==null ? -1 : last.Up));
            Label("Route",Sampler.Destinations[history.Target] + "   ·   " + link.Route);
            var advice = Advice.Evaluate(visible,edge,wan);
            Label("AdviceTitle",advice.Heading,advice.Color);
            Label("AdviceDetail",advice.Detail);
            var brush = Ink(advice.Color);
            C<System.Windows.Shapes.Path>("AdviceMark").Stroke = brush;
            C<Border>("AdviceBox").Background = Ink("#20" + advice.Color.Substring(1));
            plot.Show(visible,span);
        }
        void Finish(string previousMode = null)
        {
            if (samples.Count >= 10)
            {
                history.Insert(History.Summarize(samples,history.Platform,previousMode ?? mode.Mode));
                Persist();
                if (page == 2 && !closed) Populate();
            }
            samples.Clear();
            ignoreBefore = DateTime.Now;
        }
        void Persist()
        {
            writeFailed = !history.Write();
            if (writeFailed) Toast("本地保存失败，记录可从「监测记录」导出。");
        }
        Grid Line(string[] texts,bool header)
        {
            var g = new Grid { Height = header ? 39 : 46, Margin = new Thickness(12,0,0,0) };
            int[] widths = { 128,94,95,72,80,76,73,90,94 };
            for (int i=0; i<texts.Length; i++)
            {
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(widths[i]) });
                var t = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Text = texts[i], FontSize = 13,
                    TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Ink(header ? muted : (i==5 ? mint : "#DCE6F2")) };
                Grid.SetColumn(t,i); g.Children.Add(t);
            }
            return g;
        }
        void Populate()
        {
            Label("Summary", String.IsNullOrEmpty(history.LastTrial) ? defaultSummary : history.LastTrial.Replace("　·　外网 P95", "\n外网 P95"),
                String.IsNullOrEmpty(history.LastTrial) ? muted : mint);
            var panel = C<StackPanel>("TableRows");
            panel.Children.Clear();
            bool any = history.Rows.Count != 0;
            Visible("Empty", !any);
            C<Button>("Export").IsEnabled = any;
            C<Button>("Clear").IsEnabled = any && trial==null;
            int index = 0;
            foreach (var r in history.Rows)
            {
                var g = Line(new [] {r[0].Length == 19 ? r[0].Substring(5) : r[0],r[1],r[2],r[5],r[6],r[7],r[8],r[9]=="—" ? "—" : r[9]+"%",r[10]},false);
                var b = new Border { BorderBrush = Ink("#253140"), BorderThickness = new Thickness(0,0,0,1), Child = g,
                    Background = Ink(index++%2==0 ? clear : "#111A26"), ToolTip = r[0]+"   ·   "+r[3]+"   ·   "+r[4]+"   ·   网关未响应 "+r[11]+"%" };
                panel.Children.Add(b);
            }
        }
        void Export()
        {
            var dialog = new SaveFileDialog { Title="导出监测记录", Filter="CSV 表格 (*.csv)|*.csv", FileName="稳线-"+DateTime.Now.ToString("yyyyMMdd-HHmm")+".csv" };
            if (dialog.ShowDialog(Root)!=true) return;
            try { History.Export(dialog.FileName,history.Rows); Toast("已导出 " + history.Rows.Count + " 段监测记录。"); }
            catch (Exception) { Toast("导出失败，请检查文件是否已被打开，或换一个位置保存。"); }
        }
        void ClearData()
        {
            if (MessageBox.Show(Root,"清空本机保存的所有监测记录？正在采样的分段会保留。","稳线",
                MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No) != MessageBoxResult.Yes) return;
            history.LastTrial = null;
            history.Rows.Clear(); Persist(); Populate();
        }
        public void Dispose()
        {
            if (closed) return;
            closed = true;
            stop.Cancel(); toastTimer.Stop();
            try { Finish(); }
            finally { mode.Dispose(); }
        }
    }
}
