using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace StockFloat
{
    public class RecommendItem
    {
        public string Symbol;
        public string Code;
        public string Name;
        public double Price;
        public double PrevClose;
        public double Open;
        public double High;
        public double Low;
        public double Percent;
        public double AmountWan;      // 成交额(万元)
        public double TurnoverRate;   // 换手率(%)
        public double PeRatio;        // 动态市盈率
        public double FloatCapYi;     // 流通市值(亿)
        public double Ma5;
        public double Ma10;
        public double Ma20;
        public int Score;             // 0..99
        public string Tag;            // 多头回踩 / 温和启动 / 低位企稳 / 均线支撑
        public string EntryZone;      // e.g. "17.80 ~ 18.35"
        public string StopLoss;       // e.g. "16.90 (-5.2%)"
        public string Reason;         // 筛选依据摘要
        public StockQuote Quote;
    }

    public static class RecommendService
    {
        public static async Task<List<RecommendItem>> ScreenAsync(
            double maxPrice,
            IEnumerable<StockQuote> watchlistQuotes,
            bool watchlistOnly,
            StrategyParams brainParams = null)
        {
            var sp = brainParams ?? new StrategyParams();
            List<RecommendItem> rawCandidates;
            if (watchlistOnly)
            {
                rawCandidates = BuildFromWatchlist(watchlistQuotes, maxPrice);
            }
            else
            {
                rawCandidates = await FetchMarketCandidatesAsync(maxPrice).ConfigureAwait(false);
                if (rawCandidates.Count == 0 && watchlistQuotes != null)
                    rawCandidates = BuildFromWatchlist(watchlistQuotes, maxPrice);
            }

            if (rawCandidates.Count == 0) return new List<RecommendItem>();

            // Pre-score using intraday snapshot to pick top 16 for K-line technical enrichment
            foreach (var item in rawCandidates)
                item.Score = ComputeBaseScore(item, sp);

            var topPool = rawCandidates
                .OrderByDescending(x => x.Score)
                .ThenByDescending(x => x.AmountWan)
                .Take(16)
                .ToList();

            // Fetch 25-day K-lines in parallel (capped concurrency = 6) for real MA5/MA10/MA20 evaluation
            using (var sem = new SemaphoreSlim(6))
            {
                var tasks = topPool.Select(async item =>
                {
                    await sem.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        var bars = await QuoteService.FetchDailyKLineAsync(item.Symbol, 25).ConfigureAwait(false);
                        EvaluateTechnicals(item, bars, sp);
                    }
                    catch
                    {
                        EvaluateTechnicals(item, null, sp);
                    }
                    finally
                    {
                        sem.Release();
                    }
                }).ToArray();
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }

            return topPool
                .OrderByDescending(x => x.Score)
                .ThenByDescending(x => x.AmountWan)
                .Take(12)
                .ToList();
        }

        private static List<RecommendItem> BuildFromWatchlist(IEnumerable<StockQuote> quotes, double maxPrice)
        {
            var list = new List<RecommendItem>();
            if (quotes == null) return list;
            foreach (var q in quotes)
            {
                if (q == null || !q.Loaded) continue;
                if (!QuoteService.IsAShareStock(q.Symbol)) continue;
                if (q.Price < 2.0 || q.Price > maxPrice) continue;
                if (IsExcludedName(q.Name)) continue;
                if (q.Percent >= 9.5 || q.Percent <= -8.8) continue;

                list.Add(new RecommendItem
                {
                    Symbol = q.Symbol,
                    Code = q.Code,
                    Name = q.Name,
                    Price = q.Price,
                    PrevClose = q.PrevClose,
                    Open = q.Open,
                    High = q.High,
                    Low = q.Low,
                    Percent = q.Percent,
                    AmountWan = q.AmountWan,
                    TurnoverRate = q.TurnoverRate,
                    PeRatio = q.PeRatio,
                    FloatCapYi = q.FloatCapYi,
                    Quote = q
                });
            }
            return list;
        }

        private static async Task<List<RecommendItem>> FetchMarketCandidatesAsync(double maxPrice)
        {
            var list = new List<RecommendItem>();
            // Top 180 most active A-shares by turnover amount (ensures high liquidity & real institutional participation)
            string url = "https://push2.eastmoney.com/api/qt/clist/get" +
                "?pn=1&pz=180&po=1&np=1&fltt=2&invt=2&fid=f6" +
                "&fs=m:0+t:6,m:0+t:80,m:1+t:2,m:1+t:23" +
                "&fields=f12,f13,f14,f2,f3,f6,f8,f9,f15,f16,f17,f18,f21";

            string json = await Task.Run(() => DownloadUtf8(url)).ConfigureAwait(false);
            if (string.IsNullOrEmpty(json)) return list;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match obj in Regex.Matches(json, "\\{[^{}]+\\}"))
            {
                string block = obj.Value;
                string code = ExtractJsonString(block, "f12");
                if (string.IsNullOrEmpty(code) || code.Length != 6) continue;
                int market = (int)ExtractJsonDouble(block, "f13");
                string prefix = market == 1 ? "sh" : "sz";
                string sym = prefix + code;
                if (!seen.Add(sym)) continue;

                string name = ExtractJsonString(block, "f14");
                if (IsExcludedName(name)) continue;

                double price = ExtractJsonDouble(block, "f2");
                if (price < 2.0 || price > maxPrice) continue;

                double pct = ExtractJsonDouble(block, "f3");
                // Avoid limit-up locked (can't enter) or limit-down falling knife
                if (pct >= 9.5 || pct <= -8.5) continue;

                double amountYuan = ExtractJsonDouble(block, "f6");
                double amountWan = amountYuan / 10000.0;
                if (amountWan < 10000.0) continue; // 成交额 >= 1亿

                double turnover = ExtractJsonDouble(block, "f8");
                double pe = ExtractJsonDouble(block, "f9");
                double high = ExtractJsonDouble(block, "f15");
                double low = ExtractJsonDouble(block, "f16");
                double open = ExtractJsonDouble(block, "f17");
                double prev = ExtractJsonDouble(block, "f18");
                double floatCapYi = ExtractJsonDouble(block, "f21") / 100000000.0;
                if (floatCapYi > 0 && floatCapYi < 25.0) continue; // 剔除过小盘波动标的

                list.Add(new RecommendItem
                {
                    Symbol = sym,
                    Code = code,
                    Name = name,
                    Price = price,
                    PrevClose = prev,
                    Open = open,
                    High = high,
                    Low = low,
                    Percent = pct,
                    AmountWan = amountWan,
                    TurnoverRate = turnover,
                    PeRatio = pe,
                    FloatCapYi = floatCapYi,
                    Quote = new StockQuote
                    {
                        Symbol = sym,
                        Code = code,
                        Name = name,
                        Price = price,
                        PrevClose = prev,
                        Open = open,
                        High = high,
                        Low = low,
                        Change = prev > 0 ? price - prev : 0,
                        Percent = pct,
                        AmountWan = amountWan,
                        TurnoverRate = turnover,
                        PeRatio = pe,
                        FloatCapYi = floatCapYi,
                        Loaded = true
                    }
                });
            }
            return list;
        }

        private static int ComputeBaseScore(RecommendItem x, StrategyParams sp)
        {
            double score = 20.0;

            // Momentum & intraday support weighted by evolved WMomentum
            double momPts = 0;
            if (x.Percent >= -1.8 && x.Percent <= 4.2) momPts += 16;
            else if (x.Percent > 4.2 && x.Percent <= 6.5) momPts += 9;
            else if (x.Percent >= -4.0 && x.Percent < -1.8) momPts += 10;
            if (x.Open > 0 && x.Price >= x.Open) momPts += 5;
            score += momPts * sp.WMomentum;

            // Turnover & liquidity weighted by evolved WLiquidity
            double liqPts = 0;
            if (x.TurnoverRate >= 2.2 && x.TurnoverRate <= 11.0) liqPts += 11;
            else if (x.TurnoverRate > 1.2 && x.TurnoverRate <= 16.0) liqPts += 6;
            else if (x.TurnoverRate > 22.0) liqPts -= 6;
            if (x.AmountWan >= 60000) liqPts += 7;
            else if (x.AmountWan >= 25000) liqPts += 5;
            else if (x.AmountWan >= 10000) liqPts += 3;
            score += liqPts * sp.WLiquidity;

            // Valuation & cap stability weighted by evolved WValuation
            double valPts = 0;
            if (x.PeRatio > 0 && x.PeRatio <= 35) valPts += 12;
            else if (x.PeRatio > 35 && x.PeRatio <= 65) valPts += 6;
            else if (x.PeRatio > 150 || x.PeRatio < 0) valPts -= 4;
            if (x.FloatCapYi >= 80) valPts += 6;
            else if (x.FloatCapYi >= 40) valPts += 4;
            score += valPts * sp.WValuation;

            return (int)Math.Round(score);
        }

        private static void EvaluateTechnicals(RecommendItem x, List<KLineBar> bars, StrategyParams sp)
        {
            double score = ComputeBaseScore(x, sp);
            var reasons = new List<string>();
            string tag = "关注观察";

            if (bars != null && bars.Count >= 10)
            {
                int n = bars.Count;
                double ma5 = CalcMa(bars, n, 5);
                double ma10 = CalcMa(bars, n, 10);
                double ma20 = CalcMa(bars, n, Math.Min(20, n));
                double high20 = bars.Skip(Math.Max(0, n - 20)).Max(b => b.High);

                x.Ma5 = ma5;
                x.Ma10 = ma10;
                x.Ma20 = ma20;

                double distMa10 = ma10 > 0 ? (x.Price - ma10) / ma10 * 100.0 : 0;
                double distMa20 = ma20 > 0 ? (x.Price - ma20) / ma20 * 100.0 : 0;
                double drawdown = high20 > 0 ? (high20 - x.Price) / high20 * 100.0 : 0;

                if (ma10 >= ma20 * 0.995 && distMa10 >= -2.5 && distMa10 <= 3.0)
                {
                    score += 14.0 * sp.WPullback;
                    tag = "多头回踩";
                    reasons.Add("多头回踩MA10(" + ma10.ToString("F2") + ")");
                }
                else if (x.Price >= ma5 && ma5 >= ma10 && x.Percent >= 0.8 && x.Percent <= 5.5 && distMa20 <= 11.0)
                {
                    score += 12.0 * sp.WBreakout;
                    tag = "温和启动";
                    reasons.Add("站上MA5/MA10温和放量");
                }
                else if (drawdown >= 10.0 && drawdown <= 30.0 && x.Percent >= -1.8 && (x.Open <= 0 || x.Price >= x.Open * 0.995))
                {
                    score += 10.0 * sp.WRebound;
                    tag = "低位企稳";
                    reasons.Add("20日回调" + drawdown.ToString("F0") + "%企稳");
                }
                else if (Math.Abs(distMa20) <= 3.0)
                {
                    score += 9.0 * sp.WSupport;
                    tag = "均线支撑";
                    reasons.Add("贴近MA20(" + ma20.ToString("F2") + ")支撑");
                }
                else if (distMa20 > 18.0)
                {
                    score -= 10.0;
                    tag = "短期偏高";
                    reasons.Add("乖离MA20偏大，防追高");
                }
                else
                {
                    tag = "震荡蓄势";
                    reasons.Add("MA20(" + ma20.ToString("F2") + ")附近震荡");
                }

                double support = ma10 > 0 ? Math.Min(x.Price, ma10) : x.Price * 0.98;
                double entryLow = Math.Max(x.Price * 0.965, support * 0.992);
                double entryHigh = x.Price * 1.008;
                if (entryLow > entryHigh) entryLow = x.Price * 0.985;
                x.EntryZone = entryLow.ToString("F2") + "~" + entryHigh.ToString("F2");

                double slMult = 1.0 + sp.StopLossPct / 100.0;
                double stopBase = ma20 > 0 && ma20 < x.Price * 0.985
                    ? Math.Max(x.Price * slMult, ma20 * 0.98)
                    : x.Price * slMult;
                double stopPct = x.Price > 0 ? (stopBase - x.Price) / x.Price * 100.0 : sp.StopLossPct;
                x.StopLoss = stopBase.ToString("F2") + " (" + stopPct.ToString("F1") + "%)";
            }
            else
            {
                double slMult = 1.0 + sp.StopLossPct / 100.0;
                tag = x.Percent >= 0 ? "活跃关注" : "回调观察";
                x.EntryZone = (x.Price * 0.985).ToString("F2") + "~" + (x.Price * 1.005).ToString("F2");
                x.StopLoss = (x.Price * slMult).ToString("F2") + " (" + sp.StopLossPct.ToString("F1") + "%)";
            }

            if (x.TurnoverRate > 0) reasons.Add("换手" + x.TurnoverRate.ToString("F1") + "%");
            if (x.AmountWan >= 10000) reasons.Add("成交" + (x.AmountWan / 10000.0).ToString("F1") + "亿");
            else if (x.AmountWan > 0) reasons.Add("成交" + x.AmountWan.ToString("F0") + "万");
            if (x.PeRatio > 0 && x.PeRatio < 200) reasons.Add("PE " + x.PeRatio.ToString("F1"));

            x.Score = Math.Max(40, Math.Min(98, (int)Math.Round(score)));
            x.Tag = tag;
            x.Reason = string.Join(" · ", reasons);
        }

        private static double CalcMa(List<KLineBar> bars, int count, int period)
        {
            int take = Math.Min(count, period);
            if (take <= 0) return 0;
            double sum = 0;
            for (int i = count - take; i < count; i++) sum += bars[i].Close;
            return sum / take;
        }

        private static bool IsExcludedName(string name)
        {
            if (string.IsNullOrEmpty(name)) return true;
            string u = name.ToUpperInvariant();
            return u.Contains("ST") || u.Contains("退") || u.StartsWith("N") || u.StartsWith("C");
        }

        private static string ExtractJsonString(string obj, string key)
        {
            var m = Regex.Match(obj, "\"" + key + "\":\"([^\"]*)\"");
            return m.Success ? m.Groups[1].Value : "";
        }

        private static double ExtractJsonDouble(string obj, string key)
        {
            var m = Regex.Match(obj, "\"" + key + "\":(-?[0-9]+(?:\\.[0-9]+)?)");
            double v;
            return m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out v) ? v : 0.0;
        }

        private static string DownloadUtf8(string url)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.Timeout = 7000;
                req.ReadWriteTimeout = 7000;
                req.UserAgent = "Mozilla/5.0";
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var stream = resp.GetResponseStream())
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                    return reader.ReadToEnd();
            }
            catch
            {
                return "";
            }
        }
    }
}
