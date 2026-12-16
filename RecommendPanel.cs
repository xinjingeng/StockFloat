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
        private bool _loading;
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

            _btnMarket = MakePill("全市场", S(10), S(62));
            _btnMarket.Click += (s, e) => { _watchlistOnly = false; UpdateControlStyles(); RunScreenAsync(true); };

            _btnWatchOnly = MakePill("仅自选", S(76), S(60));
            _btnWatchOnly.Click += (s, e) => { _watchlistOnly = true; UpdateControlStyles(); RunScreenAsync(true); };

            _btnMaxPrice = MakePill("≤50元", S(144), S(60));
            _btnMaxPrice.BackColor = Color.FromArgb(48, 52, 60);
            _btnMaxPrice.ForeColor = Color.FromArgb(250, 204, 82);
            _btnMaxPrice.Click += (s, e) =>
            {
                _pricePresetIdx = (_pricePresetIdx + 1) % _pricePresets.Length;
                _maxPrice = _pricePresets[_pricePresetIdx];
                _btnMaxPrice.Text = "≤" + ((int)_maxPrice) + "元";
                RunScreenAsync(true);
            };

            _btnRefresh = new Button
            {
                Text = "↻ 刷新筛选",
                Dock = DockStyle.Right,
                Width = S(80),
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
                Text = "基于实时行情与20日均线量化筛选 · 仅供参考，不构成投资建议",
                Dock = DockStyle.Bottom,
                Height = S(22),
                BackColor = Color.FromArgb(26, 27, 30),
                ForeColor = Color.FromArgb(124, 132, 144),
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
            _btnMarket.BackColor = !_watchlistOnly ? AccentBlue : Color.FromArgb(46, 49, 55);
            _btnMarket.ForeColor = !_watchlistOnly ? Color.White : TextMuted;
            _btnWatchOnly.BackColor = _watchlistOnly ? AccentBlue : Color.FromArgb(46, 49, 55);
            _btnWatchOnly.ForeColor = _watchlistOnly ? Color.White : TextMuted;
        }

        public void EnsureLoaded()
        {
            if (_items.Count == 0 || (DateTime.UtcNow - _lastScreenAt).TotalSeconds > 60)
                RunScreenAsync(false);
        }

        public async void RunScreenAsync(bool force)
        {
            if (_loading) return;
            if (!force && _items.Count > 0 && (DateTime.UtcNow - _lastScreenAt).TotalSeconds <= 60) return;

            _loading = true;
            _btnRefresh.Enabled = false;
            _btnRefresh.Text = "筛选中...";
            _canvas.SetLoading(true, _maxPrice, _watchlistOnly);

            try
            {
                var wl = _getWatchlistQuotes != null ? _getWatchlistQuotes() : null;
                var bp = _getBrainParams != null ? _getBrainParams() : null;
                var res = await RecommendService.ScreenAsync(_maxPrice, wl, _watchlistOnly, bp);
                if (IsDisposed) return;
                _items = res;
                _lastScreenAt = DateTime.UtcNow;
                _canvas.SetItems(_items, _maxPrice, _watchlistOnly);
            }
            catch
            {
                if (!IsDisposed) _canvas.SetItems(new List<RecommendItem>(), _maxPrice, _watchlistOnly);
            }
            finally
            {
                _loading = false;
                if (!IsDisposed)
                {
                    _btnRefresh.Enabled = true;
                    _btnRefresh.Text = "↻ 刷新筛选";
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
        private int _scrollOffset;
        private int _hoverIdx = -1;
        private readonly Dictionary<int, Rectangle> _addBtnRects = new Dictionary<int, Rectangle>();

        private int CardHeight { get { return S(76); } }
        private int CardGap { get { return S(6); } }
        private int Stride { get { return CardHeight + CardGap; } }

        public event Action<RecommendItem> CardClicked;
        public event Action<RecommendItem> AddClicked;

        private readonly Font _fontTitle = new Font("Microsoft YaHei UI", 9.2f, FontStyle.Bold);
        private readonly Font _fontNum = new Font("Consolas", 9f, FontStyle.Bold);
        private readonly Font _fontSmall = new Font("Microsoft YaHei UI", 8f);
        private readonly Font _fontMono = new Font("Consolas", 8f);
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

        public void SetItems(List<RecommendItem> items, double maxPrice, bool watchlistOnly)
        {
            _loading = false;
            _items = items ?? new List<RecommendItem>();
            _maxPrice = maxPrice;
            _watchlistOnly = watchlistOnly;
            _scrollOffset = 0;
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

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            _scrollOffset -= Math.Sign(e.Delta) * S(54);
            ClampScroll();
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int idx = (e.Y + _scrollOffset - S(6)) / Stride;
            int next = (idx >= 0 && idx < _items.Count) ? idx : -1;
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
                    if (AddClicked != null) AddClicked(_items[kv.Key]);
                    return;
                }
            }

            int idx = (e.Y + _scrollOffset - S(6)) / Stride;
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
                DrawCenterText(g, "正在扫描" + (_watchlistOnly ? "自选" : "全市场") + " ≤" + ((int)_maxPrice) + "元标的并计算20日均线...");
                return;
            }
            if (_items.Count == 0)
            {
                DrawCenterText(g, "暂无符合 ≤" + ((int)_maxPrice) + "元 条件的标的，可点击右上角刷新");
                return;
            }

            int padX = S(10);
            int cardW = Width - padX * 2 - S(6);
            var leftFmt = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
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
                    : (item.Score >= 82 ? Color.FromArgb(30, 88, 62) : Color.FromArgb(72, 58, 26));
                Color scoreFg = _cfg.StealthMode
                    ? Color.FromArgb(215, 220, 228)
                    : (item.Score >= 82 ? Color.FromArgb(110, 238, 170) : Color.FromArgb(252, 211, 77));
                var scoreRect = new Rectangle(padX + S(8), r1Y + S(2), S(38), S(18));
                using (var br = new SolidBrush(scoreBg)) FillRoundRect(g, br, scoreRect, S(4));
                using (var br = new SolidBrush(scoreFg)) g.DrawString(item.Score + "分", _fontBadge, br, scoreRect, centerFmt);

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

                // Row 2: Setup tag + Entry Zone + Stop Loss
                int r2Y = y + S(31);
                int r2H = S(19);
                var tagRect = new Rectangle(padX + S(8), r2Y + S(1), S(54), S(17));
                Color tagBg = _cfg.StealthMode ? Color.FromArgb(52, 56, 64) : Color.FromArgb(30, 58, 86);
                Color tagFg = _cfg.StealthMode ? Color.FromArgb(196, 202, 210) : Color.FromArgb(116, 196, 255);
                using (var br = new SolidBrush(tagBg)) FillRoundRect(g, br, tagRect, S(4));
                using (var br = new SolidBrush(tagFg)) g.DrawString(item.Tag ?? "观察", _fontBadge, br, tagRect, centerFmt);

                string planTxt = "建仓 " + item.EntryZone + "   止损 " + item.StopLoss;
                var planRect = new Rectangle(tagRect.Right + S(6), r2Y, cardRect.Right - tagRect.Right - S(14), r2H);
                using (var br = new SolidBrush(Color.FromArgb(204, 212, 222)))
                    g.DrawString(planTxt, _fontMono, br, planRect, leftFmt);

                // Row 3: Reason summary
                int r3Y = y + S(53);
                var reasonRect = new Rectangle(padX + S(8), r3Y, cardW - S(16), S(17));
                using (var br = new SolidBrush(Color.FromArgb(142, 152, 166)))
                    g.DrawString(item.Reason ?? "", _fontSmall, br, reasonRect, leftFmt);
            }

            if (MaxScroll > 0)
            {
                float ratio = (float)Height / (_items.Count * Stride + S(12));
                int thumbH = Math.Max(S(24), (int)(Height * ratio));
                int thumbY = (int)((Height - thumbH) * ((float)_scrollOffset / MaxScroll));
                using (var br = new SolidBrush(Color.FromArgb(85, 92, 102)))
                    g.FillRectangle(br, Width - S(5), thumbY, S(3), thumbH);
            }
        }

        private void DrawCenterText(Graphics g, string text)
        {
            using (var br = new SolidBrush(Color.FromArgb(148, 156, 168)))
            {
                var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(text, _fontSmall, br, new Rectangle(S(16), 0, Width - S(32), Height), sf);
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
