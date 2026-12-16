using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace StockFloat
{
    public class SimPosition
    {
        public string Symbol;
        public string Code;
        public string Name;
        public int TotalShares;
        public int LockedShares;        // 今日买入(T+1不可卖)
        public string LockedDate;       // "yyyy-MM-dd"
        public double CostPrice;        // 含手续费摊薄成本
        public double PeakPrice;        // 持仓期间最高价(用于移动止盈)
        public string BuyDate;          // 首次建仓日期
        public string EntryReason;

        public int SellableShares
        {
            get
            {
                string today = DateTime.Now.ToString("yyyy-MM-dd");
                int locked = string.Equals(LockedDate, today, StringComparison.Ordinal) ? LockedShares : 0;
                return Math.Max(0, TotalShares - locked);
            }
        }
    }

    public class SimTradeRecord
    {
        public string Time;             // "MM-dd HH:mm"
        public string Action;           // "买入" / "卖出"
        public string Symbol;
        public string Code;
        public string Name;
        public double Price;
        public int Shares;
        public double Fee;
        public double RealizedPnl;      // 卖出时已实现盈亏
        public string Reason;
    }

    public class SimAccountState
    {
        public double InitialCapital = 100000.0;
        public double Cash = 100000.0;
        public double RealizedPnl = 0.0;
        public double TotalFees = 0.0;
        public bool AutoTradeEnabled = true;
        public string LastActionSummary = "等待首个交易信号...";
        public List<SimPosition> Positions = new List<SimPosition>();
        public List<SimTradeRecord> Trades = new List<SimTradeRecord>();
    }

    public class SimPortfolioService
    {
        private readonly string _filePath;
        private readonly object _lock = new object();
        private bool _evaluating;
        public SimAccountState State { get; private set; }

        public SimPortfolioService(string filePath)
        {
            _filePath = filePath;
            State = Load();
            RefreshDailyUnlock();
        }

        public List<string> GetHeldSymbols()
        {
            lock (_lock)
                return State.Positions.Select(p => p.Symbol).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        public void SetAutoTrade(bool enabled)
        {
            lock (_lock)
            {
                State.AutoTradeEnabled = enabled;
                Save();
            }
        }

        public void SetLastActionSummary(string summary)
        {
            lock (_lock)
            {
                State.LastActionSummary = summary ?? "";
                Save();
            }
        }

        public void ResetAccount()
        {
            lock (_lock)
            {
                State = new SimAccountState
                {
                    InitialCapital = 100000.0,
                    Cash = 100000.0,
                    AutoTradeEnabled = true,
                    LastActionSummary = "账户已重置为 ¥100,000.00"
                };
                Save();
            }
        }

        public void RefreshDailyUnlock()
        {
            string today = DateTime.Now.ToString("yyyy-MM-dd");
            bool changed = false;
            lock (_lock)
            {
                foreach (var p in State.Positions)
                {
                    if (p.LockedShares > 0 && !string.Equals(p.LockedDate, today, StringComparison.Ordinal))
                    {
                        p.LockedShares = 0;
                        p.LockedDate = "";
                        changed = true;
                    }
                }
                if (changed) Save();
            }
        }

        public static bool IsContinuousTradingTime()
        {
            var now = DateTime.Now;
            if (now.DayOfWeek == DayOfWeek.Saturday || now.DayOfWeek == DayOfWeek.Sunday) return false;
            int hhmm = now.Hour * 100 + now.Minute;
            return (hhmm >= 930 && hhmm <= 1130) || (hhmm >= 1300 && hhmm <= 1457);
        }

        private static double GetLimitThreshold(string code)
        {
            if (string.IsNullOrEmpty(code)) return 9.8;
            if (code.StartsWith("300") || code.StartsWith("301") || code.StartsWith("688")) return 19.6;
            if (code.StartsWith("8") || code.StartsWith("4") || code.StartsWith("920")) return 29.5;
            return 9.8;
        }

        private static double CalcBuyFee(double amount)
        {
            double comm = Math.Max(5.0, amount * 0.00025);   // 万2.5佣金，最低5元
            double transfer = amount * 0.00001;             // 过户费十万分之一
            return Math.Round(comm + transfer, 2);
        }

        private static double CalcSellFee(double amount)
        {
            double comm = Math.Max(5.0, amount * 0.00025);
            double transfer = amount * 0.00001;
            double stamp = amount * 0.0005;                 // 卖出印花税千0.5(现行标准)
            return Math.Round(comm + transfer + stamp, 2);
        }

        public bool TryBuy(StockQuote q, double budget, string reason, out string message)
        {
            message = "";
            if (q == null || !q.Loaded || q.Price <= 0)
            {
                message = "行情无效，无法买入";
                return false;
            }
            double limitPct = GetLimitThreshold(q.Code);
            if (q.Percent >= limitPct)
            {
                message = q.Name + " 已涨停封板，A股规则无法买入";
                return false;
            }

            lock (_lock)
            {
                double usable = Math.Min(budget, State.Cash);
                int maxLots = (int)Math.Floor((usable - 6.0) / (q.Price * 100.0));
                if (maxLots <= 0)
                {
                    message = "可用资金不足以买入1手(100股) " + q.Name;
                    return false;
                }

                int shares = maxLots * 100;
                double gross = shares * q.Price;
                double fee = CalcBuyFee(gross);
                while (shares >= 100 && gross + fee > State.Cash)
                {
                    shares -= 100;
                    gross = shares * q.Price;
                    fee = CalcBuyFee(gross);
                }
                if (shares < 100)
                {
                    message = "资金不足支付1手及税费";
                    return false;
                }

                string today = DateTime.Now.ToString("yyyy-MM-dd");
                State.Cash = Math.Round(State.Cash - gross - fee, 2);
                State.TotalFees = Math.Round(State.TotalFees + fee, 2);

                var existing = State.Positions.FirstOrDefault(p => string.Equals(p.Symbol, q.Symbol, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    double totalCost = existing.CostPrice * existing.TotalShares + gross + fee;
                    existing.TotalShares += shares;
                    existing.CostPrice = totalCost / existing.TotalShares;
                    if (string.Equals(existing.LockedDate, today, StringComparison.Ordinal))
                        existing.LockedShares += shares;
                    else
                    {
                        existing.LockedShares = shares;
                        existing.LockedDate = today;
                    }
                    existing.PeakPrice = Math.Max(existing.PeakPrice, q.Price);
                }
                else
                {
                    State.Positions.Add(new SimPosition
                    {
                        Symbol = q.Symbol,
                        Code = q.Code,
                        Name = q.Name,
                        TotalShares = shares,
                        LockedShares = shares,
                        LockedDate = today,
                        CostPrice = (gross + fee) / shares,
                        PeakPrice = q.Price,
                        BuyDate = today,
                        EntryReason = reason
                    });
                }

                State.Trades.Insert(0, new SimTradeRecord
                {
                    Time = DateTime.Now.ToString("MM-dd HH:mm"),
                    Action = "买入",
                    Symbol = q.Symbol,
                    Code = q.Code,
                    Name = q.Name,
                    Price = q.Price,
                    Shares = shares,
                    Fee = fee,
                    RealizedPnl = 0,
                    Reason = reason
                });
                if (State.Trades.Count > 120) State.Trades.RemoveRange(120, State.Trades.Count - 120);

                message = "买入 " + q.Name + " " + shares + "股 @" + q.Price.ToString("F2");
                State.LastActionSummary = DateTime.Now.ToString("HH:mm") + " " + message;
                Save();
                return true;
            }
        }

        public bool TrySell(string symbol, StockQuote q, string reason, out string message)
        {
            message = "";
            if (q == null || !q.Loaded || q.Price <= 0)
            {
                message = "缺少实时报价，无法卖出";
                return false;
            }
            double limitPct = GetLimitThreshold(q.Code);
            if (q.Percent <= -limitPct)
            {
                message = q.Name + " 已跌停封板，A股规则无法卖出";
                return false;
            }

            RefreshDailyUnlock();
            lock (_lock)
            {
                var pos = State.Positions.FirstOrDefault(p => string.Equals(p.Symbol, symbol, StringComparison.OrdinalIgnoreCase));
                if (pos == null)
                {
                    message = "未持有该股票";
                    return false;
                }
                int sellable = pos.SellableShares;
                if (sellable <= 0)
                {
                    message = pos.Name + " 为今日买入，遵循A股T+1规则次交易日可卖";
                    return false;
                }

                double gross = sellable * q.Price;
                double fee = CalcSellFee(gross);
                double netProceeds = gross - fee;
                double costBasis = pos.CostPrice * sellable;
                double pnl = Math.Round(netProceeds - costBasis, 2);

                State.Cash = Math.Round(State.Cash + netProceeds, 2);
                State.TotalFees = Math.Round(State.TotalFees + fee, 2);
                State.RealizedPnl = Math.Round(State.RealizedPnl + pnl, 2);

                pos.TotalShares -= sellable;
                if (pos.TotalShares <= 0)
                    State.Positions.Remove(pos);

                State.Trades.Insert(0, new SimTradeRecord
                {
                    Time = DateTime.Now.ToString("MM-dd HH:mm"),
                    Action = "卖出",
                    Symbol = pos.Symbol,
                    Code = pos.Code,
                    Name = pos.Name,
                    Price = q.Price,
                    Shares = sellable,
                    Fee = fee,
                    RealizedPnl = pnl,
                    Reason = reason
                });
                if (State.Trades.Count > 120) State.Trades.RemoveRange(120, State.Trades.Count - 120);

                string pnlSign = pnl >= 0 ? "+" : "";
                message = "卖出 " + pos.Name + " " + sellable + "股 @" + q.Price.ToString("F2") + " (" + pnlSign + pnl.ToString("F0") + "元)";
                State.LastActionSummary = DateTime.Now.ToString("HH:mm") + " " + message;
                Save();
                return true;
            }
        }

        public async Task<string> RunAutoStrategyAsync(
            Dictionary<string, StockQuote> liveQuotes,
            IEnumerable<StockQuote> watchlistQuotes,
            StrategyParams brainParams,
            bool manualTrigger)
        {
            if (_evaluating) return "策略执行中...";
            RefreshDailyUnlock();
            var sp = brainParams ?? new StrategyParams();

            if (!manualTrigger && !State.AutoTradeEnabled) return "自动交易已暂停";
            if (!IsContinuousTradingTime())
            {
                string msg = "非A股连续竞价时段(09:30-11:30 / 13:00-14:57)，暂停委托";
                lock (_lock) { State.LastActionSummary = msg; }
                return msg;
            }

            _evaluating = true;
            try
            {
                var actions = new List<string>();

                // 1. Refresh peak prices & evaluate T+1 sell rules using evolved risk thresholds
                List<SimPosition> snapshot;
                lock (_lock) snapshot = State.Positions.ToList();

                if (snapshot.Count > 0)
                {
                    var heldQuotes = await QuoteService.FetchQuotesAsync(snapshot.Select(p => p.Symbol)).ConfigureAwait(false);
                    foreach (var kv in heldQuotes) liveQuotes[kv.Key] = kv.Value;

                    foreach (var pos in snapshot)
                    {
                        StockQuote q;
                        if (!heldQuotes.TryGetValue(pos.Symbol, out q) || !q.Loaded || q.Price <= 0) continue;
                        lock (_lock) { if (q.Price > pos.PeakPrice) pos.PeakPrice = q.Price; }

                        if (pos.SellableShares <= 0) continue; // T+1 locked today

                        double pnlPct = (q.Price - pos.CostPrice) / pos.CostPrice * 100.0;
                        double peakPct = (pos.PeakPrice - pos.CostPrice) / pos.CostPrice * 100.0;
                        double drawFromPeak = pos.PeakPrice > 0 ? (pos.PeakPrice - q.Price) / pos.PeakPrice * 100.0 : 0;

                        string sellReason = null;
                        if (pnlPct <= sp.StopLossPct) sellReason = "v" + sp.Generation + "止损(" + pnlPct.ToString("F1") + "%) · " + pos.EntryReason;
                        else if (pnlPct >= sp.TakeProfitPct) sellReason = "v" + sp.Generation + "止盈(+" + pnlPct.ToString("F1") + "%) · " + pos.EntryReason;
                        else if (peakPct >= 5.0 && drawFromPeak >= sp.TrailDrawdownPct) sellReason = "v" + sp.Generation + "回撤止盈 · " + pos.EntryReason;

                        if (sellReason != null)
                        {
                            string m;
                            if (TrySell(pos.Symbol, q, sellReason, out m)) actions.Add(m);
                        }
                    }
                }

                // 2. Evaluate new buys using evolved MinEntryScore, MaxPositions, TargetPosPct
                int maxPositions = sp.MaxPositions;
                int currentCount;
                double cashNow;
                double totalEquity;
                lock (_lock)
                {
                    currentCount = State.Positions.Count;
                    cashNow = State.Cash;
                    double mv = 0;
                    foreach (var p in State.Positions)
                    {
                        StockQuote pq;
                        double px = (liveQuotes.TryGetValue(p.Symbol, out pq) && pq.Loaded && pq.Price > 0) ? pq.Price : p.CostPrice;
                        mv += px * p.TotalShares;
                    }
                    totalEquity = cashNow + mv;
                }

                if (currentCount < maxPositions && cashNow >= 3000)
                {
                    var picks = await RecommendService.ScreenAsync(50.0, watchlistQuotes, false, sp).ConfigureAwait(false);
                    var eligible = picks
                        .Where(p => p.Score >= sp.MinEntryScore && p.Price >= 5.0 && p.Price <= 50.0 && p.Percent >= -2.5 && p.Percent <= 5.0)
                        .ToList();

                    if (eligible.Count > 0)
                    {
                        var buyQuotes = await QuoteService.FetchQuotesAsync(eligible.Take(8).Select(e => e.Symbol)).ConfigureAwait(false);
                        foreach (var kv in buyQuotes) liveQuotes[kv.Key] = kv.Value;

                        foreach (var pick in eligible)
                        {
                            int curPosCount;
                            lock (_lock)
                            {
                                curPosCount = State.Positions.Count;
                                if (curPosCount >= maxPositions) break;
                                if (State.Positions.Any(p => string.Equals(p.Symbol, pick.Symbol, StringComparison.OrdinalIgnoreCase)))
                                    continue;
                                cashNow = State.Cash;
                            }
                            if (cashNow < 2500) break;

                            StockQuote q;
                            if (!buyQuotes.TryGetValue(pick.Symbol, out q) || !q.Loaded) q = pick.Quote;
                            // Full-invested 4-way split: last slot deploys all remaining usable cash (rounded down to 100-share lots)
                            bool isLastSlot = (curPosCount == maxPositions - 1);
                            double targetBudget = isLastSlot
                                ? cashNow
                                : Math.Min(cashNow, totalEquity * sp.TargetPosPct);
                            if (targetBudget < q.Price * 100.0 + 6.0) continue;

                            string m;
                            if (TryBuy(q, targetBudget, "v" + sp.Generation + "建仓 · " + pick.Tag + "(" + pick.Score + "分)", out m))
                                actions.Add(m);
                        }
                    }
                }

                string summary;
                if (actions.Count > 0)
                    summary = string.Join("；", actions);
                else
                    summary = DateTime.Now.ToString("HH:mm") + " 算法v" + sp.Generation + " 巡检完成，维持当前仓位";

                lock (_lock)
                {
                    State.LastActionSummary = summary;
                    Save();
                }
                return summary;
            }
            catch (Exception ex)
            {
                return "策略巡检异常: " + ex.Message;
            }
            finally
            {
                _evaluating = false;
            }
        }

        private SimAccountState Load()
        {
            var st = new SimAccountState();
            if (!File.Exists(_filePath)) return st;
            try
            {
                foreach (var raw in File.ReadAllLines(_filePath, Encoding.UTF8))
                {
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    var parts = raw.Split('|');
                    string kind = parts[0];
                    if (kind == "META" && parts.Length >= 6)
                    {
                        st.InitialCapital = ParseD(parts[1], 100000.0);
                        st.Cash = ParseD(parts[2], 100000.0);
                        st.RealizedPnl = ParseD(parts[3], 0.0);
                        st.TotalFees = ParseD(parts[4], 0.0);
                        bool at;
                        st.AutoTradeEnabled = !bool.TryParse(parts[5], out at) || at;
                        if (parts.Length >= 7) st.LastActionSummary = parts[6];
                    }
                    else if (kind == "POS" && parts.Length >= 10)
                    {
                        st.Positions.Add(new SimPosition
                        {
                            Symbol = parts[1],
                            Code = parts[2],
                            Name = parts[3],
                            TotalShares = ParseI(parts[4], 0),
                            LockedShares = ParseI(parts[5], 0),
                            LockedDate = parts[6],
                            CostPrice = ParseD(parts[7], 0),
                            PeakPrice = ParseD(parts[8], 0),
                            BuyDate = parts[9],
                            EntryReason = parts.Length >= 11 ? parts[10] : ""
                        });
                    }
                    else if (kind == "TRD" && parts.Length >= 10)
                    {
                        st.Trades.Add(new SimTradeRecord
                        {
                            Time = parts[1],
                            Action = parts[2],
                            Symbol = parts[3],
                            Code = parts[4],
                            Name = parts[5],
                            Price = ParseD(parts[6], 0),
                            Shares = ParseI(parts[7], 0),
                            Fee = ParseD(parts[8], 0),
                            RealizedPnl = ParseD(parts[9], 0),
                            Reason = parts.Length >= 11 ? parts[10] : ""
                        });
                    }
                }
            }
            catch { }
            return st;
        }

        private void Save()
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine(string.Join("|",
                    "META",
                    State.InitialCapital.ToString("F2", CultureInfo.InvariantCulture),
                    State.Cash.ToString("F2", CultureInfo.InvariantCulture),
                    State.RealizedPnl.ToString("F2", CultureInfo.InvariantCulture),
                    State.TotalFees.ToString("F2", CultureInfo.InvariantCulture),
                    State.AutoTradeEnabled.ToString(),
                    Clean(State.LastActionSummary)));

                foreach (var p in State.Positions)
                {
                    sb.AppendLine(string.Join("|",
                        "POS", p.Symbol, p.Code, Clean(p.Name),
                        p.TotalShares, p.LockedShares, p.LockedDate ?? "",
                        p.CostPrice.ToString("F4", CultureInfo.InvariantCulture),
                        p.PeakPrice.ToString("F4", CultureInfo.InvariantCulture),
                        p.BuyDate ?? "", Clean(p.EntryReason)));
                }

                foreach (var t in State.Trades)
                {
                    sb.AppendLine(string.Join("|",
                        "TRD", t.Time, t.Action, t.Symbol, t.Code, Clean(t.Name),
                        t.Price.ToString("F2", CultureInfo.InvariantCulture),
                        t.Shares,
                        t.Fee.ToString("F2", CultureInfo.InvariantCulture),
                        t.RealizedPnl.ToString("F2", CultureInfo.InvariantCulture),
                        Clean(t.Reason)));
                }

                File.WriteAllText(_filePath, sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        private static string Clean(string s)
        {
            return string.IsNullOrEmpty(s) ? "" : s.Replace("|", " ").Replace("\r", "").Replace("\n", " ");
        }

        private static double ParseD(string s, double fallback)
        {
            double v;
            return double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out v) ? v : fallback;
        }

        private static int ParseI(string s, int fallback)
        {
            int v;
            return int.TryParse(s, out v) ? v : fallback;
        }
    }
}
