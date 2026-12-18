using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;

namespace StockFloat
{
    public class RecommendPanel : UserControl
    {
        private readonly AppConfig _cfg;
        private readonly Func<List<StockQuote>> _getWatchlistQuotes;
        private readonly Func<StrategyParams> _getBrainParams;
        private readonly Func<string, bool> _isInWatchlist;
        private readonly Func<string, bool> _onAddWatchlist;
        private readonly Action<RecommendItem> _onOpenDetail;

        private float _scale = 1f;
        private int S(int px) { return (int)Math.Round(px * _scale); }

        private bool _watchlistOnly;
        private double _maxPrice = 50.0;
        private readonly double[] _pricePresets = { 50.0, 30.0, 20.0, 80.0 };
        private int _pricePresetIdx = 0;
        private bool _loading, _qualifiedOnly, _hotOnly;
        private int _revision;
        private ScreenSummary _summary;
        private Button _btnQualified, _btnHot;
        private readonly Timer _refreshTimer = new Timer { Interval = 5000 };
        private DateTime _lastScreenAt = DateTime.MinValue;
        private List<RecommendItem> _items = new List<RecommendItem>();

        private Button _btnMarket;
        private Button _btnWatchOnly;
        private Button _btnMaxPrice;
        private Button _btnRefresh;
        private Label _lblHint;
        private RecommendListCanvas _canvas;

        private static readonly Color BgWindow = Color.FromArgb(30, 30, 30);
        private static readonly Color BgBar = Color.FromArgb(36, 38, 42);
        private static readonly Color BorderColor = Color.FromArgb(54, 58, 64);
        private static readonly Color TextPrimary = Color.FromArgb(228, 232, 238);
        private static readonly Color TextMuted = Color.FromArgb(148, 156, 168);
        private static readonly Color AccentBlue = Color.FromArgb(14, 124, 232);

        public RecommendPanel(
            AppConfig cfg,
            Func<List<StockQuote>> getWatchlistQuotes,
            Func<StrategyParams> getBrainParams,
            Func<string, bool> isInWatchlist,
            Func<string, bool> onAddWatchlist,
            Action<RecommendItem> onOpenDetail)
        {
            _cfg = cfg;
            _getWatchlistQuotes = getWatchlistQuotes;
            _getBrainParams = getBrainParams;
            _isInWatchlist = isInWatchlist;
            _onAddWatchlist = onAddWatchlist;
            _onOpenDetail = onOpenDetail;

            using (var g = CreateGraphics())
                _scale = Math.Max(1f, g.DpiX / 96f);

            Dock = DockStyle.Fill;
            BackColor = BgWindow;
            DoubleBuffered = true;
            BuildUi();
            _refreshTimer.Tick += delegate {
                if (Visible && QuoteService.IsTradingTimeNow()) EnsureLoaded();
            };
            VisibleChanged += delegate {
                _refreshTimer.Enabled = Visible;
                if (Visible) EnsureLoaded();
            };
            Disposed += delegate { _refreshTimer.Dispose(); };
        }

