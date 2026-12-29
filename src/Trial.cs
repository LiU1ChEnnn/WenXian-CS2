using System;
using System.Collections.Generic;
using System.Linq;

namespace WenXian
{
    internal sealed class Trial
    {
        const int Size = 30;
        readonly List<Sample> normal = new List<Sample>(), enabled = new List<Sample>();
        public int Count { get { return normal.Count + enabled.Count; } }
        public int Round { get { return Count / Size; } }
        public bool Complete { get { return Count >= Size * 4; } }
        public bool Boost { get { return Round % 2 == 1; } }
        public string Mode;
        public bool Add(Sample p)
        {
            (Boost ? enabled : normal).Add(p);
            return Count % Size == 0;
        }
        public string Progress
        {
            get
            {
                return "第 " + (Round+1) + "/4 轮  ·  " + (Boost ? Mode : "常规模式") +
                    "  ·  剩余 " + (120-Count) + " 次";
            }
        }
        public string Summary()
        {
            // Break the jitter calculation at the gap between the two non-contiguous rounds.
            Func<List<Sample>, Stats> aggregate = set => new Stats(set.Take(Size).Select(x=>x.Wan)
                .Concat(new[] {-2}).Concat(set.Skip(Size).Select(x=>x.Wan)));
            var a = aggregate(normal);
            var b = aggregate(enabled);
            var ga = new Stats(normal.Select(x=>x.Edge));
            var gb = new Stats(enabled.Select(x=>x.Edge));
            string verdict;
            if (a.Valid < 40 || b.Valid < 40) verdict="有效响应不足";
            else if (b.Lost - a.Lost >= 3 || b.High > a.High*1.15+4 || b.Jitter > a.Jitter*1.2+3)
                verdict="没有一致改善";
            else if (a.High - b.High >= Math.Max(5, a.High*.12) && b.Lost <= a.Lost+1 && b.Jitter <= a.Jitter + 1)
                verdict=b.Lost>a.Lost ? "高延迟下降，未响应增加" : "本轮高延迟有所下降";
            else verdict="本轮效果不明显";
            return "常规 → " + Mode + "　" + verdict + "　·　外网 P95 " + Stats.Ms(a.High) + " → " + Stats.Ms(b.High)
                + " ms　·　抖动 " + Stats.One(a.Jitter) + " → " + Stats.One(b.Jitter)
                + " ms　·　未响应 " + Stats.One(a.Loss) + "% → " + Stats.One(b.Loss)
                + "%　·　网关 P95 " + Stats.Ms(ga.High) + " → " + Stats.Ms(gb.High) + " ms";
        }
    }
}
