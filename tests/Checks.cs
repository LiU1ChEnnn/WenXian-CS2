using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls;

namespace WenXian
{
    class Checks
    {
        static int count;
        static void Check(bool value,string label)
        {
            if(!value) throw new Exception("Failed: "+label);
            Console.WriteLine("OK "+label);
            count++;
        }
        static void Click(Desk d,string name) { d.C<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
        public static void Shot(Desk d,string name)
        {
            var ui = (FrameworkElement)d.Root.Content;
            var box = new Size(1020,710);
            ui.Measure(box); ui.Arrange(new Rect(box)); ui.UpdateLayout();
            RenderTargetBitmap bmp = new RenderTargetBitmap(1020,710,96,96,PixelFormats.Pbgra32);
            bmp.Render(ui);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using (var file = File.Create("tests/"+name+".png")) encoder.Save(file);
        }
        [STAThread]
        static int Main()
        {
            try
            {
                var app = new Application();
                var test = new Stats(new [] {10,20,-1,90,100,-2,75});
                Check(test.Sent==6 && test.Valid==5 && test.Lost==1 && test.Median==75 && test.High==100,"statistics");
                Check(test.Jitter==10 && Stats.One(test.Loss)=="16.7","timeouts excluded from jitter");
                var empty = new Stats(new int[0]);
                Check(empty.Loss==-1 && empty.Jitter==-1 && empty.High==-1,"empty values");
                Check(new Stats(new[] {4,2,6,10}).Median==5,"even median");
                var trial=new Trial {Mode="游戏模式"};
                for(int i=0;i<120;i++)
                {
                    bool boost=(i/30)%2==1;
                    var sample=new Sample {Edge=5,Wan=(boost ? 19 : 56) + (i>=60 ? 8 : 0)};
                    if (trial.Boost!=boost || trial.Add(sample)!=(i%30==29)) throw new Exception("bad round");
                }
                Check(trial.Complete && trial.Summary().Contains("有所下降") && trial.Summary().Contains("抖动 0 → 0"),"A/B comparison, no jitter across gaps");
                string path = Path.Combine(Path.GetTempPath(),"wenxian-test-"+Guid.NewGuid()+".tsv");
                var state = new History(path);
                var info = new Link {Wifi=true,Via="Wi-Fi",Tunnel=false,Signal=93,Band="5 GHz",Gateway="192.0.2.1",Id=Guid.NewGuid()};
                var start=DateTime.Now.AddSeconds(-61);
                var samples=Enumerable.Range(0,60).Select(i=>new Sample {Time=start.AddSeconds(i), Link=info, Target=0,
                    Edge = i==25 ? 51 : i==43 ? 64 : i%12+3, Wan=i==25 ? 83 : i==43 ? 102 : 22+i%15+i%6,
                    Down=.167, Up=.023, Refreshed=i%5==0}).ToList();
                var row=History.Summarize(samples,1,"常规");
                state.Insert(row);
                state.LastTrial=trial.Summary();
                Check(state.Write() && new History(path).Rows.First().SequenceEqual(row) && new History(path).LastTrial==state.LastTrial,"history round trip");
                File.Delete(path);
                state=new History(null);
                row[4]="=1+1";
                History.Export(path,new [] {row});
                Check(File.ReadAllText(path).Contains("'=1+1"),"CSV escapes formulas");
                File.Delete(path);
                using (var d = new Desk(state,false))
                {
                    foreach(var s in samples) d.Accept(s);
                    Check(d.C<TextBlock>("Ping").Text==samples.Last().Wan.ToString(),"current ping");
                    Check(d.C<TextBlock>("AdviceTitle").Text.Contains("同时波动"),"gateway and reference spikes");
                    Check(d.C<Button>("Save").IsEnabled,"save segment enabled");
                    Shot(d,"live");
                    Click(d,"Range1");
                    Shot(d,"five");
                    Click(d,"Nav1");
                    Shot(d,"tune");
                    Click(d,"Nav2");
                    Shot(d,"empty");
                    Click(d,"Save");
                    Check(state.Rows.Count==1 && state.Rows[0][5]=="60","save segment");
                    d.C<Border>("Toast").Visibility=Visibility.Collapsed;
                    Shot(d,"history");
                    state.LastTrial="12-28 22:00  完美世界   "+trial.Summary();
                    Click(d,"Nav2");
                    Check(d.C<TextBlock>("Summary").Text.Contains("\n外网 P95"),"comparison heading");
                    Shot(d,"comparison");
                    for (int n=0; n<4; n++)
                    {
                        Click(d,"P"+n);
                        Check(state.Platform==n && d.C<TextBlock>("PlatformTitle").Text.Contains(History.Platforms[n]),"platform "+n);
                    }
                    Click(d,"D1");
                    Check(state.Target==1,"target change");
                    Click(d,"Nav0");
                    var noResponse=new Sample {Link=info,Time=DateTime.Now.AddSeconds(3),Target=1,Edge=-1,Wan=-1};
                    for(int j=0;j<12;j++) d.Accept(noResponse);
                    Check(d.C<TextBlock>("Loss").Text=="100" && d.C<TextBlock>("AdviceTitle").Text.Contains("没有响应"),"both unresponsive");
                    d.C<Border>("Toast").Visibility=Visibility.Collapsed;
                    Shot(d,"unresponsive");
                }
                Check(state.Rows.Count==2,"save on exit");
                for (int n=0;n<70;n++) state.Insert(row);
                Check(state.Rows.Count==50,"history bound");
                Console.WriteLine("Passed "+count+" checks");
                app.Shutdown();
                return 0;
            }
            catch (Exception e) { Console.WriteLine(e.ToString()); return 1; }
        }
    }
}
