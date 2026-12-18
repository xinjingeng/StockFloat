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
        public double VolumeRatio;    // 量比
        public double PeRatio;        // 动态市盈率
        public double FloatCapYi;     // 流通市值(亿)
        public double Ma5;
        public double Ma10;
        public double Ma20;
        public int Score;             // 0..99
        public string Tag;            // 放量突破 / 强股回踩 / 短线反包 / 均线蓄势
        public string EntryZone;      // e.g. "17.80 ~ 18.35"
        public string StopLoss;       // e.g. "16.90 (-5.2%)"
        public string Reason;         // 筛选依据摘要
        public InstitutionalFlowInfo InstFlow;
        public StockQuote Quote;
        internal double PreviousHigh5;
        internal double Change3Days;
        internal double UncappedScore;
        internal string Review;
        internal bool Qualified;
        internal bool HasHistory;
        internal double[] Trend;
        internal Popularity Heat;
        internal double HeatBonus { get { return Heat == null ? 0 : Heat.Bonus; } }
    }

    internal sealed class ScreenSummary
    {
        internal int Scanned;
        internal int MinScore;
        internal bool Unavailable;
        internal bool HotQuotesIncomplete, HotOnlySource;
        internal HotLists Ranks;
        internal readonly HashSet<string> MarketSymbols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    public static class RecommendService
    {
        public static Task<List<RecommendItem>> ScreenAsync(
            double maxPrice,
            IEnumerable<StockQuote> watchlistQuotes,
            bool watchlistOnly,
            StrategyParams brainParams = null)
        {
            return ScreenCoreAsync(maxPrice, watchlistQuotes, watchlistOnly, brainParams, null);
        }

        // Presentation filters are independent of the simulation's entry rules.
        internal static async Task<List<RecommendItem>> ScreenCoreAsync(double maxPrice,
            IEnumerable<StockQuote> watchlistQuotes, bool watchlistOnly, StrategyParams brainParams,
            ScreenSummary summary)
        {
            var sp = brainParams ?? new StrategyParams();
            if (summary != null) summary.MinScore = sp.MinEntryScore;
            var rankTask = summary != null ? HotLists.FetchAsync() : null;
            List<RecommendItem> rawCandidates;
            if (watchlistOnly)
            {
                rawCandidates = BuildFromWatchlist(watchlistQuotes, maxPrice);
                if (summary != null && watchlistQuotes != null)
                {
                    summary.Scanned = watchlistQuotes.Count(q => q != null && q.Loaded);
                    summary.Unavailable = summary.Scanned == 0 && watchlistQuotes.Any();
                }
            }
            else
            {
                rawCandidates = await FetchMarketCandidatesAsync(maxPrice, summary).ConfigureAwait(false);
                if (summary == null && rawCandidates.Count == 0 && watchlistQuotes != null)
                    rawCandidates = BuildFromWatchlist(watchlistQuotes, maxPrice);
            }

            if (summary != null)
            {
                summary.Ranks = await rankTask.ConfigureAwait(false);
                if (!watchlistOnly)
                    await AddHotCandidatesAsync(rawCandidates, maxPrice, summary).ConfigureAwait(false);
                foreach (var item in rawCandidates)
                    summary.Ranks.Entries.TryGetValue(item.Symbol, out item.Heat);
            }
            if (rawCandidates.Count == 0) return new List<RecommendItem>();

            // Use a wider shortlist for the interactive panel; preserve the simulation pool.
            foreach (var item in rawCandidates)
                item.Score = ComputeBaseScore(item, sp);

            var topPool = rawCandidates
                .Where(x => summary == null || watchlistOnly || summary.HotOnlySource ||
                    summary.MarketSymbols.Contains(x.Symbol))
                .OrderByDescending(x => x.Score)
                .ThenByDescending(x => x.AmountWan)
                .Take(summary == null ? 16 : 32)
                .ToList();

            // Keep the original shortlist. Give up to ten other popular stocks the same data checks.
            if (summary != null)
            {
                var shortlisted = new HashSet<string>(topPool.Select(x => x.Symbol), StringComparer.OrdinalIgnoreCase);
                topPool.AddRange(rawCandidates.Where(x => x.Heat != null && !shortlisted.Contains(x.Symbol))
                    .OrderByDescending(x => x.Score + x.HeatBonus).ThenByDescending(x => x.HeatBonus).Take(10));
            }

            // Fetch fund flow and 25-day K-lines in parallel.
            var poolQuotes = new Dictionary<string, StockQuote>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in topPool)
            {
                if (it.Quote != null) poolQuotes[it.Symbol] = it.Quote;
            }
            var flowTask = QuoteService.FetchInstFlowAsync(topPool.Select(x => x.Symbol), poolQuotes);

            var klineMap = new Dictionary<string, List<KLineBar>>(StringComparer.OrdinalIgnoreCase);
            var klineLock = new object();
            using (var sem = new SemaphoreSlim(6))
            {
                var tasks = topPool.Select(async item =>
                {
                    await sem.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        var bars = await QuoteService.FetchDailyKLineAsync(item.Symbol, 25).ConfigureAwait(false);
                        lock (klineLock) klineMap[item.Symbol] = bars;
                    }
                    catch
                    {
                        lock (klineLock) klineMap[item.Symbol] = null;
                    }
                    finally
                    {
                        sem.Release();
                    }
                }).ToArray();
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }

            Dictionary<string, InstitutionalFlowInfo> flowMap = null;
            try { flowMap = await flowTask.ConfigureAwait(false); } catch { }

            foreach (var item in topPool)
            {
                InstitutionalFlowInfo fi = null;
                if (flowMap != null) flowMap.TryGetValue(item.Symbol, out fi);
                item.InstFlow = fi;
                List<KLineBar> bars = null;
                klineMap.TryGetValue(item.Symbol, out bars);
                EvaluateTechnicals(item, bars, sp, summary != null);
                if (summary != null) ReviewCandidate(item, bars, summary.MinScore);
            }

            if (summary != null)
            {
                return topPool.OrderByDescending(x => x.Qualified)
                    .ThenByDescending(x => x.HasHistory)
                    .ThenByDescending(x => x.Score + x.HeatBonus)
                    .ThenByDescending(x => x.UncappedScore)
                    .ThenByDescending(x => x.AmountWan).ToList();
            }

            return topPool
                .OrderByDescending(x => x.Score)
                .ThenByDescending(x => x.InstFlow != null ? x.InstFlow.BuyProb : 50)
                .ThenByDescending(x => x.AmountWan)
                .Take(12)
                .ToList();
        }

        private static async Task AddHotCandidatesAsync(List<RecommendItem> candidates, double maxPrice, ScreenSummary info)
        {
            var extra = info.Ranks.Entries.Keys.Where(s => !info.MarketSymbols.Contains(s)).ToList();
            if (extra.Count == 0) return;
            var quotes = await QuoteService.FetchQuotesAsync(extra).ConfigureAwait(false);
            var valid = quotes.Values.Where(q => q.Loaded && q.Price > 0 && extra.Contains(q.Symbol)).ToList();
            info.HotQuotesIncomplete = valid.Count < extra.Count;
            info.Scanned += valid.Count;
            if (info.Unavailable && valid.Count > 0)
            {
                info.HotOnlySource = true;
                info.Unavailable = false;
            }
            candidates.AddRange(BuildFromWatchlist(valid, maxPrice).Where(x =>
                x.Percent > -8.5 && x.AmountWan >= 10000 && (x.FloatCapYi <= 0 || x.FloatCapYi >= 25)));
        }

        internal static void ReviewCandidate(RecommendItem x, List<KLineBar> bars, int threshold)
        {
            x.Qualified = false;
            x.HasHistory = bars != null && bars.Count >= 20;
            if (!x.HasHistory)
            {
                x.Tag = "待核验";
                x.Review = "日K不足20根";
                x.EntryZone = x.StopLoss = null;
                return;
            }

            x.Trend = bars.Skip(bars.Count - 20).Select(b => b.Close).ToArray();
            var reasons = new List<string>();
            if (QuoteService.IsTradingTimeNow() && bars.Last().Date != DateTime.Now.ToString("yyyy-MM-dd"))
                reasons.Add("日K未更新");
            bool nearHigh = x.Tag == "放量突破" && x.Price <= x.PreviousHigh5;
            if (nearHigh) x.Tag = "接近前高";
            if (x.Tag == "短线过热" || x.Change3Days > 17.5) reasons.Add("涨幅偏高");
            else if (nearHigh) reasons.Add("未过" + x.PreviousHigh5.ToString("F2"));
            else if (x.Tag == "短线观察") reasons.Add("形态未确认");
            if (x.Open <= 0 || x.High < x.Price || x.Low <= 0 || x.Low > x.Price || x.PrevClose <= 0 ||
                x.AmountWan <= 0 || x.VolumeRatio <= 0 || x.TurnoverRate <= 0)
                reasons.Add("行情不全");
            else if ((x.High / x.Price - 1) * 100 > 2.8) reasons.Add("冲高回落");
            if (x.InstFlow == null || !x.InstFlow.HasFlowData) reasons.Add("缺资金数据");
            else if (x.InstFlow.MainNetWan <= 0) reasons.Add("资金未净流入");
            if (x.Score < threshold) reasons.Add("未满" + threshold + "分");
            x.Qualified = reasons.Count == 0;
            x.Review = x.Qualified ? "形态达标 · 净流入" : string.Join(" · ", reasons.Take(2));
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
                    VolumeRatio = q.VolumeRatio,
                    PeRatio = q.PeRatio,
                    FloatCapYi = q.FloatCapYi,
                    Quote = q
                });
            }
            return list;
        }

        private static async Task<List<RecommendItem>> FetchMarketCandidatesAsync(double maxPrice, ScreenSummary summary)
        {
            var list = new List<RecommendItem>();
            // One page ranked by turnover. The provider may cap the requested page size.
            string url = "https://push2.eastmoney.com/api/qt/clist/get" +
                "?pn=1&pz=180&po=1&np=1&fltt=2&invt=2&fid=f6" +
                "&fs=m:0+t:6,m:0+t:80,m:1+t:2,m:1+t:23" +
                "&fields=f12,f13,f14,f2,f3,f6,f8,f9,f10,f15,f16,f17,f18,f21";

            string json = await Task.Run(() => DownloadUtf8(url)).ConfigureAwait(false);
            if (summary != null) summary.Unavailable = true;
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
                if (summary != null && price > 0)
                {
                    summary.Unavailable = false;
                    summary.MarketSymbols.Add(sym);
                    summary.Scanned++;
                }
                if (price < 2.0 || price > maxPrice) continue;

                double pct = ExtractJsonDouble(block, "f3");
                // Avoid limit-up locked (can't enter) or limit-down falling knife
                if (pct >= 9.5 || pct <= -8.5) continue;

                double amountYuan = ExtractJsonDouble(block, "f6");
                double amountWan = amountYuan / 10000.0;
                if (amountWan < 10000.0) continue; // 成交额 >= 1亿

                double turnover = ExtractJsonDouble(block, "f8");
                double pe = ExtractJsonDouble(block, "f9");
                double volRatio = ExtractJsonDouble(block, "f10");
                double high = ExtractJsonDouble(block, "f15");
                double low = ExtractJsonDouble(block, "f16");
                double open = ExtractJsonDouble(block, "f17");
                double prev = ExtractJsonDouble(block, "f18");
                double floatCapYi = ExtractJsonDouble(block, "f21") / 100000000.0;
                if (floatCapYi > 0 && floatCapYi < 25.0) continue; // 剔除过小盘流动性差标的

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
                    VolumeRatio = volRatio,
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
                        VolumeRatio = volRatio,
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
            // Specialized 2-3 day A-share short-term momentum & liquidity scoring
            double score = 18.0;

            // 1. Short-term intraday momentum & candle strength (拒长上影、重分时承接)
            double momPts = 0;
            if (x.Percent >= 1.2 && x.Percent <= 6.2) momPts += 17;         // 黄金短线启动涨幅区
            else if (x.Percent >= -1.2 && x.Percent < 1.2) momPts += 11;    // 蓄势/低吸区
            else if (x.Percent > 6.2 && x.Percent <= 8.2) momPts += 10;     // 强势加速区
            else if (x.Percent >= -3.5 && x.Percent < -1.2) momPts += 5;    // 强股首阴低吸候选

            if (x.Open > 0 && x.Price >= x.Open) momPts += 5;               // 阳线/低开高走
            if (x.High > x.Low && x.Price > 0)
            {
                double closePos = (x.Price - x.Low) / (x.High - x.Low);
                double upperWickPct = (x.High - x.Price) / x.Price * 100.0;
                if (closePos >= 0.72) momPts += 5;                          // 贴近当日高点，承接强
                else if (closePos < 0.35) momPts -= 5;                      // 冲高回落弱势
                if (upperWickPct >= 3.2) momPts -= 7;                       // 长上影避雷(抛压重)
            }
            score += momPts * sp.WMomentum;

            // 2. Active short-term turnover & volume surge (量能催化是2-3天爆发核心)
            double liqPts = 0;
            if (x.TurnoverRate >= 4.0 && x.TurnoverRate <= 16.0) liqPts += 12;      // 黄金短线换手
            else if (x.TurnoverRate >= 2.5 && x.TurnoverRate < 4.0) liqPts += 7;
            else if (x.TurnoverRate > 16.0 && x.TurnoverRate <= 24.0) liqPts += 5;
            else if (x.TurnoverRate < 1.5) liqPts -= 5;                             // 缩量僵死票不适合2-3日短线
            else if (x.TurnoverRate > 28.0) liqPts -= 6;                            // 过度爆量防出货

            if (x.VolumeRatio >= 1.4 && x.VolumeRatio <= 4.8) liqPts += 8;          // 显著放量催化
            else if (x.VolumeRatio >= 1.15 && x.VolumeRatio < 1.4) liqPts += 4;
            else if (x.VolumeRatio > 0 && x.VolumeRatio < 0.75) liqPts -= 4;

            if (x.AmountWan >= 40000) liqPts += 6;
            else if (x.AmountWan >= 18000) liqPts += 4;
            else if (x.AmountWan >= 10000) liqPts += 2;
            score += liqPts * sp.WLiquidity;

            // 3. Short-term float cap sweet spot (30~260亿最易2-3天走出弹性波段)
            double capPts = 0;
            if (x.FloatCapYi >= 30 && x.FloatCapYi <= 240) capPts += 11;            // 弹性最佳短线盘子
            else if (x.FloatCapYi > 240 && x.FloatCapYi <= 600) capPts += 6;
            else if (x.FloatCapYi > 1000) capPts -= 4;                              // 巨无霸大象2-3天难爆发
            if (x.PeRatio > 0 && x.PeRatio <= 80) capPts += 4;
            else if (x.PeRatio < 0) capPts -= 2;
            score += capPts * sp.WValuation;

            return (int)Math.Round(score);
        }

        private static void EvaluateTechnicals(RecommendItem x, List<KLineBar> bars, StrategyParams sp, bool panel)
        {
            double score = ComputeBaseScore(x, sp);
            var reasons = new List<string>();
            string tag = "短线观察";

            if (bars != null && bars.Count >= 10)
            {
                int n = bars.Count;
                double ma5 = CalcMa(bars, n, 5);
                double ma10 = CalcMa(bars, n, 10);
                double ma20 = CalcMa(bars, n, Math.Min(20, n));

                // Recent 5-day high & 3-day cumulative gain (to detect fresh breakouts vs overextended chases)
                var prevBar = bars[n - 1];
                string todayStr = DateTime.Now.ToString("yyyy-MM-dd");
                if (prevBar.Date == todayStr && n >= 2) prevBar = bars[n - 2];

                int completedEnd = (bars[n - 1].Date == todayStr) ? (n - 1) : n;
                double high5 = 0;
                double maxPrevDayGain = 0;
                double avgVol5 = 0;
                int volCnt = 0;
                for (int i = Math.Max(1, completedEnd - 5); i < completedEnd; i++)
                {
                    if (bars[i].High > high5) high5 = bars[i].High;
                    if (bars[i - 1].Close > 0)
                    {
                        double dg = (bars[i].Close - bars[i - 1].Close) / bars[i - 1].Close * 100.0;
                        if (dg > maxPrevDayGain) maxPrevDayGain = dg;
                    }
                    avgVol5 += bars[i].Volume;
                    volCnt++;
                }
                if (volCnt > 0) avgVol5 /= volCnt;

                double ref3Close = completedEnd >= 3 ? bars[completedEnd - 3].Close : (x.PrevClose > 0 ? x.PrevClose : x.Price);
                double ret3d = ref3Close > 0 ? (x.Price - ref3Close) / ref3Close * 100.0 : x.Percent;

                x.PreviousHigh5 = high5;
                x.Change3Days = ret3d;
                x.Ma5 = ma5;
                x.Ma10 = ma10;
                x.Ma20 = ma20;

                double distMa5 = ma5 > 0 ? (x.Price - ma5) / ma5 * 100.0 : 0;
                double distMa10 = ma10 > 0 ? (x.Price - ma10) / ma10 * 100.0 : 0;
                double distMa20 = ma20 > 0 ? (x.Price - ma20) / ma20 * 100.0 : 0;

                bool volSurge = x.VolumeRatio >= 1.35 || (avgVol5 > 0 && bars[n - 1].Date == todayStr && bars[n - 1].Volume >= avgVol5 * 1.25);
                bool prevDown = prevBar.Open > 0 && prevBar.Close < prevBar.Open;
                bool bullishReclaim = prevDown && x.Price >= prevBar.Open * 0.996 && x.Percent >= 1.2 && (x.Open <= 0 || x.Price >= x.Open);

                // 4 Specialized 2-3 Day Short-Term Setups (aligned with StrategyBrain setup weights)
                if (x.Price >= ma5 && ma5 >= ma10 * 0.992 && x.Percent >= 1.5 && x.Percent <= 7.2 &&
                    (high5 <= 0 || x.Price >= high5 * 0.985) && volSurge && ret3d <= 15.0)
                {
                    if (!panel || x.Price > high5) score += 15.0 * sp.WBreakout;
                    tag = "放量突破";
                    reasons.Add("放量突破5日高点(" + (high5 > 0 ? high5.ToString("F2") : ma5.ToString("F2")) + ")");
                }
                else if (ma5 >= ma10 * 0.995 && distMa5 >= -2.2 && distMa5 <= 2.4 && maxPrevDayGain >= 3.0 && ret3d <= 12.0)
                {
                    score += 14.0 * sp.WPullback;
                    tag = "强股回踩";
                    reasons.Add("强势回踩5日线(" + ma5.ToString("F2") + ")低吸");
                }
                else if (bullishReclaim && distMa10 >= -2.5 && distMa10 <= 6.0 && ret3d <= 10.0)
                {
                    score += 13.0 * sp.WRebound;
                    tag = "短线反包";
                    reasons.Add("阳线反包昨阴，短线转强");
                }
                else if (ma5 >= ma10 * 0.995 && ma10 >= ma20 * 0.99 && distMa5 >= -1.5 && distMa5 <= 3.5 && ret3d >= 0.5 && ret3d <= 9.5)
                {
                    score += 11.0 * sp.WSupport;
                    tag = "均线蓄势";
                    reasons.Add("多头紧贴MA5(" + ma5.ToString("F2") + ")蓄势");
                }
                else if (ret3d > 17.5 || distMa20 > 18.0)
                {
                    score -= 13.0;
                    tag = "短线过热";
                    reasons.Add("3日已涨" + ret3d.ToString("F0") + "%防接棒");
                }
                else
                {
                    tag = "短线观察";
                    reasons.Add("MA5(" + ma5.ToString("F2") + ")附近震荡");
                }

                // Short-term entry zone anchored around MA5 & intraday support
                double support = ma5 > 0 ? Math.Min(x.Price, ma5) : x.Price * 0.985;
                double entryLow = Math.Max(x.Price * 0.975, support * 0.994);
                double entryHigh = x.Price * 1.006;
                if (entryLow > entryHigh) entryLow = x.Price * 0.988;
                x.EntryZone = entryLow.ToString("F2") + "~" + entryHigh.ToString("F2");

                double slPct = Math.Max(-5.5, Math.Min(-2.5, sp.StopLossPct));
                double slMult = 1.0 + slPct / 100.0;
                double stopBase = ma10 > 0 && ma10 < x.Price * 0.988
                    ? Math.Max(x.Price * slMult, ma10 * 0.988)
                    : x.Price * slMult;
                double stopPct = x.Price > 0 ? (stopBase - x.Price) / x.Price * 100.0 : slPct;
                x.StopLoss = stopBase.ToString("F2") + " (" + stopPct.ToString("F1") + "%)";
            }
            else
            {
                double slPct = Math.Max(-5.5, Math.Min(-2.5, sp.StopLossPct));
                double slMult = 1.0 + slPct / 100.0;
                tag = x.Percent >= 1.0 ? "放量关注" : "回调观察";
                x.EntryZone = (x.Price * 0.988).ToString("F2") + "~" + (x.Price * 1.005).ToString("F2");
                x.StopLoss = (x.Price * slMult).ToString("F2") + " (" + slPct.ToString("F1") + "%)";
            }

            // Institutional buy/sell probability scoring (weighted by evolved WInstFlow)
            if (x.InstFlow != null && (!panel || x.InstFlow.HasFlowData))
            {
                var fi = x.InstFlow;
                double wInst = sp.WInstFlow > 0.2 ? sp.WInstFlow : 1.0;
                if (fi.BuyProb >= 72)
                {
                    score += 11.0 * wInst;
                    reasons.Insert(0, "机构买" + fi.BuyProb + "%(" + fi.SignalTag + ",主力" + fi.FormatNetWan(fi.MainNetWan) + ")");
                }
                else if (fi.BuyProb >= 60)
                {
                    score += 6.0 * wInst;
                    reasons.Insert(0, "机构买" + fi.BuyProb + "%(主力" + fi.FormatNetWan(fi.MainNetWan) + ")");
                }
                else if (fi.BuyProb <= 32)
                {
                    score -= 12.0 * wInst;
                    reasons.Insert(0, "⚠机构卖" + fi.SellProb + "%(派发" + fi.FormatNetWan(fi.MainNetWan) + ")");
                }
                else if (fi.BuyProb <= 42)
                {
                    score -= 5.0 * wInst;
                    reasons.Insert(0, "机构卖" + fi.SellProb + "%(主力" + fi.FormatNetWan(fi.MainNetWan) + ")");
                }
                else
                {
                    reasons.Add("机构买" + fi.BuyProb + "%/卖" + fi.SellProb + "%");
                }
            }

            if (x.TurnoverRate > 0) reasons.Add("换手" + x.TurnoverRate.ToString("F1") + "%");
            if (x.AmountWan >= 10000) reasons.Add("成交" + (x.AmountWan / 10000.0).ToString("F1") + "亿");
            else if (x.AmountWan > 0) reasons.Add("成交" + x.AmountWan.ToString("F0") + "万");
            if (x.PeRatio > 0 && x.PeRatio < 200) reasons.Add("PE " + x.PeRatio.ToString("F1"));

            x.UncappedScore = score;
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
