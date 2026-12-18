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
        public bool PartialSold;        // 是否已完成第一阶段分批止盈(50%)
        public double AtrPct;           // 14日平均真实波幅占比(%)，用于动态风控
        public int SoftStopHits;        // 常规/破位止损连续确认次数(防洗盘毛刺)
        public int InstBuyProb = 50;    // 实时机构买入概率(6..94%)
        public double MainNetWan;       // 实时主力净流入(万元)
        public string InstTag;          // 机构强吸 / 机构偏买 / 多空平衡 / 机构偏卖 / 机构派发
        public string RiskBrief;        // 当前动态止盈止损状态摘要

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

    public class DynamicExitPlan
    {
        public double EffectiveStopLossPct;   // 动态止损线(负数)
        public double HardStopLossPct;        // 极端硬止损线(负数)
        public double Stage1TakeProfitPct;    // 分批止盈线(正数)
        public double EffectiveTakeProfitPct; // 全仓目标止盈线(正数)
        public double EffectiveTrailPct;      // 阶梯移动回撤止盈线(正数)
        public double BreakevenTriggerPct;    // 保本激活浮盈线(正数)
        public bool BreakevenActive;          // 是否已激活保本保护(+0.3%)
        public bool NearLimitUp;              // 是否逼近涨停(触发强势留仓豁免)
        public double AtrPct;                 // 使用的ATR%
        public double Ma5;
        public double Ma10;
        public double RelAlphaPct;            // 相对基准指数超额涨跌幅
        public int InstBuyProb = 50;          // 实时机构买入概率(%)
        public int InstSellProb = 50;         // 实时机构卖出概率(%)
        public string InstTag = "多空平衡";
        public double MainNetWan;
        public int HoldingTradingDays;
    }

    public class MarketRegimeSnapshot
    {
        public string Label = "震荡";         // 强势 / 震荡 / 偏弱 / 恐慌
        public double Score = 0.0;            // -2.0 .. +2.0
        public double ShIndexPct = 0.0;       // 上证指数涨跌幅
        public double CybIndexPct = 0.0;      // 创业板指涨跌幅
        public double Hs300Pct = 0.0;         // 沪深300涨跌幅
        public double BreadthUpRatio = 0.5;   // 观察池上涨占比
        public double SlScale = 1.0;          // 止损宽度系数(<1收紧, >1略宽)
        public double TpScale = 1.0;          // 止盈目标系数(>1放飞利润, <1见好就收)
        public double TrailScale = 1.0;       // 移动回撤系数(>1防洗出, <1紧锁利)
        public double BreakevenTriggerPct = 3.5;
        public int EntryScoreDelta = 0;       // 实时买入门槛动态偏移
        public bool PauseNewBuys = false;     // 极端恐慌时暂停普通新开仓
        public DateTime UpdatedAt = DateTime.MinValue;
    }

    internal class StockTechSnapshot
    {
        public double AtrPct;
        public double Ma5;
        public double Ma10;
        public List<string> Dates = new List<string>();
        public DateTime FetchedAt;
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
        private readonly Dictionary<string, StockTechSnapshot> _techCache = new Dictionary<string, StockTechSnapshot>(StringComparer.OrdinalIgnoreCase);
        private bool _evaluating;
        public SimAccountState State { get; private set; }
        public MarketRegimeSnapshot CurrentRegime { get; private set; }

        public SimPortfolioService(string filePath)
        {
            _filePath = filePath;
            CurrentRegime = new MarketRegimeSnapshot();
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
            return TrySell(symbol, q, -1, reason, false, out message);
        }

        public bool TrySell(string symbol, StockQuote q, int requestedShares, string reason, bool markPartialSold, out string message)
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

                int sellQty = sellable;
                if (requestedShares > 0 && requestedShares < sellable)
                {
                    int rounded = (requestedShares / 100) * 100;
                    if (rounded >= 100 && (sellable - rounded) >= 100)
                        sellQty = rounded;
                }

                double gross = sellQty * q.Price;
                double fee = CalcSellFee(gross);
                double netProceeds = gross - fee;
                double costBasis = pos.CostPrice * sellQty;
                double pnl = Math.Round(netProceeds - costBasis, 2);

                State.Cash = Math.Round(State.Cash + netProceeds, 2);
                State.TotalFees = Math.Round(State.TotalFees + fee, 2);
                State.RealizedPnl = Math.Round(State.RealizedPnl + pnl, 2);

                pos.TotalShares -= sellQty;
                if (pos.TotalShares <= 0)
                {
                    State.Positions.Remove(pos);
                }
                else
                {
                    if (markPartialSold) pos.PartialSold = true;
                    pos.SoftStopHits = 0;
                }

                State.Trades.Insert(0, new SimTradeRecord
                {
                    Time = DateTime.Now.ToString("MM-dd HH:mm"),
                    Action = "卖出",
                    Symbol = pos.Symbol,
                    Code = pos.Code,
                    Name = pos.Name,
                    Price = q.Price,
                    Shares = sellQty,
                    Fee = fee,
                    RealizedPnl = pnl,
                    Reason = reason
                });
                if (State.Trades.Count > 120) State.Trades.RemoveRange(120, State.Trades.Count - 120);

                string pnlSign = pnl >= 0 ? "+" : "";
                string verb = (pos.TotalShares > 0) ? "减仓" : "卖出";
                message = verb + " " + pos.Name + " " + sellQty + "股 @" + q.Price.ToString("F2") + " (" + pnlSign + pnl.ToString("F0") + "元)";
                State.LastActionSummary = DateTime.Now.ToString("HH:mm") + " " + message;
                Save();
                return true;
            }
        }

        private static double Clamp(double v, double min, double max)
        {
            return v < min ? min : (v > max ? max : v);
        }

        private static double GetBoardScale(string code)
        {
            if (string.IsNullOrEmpty(code)) return 1.0;
            if (code.StartsWith("300") || code.StartsWith("301") || code.StartsWith("688")) return 1.18;
            if (code.StartsWith("8") || code.StartsWith("4") || code.StartsWith("920")) return 1.28;
            return 1.0;
        }

        private static MarketRegimeSnapshot EvaluateMarketRegime(
            Dictionary<string, StockQuote> quotes,
            IEnumerable<StockQuote> watchlistQuotes)
        {
            var r = new MarketRegimeSnapshot { UpdatedAt = DateTime.Now };
            StockQuote sh = null, cyb = null, hs300 = null;
            if (quotes != null)
            {
                quotes.TryGetValue("sh000001", out sh);
                quotes.TryGetValue("sz399006", out cyb);
                quotes.TryGetValue("sh000300", out hs300);
            }

            double shPct = (sh != null && sh.Loaded) ? sh.Percent : 0.0;
            double cybPct = (cyb != null && cyb.Loaded) ? cyb.Percent : shPct;
            double hsPct = (hs300 != null && hs300.Loaded) ? hs300.Percent : shPct;
            r.ShIndexPct = shPct;
            r.CybIndexPct = cybPct;
            r.Hs300Pct = hsPct;

            // Intraday candle momentum: 低开高走(+) vs 高开低走(-)
            double intraMom = 0.0;
            if (sh != null && sh.Loaded && sh.Open > 0 && sh.Price > 0)
                intraMom += (sh.Price - sh.Open) / sh.Open * 100.0 * 0.55;
            if (cyb != null && cyb.Loaded && cyb.Open > 0 && cyb.Price > 0)
                intraMom += (cyb.Price - cyb.Open) / cyb.Open * 100.0 * 0.45;

            // Watchlist real-time market breadth
            double upRatio = 0.5;
            if (watchlistQuotes != null)
            {
                int total = 0, up = 0;
                foreach (var w in watchlistQuotes)
                {
                    if (w == null || !w.Loaded || w.Price <= 0) continue;
                    total++;
                    if (w.Percent > 0.05) up++;
                }
                if (total >= 5) upRatio = (double)up / total;
            }
            r.BreadthUpRatio = upRatio;

            double idxComposite = shPct * 0.45 + cybPct * 0.35 + hsPct * 0.20;
            double score = idxComposite * 0.65 + intraMom * 0.35 + (upRatio - 0.5) * 1.4;
            r.Score = Math.Round(Clamp(score, -2.0, 2.0), 2);

            if (r.Score >= 0.55)
            {
                // 强势进攻：放大止盈目标与移动容忍度，让利润奔跑
                r.Label = "强势";
                r.SlScale = 1.05;
                r.TpScale = 1.24;
                r.TrailScale = 1.12;
                r.BreakevenTriggerPct = 3.0;
                r.EntryScoreDelta = -2;
                r.PauseNewBuys = false;
            }
            else if (r.Score <= -1.05 || shPct <= -1.6 || cybPct <= -2.4)
            {
                // 恐慌避险：急收紧止损与移动止盈，提前激活保本，暂停普通开仓
                r.Label = "恐慌";
                r.SlScale = 0.78;
                r.TpScale = 0.76;
                r.TrailScale = 0.70;
                r.BreakevenTriggerPct = 1.8;
                r.EntryScoreDelta = 6;
                r.PauseNewBuys = true;
            }
            else if (r.Score <= -0.45)
            {
                // 偏弱防御：收紧止损与止盈落袋，提高新开仓门槛
                r.Label = "偏弱";
                r.SlScale = 0.88;
                r.TpScale = 0.85;
                r.TrailScale = 0.84;
                r.BreakevenTriggerPct = 2.2;
                r.EntryScoreDelta = 3;
                r.PauseNewBuys = false;
            }
            else
            {
                // 震荡分化：2-3日短线快进快出标准动态ATR策略
                r.Label = "震荡";
                r.SlScale = 1.00;
                r.TpScale = 1.00;
                r.TrailScale = 1.00;
                r.BreakevenTriggerPct = 2.5;
                r.EntryScoreDelta = 0;
                r.PauseNewBuys = false;
            }
            return r;
        }

        private async Task<StockTechSnapshot> GetOrFetchTechAsync(string symbol, StockQuote liveQuote)
        {
            StockTechSnapshot cached = null;
            lock (_lock)
            {
                StockTechSnapshot hit;
                if (_techCache.TryGetValue(symbol, out hit) && (DateTime.Now - hit.FetchedAt).TotalMinutes < 15.0)
                    cached = hit;
            }
            if (cached != null) return cached;

            var snap = new StockTechSnapshot { FetchedAt = DateTime.Now };
            try
            {
                var bars = await QuoteService.FetchDailyKLineAsync(symbol, 22).ConfigureAwait(false);
                if (bars != null && bars.Count >= 6)
                {
                    foreach (var b in bars) snap.Dates.Add(b.Date);

                    // Compute 14-day ATR%
                    int n = bars.Count;
                    int start = Math.Max(1, n - 14);
                    double trSum = 0.0;
                    int trCnt = 0;
                    for (int i = start; i < n; i++)
                    {
                        double prevC = bars[i - 1].Close;
                        if (prevC <= 0) continue;
                        double tr = Math.Max(bars[i].High - bars[i].Low,
                            Math.Max(Math.Abs(bars[i].High - prevC), Math.Abs(bars[i].Low - prevC)));
                        trSum += (tr / prevC) * 100.0;
                        trCnt++;
                    }
                    if (trCnt > 0) snap.AtrPct = Math.Round(trSum / trCnt, 2);

                    // Compute MA5 / MA10 blending latest live price if today's bar is not yet appended
                    var closes = bars.Select(b => b.Close).ToList();
                    string today = DateTime.Now.ToString("yyyy-MM-dd");
                    if (liveQuote != null && liveQuote.Loaded && liveQuote.Price > 0)
                    {
                        if (bars[n - 1].Date == today) closes[closes.Count - 1] = liveQuote.Price;
                        else closes.Add(liveQuote.Price);
                    }
                    if (closes.Count >= 5)
                        snap.Ma5 = closes.Skip(closes.Count - 5).Average();
                    if (closes.Count >= 10)
                        snap.Ma10 = closes.Skip(closes.Count - 10).Average();
                }
            }
            catch { }

            lock (_lock) _techCache[symbol] = snap;
            return snap;
        }

        private static int CountHoldingTradingDays(string buyDate, StockTechSnapshot tech)
        {
            if (string.IsNullOrEmpty(buyDate)) return 0;
            if (tech != null && tech.Dates != null && tech.Dates.Count > 0)
            {
                int cnt = 0;
                foreach (var d in tech.Dates)
                {
                    if (string.CompareOrdinal(d, buyDate) > 0) cnt++;
                }
                string today = DateTime.Now.ToString("yyyy-MM-dd");
                if (string.CompareOrdinal(today, buyDate) > 0 && (tech.Dates.Count == 0 || tech.Dates[tech.Dates.Count - 1] != today))
                    cnt++;
                return cnt;
            }
            DateTime bd;
            if (!DateTime.TryParseExact(buyDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out bd))
                return 0;
            int weekdays = 0;
            for (var dt = bd.Date.AddDays(1); dt <= DateTime.Today; dt = dt.AddDays(1))
            {
                if (dt.DayOfWeek != DayOfWeek.Saturday && dt.DayOfWeek != DayOfWeek.Sunday)
                    weekdays++;
            }
            return weekdays;
        }

        public DynamicExitPlan ComputeLiveExitPlan(SimPosition pos, StockQuote q, StrategyParams sp)
        {
            StockTechSnapshot tech = null;
            lock (_lock)
            {
                if (pos != null && !string.IsNullOrEmpty(pos.Symbol))
                    _techCache.TryGetValue(pos.Symbol, out tech);
            }
            InstitutionalFlowInfo flow = (q != null && q.InstFlow != null)
                ? q.InstFlow
                : (pos != null ? QuoteService.GetCachedInstFlow(pos.Symbol) : null);
            return ComputeDynamicExitPlan(pos, q, sp ?? new StrategyParams(), CurrentRegime ?? new MarketRegimeSnapshot(), tech, flow);
        }

        private static DynamicExitPlan ComputeDynamicExitPlan(
            SimPosition pos,
            StockQuote q,
            StrategyParams sp,
            MarketRegimeSnapshot regime,
            StockTechSnapshot tech,
            InstitutionalFlowInfo flow)
        {
            var plan = new DynamicExitPlan();
            string code = (pos != null && !string.IsNullOrEmpty(pos.Code)) ? pos.Code : (q != null ? q.Code : "");
            double boardScale = GetBoardScale(code);
            double atr = (tech != null && tech.AtrPct > 0.4) ? tech.AtrPct : (pos != null && pos.AtrPct > 0.4 ? pos.AtrPct : 0.0);
            plan.AtrPct = atr;
            plan.Ma5 = tech != null ? tech.Ma5 : 0.0;
            plan.Ma10 = tech != null ? tech.Ma10 : 0.0;
            plan.HoldingTradingDays = pos != null ? CountHoldingTradingDays(pos.BuyDate, tech) : 0;

            int instBuy = flow != null ? flow.BuyProb : (pos != null && pos.InstBuyProb > 0 ? pos.InstBuyProb : 50);
            plan.InstBuyProb = instBuy;
            plan.InstSellProb = 100 - instBuy;
            plan.InstTag = flow != null ? flow.SignalTag : (pos != null && !string.IsNullOrEmpty(pos.InstTag) ? pos.InstTag : "多空平衡");
            plan.MainNetWan = flow != null ? flow.MainNetWan : (pos != null ? pos.MainNetWan : 0.0);

            // Benchmark index for relative alpha (20cm -> 创业板指为主, 主板 -> 上证+沪深300为主)
            bool is20cm = boardScale > 1.1;
            double benchPct = is20cm
                ? (regime.CybIndexPct * 0.65 + regime.ShIndexPct * 0.35)
                : (regime.ShIndexPct * 0.60 + regime.Hs300Pct * 0.40);
            double stockPct = (q != null && q.Loaded) ? q.Percent : 0.0;
            double relAlpha = stockPct - benchPct;
            plan.RelAlphaPct = Math.Round(relAlpha, 2);

            // Relative-strength adaptive multipliers: 留强去弱最大化收益
            double alphaTpMult = 1.0;
            double alphaSlMult = 1.0;
            double alphaTrailMult = 1.0;
            if (relAlpha >= 2.5 && stockPct > 1.0)
            {
                alphaTpMult = 1.24;
                alphaTrailMult = 1.12;
                alphaSlMult = 1.05;
            }
            else if (relAlpha <= -2.5 && stockPct < -0.5)
            {
                alphaSlMult = 0.82;
                alphaTpMult = 0.85;
                alphaTrailMult = 0.82;
            }

            // Institutional Buy/Sell Probability adaptive multipliers:
            // 机构强吸 -> 防止洗盘甩下车，放宽移动回撤与止盈上限
            // 机构派发 -> 及时收紧回撤/止损，提前锁住收益防阴跌
            double instTpMult = 1.0;
            double instSlMult = 1.0;
            double instTrailMult = 1.0;
            double instBeAdjust = 0.0;
            if (instBuy >= 68)
            {
                instTpMult = 1.18;
                instTrailMult = 1.26;
                instSlMult = 1.08;
                instBeAdjust = 0.4;
            }
            else if (instBuy >= 58)
            {
                instTpMult = 1.08;
                instTrailMult = 1.10;
                instSlMult = 1.03;
            }
            else if (instBuy <= 32)
            {
                instTpMult = 0.78;
                instTrailMult = 0.72;
                instSlMult = 0.84;
                instBeAdjust = -0.9;
            }
            else if (instBuy <= 42)
            {
                instTpMult = 0.88;
                instTrailMult = 0.84;
                instSlMult = 0.92;
                instBeAdjust = -0.4;
            }

            // 1. Short-term (2-3 day) ATR + Board + MarketRegime + Alpha + InstFlow Stop-Loss
            double baseSl = Clamp(sp.StopLossPct, -5.5, -2.5) * boardScale;
            double blendedSl = atr > 0 ? (baseSl * 0.50 + (-Clamp(atr * 1.25, 2.6, 5.8)) * 0.50) : baseSl;
            plan.EffectiveStopLossPct = Math.Round(Clamp(blendedSl * regime.SlScale * alphaSlMult * instSlMult, -6.2, -2.5), 1);
            plan.HardStopLossPct = Math.Round(Math.Max(-8.0, plan.EffectiveStopLossPct - 1.5), 1);

            // 2. Short-term (2-3 day) ATR + Board + MarketRegime + Alpha + InstFlow Take-Profit
            double baseTp = Clamp(sp.TakeProfitPct, 5.0, 11.5) * boardScale;
            double blendedTp = atr > 0 ? (baseTp * 0.50 + Clamp(atr * 2.25, 5.5, 13.0) * 0.50) : baseTp;
            plan.EffectiveTakeProfitPct = Math.Round(Clamp(blendedTp * regime.TpScale * alphaTpMult * instTpMult, 4.8, 16.5), 1);
            plan.Stage1TakeProfitPct = Math.Round(Clamp(plan.EffectiveTakeProfitPct * 0.58, 3.5, 8.2), 1);

            // 3. Tiered Short-Term Trailing Drawdown (activates faster at +3.8% peak, tightens on big bursts)
            double baseTrail = Clamp(sp.TrailDrawdownPct, 1.5, 3.2) * boardScale;
            double blendedTrail = atr > 0 ? (baseTrail * 0.50 + Clamp(atr * 0.68, 1.5, 3.6) * 0.50) : baseTrail;
            double effTrail = Clamp(blendedTrail * regime.TrailScale * alphaTrailMult * instTrailMult, 1.4, 4.2);

            double cost = (pos != null && pos.CostPrice > 0) ? pos.CostPrice : (q != null ? q.Price : 0);
            double peak = (pos != null && pos.PeakPrice > 0) ? pos.PeakPrice : (q != null ? q.Price : cost);
            if (q != null && q.Loaded && q.Price > peak) peak = q.Price;
            double peakPct = cost > 0 ? (peak - cost) / cost * 100.0 : 0.0;

            if (peakPct >= 10.0) effTrail = Math.Max(1.4, effTrail * 0.72);
            else if (peakPct >= 6.5) effTrail = Math.Max(1.6, effTrail * 0.84);
            plan.EffectiveTrailPct = Math.Round(effTrail, 1);

            // 4. Faster Short-Term Breakeven Shield (+2.5% default) & Limit-Up Exemption
            plan.BreakevenTriggerPct = Math.Round(Clamp(regime.BreakevenTriggerPct + instBeAdjust, 1.6, 3.6), 1);
            plan.BreakevenActive = (pos != null && pos.PartialSold) || peakPct >= plan.BreakevenTriggerPct;
            double limitPct = GetLimitThreshold(code);
            plan.NearLimitUp = (q != null && q.Loaded && q.Percent >= limitPct - 1.0);

            return plan;
        }

        private static string FormatRiskBrief(SimPosition pos, DynamicExitPlan plan, double peakPct)
        {
            string dayTag = plan.HoldingTradingDays > 0 ? ("T+" + plan.HoldingTradingDays + "·") : "T+0·";
            string instPart = plan.InstBuyProb >= 50
                ? ("机构买" + plan.InstBuyProb + "%")
                : ("机构卖" + plan.InstSellProb + "%");
            string slText = plan.BreakevenActive
                ? "保本+0.3%"
                : ("损" + plan.EffectiveStopLossPct.ToString("F1") + "%");
            string tpText;
            if (plan.NearLimitUp)
                tpText = "涨停豁免";
            else if (pos != null && pos.PartialSold)
                tpText = "已减半·撤" + plan.EffectiveTrailPct.ToString("F1") + "%";
            else if (peakPct >= 3.8)
                tpText = "峰+" + peakPct.ToString("F1") + "%·撤" + plan.EffectiveTrailPct.ToString("F1") + "%";
            else
                tpText = "减半+" + plan.Stage1TakeProfitPct.ToString("F1") + "%·盈+" + plan.EffectiveTakeProfitPct.ToString("F1") + "%";

            return instPart + " · " + dayTag + slText + " · " + tpText;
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
                string today = DateTime.Now.ToString("yyyy-MM-dd");
                int hhmm = DateTime.Now.Hour * 100 + DateTime.Now.Minute;
                bool morningWashout = (hhmm >= 930 && hhmm < 950);

                // 0. Fetch benchmark indices + held stock quotes in one real-time batch
                List<SimPosition> snapshot;
                lock (_lock) snapshot = State.Positions.ToList();

                var fetchSyms = new List<string> { "sh000001", "sz399006", "sh000300" };
                foreach (var p in snapshot)
                {
                    if (!fetchSyms.Contains(p.Symbol)) fetchSyms.Add(p.Symbol);
                }
                var batchQuotes = await QuoteService.FetchQuotesAsync(fetchSyms).ConfigureAwait(false);
                foreach (var kv in batchQuotes) liveQuotes[kv.Key] = kv.Value;

                var regime = EvaluateMarketRegime(liveQuotes, watchlistQuotes);
                CurrentRegime = regime;

                // 1. Evaluate dynamic ATR + Market-Regime + Institutional-Flow + Tiered Trailing / Partial-TP / Stop-Loss exits
                if (snapshot.Count > 0)
                {
                    var heldFlowMap = await QuoteService.FetchInstFlowAsync(snapshot.Select(p => p.Symbol), liveQuotes, manualTrigger).ConfigureAwait(false);

                    foreach (var pos in snapshot)
                    {
                        StockQuote q;
                        if (!batchQuotes.TryGetValue(pos.Symbol, out q) || !q.Loaded || q.Price <= 0) continue;

                        InstitutionalFlowInfo flow = null;
                        if (heldFlowMap != null) heldFlowMap.TryGetValue(pos.Symbol, out flow);
                        var tech = await GetOrFetchTechAsync(pos.Symbol, q).ConfigureAwait(false);

                        lock (_lock)
                        {
                            if (tech.AtrPct > 0.4) pos.AtrPct = tech.AtrPct;
                            if (flow != null)
                            {
                                pos.InstBuyProb = flow.BuyProb;
                                pos.MainNetWan = flow.MainNetWan;
                                pos.InstTag = flow.SignalTag;
                            }
                            double observedHigh = string.Equals(pos.BuyDate, today, StringComparison.Ordinal)
                                ? q.Price
                                : Math.Max(q.Price, q.High);
                            if (observedHigh > pos.PeakPrice) pos.PeakPrice = observedHigh;
                        }

                        double pnlPct = pos.CostPrice > 0 ? (q.Price - pos.CostPrice) / pos.CostPrice * 100.0 : 0.0;
                        double peakPct = pos.CostPrice > 0 ? (pos.PeakPrice - pos.CostPrice) / pos.CostPrice * 100.0 : 0.0;
                        double drawFromPeak = pos.PeakPrice > 0 ? (pos.PeakPrice - q.Price) / pos.PeakPrice * 100.0 : 0.0;

                        var plan = ComputeDynamicExitPlan(pos, q, sp, regime, tech, flow);
                        string brief = FormatRiskBrief(pos, plan, peakPct);

                        if (pos.SellableShares <= 0)
                        {
                            lock (_lock) { pos.RiskBrief = brief; }
                            continue; // T+1 locked today
                        }

                        string sellReason = null;
                        int sellShares = -1; // -1 = sell all sellable
                        bool markPartial = false;

                        // Priority 1: Extreme Hard Circuit-Breaker Stop (immediate full exit, no waiting)
                        if (pnlPct <= plan.HardStopLossPct)
                        {
                            sellReason = "v" + sp.Generation + "硬止损(" + pnlPct.ToString("F1") + "%/" + regime.Label + ") · " + pos.EntryReason;
                        }
                        // Priority 2: Breakeven Shield (never turn a winner or partial-sold runner into a big loss)
                        else if (plan.BreakevenActive && pnlPct <= 0.30)
                        {
                            string beLabel = pnlPct >= 0 ? "保本止盈" : "破保本止损";
                            sellReason = "v" + sp.Generation + beLabel + "(峰+" + peakPct.ToString("F1") + "%→" + (pnlPct >= 0 ? "+" : "") + pnlPct.ToString("F1") + "%) · " + pos.EntryReason;
                        }
                        // Priority 2.5: Proactive Institutional Distribution Take-Profit (机构卖概率>=70%且跌破日内均价线提前锁利)
                        else if (plan.InstSellProb >= 70 && pnlPct >= 2.2 && q.Vwap > 0 && q.Price < q.Vwap * 0.996 && !plan.NearLimitUp)
                        {
                            sellReason = "v" + sp.Generation + "机构派发锁利(卖" + plan.InstSellProb + "%,+" + pnlPct.ToString("F1") + "%) · " + pos.EntryReason;
                        }
                        // Priority 3: Tiered Short-Term Trailing Drawdown (activates at +3.8% peak; guards institutional washouts)
                        else if ((peakPct >= 3.8 || (pos.PartialSold && peakPct >= 2.4)))
                        {
                            double allowedDraw = plan.NearLimitUp ? Math.Min(plan.EffectiveTrailPct, 1.8) : plan.EffectiveTrailPct;
                            if (peakPct >= 10.0)
                                allowedDraw = Math.Min(allowedDraw, Math.Max(1.4, peakPct * 0.30));
                            bool instWashoutGuard = plan.InstBuyProb >= 70 && q.Vwap > 0 && q.Price >= q.Vwap * 0.998;
                            if (drawFromPeak >= allowedDraw && !instWashoutGuard)
                            {
                                sellReason = "v" + sp.Generation + "短线移动止盈(峰+" + peakPct.ToString("F1") + "%,撤" + drawFromPeak.ToString("F1") + "%/买" + plan.InstBuyProb + "%) · " + pos.EntryReason;
                            }
                        }

                        // Priority 4: Partial Take-Profit / Target Take-Profit (exempt if surging near limit-up)
                        if (sellReason == null && !plan.NearLimitUp)
                        {
                            if (!pos.PartialSold && pos.SellableShares >= 200 && pnlPct >= plan.Stage1TakeProfitPct && pnlPct < plan.EffectiveTakeProfitPct)
                            {
                                int halfQty = ((pos.SellableShares / 2) / 100) * 100;
                                if (halfQty >= 100 && (pos.SellableShares - halfQty) >= 100)
                                {
                                    sellShares = halfQty;
                                    markPartial = true;
                                    sellReason = "v" + sp.Generation + "分批止盈50%(+" + pnlPct.ToString("F1") + "%/" + regime.Label + ") · " + pos.EntryReason;
                                }
                            }
                            else if (pnlPct >= plan.EffectiveTakeProfitPct)
                            {
                                // Strong intraday leader (>=+4.5% today) not yet scaled out: sell 50% first and let runner ride with breakeven+trailing
                                if (!pos.PartialSold && pos.SellableShares >= 200 && q.Percent >= 4.5 && regime.Score >= -0.2)
                                {
                                    int halfQty = ((pos.SellableShares / 2) / 100) * 100;
                                    if (halfQty >= 100 && (pos.SellableShares - halfQty) >= 100)
                                    {
                                        sellShares = halfQty;
                                        markPartial = true;
                                        sellReason = "v" + sp.Generation + "强势减半锁利(+" + pnlPct.ToString("F1") + "%,留仓奔跑) · " + pos.EntryReason;
                                    }
                                }
                                if (sellReason == null)
                                    sellReason = "v" + sp.Generation + "目标止盈(+" + pnlPct.ToString("F1") + "%/" + regime.Label + ") · " + pos.EntryReason;
                            }
                        }

                        // Priority 5: Dynamic Short-Term Stop-Loss & MA5 Lifeline Breakdown (with anti-shakeout confirmation)
                        if (sellReason == null)
                        {
                            bool hitDynamicSl = pnlPct <= plan.EffectiveStopLossPct;
                            bool hitMa5Break = tech.Ma5 > 0 && q.Price < tech.Ma5 * 0.992 &&
                                               pnlPct <= Math.Max(plan.EffectiveStopLossPct * 0.65, -2.0) &&
                                               (q.Percent <= -1.5 || plan.InstSellProb >= 58);

                            if (hitDynamicSl || hitMa5Break)
                            {
                                int hits;
                                lock (_lock) { pos.SoftStopHits++; hits = pos.SoftStopHits; }
                                bool confirmImmediate = manualTrigger ||
                                    hits >= 2 ||
                                    (!morningWashout && q.Open > 0 && q.Price < q.Open && (q.Percent <= -2.5 || plan.InstSellProb >= 62 || regime.Score <= -0.7));

                                if (confirmImmediate)
                                {
                                    string tag = hitDynamicSl
                                        ? ("短线止损(" + pnlPct.ToString("F1") + "%,线" + plan.EffectiveStopLossPct.ToString("F1") + "%/" + regime.Label + ")")
                                        : ("破5日线止损(" + pnlPct.ToString("F1") + "%,卖" + plan.InstSellProb + "%)");
                                    sellReason = "v" + sp.Generation + tag + " · " + pos.EntryReason;
                                }
                                else
                                {
                                    brief = "⚠触及止损待确认(" + hits + "/2) · " + brief;
                                }
                            }
                            else if (pnlPct > plan.EffectiveStopLossPct + 0.30)
                            {
                                lock (_lock) { pos.SoftStopHits = 0; }
                            }
                        }

                        // Priority 6: Strict 2-3 Day Short-Term Horizon Discipline (快进快出，绝不把短线做成套牢盘)
                        if (sellReason == null && !plan.NearLimitUp)
                        {
                            bool strongRunner = q.Percent >= 3.5 && plan.InstBuyProb >= 65 && (q.Vwap <= 0 || q.Price >= q.Vwap);
                            // T+3 (第3个交易日14:20后): 除非正在主升强加速，否则短线到期自动兑现换仓
                            if (plan.HoldingTradingDays >= 3 && hhmm >= 1420 && !strongRunner)
                            {
                                sellReason = "v" + sp.Generation + "T+" + plan.HoldingTradingDays + "短线到期兑现(" + (pnlPct >= 0 ? "+" : "") + pnlPct.ToString("F1") + "%) · " + pos.EntryReason;
                            }
                            // T+2 (第2个交易日14:25后): 若两天仍不涨且弱于均价线/机构偏卖，提前换仓抓明天强股
                            else if (plan.HoldingTradingDays == 2 && hhmm >= 1425 && !pos.PartialSold &&
                                     pnlPct < 0.8 && (plan.InstSellProb >= 55 || (q.Vwap > 0 && q.Price < q.Vwap * 0.996)))
                            {
                                sellReason = "v" + sp.Generation + "T+2弱势换仓(" + (pnlPct >= 0 ? "+" : "") + pnlPct.ToString("F1") + "%,卖" + plan.InstSellProb + "%) · " + pos.EntryReason;
                            }
                        }

                        lock (_lock) { pos.RiskBrief = brief; }

                        if (sellReason != null)
                        {
                            string m;
                            if (TrySell(pos.Symbol, q, sellShares, sellReason, markPartial, out m))
                                actions.Add(m);
                        }
                    }
                }

                // 2. Evaluate new buys dynamically adapted to live market regime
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

                // Short-term golden timing window adjustments:
                // 09:30-09:42 开盘剧烈波动期提高门槛防追高; 14:15-14:55 尾盘明牌黄金潜伏期(T+1隔夜风险最小)略优门槛
                bool openingChaos = (hhmm >= 930 && hhmm < 942);
                bool lateGoldenWindow = (hhmm >= 1415 && hhmm <= 1455);
                int timeScoreAdj = openingChaos ? 4 : (lateGoldenWindow && regime.Score > -0.45 ? -2 : 0);
                int minInstBuy = openingChaos ? 62 : 52;
                int liveMinScore = (int)Clamp(sp.MinEntryScore + regime.EntryScoreDelta + timeScoreAdj, 72, 90);
                bool allowBuy = !regime.PauseNewBuys || manualTrigger;
                if (allowBuy && currentCount < maxPositions && cashNow >= 3000)
                {
                    var picks = await RecommendService.ScreenAsync(50.0, watchlistQuotes, false, sp).ConfigureAwait(false);
                    // Short-term entry filter: active momentum, no long upper-wick trap, institutional buying bias
                    var eligible = picks
                        .Where(p => p.Score >= liveMinScore &&
                                    p.Price >= 5.0 && p.Price <= 50.0 &&
                                    p.Percent >= -1.8 && p.Percent <= 6.8 &&
                                    (p.High <= p.Price || (p.High - p.Price) / p.Price * 100.0 <= 2.8) &&
                                    (p.InstFlow == null || p.InstFlow.BuyProb >= minInstBuy))
                        .OrderByDescending(p => p.Score + (p.InstFlow != null ? (p.InstFlow.BuyProb - 50) * 0.30 : 0.0))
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
                            // Intraday VWAP confirmation: avoid catching falling intraday dumps below VWAP
                            if (q.Vwap > 0 && q.Price < q.Vwap * 0.994 && q.Percent < 0) continue;

                            // In weak/panic regime, cap single position size slightly for safety; in normal/bullish deploy full slots
                            double regimePosScale = regime.Score <= -0.45 ? 0.85 : 1.0;
                            bool isLastSlot = (curPosCount == maxPositions - 1) && regime.Score > -0.45;
                            double targetBudget = isLastSlot
                                ? cashNow
                                : Math.Min(cashNow, totalEquity * sp.TargetPosPct * regimePosScale);
                            if (targetBudget < q.Price * 100.0 + 6.0) continue;

                            string instNote = pick.InstFlow != null ? ("·机构买" + pick.InstFlow.BuyProb + "%") : "";
                            string m;
                            if (TryBuy(q, targetBudget, "v" + sp.Generation + "短线(" + regime.Label + instNote + ") · " + pick.Tag + "(" + pick.Score + "分)", out m))
                                actions.Add(m);
                        }
                    }
                }

                string idxTag = "短线·" + regime.Label + "(沪" + (regime.ShIndexPct >= 0 ? "+" : "") + regime.ShIndexPct.ToString("F2") + "%/创" + (regime.CybIndexPct >= 0 ? "+" : "") + regime.CybIndexPct.ToString("F2") + "%)";
                string summary;
                if (actions.Count > 0)
                    summary = idxTag + " · " + string.Join("；", actions);
                else
                    summary = DateTime.Now.ToString("HH:mm") + " " + idxTag + " · v" + sp.Generation + "短线监控中";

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
                            EntryReason = parts.Length >= 11 ? parts[10] : "",
                            PartialSold = parts.Length >= 12 && parts[11] == "1",
                            AtrPct = parts.Length >= 13 ? ParseD(parts[12], 0.0) : 0.0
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
                        p.BuyDate ?? "", Clean(p.EntryReason),
                        p.PartialSold ? "1" : "0",
                        p.AtrPct.ToString("F2", CultureInfo.InvariantCulture)));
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
