using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace StockFloat
{
    public class StrategyParams
    {
        public int Generation = 1;
        public string LastEvolvedDate = "";

        // Setup weights (bounded 0.45 .. 1.85)
        public double WPullback = 1.00;   // 多头回踩
        public double WBreakout = 1.00;   // 温和启动
        public double WRebound = 1.00;    // 低位企稳
        public double WSupport = 1.00;    // 均线支撑

        // Factor weights (bounded 0.55 .. 1.75)
        public double WMomentum = 1.00;   // 日内承接与涨幅
        public double WLiquidity = 1.00;  // 换手与成交额
        public double WValuation = 1.00;  // PE与市值安全垫
        public double WInstFlow = 1.00;   // 机构资金买卖概率权重

        // Risk & allocation parameters (specialized for 2-3 day A-share short-term swings)
        public double StopLossPct = -3.8;       // -2.5 .. -5.5
        public double TakeProfitPct = 7.5;      // 5.0 .. 11.5
        public double TrailDrawdownPct = 2.2;   // 1.5 .. 3.2
        public int MinEntryScore = 76;          // 72 .. 86
        public int MaxPositions = 4;            // 3 .. 5
        public double TargetPosPct = 0.25;      // 0.22 .. 0.34
    }

    public class DailyEvoRecord
    {
        public string Date;          // yyyy-MM-dd
        public int Generation;
        public double Equity;
        public double DayReturnPct;
        public double CumReturnPct;
        public string Summary;
    }

    public class StrategyBrain
    {
        private readonly string _filePath;
        private readonly object _lock = new object();

        public StrategyParams Params { get; private set; }
        public List<DailyEvoRecord> History { get; private set; }

        public StrategyBrain(string filePath)
        {
            _filePath = filePath;
            Params = new StrategyParams();
            History = new List<DailyEvoRecord>();
            Load();
        }

        public StrategyParams SnapshotParams()
        {
            lock (_lock)
            {
                return new StrategyParams
                {
                    Generation = Params.Generation,
                    LastEvolvedDate = Params.LastEvolvedDate,
                    WPullback = Params.WPullback,
                    WBreakout = Params.WBreakout,
                    WRebound = Params.WRebound,
                    WSupport = Params.WSupport,
                    WMomentum = Params.WMomentum,
                    WLiquidity = Params.WLiquidity,
                    WValuation = Params.WValuation,
                    WInstFlow = Params.WInstFlow,
                    StopLossPct = Params.StopLossPct,
                    TakeProfitPct = Params.TakeProfitPct,
                    TrailDrawdownPct = Params.TrailDrawdownPct,
                    MinEntryScore = Params.MinEntryScore,
                    MaxPositions = Params.MaxPositions,
                    TargetPosPct = Params.TargetPosPct
                };
            }
        }

        public bool ShouldAutoEvolveToday()
        {
            var now = DateTime.Now;
            if (now.DayOfWeek == DayOfWeek.Saturday || now.DayOfWeek == DayOfWeek.Sunday) return false;
            if (now.Hour < 15 || (now.Hour == 15 && now.Minute < 5)) return false;
            string today = now.ToString("yyyy-MM-dd");
            lock (_lock)
                return !string.Equals(Params.LastEvolvedDate, today, StringComparison.Ordinal);
        }

        public async Task<string> EvolveDailyAsync(
            SimAccountState account,
            Dictionary<string, StockQuote> liveQuotes,
            StockQuote indexQuote)
        {
            string today = DateTime.Now.ToString("yyyy-MM-dd");
            double marketVal = 0.0;
            var tagReturns = new Dictionary<string, List<double>>
            {
                { "强股回踩", new List<double>() },
                { "放量突破", new List<double>() },
                { "短线反包", new List<double>() },
                { "均线蓄势", new List<double>() }
            };

            // 1. Collect unrealized returns from current positions
            var replaySymbols = new List<string>();
            foreach (var p in account.Positions)
            {
                replaySymbols.Add(p.Symbol);
                StockQuote q;
                double px = (liveQuotes != null && liveQuotes.TryGetValue(p.Symbol, out q) && q.Loaded && q.Price > 0) ? q.Price : p.CostPrice;
                marketVal += px * p.TotalShares;
                double pct = p.CostPrice > 0 ? (px - p.CostPrice) / p.CostPrice * 100.0 : 0.0;
                RecordTagReturn(tagReturns, p.EntryReason, pct);
            }

            // 2. Collect realized returns from recent closed trades (last 30 sells)
            int wins = 0, losses = 0;
            foreach (var t in account.Trades.Where(x => x.Action == "卖出").Take(30))
            {
                if (!replaySymbols.Contains(t.Symbol)) replaySymbols.Add(t.Symbol);
                double notional = Math.Max(1.0, t.Price * t.Shares);
                double pct = t.RealizedPnl / notional * 100.0;
                if (t.RealizedPnl >= 0) wins++; else losses++;
                RecordTagReturn(tagReturns, t.Reason, pct);
            }

            double equity = account.Cash + marketVal;
            double cumRetPct = account.InitialCapital > 0 ? (equity - account.InitialCapital) / account.InitialCapital * 100.0 : 0.0;
            double prevEquity = History.Count > 0 ? History[0].Equity : account.InitialCapital;
            double dayRetPct = prevEquity > 0 ? (equity - prevEquity) / prevEquity * 100.0 : cumRetPct;

            // 3. Walk-forward 25-day K-line grid calibration for optimal (StopLoss, TakeProfit, TrailDrawdown) under A-share T+1
            double bestSl = Params.StopLossPct;
            double bestTp = Params.TakeProfitPct;
            double bestTrail = Params.TrailDrawdownPct;
            bool replayCalibrated = false;
            if (replaySymbols.Count > 0)
            {
                var klineMap = new Dictionary<string, List<KLineBar>>();
                foreach (var sym in replaySymbols.Take(6))
                {
                    try
                    {
                        var bars = await QuoteService.FetchDailyKLineAsync(sym, 30).ConfigureAwait(false);
                        if (bars != null && bars.Count >= 15) klineMap[sym] = bars;
                    }
                    catch { }
                }
                if (klineMap.Count > 0)
                {
                    CalibrateExitThresholds(klineMap, out bestSl, out bestTp, out bestTrail);
                    replayCalibrated = true;
                }
            }

            // 4. Apply bounded Multiplicative Weights Update + EMA risk adaptation
            var changes = new List<string>();
            lock (_lock)
            {
                Params.WPullback = UpdateWeight(Params.WPullback, tagReturns["强股回踩"], "强股回踩", changes);
                Params.WBreakout = UpdateWeight(Params.WBreakout, tagReturns["放量突破"], "放量突破", changes);
                Params.WRebound = UpdateWeight(Params.WRebound, tagReturns["短线反包"], "短线反包", changes);
                Params.WSupport = UpdateWeight(Params.WSupport, tagReturns["均线蓄势"], "均线蓄势", changes);

                // Keep mean setup weight normalized around 1.0 so score scale stays stable
                double meanW = (Params.WPullback + Params.WBreakout + Params.WRebound + Params.WSupport) / 4.0;
                if (meanW > 0.1)
                {
                    Params.WPullback = Clamp(Params.WPullback / meanW, 0.45, 1.85);
                    Params.WBreakout = Clamp(Params.WBreakout / meanW, 0.45, 1.85);
                    Params.WRebound = Clamp(Params.WRebound / meanW, 0.45, 1.85);
                    Params.WSupport = Clamp(Params.WSupport / meanW, 0.45, 1.85);
                }

                // Smoothly blend calibrated 2-3 day short-term stop-loss / take-profit / trailing drawdown (35% EMA)
                if (replayCalibrated)
                {
                    double nextSl = Math.Round(Clamp(Params.StopLossPct * 0.65 + bestSl * 0.35, -5.5, -2.5), 1);
                    double nextTp = Math.Round(Clamp(Params.TakeProfitPct * 0.65 + bestTp * 0.35, 5.0, 11.5), 1);
                    double nextTrail = Math.Round(Clamp(Params.TrailDrawdownPct * 0.65 + bestTrail * 0.35, 1.5, 3.2), 1);
                    if (Math.Abs(nextSl - Params.StopLossPct) >= 0.1)
                    {
                        changes.Add("止损" + Params.StopLossPct.ToString("F1") + "%→" + nextSl.ToString("F1") + "%");
                        Params.StopLossPct = nextSl;
                    }
                    if (Math.Abs(nextTp - Params.TakeProfitPct) >= 0.1)
                    {
                        changes.Add("止盈" + Params.TakeProfitPct.ToString("F1") + "%→" + nextTp.ToString("F1") + "%");
                        Params.TakeProfitPct = nextTp;
                    }
                    if (Math.Abs(nextTrail - Params.TrailDrawdownPct) >= 0.1)
                    {
                        changes.Add("回撤" + Params.TrailDrawdownPct.ToString("F1") + "%→" + nextTrail.ToString("F1") + "%");
                        Params.TrailDrawdownPct = nextTrail;
                    }
                }

                // Market regime & drawdown risk governor
                double idxPct = (indexQuote != null && indexQuote.Loaded) ? indexQuote.Percent : 0.0;
                if (dayRetPct <= -1.5 || cumRetPct <= -3.5 || idxPct <= -1.2)
                {
                    // Defensive adaptation
                    Params.MinEntryScore = Math.Min(84, Params.MinEntryScore + 1);
                    Params.TargetPosPct = Math.Round(Clamp(Params.TargetPosPct - 0.01, 0.22, 0.34), 2);
                    Params.WValuation = Clamp(Params.WValuation * 1.06, 0.55, 1.75);
                    Params.WMomentum = Clamp(Params.WMomentum * 0.95, 0.55, 1.75);
                    Params.WInstFlow = Clamp(Params.WInstFlow * 1.05, 0.60, 1.80);
                    changes.Add("防守调仓(门槛" + Params.MinEntryScore + "分)");
                }
                else if (dayRetPct >= 1.2 || (wins + losses >= 3 && (double)wins / (wins + losses) >= 0.6))
                {
                    // Positive expectancy: modestly lean into momentum & winners
                    Params.MinEntryScore = Math.Max(74, Params.MinEntryScore - 1);
                    Params.TargetPosPct = Math.Round(Clamp(Params.TargetPosPct + 0.01, 0.22, 0.34), 2);
                    Params.WMomentum = Clamp(Params.WMomentum * 1.05, 0.55, 1.75);
                    Params.WInstFlow = Clamp(Params.WInstFlow * 1.03, 0.60, 1.80);
                    changes.Add("顺势增益(门槛" + Params.MinEntryScore + "分)");
                }

                Params.Generation++;
                Params.LastEvolvedDate = today;

                string summary = changes.Count > 0 ? string.Join(" · ", changes) : "各因子均衡，维持当前最优参数";
                var existing = History.FirstOrDefault(h => string.Equals(h.Date, today, StringComparison.Ordinal));
                var rec = new DailyEvoRecord
                {
                    Date = today,
                    Generation = Params.Generation,
                    Equity = Math.Round(equity, 2),
                    DayReturnPct = Math.Round(dayRetPct, 2),
                    CumReturnPct = Math.Round(cumRetPct, 2),
                    Summary = summary
                };
                if (existing != null) History.Remove(existing);
                History.Insert(0, rec);
                if (History.Count > 60) History.RemoveRange(60, History.Count - 60);

                Save();
                return "v" + Params.Generation + " 进化完成：" + summary;
            }
        }

        private static void RecordTagReturn(Dictionary<string, List<double>> map, string text, double pct)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (text.Contains("强股回踩") || text.Contains("多头回踩")) { map["强股回踩"].Add(pct); return; }
            if (text.Contains("放量突破") || text.Contains("温和启动")) { map["放量突破"].Add(pct); return; }
            if (text.Contains("短线反包") || text.Contains("低位企稳")) { map["短线反包"].Add(pct); return; }
            if (text.Contains("均线蓄势") || text.Contains("均线支撑")) { map["均线蓄势"].Add(pct); return; }
        }

        private static double UpdateWeight(double current, List<double> returns, string label, List<string> changes)
        {
            if (returns == null || returns.Count == 0) return current;
            double avg = returns.Average();
            if (Math.Abs(avg) < 0.25) return current;
            double mult = 1.0 + Clamp(avg * 0.03, -0.14, 0.16);
            double next = Clamp(current * mult, 0.45, 1.85);
            if (Math.Abs(next - current) >= 0.02)
                changes.Add(label + (next > current ? "↑" : "↓") + next.ToString("F2"));
            return next;
        }

        private static void CalibrateExitThresholds(
            Dictionary<string, List<KLineBar>> klineMap,
            out double bestSl,
            out double bestTp,
            out double bestTrail)
        {
            // Specialized 2-3 trading day short-term A-share T+1 grid
            double[] slGrid = { -2.8, -3.4, -4.0, -4.8 };
            double[] tpGrid = { 5.5, 7.0, 8.5, 10.5 };
            double[] trailGrid = { 1.6, 2.0, 2.5, 3.0 };
            bestSl = -3.8;
            bestTp = 7.5;
            bestTrail = 2.2;
            double bestObj = double.NegativeInfinity;

            // Precompute 14-day ATR% per symbol for volatility-adaptive simulation
            var atrMap = new Dictionary<string, double>();
            foreach (var kv in klineMap)
            {
                var bars = kv.Value;
                int start = Math.Max(1, bars.Count - 14);
                double sum = 0.0;
                int cnt = 0;
                for (int i = start; i < bars.Count; i++)
                {
                    double pc = bars[i - 1].Close;
                    if (pc <= 0) continue;
                    double tr = Math.Max(bars[i].High - bars[i].Low,
                        Math.Max(Math.Abs(bars[i].High - pc), Math.Abs(bars[i].Low - pc)));
                    sum += tr / pc * 100.0;
                    cnt++;
                }
                atrMap[kv.Key] = cnt > 0 ? (sum / cnt) : 3.2;
            }

            foreach (double sl in slGrid)
            {
                foreach (double tp in tpGrid)
                {
                    foreach (double tr in trailGrid)
                    {
                        double totalRet = 0.0;
                        double maxDd = 0.0;
                        int trades = 0;
                        int wins = 0;

                        foreach (var kv in klineMap)
                        {
                            var bars = kv.Value;
                            double atr = atrMap[kv.Key];
                            double effSl = Clamp(sl * 0.5 + (-Clamp(atr * 1.25, 2.6, 5.8)) * 0.5, -6.0, -2.5);
                            double effTp = Clamp(tp * 0.5 + Clamp(atr * 2.25, 5.5, 13.0) * 0.5, 4.8, 15.0);
                            double stage1Tp = Clamp(effTp * 0.58, 3.5, 8.0);
                            double effTrail = Clamp(tr * 0.5 + Clamp(atr * 0.68, 1.5, 3.6) * 0.5, 1.4, 3.8);

                            for (int i = 5; i < bars.Count - 2; i += 2)
                            {
                                double entry = bars[i].Close;
                                if (entry <= 0) continue;

                                double peak = entry;
                                bool partialSold = false;
                                double partialRet = 0.0;
                                double remWeight = 1.0;
                                double remExitPrice = bars[Math.Min(bars.Count - 1, i + 3)].Close;

                                // Strict 2-3 trading day horizon (T+1 .. T+3)
                                for (int d = i + 1; d <= Math.Min(bars.Count - 1, i + 3); d++)
                                {
                                    double barHigh = bars[d].High;
                                    double barLow = bars[d].Low;
                                    double barClose = bars[d].Close;
                                    if (barHigh > peak) peak = barHigh;

                                    double lowPct = (barLow - entry) / entry * 100.0;
                                    double highPct = (barHigh - entry) / entry * 100.0;
                                    double peakPct = (peak - entry) / entry * 100.0;

                                    // 1. Faster short-term breakeven shield (+2.5%) or stop-loss
                                    bool beActive = partialSold || peakPct >= 2.5;
                                    if (beActive && lowPct <= 0.30)
                                    {
                                        remExitPrice = entry * 1.003;
                                        break;
                                    }
                                    if (!beActive && lowPct <= effSl)
                                    {
                                        remExitPrice = entry * (1.0 + effSl / 100.0);
                                        break;
                                    }

                                    // 2. Stage-1 50% partial take-profit
                                    if (!partialSold && highPct >= stage1Tp)
                                    {
                                        partialSold = true;
                                        partialRet = stage1Tp * 0.5;
                                        remWeight = 0.5;
                                    }

                                    // 3. Full target take-profit
                                    if (highPct >= effTp)
                                    {
                                        remExitPrice = entry * (1.0 + effTp / 100.0);
                                        break;
                                    }

                                    // 4. Short-term trailing drawdown exit
                                    if (peakPct >= 3.8)
                                    {
                                        double dynTrail = peakPct >= 10.0 ? Math.Max(1.4, effTrail * 0.72)
                                            : (peakPct >= 6.5 ? Math.Max(1.6, effTrail * 0.84) : effTrail);
                                        double drawPct = (peak - barClose) / peak * 100.0;
                                        if (drawPct >= dynTrail)
                                        {
                                            remExitPrice = barClose;
                                            break;
                                        }
                                    }

                                    remExitPrice = barClose;
                                }

                                double remRet = (remExitPrice - entry) / entry * 100.0 * remWeight;
                                double netPct = partialRet + remRet - 0.11;
                                totalRet += netPct;
                                if (netPct > 0) wins++;
                                if (netPct < maxDd) maxDd = netPct;
                                trades++;
                            }
                        }

                        if (trades > 0)
                        {
                            double avgRet = totalRet / trades;
                            double winRate = (double)wins / trades;
                            double obj = avgRet + maxDd * 0.24 + (winRate - 0.5) * 0.8;
                            if (obj > bestObj)
                            {
                                bestObj = obj;
                                bestSl = sl;
                                bestTp = tp;
                                bestTrail = tr;
                            }
                        }
                    }
                }
            }
        }

        private static double Clamp(double v, double min, double max)
        {
            return v < min ? min : (v > max ? max : v);
        }

        private void Load()
        {
            if (!File.Exists(_filePath)) return;
            try
            {
                foreach (var line in File.ReadAllLines(_filePath, Encoding.UTF8))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    var p = line.Split('|');
                    if (p[0] == "PARAMS" && p.Length >= 15)
                    {
                        Params.Generation = ParseI(p[1], 1);
                        Params.LastEvolvedDate = p[2];
                        Params.WPullback = ParseD(p[3], 1.0);
                        Params.WBreakout = ParseD(p[4], 1.0);
                        Params.WRebound = ParseD(p[5], 1.0);
                        Params.WSupport = ParseD(p[6], 1.0);
                        Params.WMomentum = ParseD(p[7], 1.0);
                        Params.WLiquidity = ParseD(p[8], 1.0);
                        Params.WValuation = ParseD(p[9], 1.0);
                        Params.StopLossPct = Clamp(ParseD(p[10], -3.8), -5.5, -2.5);
                        Params.TakeProfitPct = Clamp(ParseD(p[11], 7.5), 5.0, 11.5);
                        Params.TrailDrawdownPct = Clamp(ParseD(p[12], 2.2), 1.5, 3.2);
                        Params.MinEntryScore = ParseI(p[13], 76);
                        Params.MaxPositions = ParseI(p[14], 3);
                        if (p.Length >= 16) Params.TargetPosPct = ParseD(p[15], 0.27);
                        if (p.Length >= 17) Params.WInstFlow = ParseD(p[16], 1.00);
                    }
                    else if (p[0] == "EVO" && p.Length >= 7)
                    {
                        History.Add(new DailyEvoRecord
                        {
                            Date = p[1],
                            Generation = ParseI(p[2], 1),
                            Equity = ParseD(p[3], 100000.0),
                            DayReturnPct = ParseD(p[4], 0.0),
                            CumReturnPct = ParseD(p[5], 0.0),
                            Summary = p[6]
                        });
                    }
                }
            }
            catch { }
        }

        private void Save()
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine(string.Join("|",
                    "PARAMS",
                    Params.Generation,
                    Params.LastEvolvedDate ?? "",
                    F(Params.WPullback), F(Params.WBreakout), F(Params.WRebound), F(Params.WSupport),
                    F(Params.WMomentum), F(Params.WLiquidity), F(Params.WValuation),
                    Params.StopLossPct.ToString("F1", CultureInfo.InvariantCulture),
                    Params.TakeProfitPct.ToString("F1", CultureInfo.InvariantCulture),
                    Params.TrailDrawdownPct.ToString("F1", CultureInfo.InvariantCulture),
                    Params.MinEntryScore,
                    Params.MaxPositions,
                    Params.TargetPosPct.ToString("F2", CultureInfo.InvariantCulture),
                    F(Params.WInstFlow)));

                foreach (var h in History)
                {
                    sb.AppendLine(string.Join("|",
                        "EVO",
                        h.Date,
                        h.Generation,
                        h.Equity.ToString("F2", CultureInfo.InvariantCulture),
                        h.DayReturnPct.ToString("F2", CultureInfo.InvariantCulture),
                        h.CumReturnPct.ToString("F2", CultureInfo.InvariantCulture),
                        (h.Summary ?? "").Replace("|", " ")));
                }
                File.WriteAllText(_filePath, sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        private static string F(double v) { return v.ToString("F3", CultureInfo.InvariantCulture); }
        private static double ParseD(string s, double fb) { double v; return double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out v) ? v : fb; }
        private static int ParseI(string s, int fb) { int v; return int.TryParse(s, out v) ? v : fb; }
    }
}