        private void BuildUi()
        {
            // 1. Top Control Strip
            var top = new Panel
            {
                Dock = DockStyle.Top,
                Height = S(36),
                BackColor = BgBar,
                Padding = new Padding(S(10), S(5), S(10), S(5))
            };
            top.Paint += (s, e) =>
            {
                using (var pen = new Pen(BorderColor))
                    e.Graphics.DrawLine(pen, 0, top.Height - 1, top.Width, top.Height - 1);
            };

            _btnMarket = MakePill("综合", S(9), S(48));
            _btnMarket.Click += (s, e) => { _watchlistOnly = false; UpdateControlStyles(); RunScreenAsync(true); };

            _btnWatchOnly = MakePill("自选", S(59), S(48));
            _btnWatchOnly.Click += (s, e) => { _watchlistOnly = true; UpdateControlStyles(); RunScreenAsync(true); };

            _btnMaxPrice = MakePill("≤50元", S(114), S(56));
            _btnMaxPrice.BackColor = Color.FromArgb(48, 52, 60);
            _btnMaxPrice.ForeColor = Color.FromArgb(250, 204, 82);
            _btnMaxPrice.Click += (s, e) =>
            {
                _pricePresetIdx = (_pricePresetIdx + 1) % _pricePresets.Length;
                _maxPrice = _pricePresets[_pricePresetIdx];
                _btnMaxPrice.Text = "≤" + ((int)_maxPrice) + "元";
                RunScreenAsync(true);
            };

            _btnHot = MakePill("热门", S(177), S(52));
            _btnHot.Click += delegate {
                _hotOnly = !_hotOnly;
                UpdateControlStyles();
                if (_summary != null) DisplayResults(false);
            };
            top.Controls.Add(_btnHot);
            _btnQualified = MakePill("只看达标", S(232), S(68));
            _btnQualified.Click += delegate {
                _qualifiedOnly = !_qualifiedOnly;
                UpdateControlStyles();
                if (_summary != null) DisplayResults(false);
            };
            top.Controls.Add(_btnQualified);
            _btnRefresh = new Button
            {
                Text = "↻ 刷新",
                Dock = DockStyle.Right,
                Width = S(66),
                FlatStyle = FlatStyle.Flat,
                UseCompatibleTextRendering = false,
                BackColor = Color.FromArgb(46, 50, 58),
                ForeColor = TextPrimary,
                Font = new Font("Microsoft YaHei UI", 8.2f),
                Cursor = Cursors.Hand
            };
            _btnRefresh.FlatAppearance.BorderSize = 0;
            _btnRefresh.FlatAppearance.MouseOverBackColor = Color.FromArgb(62, 68, 78);
            _btnRefresh.Click += (s, e) => RunScreenAsync(true);

            top.Controls.Add(_btnRefresh);
            top.Controls.Add(_btnMarket);
            top.Controls.Add(_btnWatchOnly);
            top.Controls.Add(_btnMaxPrice);

            // 2. Disclaimer footer strip
            _lblHint = new Label
            {
                Text = "2–3 日短线筛选 · 评分仅供模拟参考",
                Dock = DockStyle.Bottom,
                Height = S(22),
                BackColor = Color.FromArgb(26, 27, 30),
                ForeColor = Color.FromArgb(172, 182, 196),
                Font = new Font("Microsoft YaHei UI", 7.6f),
                TextAlign = ContentAlignment.MiddleCenter
            };

            // 3. Scrollable Cards Canvas
            _canvas = new RecommendListCanvas(_cfg, _scale, _isInWatchlist)
            {
                Dock = DockStyle.Fill
            };
            _canvas.CardClicked += item =>
            {
                if (_onOpenDetail != null) _onOpenDetail(item);
            };
            _canvas.AddClicked += item =>
            {
                if (_onAddWatchlist != null)
                {
                    _onAddWatchlist(item.Symbol);
                    _canvas.Invalidate();
                }
            };

            Controls.Add(_canvas);
            Controls.Add(top);
            Controls.Add(_lblHint);
            UpdateControlStyles();
        }

