using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace WenXian
{
    internal sealed class Plot : FrameworkElement
    {
        List<Sample> points = new List<Sample>();
        int seconds = 60;
        readonly Brush mint = Ink("#51E3BC"), blue = Ink("#75ACFF"), muted = Ink("#95A5BB"),
            line = Ink("#2B3646"), orange = Ink("#FFAD61");
        static Brush Ink(string color)
        {
            var b = (Brush)new BrushConverter().ConvertFromString(color);
            b.Freeze();
            return b;
        }
        public void Show(List<Sample> list, int span)
        {
            points = list;
            seconds = span;
            InvalidateVisual();
        }
        void Label(DrawingContext dc, string text, double x, double y, double align)
        {
            var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 12, muted, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(formatted, new Point(x - align * formatted.Width, y));
        }
        protected override void OnRender(DrawingContext dc)
        {
            double left = 43, right = ActualWidth - 7, top = 10, low = ActualHeight - 27;
            if (right <= left || low <= top) return;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0,0,ActualWidth,ActualHeight));
            int peak = points.Count == 0 ? 0 : points.Max(p => Math.Max(p.Wan, p.Edge));
            int step = new [] {10,15,20,25,30,40,50,75,100,150,200,250,500,1000}.FirstOrDefault(n => n * 4 >= peak);
            if (step == 0) step = (int)Math.Ceiling(peak / 4000.0) * 1000;
            var pen = new Pen(line, 1);
            for (int i = 0; i <= 4; i++)
            {
                double y = low - (low - top) * i / 4;
                Label(dc, (i*step).ToString(), left - 12, y - 8, 1);
                dc.DrawLine(pen, new Point(left, y), new Point(right, y));
                double x = left + (right-left) * i / 4;
                Label(dc, i==4 ? "0 s" : "−" + ((4-i)*seconds/4) + " s", x, low+6, i == 4 ? 1 : i == 0 ? 0 : .5);
            }
            if (points.Count == 0) return;
            DateTime last = points.Last().Time;
            Func<Sample,double> horizontal = s => Math.Max(left, Math.Min(right,right-(last-s.Time).TotalSeconds*(right-left)/seconds));
            Func<int,double> vertical = ms => low - (low-top) * ms / (step*4.0);
            foreach (var p in points)
                if (p.Wan == -1) dc.DrawEllipse(orange,null,new Point(horizontal(p), top),1.8,1.8);
            Series(dc, horizontal, vertical, low, s=>s.Wan, mint, true);
            Series(dc, horizontal, vertical, low, s=>s.Edge, blue, false);
        }
        void Series(DrawingContext dc, Func<Sample,double> x, Func<int,double> y, double low, Func<Sample,int> value, Brush brush, bool fill)
        {
            var pen = new Pen(brush, 1.85) { LineJoin=PenLineJoin.Round, StartLineCap=PenLineCap.Round, EndLineCap=PenLineCap.Round };
            var area = new LinearGradientBrush(Color.FromArgb(54,81,227,188), Color.FromArgb(0,81,227,188), 90);
            int i = 0;
            while (i < points.Count)
            {
                if (value(points[i]) < 0) { i++; continue; }
                Point a = new Point(x(points[i]), y(value(points[i]))), b = a;
                int start = i++;
                var g = new StreamGeometry();
                using (var c = g.Open())
                {
                    c.BeginFigure(a,fill,false);
                    while (i < points.Count && value(points[i]) >= 0 && (points[i].Time-points[i-1].Time).TotalSeconds < 2.5)
                    {
                        b = new Point(x(points[i]), y(value(points[i])));
                        c.LineTo(b,true,false);
                        i++;
                    }
                    if (fill)
                    {
                        c.LineTo(new Point(b.X,low),false,false);
                        c.LineTo(new Point(a.X,low),false,false);
                    }
                }
                g.Freeze();
                dc.DrawGeometry(fill ? area : null,pen,g);
                if (i == points.Count || start == i-1)
                {
                    if (i == points.Count)
                    {
                        dc.PushOpacity(.18);
                        dc.DrawEllipse(brush,null,b,7,7);
                        dc.Pop();
                    }
                    var r = i == points.Count ? 3.3 : 1.8;
                    dc.DrawEllipse(brush,null,b,r,r);
                }
            }
        }
    }
}
