using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace StockFloat
{
    internal sealed class Popularity
    {
        internal int EastRank, ThsRank;
        internal double Bonus { get { return RankPoints(EastRank) + RankPoints(ThsRank); } }
        private static double RankPoints(int rank)
        {
            // Ranks 1–4 add 2.5, then each group of four adds 0.1 less.
            return rank < 1 || rank > 100 ? 0 : (25 - (rank - 1) / 4) / 10.0;
        }
    }

    internal sealed class HotLists
    {
        internal readonly Dictionary<string, Popularity> Entries =
            new Dictionary<string, Popularity>(StringComparer.OrdinalIgnoreCase);
        internal bool HasEast, HasThs;
        internal string Sources
        {
            get { return HasEast ? (HasThs ? "双榜" : "仅东财") : (HasThs ? "仅同花顺" : "榜单不可用"); }
        }

        private static readonly object Sync = new object();
        private static Task<HotLists> current;
        private static DateTime expires;

        internal static Task<HotLists> FetchAsync()
        {
            lock (Sync)
            {
                if (current == null || (current.IsCompleted && DateTime.UtcNow >= expires))
                {
                    expires = DateTime.UtcNow.AddSeconds(45);
                    current = FetchBothAsync();
                }
                return current;
            }
        }

        private static async Task<HotLists> FetchBothAsync()
        {
            var east = Task.Run(() => Download(true));
            var ths = Task.Run(() => Download(false));
            await Task.WhenAll(east, ths).ConfigureAwait(false);
            return Parse(east.Result, ths.Result);
        }

        private static string Download(bool east)
        {
            try
            {
                string url = east ? "https://emappdata.eastmoney.com/stockrank/getAllCurrentList"
                    : "https://eq.10jqka.com.cn/open/api/hot_list/v1/hot_stock/a/hour/data.txt";
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Timeout = req.ReadWriteTimeout = 4500;
                req.UserAgent = "Mozilla/5.0";
                req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                if (east)
                {
                    req.Method = "POST";
                    req.ContentType = "application/json";
                    byte[] post = Encoding.UTF8.GetBytes(
                        "{\"appId\":\"appId01\",\"globalId\":\"786e4c21-70dc-435a-93bb-38\",\"marketType\":\"\",\"pageNo\":1,\"pageSize\":100}");
                    req.ContentLength = post.Length;
                    using (var stream = req.GetRequestStream()) stream.Write(post, 0, post.Length);
                }
                using (var response = req.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                    return reader.ReadToEnd();
            }
            catch (WebException) { return null; }
            catch (IOException) { return null; }
        }

        internal static HotLists Parse(string eastJson, string thsJson)
        {
            var result = new HotLists();
            result.HasEast = result.AddList(eastJson, true);
            result.HasThs = result.AddList(thsJson, false);
            return result;
        }

        private static object Field(object obj, string key)
        {
            var map = obj as Dictionary<string, object>;
            object value;
            return map != null && map.TryGetValue(key, out value) ? value : null;
        }

        private bool AddList(string json, bool east)
        {
            if (string.IsNullOrWhiteSpace(json) || !json.TrimStart().StartsWith("{")) return false;
            object root;
            try { root = new JavaScriptSerializer().DeserializeObject(json); }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
            if (Convert.ToString(Field(root, east ? "code" : "status_code")) != "0") return false;
            object data = Field(root, "data");
            var rows = (east ? data : Field(data, "stock_list")) as object[];
            if (rows == null) return false;
            bool valid = false;
            foreach (object row in rows)
            {
                string symbol = Convert.ToString(Field(row, east ? "sc" : "code")).ToLowerInvariant();
                if (!east)
                {
                    string market = Convert.ToString(Field(row, "market"));
                    if (market != "17" && market != "33") continue;
                    symbol = (market == "17" ? "sh" : "sz") + symbol;
                }
                int rank;
                if (!Regex.IsMatch(symbol, @"^(sh6|sz[03])\d{5}$") ||
                    !int.TryParse(Convert.ToString(Field(row, east ? "rk" : "order")), out rank) ||
                    rank < 1 || rank > 100) continue;
                Popularity entry;
                if (!Entries.TryGetValue(symbol, out entry)) Entries[symbol] = entry = new Popularity();
                if (east) entry.EastRank = entry.EastRank == 0 ? rank : Math.Min(entry.EastRank, rank);
                else entry.ThsRank = entry.ThsRank == 0 ? rank : Math.Min(entry.ThsRank, rank);
                valid = true;
            }
            return valid;
        }
    }
}