        private Button MakePill(string text, int x, int w)
        {
            var b = new Button
            {
                Text = text,
                Location = new Point(x, S(5)),
                Size = new Size(w, S(25)),
                FlatStyle = FlatStyle.Flat,
                UseCompatibleTextRendering = false,
                Font = new Font("Microsoft YaHei UI", 8.2f),
                Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderSize = 0;
            return b;
        }

        private void UpdateControlStyles()
        {
            _btnHot.BackColor = _hotOnly ? Color.FromArgb(115, 68, 26) : Color.FromArgb(46, 49, 55);
            _btnHot.ForeColor = _hotOnly ? Color.White : Color.FromArgb(255, 184, 95);
            _btnQualified.BackColor = _qualifiedOnly ? AccentBlue : Color.FromArgb(46, 49, 55);
            _btnQualified.ForeColor = _qualifiedOnly ? Color.White : TextMuted;
            _btnMarket.BackColor = !_watchlistOnly ? AccentBlue : Color.FromArgb(46, 49, 55);
            _btnMarket.ForeColor = !_watchlistOnly ? Color.White : TextMuted;
            _btnWatchOnly.BackColor = _watchlistOnly ? AccentBlue : Color.FromArgb(46, 49, 55);
            _btnWatchOnly.ForeColor = _watchlistOnly ? Color.White : TextMuted;
        }

        private double _shownMaxPrice;
        private bool _shownWatchlist;
        private DateTime _nextScan;
        private bool _stale;

        public void EnsureLoaded()
        {
            if (!_loading && DateTime.UtcNow >= _nextScan) RunScreenAsync(false);
        }

        private void DisplayResults(bool keepPosition)
        {
            var scope = _hotOnly ? _items.Where(x => x.Heat != null).ToList() : _items;
            var shown = _qualifiedOnly ? scope.Where(x => x.Qualified).ToList() : scope;
            string empty = "暂无符合条件的股票，可调整价格上限或筛选范围";
            if (_hotOnly && scope.Count == 0)
                empty = _summary.Ranks.Entries.Count == 0 ? "人气榜暂不可用，可取消「热门」查看普通筛选" :
                    "本轮复筛没有上榜股票，可取消「热门」或调整价格上限";
            else if (scope.Count > 0 && _qualifiedOnly)
                empty = "本轮暂无达标项，取消「只看达标」查看原因";
            _canvas.SetItems(shown, empty, keepPosition);
            string source = _summary.Ranks.Sources;
            if (_summary.HotOnlySource) source += " · 仅榜单";
            if (_summary.HotQuotesIncomplete) source += " · 缺行情";
            _lblHint.Text = (_stale ? "缓存 " : "") + _lastScreenAt.ToString("HH:mm") +
                "  " + source + "  扫描" + _summary.Scanned + "  复筛" + _items.Count +
                "  上榜" + _items.Count(x => x.Heat != null) + "  达标" + scope.Count(x => x.Qualified) +
                "  门槛" + _summary.MinScore + "分";
        }

        public async void RunScreenAsync(bool force)
        {
            if (_loading && !force) return;
            int request = ++_revision;
            bool same = _summary != null && _shownWatchlist == _watchlistOnly && _shownMaxPrice == _maxPrice;
            _loading = true;
            _btnRefresh.Enabled = false;
            _btnRefresh.Text = "筛选中...";
            if (!same)
            {
                _summary = null;
                _items = new List<RecommendItem>();
                _canvas.SetLoading(true, _maxPrice, _watchlistOnly);
                _lblHint.Text = "正在核对日K与资金流向";
            }

            try
            {
                var wl = _getWatchlistQuotes != null ? _getWatchlistQuotes() : null;
                var bp = _getBrainParams != null ? _getBrainParams() : null;
                var info = new ScreenSummary();
                var res = await RecommendService.ScreenCoreAsync(_maxPrice, wl, _watchlistOnly, bp, info);
                if (IsDisposed || request != _revision) return;
                if (info.Unavailable) throw new InvalidOperationException("No market snapshot");
                _items = res;
                _summary = info;
                _shownWatchlist = _watchlistOnly;
                _shownMaxPrice = _maxPrice;
                _stale = false;
                _lastScreenAt = DateTime.Now;
                _nextScan = DateTime.UtcNow.AddMinutes(1);
                DisplayResults(same);
            }
            catch (Exception ex)
            {
                if (IsDisposed || request != _revision) return;
                System.Diagnostics.Trace.WriteLine(ex.Message);
                _nextScan = DateTime.UtcNow.AddSeconds(30);
                _stale = true;
                if (same) DisplayResults(true);
                else
                {
                    _canvas.SetItems(_items, "行情获取失败，请稍后刷新", false);
                    _lblHint.Text = "未获取到有效行情";
                }
            }
            finally
            {
                if (!IsDisposed && request == _revision)
                {
                    _loading = false;
                    _btnRefresh.Enabled = true;
                    _btnRefresh.Text = "↻ 刷新";
                }
            }
        }

        public void RefreshTheme()
        {
            _canvas.Invalidate();
        }
    }

    internal class RecommendListCanvas : Control
    {
        private readonly AppConfig _cfg;
        private readonly float _scale;
        private readonly Func<string, bool> _isInWatchlist;
        private int S(int px) { return (int)Math.Round(px * _scale); }

        private List<RecommendItem> _items = new List<RecommendItem>();
        private bool _loading;
        private double _maxPrice = 50.0;
        private bool _watchlistOnly;
        private string _emptyText = "";
        private int _scrollOffset;
        private int _hoverIdx = -1;
        private readonly Dictionary<int, Rectangle> _addBtnRects = new Dictionary<int, Rectangle>();

        private int CardHeight { get { return S(123); } }
        private int CardGap { get { return S(6); } }
        private int Stride { get { return CardHeight + CardGap; } }

        public event Action<RecommendItem> CardClicked;
        public event Action<RecommendItem> AddClicked;

        private readonly Font _fontTitle = new Font("Microsoft YaHei UI", 9.2f, FontStyle.Bold);
        private readonly Font _fontNum = new Font("Consolas", 9f, FontStyle.Bold);
        private readonly Font _fontSmall = new Font("Microsoft YaHei UI", 8f);
        private readonly Font _fontBadge = new Font("Microsoft YaHei UI", 7.8f, FontStyle.Bold);

