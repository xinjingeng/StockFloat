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

        // Risk & allocation parameters (bounded to safe A-share ranges)
        public double StopLossPct = -5.5;       // -3.5 .. -7.5
        public double TakeProfitPct = 8.5;      // 6.0 .. 14.0
        public double TrailDrawdownPct = 2.8;   // 2.0 .. 4.5
        public int MinEntryScore = 76;          // 72 .. 85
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
                { "多头回踩", new List<double>() },
                { "温和启动", new List<double>() },
                { "低位企稳", new List<double>() },
                { "均线支撑", new List<double>() }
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

            // 3. Walk-forward 25-day K-line grid calibration for optimal (StopLoss, TakeProfit) under A-share T+1
            double bestSl = Params.StopLossPct;
            double bestTp = Params.TakeProfitPct;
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
                    CalibrateExitThresholds(klineMap, out bestSl, out bestTp);
                    replayCalibrated = true;
                }
            }

            // 4. Apply bounded Multiplicative Weights Update + EMA risk adaptation
            var changes = new List<string>();
            lock (_lock)
            {
                Params.WPullback = UpdateWeight(Params.WPullback, tagReturns["多头回踩"], "多头回踩", changes);
                Params.WBreakout = UpdateWeight(Params.WBreakout, tagReturns["温和启动"], "温和启动", changes);
                Params.WRebound = UpdateWeight(Params.WRebound, tagReturns["低位企稳"], "低位企稳", changes);
                Params.WSupport = UpdateWeight(Params.WSupport, tagReturns["均线支撑"], "均线支撑", changes);

                // Keep mean setup weight normalized around 1.0 so score scale stays stable
                double meanW = (Params.WPullback + Params.WBreakout + Params.WRebound + Params.WSupport) / 4.0;
                if (meanW > 0.1)
                {
                    Params.WPullback = Clamp(Params.WPullback / meanW, 0.45, 1.85);
                    Params.WBreakout = Clamp(Params.WBreakout / meanW, 0.45, 1.85);
                    Params.WRebound = Clamp(Params.WRebound / meanW, 0.45, 1.85);
                    Params.WSupport = Clamp(Params.WSupport / meanW, 0.45, 1.85);
                }

                // Smoothly blend calibrated stop-loss / take-profit (35% learning rate to prevent overfitting)
                if (replayCalibrated)
                {
                    double nextSl = Math.Round(Clamp(Params.StopLossPct * 0.65 + bestSl * 0.35, -7.5, -3.5), 1);
                    double nextTp = Math.Round(Clamp(Params.TakeProfitPct * 0.65 + bestTp * 0.35, 6.0, 14.0), 1);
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
                    changes.Add("防守调仓(门槛" + Params.MinEntryScore + "分)");
                }
                else if (dayRetPct >= 1.2 || (wins + losses >= 3 && (double)wins / (wins + losses) >= 0.6))
                {
                    // Positive expectancy: modestly lean into momentum & winners
                    Params.MinEntryScore = Math.Max(74, Params.MinEntryScore - 1);
                    Params.TargetPosPct = Math.Round(Clamp(Params.TargetPosPct + 0.01, 0.22, 0.34), 2);
                    Params.WMomentum = Clamp(Params.WMomentum * 1.05, 0.55, 1.75);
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
            foreach (var key in map.Keys)
            {
                if (text.Contains(key))
                {
                    map[key].Add(pct);
                    return;
                }
            }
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

        private static void CalibrateExitThresholds(Dictionary<string, List<KLineBar>> klineMap, out double bestSl, out double bestTp)
        {
            double[] slGrid = { -4.0, -5.0, -5.5, -6.5 };
            double[] tpGrid = { 6.5, 8.0, 10.0, 12.0 };
            bestSl = -5.5;
            bestTp = 8.5;
            double bestObj = double.NegativeInfinity;

            foreach (double sl in slGrid)
            {
                foreach (double tp in tpGrid)
                {
                    double totalRet = 0.0;
                    double maxDd = 0.0;
                    int trades = 0;

                    foreach (var bars in klineMap.Values)
                    {
                        for (int i = 5; i < bars.Count - 3; i += 4)
                        {
                            double entry = bars[i].Close;
                            if (entry <= 0) continue;
                            double exit = bars[bars.Count - 1].Close;
                            // Respect T+1: earliest sell is i + 1
                            for (int d = i + 1; d < Math.Min(bars.Count, i + 9); d++)
                            {
                                double lowPct = (bars[d].Low - entry) / entry * 100.0;
                                double highPct = (bars[d].High - entry) / entry * 100.0;
                                if (lowPct <= sl) { exit = entry * (1.0 + sl / 100.0); break; }
                                if (highPct >= tp) { exit = entry * (1.0 + tp / 100.0); break; }
                                exit = bars[d].Close;
                            }
                            double netPct = (exit - entry) / entry * 100.0 - 0.11; // ~0.11% round-trip A-share fee
                            totalRet += netPct;
                            if (netPct < maxDd) maxDd = netPct;
                            trades++;
                        }
                    }

                    if (trades > 0)
                    {
                        double avgRet = totalRet / trades;
                        double obj = avgRet + maxDd * 0.25; // Risk-adjusted objective (return penalized by tail loss)
                        if (obj > bestObj)
                        {
                            bestObj = obj;
                            bestSl = sl;
                            bestTp = tp;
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
                        Params.StopLossPct = ParseD(p[10], -5.5);
                        Params.TakeProfitPct = ParseD(p[11], 8.5);
                        Params.TrailDrawdownPct = ParseD(p[12], 2.8);
                        Params.MinEntryScore = ParseI(p[13], 76);
                        Params.MaxPositions = ParseI(p[14], 3);
                        if (p.Length >= 16) Params.TargetPosPct = ParseD(p[15], 0.27);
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
                    Params.TargetPosPct.ToString("F2", CultureInfo.InvariantCulture)));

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
