using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace StockFloat
{
    public class StockQuote
    {
        public string Symbol;        // e.g. sh603232, sz000536, hk00700
        public string Code;          // e.g. 603232
        public string Name;          // e.g. 格尔软件
        public double Price;
        public double PrevClose;
        public double Open;
        public double Change;
        public double Percent;
        public double High;
        public double Low;
        public double VolumeLots;    // 手
        public double AmountWan;     // 万元
        public double TurnoverRate;  // %
        public double PeRatio;
        public double Amplitude;     // %
        public double FloatCapYi;    // 流通市值(亿)
        public double TotalCapYi;    // 总市值(亿)
        public double LimitUp;
        public double LimitDown;
        public double OuterVol;      // 外盘(主动买手数)
        public double InnerVol;      // 内盘(主动卖手数)
        public double VolumeRatio;   // 量比
        public double Vwap;          // 日内均价
        public double[] BidPrice = new double[5];
        public long[] BidVol = new long[5];
        public double[] AskPrice = new double[5];
        public long[] AskVol = new long[5];
        public int BookLotSize; // Zero when the feed's order size unit is unknown.
        public int BookPriceDigits = 2;
        public InstitutionalFlowInfo InstFlow;
        public bool Loaded;
        public int OrderIndex;
    }

    public class InstitutionalFlowInfo
    {
        public string Symbol;
        public double MainNetWan;     // 主力净流入(万元) = 超大单 + 大单
        public double MainNetRatio;   // 主力净占比(%)
        public double SuperNetWan;    // 超大单净流入(万元, 机构核心资金)
        public double SuperNetRatio;  // 超大单净占比(%)
        public double LargeNetWan;    // 大单净流入(万元)
        public double LargeNetRatio;  // 大单净占比(%)
        public double SmallNetWan;    // 小单/散户净流入(万元)
        public double SmallNetRatio;  // 小单/散户净占比(%)
        public int BuyProb = 50;      // 机构买入概率 (6..94%)
        public int SellProb = 50;     // 机构卖出概率 (100 - BuyProb)
        public string SignalTag = "多空平衡"; // 机构强吸 / 机构偏买 / 多空平衡 / 机构偏卖 / 机构派发
        public bool HasFlowData;      // 是否获取到东财实时主力明细
        public DateTime FetchedAt;

        public string FormatNetWan(double wan)
        {
            string sign = wan >= 0 ? "+" : "-";
            double abs = Math.Abs(wan);
            if (abs >= 10000.0) return sign + (abs / 10000.0).ToString("F2") + "亿";
            if (abs >= 100.0) return sign + abs.ToString("F0") + "万";
            return sign + abs.ToString("F1") + "万";
        }

        public string ShortSummary
        {
            get
            {
                string prob = BuyProb >= 50 ? ("机构买" + BuyProb + "%") : ("机构卖" + SellProb + "%");
                if (HasFlowData)
                    return prob + "(" + SignalTag + ") 主力" + FormatNetWan(MainNetWan);
                return prob + "(" + SignalTag + ")";
            }
        }
    }

    public class StockSearchHit
    {
        public string Symbol;
        public string Code;
        public string Name;
        public string Market; // A股 / 港股
    }

    public class MinutePoint
    {
        public string Date;     // yyyy-MM-dd
        public string Time;     // "09:30"
        public double Price;
        public double AvgPrice; // VWAP
        public long Volume;     // delta lots in this minute
    }

    public class KLineBar
    {
        public string Date;
        public double Open;
        public double Close;
        public double High;
        public double Low;
        public double Volume;
    }

    public class AppConfig
    {
        public int BallX = -1;
        public int BallY = -1;
        public double Opacity = 0.95;
        public bool StealthMode = false;
        public int SortMode = 0;         // 0=跌幅↑, 1=涨幅↓, ...
        public bool Pinned = false;      // 默认点击弹窗外任意位置自动关闭
        public string BallSymbol = "sh000001";
        public string SourceEditor = "Qoder";
    }

    public static class QuoteService
    {
        private static readonly Encoding Gbk = Encoding.GetEncoding(936);

        static QuoteService()
        {
            try
            {
                ServicePointManager.SecurityProtocol =
                    SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11 | SecurityProtocolType.Tls;
            }
            catch { }
        }

        public static string NormalizeSymbol(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string s = raw.Trim().ToLowerInvariant();
            if (Regex.IsMatch(s, @"^(sh|sz|bj)\d{6}$")) return s;
            if (Regex.IsMatch(s, @"^hk\d{5}$")) return s;
            if (Regex.IsMatch(s, @"^\d{6}$"))
            {
                if (s.StartsWith("6") || s.StartsWith("5") || s.StartsWith("9")) return "sh" + s;
                if (s.StartsWith("4") || s.StartsWith("8")) return "bj" + s;
                return "sz" + s;
            }
            if (Regex.IsMatch(s, @"^\d{5}$")) return "hk" + s;
            return null;
        }

        public static bool IsAShareStock(string sym)
        {
            if (string.IsNullOrEmpty(sym)) return false;
            if (sym == "sh000001" || sym == "sh000016" || sym == "sh000300" || sym == "sh000688" || sym == "sz399001" || sym == "sz399006")
                return false;
            return Regex.IsMatch(sym, @"^(sh|sz|bj)\d{6}$");
        }

        public static List<string> ImportFromEditorSettings(string editorName, bool aShareOnly)
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string[] candidates = string.IsNullOrEmpty(editorName)
                ? new[] { "Qoder", "Code", "Antigravity", "Cursor", "Trae" }
                : new[] { editorName, "Qoder", "Code", "Antigravity", "Cursor" };

            foreach (var name in candidates.Distinct())
            {
                string path = Path.Combine(appData, name, "User", "settings.json");
                if (!File.Exists(path)) continue;
                try
                {
                    string raw = File.ReadAllText(path, Encoding.UTF8);
                    var m = Regex.Match(raw, "\"leek-fund\\.stocks\"\\s*:\\s*\\[([^\\]]*)\\]");
                    if (!m.Success) continue;
                    var list = new List<string>();
                    foreach (Match item in Regex.Matches(m.Groups[1].Value, "\"([^\"]+)\""))
                    {
                        string sym = NormalizeSymbol(item.Groups[1].Value);
                        if (sym == null) continue;
                        if (aShareOnly && !IsAShareStock(sym)) continue;
                        if (!list.Contains(sym)) list.Add(sym);
                    }
                    if (list.Count > 0) return list;
                }
                catch { }
            }
            return new List<string>
            {
                "sh600519", "sz000001", "sz300750", "sh601318", "sh600036"
            };
        }

        public static async Task<Dictionary<string, StockQuote>> FetchQuotesAsync(IEnumerable<string> symbols)
        {
            var result = new Dictionary<string, StockQuote>(StringComparer.OrdinalIgnoreCase);
            var unique = symbols.Where(s => !string.IsNullOrWhiteSpace(s))
                                .Select(s => s.Trim().ToLowerInvariant())
                                .Distinct()
                                .ToList();
            if (unique.Count == 0) return result;

            const int batchSize = 50;
            for (int i = 0; i < unique.Count; i += batchSize)
            {
                var batch = unique.Skip(i).Take(batchSize).ToList();
                string url = "https://qt.gtimg.cn/q=" + string.Join(",", batch);
                string payload = await Task.Run(() => DownloadString(url, Gbk)).ConfigureAwait(false);
                if (string.IsNullOrEmpty(payload)) continue;

                foreach (var rawLine in payload.Split(';'))
                {
                    string line = rawLine.Trim();
                    if (line.Length < 12 || !line.StartsWith("v_")) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 2) continue;
                    string sym = line.Substring(2, eq - 2).Trim().ToLowerInvariant();
                    int q1 = line.IndexOf('"', eq + 1);
                    int q2 = line.LastIndexOf('"');
                    if (q1 < 0 || q2 <= q1 + 1) continue;
                    string body = line.Substring(q1 + 1, q2 - q1 - 1);
                    string[] parts = body.Split('~');
                    if (parts.Length < 35) continue;

                    double price = ParseDouble(parts[3]);
                    double prev = ParseDouble(parts[4]);
                    double open = ParseDouble(parts[5]);
                    double chg = ParseDouble(parts[31]);
                    double pct = ParseDouble(parts[32]);
                    if (price <= 0 && prev > 0) price = prev;
                    if (Math.Abs(pct) < 0.0001 && price > 0 && prev > 0)
                    {
                        chg = price - prev;
                        pct = (chg / prev) * 100.0;
                    }

                    var q = new StockQuote
                    {
                        Symbol = sym,
                        Name = parts[1].Trim(),
                        Code = parts[2].Trim(),
                        Price = price,
                        PrevClose = prev,
                        Open = open,
                        Change = chg,
                        Percent = pct,
                        High = ParseDouble(parts[33]),
                        Low = ParseDouble(parts[34]),
                        VolumeLots = parts.Length > 36 ? ParseDouble(parts[36]) : 0,
                        AmountWan = parts.Length > 37 ? ParseDouble(parts[37]) : 0,
                        TurnoverRate = parts.Length > 38 ? ParseDouble(parts[38]) : 0,
                        PeRatio = parts.Length > 39 ? ParseDouble(parts[39]) : 0,
                        Amplitude = parts.Length > 43 ? ParseDouble(parts[43]) : 0,
                        FloatCapYi = parts.Length > 44 ? ParseDouble(parts[44]) : 0,
                        TotalCapYi = parts.Length > 45 ? ParseDouble(parts[45]) : 0,
                        LimitUp = parts.Length > 47 ? ParseDouble(parts[47]) : 0,
                        LimitDown = parts.Length > 48 ? ParseDouble(parts[48]) : 0,
                        OuterVol = parts.Length > 7 ? ParseDouble(parts[7]) : 0,
                        InnerVol = parts.Length > 8 ? ParseDouble(parts[8]) : 0,
                        VolumeRatio = parts.Length > 49 ? ParseDouble(parts[49]) : 0,
                        Vwap = parts.Length > 51 ? ParseDouble(parts[51]) : 0,
                        Loaded = true
                    };

                    if (parts.Length > 28)
                    {
                        string kind = parts.Length > 61 ? parts[61].Trim() : "";
                        if (IsAShareStock(sym) && (kind == "GP-A" || kind.StartsWith("GP-A-") ||
                            kind == "ETF" || (sym.StartsWith("bj") && kind == "GP")))
                            q.BookLotSize = 100;
                        if (kind == "ETF" || Regex.IsMatch(parts[3], @"\.\d{3}$"))
                            q.BookPriceDigits = 3;
                        for (int level = 0; level < 5; level++)
                        {
                            q.BidPrice[level] = ParseDouble(parts[9 + level * 2]);
                            q.BidVol[level] = ParseLong(parts[10 + level * 2]);
                            q.AskPrice[level] = ParseDouble(parts[19 + level * 2]);
                            q.AskVol[level] = ParseLong(parts[20 + level * 2]);
                        }
                    }

                    result[sym] = q;
                }
            }
            return result;
        }

        public static async Task<List<StockSearchHit>> SearchStocksAsync(string query)
        {
            var list = new List<StockSearchHit>();
            if (string.IsNullOrWhiteSpace(query)) return list;

            string trimmed = query.Trim();
            string url = "https://smartbox.gtimg.cn/s3/?v=2&q=" + Uri.EscapeDataString(trimmed) + "&t=all";
            string raw = await Task.Run(() => DownloadString(url, Encoding.UTF8)).ConfigureAwait(false);
            if (string.IsNullOrEmpty(raw)) return list;

            int q1 = raw.IndexOf('"');
            int q2 = raw.LastIndexOf('"');
            if (q1 < 0 || q2 <= q1 + 1) return list;

            string body = raw.Substring(q1 + 1, q2 - q1 - 1);
            if (string.IsNullOrEmpty(body) || body == "N") return list;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in body.Split('^'))
            {
                var parts = entry.Split('~');
                if (parts.Length < 4) continue;
                string mkt = parts[0].Trim().ToLowerInvariant();
                string code = parts[1].Trim();
                string name = DecodeUnicodeEscapes(parts[2].Trim());

                string sym = null;
                string mktLabel = null;
                if ((mkt == "sh" || mkt == "sz" || mkt == "bj") && Regex.IsMatch(code, @"^\d{6}$"))
                {
                    sym = mkt + code;
                    mktLabel = mkt.ToUpperInvariant();
                }
                else if (mkt == "hk" && Regex.IsMatch(code, @"^\d{5}$"))
                {
                    sym = "hk" + code;
                    mktLabel = "HK";
                }
                if (sym == null || !seen.Add(sym)) continue;

                list.Add(new StockSearchHit
                {
                    Symbol = sym,
                    Code = code,
                    Name = name,
                    Market = mktLabel
                });
                if (list.Count >= 8) break;
            }
            return list;
        }

        private static string DecodeUnicodeEscapes(string s)
        {
            if (string.IsNullOrEmpty(s) || s.IndexOf("\\u") < 0) return s;
            return Regex.Replace(s, @"\\u([0-9a-fA-F]{4})", m =>
                ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
        }

        public static async Task<List<MinutePoint>> FetchMinuteAsync(string symbol)
        {
            string key = NormalizeSymbol(symbol);
            if (key == null) return new List<MinutePoint>();
            return await Task.Run(() => LoadMinutes(key, url => DownloadString(url, Encoding.UTF8)))
                             .ConfigureAwait(false);
        }

        internal static List<MinutePoint> LoadMinutes(string key, Func<string, string> fetch)
        {
            string json = fetch("https://web.ifzq.gtimg.cn/appstock/app/minute/query?code=" + key);
            var points = ParseTencentMinutes(json, key);
            if (points.Count != 0 || key.StartsWith("hk")) return points;
            string id = (key.StartsWith("sh") ? "1." : "0.") + key.Substring(2);
            json = fetch("https://push2his.eastmoney.com/api/qt/stock/trends2/get?secid=" + id +
                "&fields1=f1,f2,f3,f4,f5,f6,f7,f8,f9,f10,f11&fields2=f51,f52,f53,f54,f55,f56,f57,f58&ndays=1&iscr=0");
            var data = ReadFeedData(json);
            object value;
            if (data == null || !data.TryGetValue("code", out value) || Convert.ToString(value) != key.Substring(2) ||
                !data.TryGetValue("market", out value) || Convert.ToString(value) != id.Substring(0,1) ||
                !data.TryGetValue("trends", out value) || !(value is object[])) return points;
            foreach (var row in (object[])value)
            {
                var fields = (row as string ?? "").Split(',');
                DateTime stamp;
                if (fields.Length < 8 || !DateTime.TryParseExact(fields[0], "yyyy-MM-dd HH:mm",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out stamp)) continue;
                double price = ParseDouble(fields[2]), avg = ParseDouble(fields[7]);
                if (!(price > 0) || double.IsInfinity(price)) continue;
                // Eastmoney reports per-minute volume, Tencent reports cumulative volume.
                points.Add(new MinutePoint { Date = fields[0].Substring(0,10), Time = fields[0].Substring(11),
                    Price = price, AvgPrice = avg > 0 && !double.IsInfinity(avg) ? avg : price,
                    Volume = Math.Max(0L, ParseLong(fields[5])) });
            }
            return points;
        }

        private static List<MinutePoint> ParseTencentMinutes(string json, string key)
        {
            var list = new List<MinutePoint>();
            var data = ReadFeedData(json);
            object value;
            foreach (string field in new[] { key, "data" })
            {
                if (data == null || !data.TryGetValue(field, out value)) return list;
                data = value as Dictionary<string, object>;
            }
            if (data == null || !data.TryGetValue("data", out value) || !(value is object[])) return list;
            object rawDate;
            DateTime date;
            string day = data.TryGetValue("date", out rawDate) &&
                DateTime.TryParseExact(Convert.ToString(rawDate), "yyyyMMdd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out date) ? date.ToString("yyyy-MM-dd") : "";
            long prevCumVol = 0;
            foreach (var row in (object[])value)
            {
                string[] fields = (row as string ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                DateTime timeOfDay;
                if (fields.Length < 3 || !DateTime.TryParseExact(fields[0], "HHmm", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out timeOfDay)) continue;
                string time = timeOfDay.ToString("HH:mm", CultureInfo.InvariantCulture);
                double price = ParseDouble(fields[1]);
                if (!(price > 0) || double.IsInfinity(price)) continue;
                long cumVol = ParseLong(fields[2]);
                double cumAmt = fields.Length >= 4 ? ParseDouble(fields[3]) : 0.0;
                long deltaVol = Math.Max(0, cumVol - prevCumVol);
                prevCumVol = cumVol;

                double avg = price;
                if (cumVol > 0 && cumAmt > 0)
                {
                    double vwap = cumAmt / (cumVol * 100.0);
                    if (vwap > price * 0.5 && vwap < price * 1.5)
                        avg = vwap;
                }

                list.Add(new MinutePoint
                {
                    Date = day, Time = time,
                    Price = price,
                    AvgPrice = avg,
                    Volume = deltaVol
                });
            }
            return list;
        }

        public static async Task<List<KLineBar>> FetchDailyKLineAsync(string symbol, int days = 60)
        {
            string key = NormalizeSymbol(symbol);
            if (key == null || days < 1) return new List<KLineBar>();
            return await Task.Run(() => LoadDailyBars(key, days, url => DownloadString(url, Encoding.UTF8)))
                             .ConfigureAwait(false);
        }

        internal static List<KLineBar> LoadDailyBars(string symbol, int days, Func<string, string> fetch)
        {
            // Both feeds use forward-adjusted prices. Never splice bars across feeds.
            if (!symbol.StartsWith("hk"))
            {
                string market = symbol.StartsWith("sh") ? "1" : "0";
                string url = "https://push2his.eastmoney.com/api/qt/stock/kline/get?secid=" +
                    market + "." + symbol.Substring(2) + "&klt=101&fqt=1&end=20500101&lmt=" + days +
                    "&fields1=f1,f2,f3,f4,f5,f6&fields2=f51,f52,f53,f54,f55,f56,f57,f58,f59,f60,f61";
                var bars = ParseDailyBars(fetch(url), symbol, true, days);
                if (bars.Count > 0) return bars;
            }
            string fallback = "https://ifzq.gtimg.cn/appstock/app/fqkline/get?param=" +
                              symbol + ",day,,," + days + ",qfq";
            return ParseDailyBars(fetch(fallback), symbol, false, days);
        }

        private static Dictionary<string, object> ReadFeedData(string json)
        {
            if (string.IsNullOrWhiteSpace(json) || !json.TrimStart().StartsWith("{")) return null;
            Dictionary<string, object> root;
            try
            {
                var parser = new System.Web.Script.Serialization.JavaScriptSerializer();
                root = parser.DeserializeObject(json) as Dictionary<string, object>;
            }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
            object value;
            if (root == null || !root.TryGetValue("data", out value)) return null;
            return value as Dictionary<string, object>;
        }

        private static List<KLineBar> ParseDailyBars(string json, string symbol, bool east, int days)
        {
            var bars = new List<KLineBar>();
            var data = ReadFeedData(json);
            if (data == null) return bars;
            object value;
            if (east)
            {
                if (!data.TryGetValue("code", out value) || Convert.ToString(value) != symbol.Substring(2) ||
                    !data.TryGetValue("market", out value) || Convert.ToString(value) != (symbol.StartsWith("sh") ? "1" : "0") ||
                    !data.TryGetValue("klines", out value)) return bars;
            }
            else
            {
                if (!data.TryGetValue(symbol, out value)) return bars;
                data = value as Dictionary<string, object>;
                if (data == null || (!data.TryGetValue("qfqday", out value) && !data.TryGetValue("day", out value))) return bars;
            }
            var rows = value as object[];
            if (rows == null) return bars;
            foreach (var row in rows)
            {
                object[] fields = east ? (row as string ?? "").Split(',') : row as object[];
                if (fields == null || fields.Length < 6) continue;
                string date = fields[0] as string;
                DateTime parsed;
                if (!DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed)) continue;
                var numbers = new double[5];
                int i = 0;
                for (; i < numbers.Length; i++)
                {
                    if (!double.TryParse(Convert.ToString(fields[i+1], CultureInfo.InvariantCulture),
                        NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[i]) ||
                        double.IsNaN(numbers[i]) || double.IsInfinity(numbers[i])) break;
                }
                if (i != 5 || numbers[3] <= 0 || numbers[4] < 0 ||
                    numbers[2] < Math.Max(numbers[0], numbers[1]) || numbers[3] > Math.Min(numbers[0], numbers[1])) continue;
                bars.Add(new KLineBar { Date = date, Open = numbers[0], Close = numbers[1],
                    High = numbers[2], Low = numbers[3], Volume = numbers[4] });
            }
            return bars.GroupBy(b => b.Date).Select(g => g.Last())
                .OrderByDescending(b => b.Date, StringComparer.Ordinal).Take(days).Reverse().ToList();
        }

        private static readonly object _flowCacheLock = new object();
        private static readonly Dictionary<string, InstitutionalFlowInfo> _flowCache =
            new Dictionary<string, InstitutionalFlowInfo>(StringComparer.OrdinalIgnoreCase);

        public static InstitutionalFlowInfo GetCachedInstFlow(string symbol)
        {
            if (string.IsNullOrEmpty(symbol)) return null;
            lock (_flowCacheLock)
            {
                InstitutionalFlowInfo info;
                if (_flowCache.TryGetValue(symbol, out info)) return info;
            }
            return null;
        }

        public static async Task<Dictionary<string, InstitutionalFlowInfo>> FetchInstFlowAsync(
            IEnumerable<string> symbols,
            Dictionary<string, StockQuote> quoteMap = null,
            bool forceRefresh = false)
        {
            var result = new Dictionary<string, InstitutionalFlowInfo>(StringComparer.OrdinalIgnoreCase);
            if (symbols == null) return result;

            var unique = symbols
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim().ToLowerInvariant())
                .Distinct()
                .ToList();
            if (unique.Count == 0) return result;

            var toFetch = new List<string>();
            DateTime now = DateTime.Now;
            lock (_flowCacheLock)
            {
                foreach (var sym in unique)
                {
                    InstitutionalFlowInfo cached;
                    if (!forceRefresh && _flowCache.TryGetValue(sym, out cached) && (now - cached.FetchedAt).TotalSeconds < 20.0)
                    {
                        result[sym] = cached;
                    }
                    else if (IsAShareStock(sym))
                    {
                        toFetch.Add(sym);
                    }
                }
            }

            if (toFetch.Count > 0)
            {
                const int batchSize = 35;
                for (int i = 0; i < toFetch.Count; i += batchSize)
                {
                    var batch = toFetch.Skip(i).Take(batchSize).ToList();
                    var secids = new List<string>();
                    var codeToSym = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var sym in batch)
                    {
                        if (sym.Length != 8) continue;
                        string prefix = sym.Substring(0, 2);
                        string code = sym.Substring(2);
                        string mkt = prefix == "sh" ? "1" : "0";
                        secids.Add(mkt + "." + code);
                        codeToSym[code] = sym;
                    }
                    if (secids.Count == 0) continue;

                    string url = "https://push2.eastmoney.com/api/qt/ulist.np/get?fltt=2&secids=" +
                                 string.Join(",", secids) +
                                 "&fields=f12,f2,f3,f62,f66,f69,f72,f75,f84,f87,f184";
                    string json = await Task.Run(() => DownloadString(url, Encoding.UTF8)).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(json))
                    {
                        foreach (Match obj in Regex.Matches(json, "\\{[^{}]+\\}"))
                        {
                            string block = obj.Value;
                            string code = ExtractJsonString(block, "f12");
                            if (string.IsNullOrEmpty(code)) continue;
                            string sym;
                            if (!codeToSym.TryGetValue(code, out sym)) continue;

                            var info = new InstitutionalFlowInfo
                            {
                                Symbol = sym,
                                MainNetWan = ExtractJsonDouble(block, "f62") / 10000.0,
                                MainNetRatio = ExtractJsonDouble(block, "f184"),
                                SuperNetWan = ExtractJsonDouble(block, "f66") / 10000.0,
                                SuperNetRatio = ExtractJsonDouble(block, "f69"),
                                LargeNetWan = ExtractJsonDouble(block, "f72") / 10000.0,
                                LargeNetRatio = ExtractJsonDouble(block, "f75"),
                                SmallNetWan = ExtractJsonDouble(block, "f84") / 10000.0,
                                SmallNetRatio = ExtractJsonDouble(block, "f87"),
                                HasFlowData = true,
                                FetchedAt = DateTime.Now
                            };
                            StockQuote q = null;
                            if (quoteMap != null) quoteMap.TryGetValue(sym, out q);
                            double pctFallback = ExtractJsonDouble(block, "f3");
                            ComputeInstProbability(info, q, pctFallback);
                            result[sym] = info;
                            if (q != null) q.InstFlow = info;
                            lock (_flowCacheLock) _flowCache[sym] = info;
                        }
                    }
                }
            }

            // Fallback microstructure estimate for any symbol missing Eastmoney flow
            foreach (var sym in unique)
            {
                if (result.ContainsKey(sym))
                {
                    StockQuote q;
                    if (quoteMap != null && quoteMap.TryGetValue(sym, out q) && q != null)
                        q.InstFlow = result[sym];
                    continue;
                }
                StockQuote q2 = null;
                if (quoteMap != null) quoteMap.TryGetValue(sym, out q2);
                if (q2 != null && q2.Loaded)
                {
                    var fb = new InstitutionalFlowInfo { Symbol = sym, HasFlowData = false, FetchedAt = DateTime.Now };
                    ComputeInstProbability(fb, q2, q2.Percent);
                    result[sym] = fb;
                    q2.InstFlow = fb;
                }
            }

            return result;
        }

        public static void ComputeInstProbability(InstitutionalFlowInfo info, StockQuote q, double pctFallback)
        {
            if (info == null) return;
            double pct = (q != null && q.Loaded) ? q.Percent : pctFallback;

            // Microstructure signal from Tencent L1 quote: active buy/sell, VWAP support, 5-level order book
            double microScore = 0.0;
            if (q != null && q.Loaded)
            {
                double totVol = q.OuterVol + q.InnerVol;
                if (totVol > 100.0)
                {
                    double oiImb = (q.OuterVol - q.InnerVol) / totVol; // -1..+1
                    microScore += Math.Tanh(oiImb * 2.5) * 0.48;
                }
                if (q.Vwap > 0 && q.Price > 0)
                {
                    double vwapGap = (q.Price - q.Vwap) / q.Vwap * 100.0;
                    microScore += Math.Tanh(vwapGap / 1.8) * 0.34;
                }
                long bidSum = 0, askSum = 0;
                for (int i = 0; i < 5; i++) { bidSum += q.BidVol[i]; askSum += q.AskVol[i]; }
                if (bidSum + askSum > 0)
                {
                    double obImb = (double)(bidSum - askSum) / (bidSum + askSum);
                    microScore += Math.Tanh(obImb * 1.6) * 0.18;
                }
            }

            double z;
            if (info.HasFlowData)
            {
                // 5-factor institutional accumulation/distribution logit model
                double superSig = Math.Tanh(info.SuperNetRatio / 4.2);                          // 超大单核心动向
                double mainSig = Math.Tanh(info.MainNetRatio / 6.2);                            // 主力净占比
                double divSig = Math.Tanh((info.MainNetRatio - info.SmallNetRatio) / 10.5);     // 机构买+散户卖背离

                // Stealth accumulation (+): strong main inflow while price stays calm
                // Distribution trap (-): price up while institutions dump
                double trapAdj = 0.0;
                if (info.MainNetRatio >= 2.0 && pct >= -1.2 && pct <= 3.2) trapAdj = 0.16;
                else if (info.MainNetRatio <= -2.0 && pct >= 1.5) trapAdj = -0.24;

                z = superSig * 1.05 + mainSig * 0.72 + divSig * 0.42 + microScore * 0.36 + trapAdj;
            }
            else
            {
                z = microScore * 1.15 + Math.Tanh(pct / 4.5) * 0.35;
            }

            double rawProb = 100.0 / (1.0 + Math.Exp(-z * 1.35));
            int buyProb = (int)Math.Round(rawProb);
            if (buyProb < 6) buyProb = 6;
            if (buyProb > 94) buyProb = 94;

            info.BuyProb = buyProb;
            info.SellProb = 100 - buyProb;
            if (buyProb >= 68) info.SignalTag = "机构强吸";
            else if (buyProb >= 58) info.SignalTag = "机构偏买";
            else if (buyProb <= 32) info.SignalTag = "机构派发";
            else if (buyProb <= 42) info.SignalTag = "机构偏卖";
            else info.SignalTag = "多空平衡";
        }

        private static string ExtractJsonString(string obj, string key)
        {
            var m = Regex.Match(obj, "\"" + key + "\":\"([^\"]*)\"");
            return m.Success ? m.Groups[1].Value : "";
        }

        private static double ExtractJsonDouble(string obj, string key)
        {
            var m = Regex.Match(obj, "\"" + key + "\":(-?[0-9]+(?:\\.[0-9]+)?)");
            return m.Success ? ParseDouble(m.Groups[1].Value) : 0.0;
        }

        private static string DownloadString(string url, Encoding encoding)
        {
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.Timeout = 6000;
                req.ReadWriteTimeout = 6000;
                req.UserAgent = "Mozilla/5.0";
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var stream = resp.GetResponseStream())
                using (var reader = new StreamReader(stream, encoding))
                {
                    return reader.ReadToEnd();
                }
            }
            catch
            {
                return "";
            }
        }

        private static double ParseDouble(string s)
        {
            double v;
            return double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out v) ? v : 0.0;
        }

        private static long ParseLong(string s)
        {
            long v;
            return long.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out v) ? v : 0L;
        }

        public static bool IsTradingTimeNow()
        {
            var now = DateTime.Now;
            if (now.DayOfWeek == DayOfWeek.Saturday || now.DayOfWeek == DayOfWeek.Sunday)
                return false;
            int hhmm = now.Hour * 100 + now.Minute;
            return (hhmm >= 915 && hhmm <= 1135) || (hhmm >= 1255 && hhmm <= 1505);
        }

        public static List<string> LoadWatchlist(string filePath)
        {
            if (File.Exists(filePath))
            {
                try
                {
                    var items = File.ReadAllLines(filePath, Encoding.UTF8)
                        .Select(NormalizeSymbol)
                        .Where(s => s != null)
                        .Distinct()
                        .ToList();
                    if (items.Count > 0) return items;
                }
                catch { }
            }
            var imported = ImportFromEditorSettings("Qoder", true);
            SaveWatchlist(filePath, imported);
            return imported;
        }

        public static void SaveWatchlist(string filePath, IEnumerable<string> symbols)
        {
            try
            {
                File.WriteAllLines(filePath, symbols.Distinct(), Encoding.UTF8);
            }
            catch { }
        }

        public static AppConfig LoadConfig(string filePath)
        {
            var cfg = new AppConfig();
            if (!File.Exists(filePath)) return cfg;
            try
            {
                foreach (var line in File.ReadAllLines(filePath, Encoding.UTF8))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim();
                    string v = line.Substring(eq + 1).Trim();
                    int iv; double dv; bool bv;
                    if (k == "BallX" && int.TryParse(v, out iv)) cfg.BallX = iv;
                    else if (k == "BallY" && int.TryParse(v, out iv)) cfg.BallY = iv;
                    else if (k == "Opacity" && double.TryParse(v, NumberStyles.Any, CultureInfo.InvariantCulture, out dv))
                        cfg.Opacity = Math.Max(0.4, Math.Min(1.0, dv));
                    else if (k == "StealthMode" && bool.TryParse(v, out bv)) cfg.StealthMode = bv;
                    else if (k == "SortMode" && int.TryParse(v, out iv)) cfg.SortMode = iv;
                    else if (k == "Pinned" && bool.TryParse(v, out bv)) cfg.Pinned = bv;
                    else if (k == "BallSymbol" && !string.IsNullOrEmpty(v)) cfg.BallSymbol = v;
                    else if (k == "SourceEditor" && !string.IsNullOrEmpty(v)) cfg.SourceEditor = v;
                }
            }
            catch { }
            return cfg;
        }

        public static void SaveConfig(string filePath, AppConfig cfg)
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("BallX=" + cfg.BallX);
                sb.AppendLine("BallY=" + cfg.BallY);
                sb.AppendLine("Opacity=" + cfg.Opacity.ToString("F2", CultureInfo.InvariantCulture));
                sb.AppendLine("StealthMode=" + cfg.StealthMode);
                sb.AppendLine("SortMode=" + cfg.SortMode);
                sb.AppendLine("Pinned=" + cfg.Pinned);
                sb.AppendLine("BallSymbol=" + cfg.BallSymbol);
                sb.AppendLine("SourceEditor=" + cfg.SourceEditor);
                File.WriteAllText(filePath, sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }
    }
}