        private static readonly Color ColorUp = Color.FromArgb(244, 78, 78);
        private static readonly Color ColorDown = Color.FromArgb(38, 200, 108);

        public RecommendListCanvas(AppConfig cfg, float scale, Func<string, bool> isInWatchlist)
        {
            _cfg = cfg;
            _scale = scale;
            _isInWatchlist = isInWatchlist;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            BackColor = Color.FromArgb(30, 30, 30);
            Cursor = Cursors.Hand;
        }

        public void SetLoading(bool loading, double maxPrice, bool watchlistOnly)
        {
            _loading = loading;
            _maxPrice = maxPrice;
            _watchlistOnly = watchlistOnly;
            Invalidate();
        }

        public void SetItems(List<RecommendItem> items, string emptyText, bool keepPosition)
        {
            _loading = false;
            _items = items;
            _emptyText = emptyText;
            if (!keepPosition) _scrollOffset = 0;
            _hoverIdx = -1;
            _addBtnRects.Clear();
            ClampScroll();
            Invalidate();
        }

        private int MaxScroll
        {
            get { return Math.Max(0, _items.Count * Stride + S(12) - Height); }
        }

        private void ClampScroll()
        {
            if (_scrollOffset < 0) _scrollOffset = 0;
            if (_scrollOffset > MaxScroll) _scrollOffset = MaxScroll;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _fontTitle.Dispose();
                _fontNum.Dispose();
                _fontSmall.Dispose();
                _fontBadge.Dispose();
            }
            base.Dispose(disposing);
        }

