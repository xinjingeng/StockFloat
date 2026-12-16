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
        public double[] BidPrice = new double[5];
        public long[] BidVol = new long[5];
        public double[] AskPrice = new double[5];
        public long[] AskVol = new long[5];
        public bool Loaded;
        public int OrderIndex;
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
                        Loaded = true
                    };

                    if (parts.Length > 28)
                    {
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
            var list = new List<MinutePoint>();
            if (string.IsNullOrWhiteSpace(symbol)) return list;
            string url = "https://web.ifzq.gtimg.cn/appstock/app/minute/query?code=" + symbol.Trim().ToLowerInvariant();
            string json = await Task.Run(() => DownloadString(url, Encoding.UTF8)).ConfigureAwait(false);
            if (string.IsNullOrEmpty(json)) return list;

            // Match entries like "0930 23.04 8496 19574784.00"
            long prevCumVol = 0;
            foreach (Match m in Regex.Matches(json, "\"(\\d{4})\\s+([0-9.]+)\\s+([0-9]+)(?:\\s+([0-9.]+))?\""))
            {
                string hhmm = m.Groups[1].Value;
                string time = hhmm.Substring(0, 2) + ":" + hhmm.Substring(2, 2);
                double price = ParseDouble(m.Groups[2].Value);
                long cumVol = ParseLong(m.Groups[3].Value);
                double cumAmt = m.Groups[4].Success ? ParseDouble(m.Groups[4].Value) : 0.0;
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
                    Time = time,
                    Price = price,
                    AvgPrice = avg,
                    Volume = deltaVol
                });
            }
            return list;
        }

        public static async Task<List<KLineBar>> FetchDailyKLineAsync(string symbol, int days = 60)
        {
            var list = new List<KLineBar>();
            if (string.IsNullOrWhiteSpace(symbol)) return list;
            string url = "https://web.ifzq.gtimg.cn/appstock/app/fqkline/get?param=" +
                         symbol.Trim().ToLowerInvariant() + ",day,,," + days + ",qfq";
            string json = await Task.Run(() => DownloadString(url, Encoding.UTF8)).ConfigureAwait(false);
            if (string.IsNullOrEmpty(json)) return list;

            // Match arrays like ["2026-09-11","15.070","14.890","15.130","14.650","38009.000"]
            foreach (Match m in Regex.Matches(json, "\\[\"(\\d{4}-\\d{2}-\\d{2})\",\"([0-9.]+)\",\"([0-9.]+)\",\"([0-9.]+)\",\"([0-9.]+)\",\"([0-9.]+)\""))
            {
                list.Add(new KLineBar
                {
                    Date = m.Groups[1].Value,
                    Open = ParseDouble(m.Groups[2].Value),
                    Close = ParseDouble(m.Groups[3].Value),
                    High = ParseDouble(m.Groups[4].Value),
                    Low = ParseDouble(m.Groups[5].Value),
                    Volume = ParseDouble(m.Groups[6].Value)
                });
            }
            return list;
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