        private int HitCard(Point location)
        {
            int offset = location.Y + _scrollOffset - S(6);
            if (location.X < S(10) || location.X >= Width - S(16) || offset < 0 ||
                offset % Stride >= CardHeight || offset / Stride >= _items.Count) return -1;
            return offset / Stride;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            _scrollOffset -= Math.Sign(e.Delta) * S(54);
            ClampScroll();
            _hoverIdx = HitCard(e.Location);
            _addBtnRects.Clear();
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int next = HitCard(e.Location);
            if (next != _hoverIdx) { _hoverIdx = next; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverIdx != -1) { _hoverIdx = -1; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (e.Button != MouseButtons.Left || _loading) return;

            foreach (var kv in _addBtnRects)
            {
                if (kv.Value.Contains(e.Location) && kv.Key >= 0 && kv.Key < _items.Count)
                {
                    if (AddClicked != null && (_isInWatchlist == null || !_isInWatchlist(_items[kv.Key].Symbol))) AddClicked(_items[kv.Key]);
                    return;
                }
            }

            int idx = HitCard(e.Location);
            if (idx >= 0 && idx < _items.Count && CardClicked != null)
                CardClicked(_items[idx]);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ClampScroll();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(BackColor);
            _addBtnRects.Clear();

            if (_loading)
            {
                DrawCenterText(g, "正在扫描" + (_watchlistOnly ? "自选" : "活跃股与人气榜") + " ≤" + ((int)_maxPrice) + "元标的并计算20日均线...");
                return;
            }
            if (_items.Count == 0)
            {
                DrawCenterText(g, _emptyText);
                return;
            }

            int padX = S(10);
            int cardW = Width - padX * 2 - S(6);
            var leftFmt = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
            var rightFmt = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
            var centerFmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

            for (int i = 0; i < _items.Count; i++)
            {
                int y = S(6) + i * Stride - _scrollOffset;
                if (y + CardHeight < 0 || y > Height) continue;

                var item = _items[i];
                var cardRect = new Rectangle(padX, y, cardW, CardHeight);
                bool hovered = i == _hoverIdx;

                using (var bg = new SolidBrush(hovered ? Color.FromArgb(44, 48, 56) : Color.FromArgb(36, 38, 43)))
                    FillRoundRect(g, bg, cardRect, S(7));
                using (var pen = new Pen(hovered ? Color.FromArgb(80, 128, 180) : Color.FromArgb(52, 56, 64)))
                    DrawRoundRect(g, pen, cardRect, S(7));

                // Row 1: Score pill + Name/Code + Price/% + "+自选" button
                int r1Y = y + S(6);
                int r1H = S(22);

                // Score badge
                Color scoreBg = _cfg.StealthMode
                    ? Color.FromArgb(58, 62, 70)
                    : (item.Qualified ? Color.FromArgb(30, 88, 62) : Color.FromArgb(72, 58, 26));
                Color scoreFg = _cfg.StealthMode
                    ? Color.FromArgb(215, 220, 228)
                    : (item.Qualified ? Color.FromArgb(110, 238, 170) : Color.FromArgb(252, 211, 77));
                var scoreRect = new Rectangle(padX + S(8), r1Y + S(2), S(38), S(18));
                using (var br = new SolidBrush(scoreBg)) FillRoundRect(g, br, scoreRect, S(4));
                using (var br = new SolidBrush(scoreFg)) g.DrawString(item.HasHistory ? item.Score + "分" : "—", _fontBadge, br, scoreRect, centerFmt);

                // +自选 button on far right
                bool inWl = _isInWatchlist != null && _isInWatchlist(item.Symbol);
                int btnW = S(46);
                var btnRect = new Rectangle(cardRect.Right - S(8) - btnW, r1Y + S(1), btnW, S(20));
                _addBtnRects[i] = btnRect;
                using (var br = new SolidBrush(inWl ? Color.FromArgb(50, 54, 62) : Color.FromArgb(14, 124, 232)))
                    FillRoundRect(g, br, btnRect, S(4));
                using (var br = new SolidBrush(inWl ? Color.FromArgb(140, 148, 160) : Color.White))
                    g.DrawString(inWl ? "已自选" : "+自选", _fontBadge, br, btnRect, centerFmt);

                // Price + Percent
                bool isUp = item.Percent > 0.0001;
                bool isDown = item.Percent < -0.0001;
                Color pctColor = _cfg.StealthMode
                    ? Color.FromArgb(208, 214, 222)
                    : (isUp ? ColorUp : (isDown ? ColorDown : Color.FromArgb(208, 214, 222)));
                string sign = item.Percent > 0 ? "+" : "";
                string priceTxt = item.Price.ToString("F2") + " " + sign + item.Percent.ToString("F2") + "%";
                var priceRect = new Rectangle(btnRect.Left - S(104), r1Y, S(98), r1H);
                using (var br = new SolidBrush(pctColor))
                    g.DrawString(priceTxt, _fontNum, br, priceRect, rightFmt);

                // Name + Code
                var nameRect = new Rectangle(scoreRect.Right + S(6), r1Y, Math.Max(S(60), priceRect.Left - scoreRect.Right - S(8)), r1H);
                using (var br = new SolidBrush(Color.FromArgb(234, 238, 244)))
                    g.DrawString(item.Name + " " + item.Code, _fontTitle, br, nameRect, leftFmt);

                int left = padX + S(8), right = cardRect.Right - S(8);
                var tagRect = new Rectangle(left, y + S(31), S(58), S(18));
                Color tagBg = _cfg.StealthMode ? Color.FromArgb(52, 56, 64) : Color.FromArgb(30, 58, 86);
                Color tagFg = _cfg.StealthMode ? Color.LightGray : Color.FromArgb(116, 196, 255);
                using (var br = new SolidBrush(tagBg)) FillRoundRect(g, br, tagRect, S(4));
                using (var br = new SolidBrush(tagFg)) g.DrawString(item.Tag, _fontBadge, br, tagRect, centerFmt);
                var flow = item.InstFlow;
                bool measured = flow != null && flow.HasFlowData;
                string net = measured ? "主力 " + flow.FormatNetWan(flow.MainNetWan) : "主力 —";
                Color neutral = Color.FromArgb(178, 188, 202);
                Color flowColor = _cfg.StealthMode || !measured || flow.MainNetWan == 0 ? neutral :
                    (flow.MainNetWan > 0 ? ColorUp : ColorDown);
                var flowRect = new Rectangle(right - S(111), tagRect.Y, S(111), tagRect.Height);
                using (var br = new SolidBrush(flowColor)) g.DrawString(net, _fontSmall, br, flowRect, rightFmt);
                using (var br = new SolidBrush(scoreFg))
                    g.DrawString(item.Review, _fontSmall, br, new Rectangle(tagRect.Right + S(6), tagRect.Y,
                        flowRect.Left - tagRect.Right - S(6), tagRect.Height), leftFmt);

                var heat = item.Heat;
                if (heat != null)
                {
                    bool both = heat.EastRank > 0 && heat.ThsRank > 0;
                    string ranks = heat.EastRank > 0 ? "东财 #" + heat.EastRank : "";
                    if (heat.ThsRank > 0) ranks += (both ? "     " : "") + "同花顺 #" + heat.ThsRank;
                    Color hot = _cfg.StealthMode ? neutral : Color.FromArgb(255, 188, 110);
                    using (var br = new SolidBrush(hot))
                    {
                        g.DrawString((both ? "双榜   " : "上榜   ") + ranks, _fontSmall, br,
                            new Rectangle(left, y + S(52), right - left - S(105), S(19)), leftFmt);
                        g.DrawString("排序 +" + item.HeatBonus.ToString("F1"), _fontSmall, br,
                            new Rectangle(right - S(100), y + S(52), S(100), S(19)), rightFmt);
                    }
                }
                else
                {
                    using (var br = new SolidBrush(neutral))
                        g.DrawString("无可用排名 · 排序不加分", _fontSmall, br,
                            new Rectangle(left, y + S(52), right - left, S(19)), leftFmt);
                }
                string metrics = "3日 " + (item.HasHistory ? item.Change3Days.ToString("+0.0;-0.0;0.0") + "%" : "—") +
                    "    量比 " + (item.VolumeRatio > 0 ? item.VolumeRatio.ToString("F2") : "—") +
                    "    换手 " + (item.TurnoverRate > 0 ? item.TurnoverRate.ToString("F1") + "%" : "—") +
                    "    MA5 " + (item.HasHistory ? item.Ma5.ToString("F2") : "—");
                using (var br = new SolidBrush(neutral))
                    g.DrawString(metrics, _fontSmall, br, new Rectangle(left, y + S(72), right - left, S(19)), leftFmt);
                using (var pen = new Pen(Color.FromArgb(56, 61, 70)))
                    g.DrawLine(pen, left, y + S(93), right, y + S(93));
                string plan = item.HasHistory ? "参考区间  " + item.EntryZone + "      止损参考  " + item.StopLoss :
                    "历史数据不足，暂不展示参考区间";
                using (var br = new SolidBrush(Color.FromArgb(208, 217, 230)))
                    g.DrawString(plan, _fontSmall, br, new Rectangle(left, y + S(97), right - left, S(20)), leftFmt);
                if (item.Trend != null && g.MeasureString(plan, _fontSmall).Width < right - left - S(68))
                    DrawTrend(g, item.Trend, new Rectangle(right - S(61), y + S(99), S(59), S(15)));
            }
            leftFmt.Dispose();
            rightFmt.Dispose();
            centerFmt.Dispose();

            if (MaxScroll > 0)
            {
                float ratio = (float)Height / (_items.Count * Stride + S(12));
                int thumbH = Math.Max(S(24), (int)(Height * ratio));
                int thumbY = (int)((Height - thumbH) * ((float)_scrollOffset / MaxScroll));
                using (var br = new SolidBrush(Color.FromArgb(85, 92, 102)))
                    g.FillRectangle(br, Width - S(5), thumbY, S(3), thumbH);
            }
        }

        private void DrawTrend(Graphics g, double[] closes, Rectangle area)
        {
            double low = closes.Min(), span = closes.Max() - low;
            var points = new PointF[closes.Length];
            for (int i = 0; i < closes.Length; i++)
            {
                float fraction = span > 0 ? (float)((closes[i] - low) / span) : 0.5f;
                points[i] = new PointF(area.Left + i * area.Width / (closes.Length - 1f),
                    area.Bottom - fraction * area.Height);
            }
            Color color = _cfg.StealthMode ? Color.Silver : Color.FromArgb(104, 178, 235);
            using (var pen = new Pen(color, _scale)) g.DrawLines(pen, points);
        }

        private void DrawCenterText(Graphics g, string text)
        {
            using (var br = new SolidBrush(Color.FromArgb(148, 156, 168)))
            {
                var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(text, _fontSmall, br, new Rectangle(S(16), 0, Width - S(32), Height), sf);
                sf.Dispose();
            }
        }

        private static void FillRoundRect(Graphics g, Brush brush, Rectangle r, int rad)
        {
            using (var p = CreateRoundPath(r, rad)) g.FillPath(brush, p);
        }

        private static void DrawRoundRect(Graphics g, Pen pen, Rectangle r, int rad)
        {
            using (var p = CreateRoundPath(r, rad)) g.DrawPath(pen, p);
        }

        private static GraphicsPath CreateRoundPath(Rectangle r, int rad)
        {
            var path = new GraphicsPath();
            int d = rad * 2;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
