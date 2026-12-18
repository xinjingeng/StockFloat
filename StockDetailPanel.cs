using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace StockFloat
{
    public class StockDetailPanel : UserControl
    {
        private readonly AppConfig _cfg;
        private readonly Action _onBack;
        private readonly Action<string> _onPinToBall;
        private float _scale = 1f;
        private int S(int px) { return (int)Math.Round(px * _scale); }

        private StockQuote _quote;
        private List<MinutePoint> _minutes = new List<MinutePoint>();
        private List<KLineBar> _klines = new List<KLineBar>();
        private bool _isKLineMode;
        private int _loadSeq;
        private bool _chartBusy;
        private DateTime _nextDayRefresh, _nextMinuteRefresh;
        private readonly int[] _ranges = { 20, 60, 120 };
        private readonly List<Button> _rangeButtons = new List<Button>();
        private Panel _tabLeft;
        private string _chartStatus = "";
        private bool _hovering;

        private Label _lblName;
        private Button _btnPinBall;
        private Label _lblPrice;
        private Label _lblDelta;
        private Label _lblLimits;
        private TableLayoutPanel _statsGrid;
        private readonly Label[] _statVals = new Label[9];
        private Button _btnTabMin;
        private Button _btnTabDay;
        private Label _lblHoverInfo;
        private InstFlowStrip _instStrip;
        private StockChartCanvas _chart;
        private OrderBookCanvas _orderBook;

        private static readonly Color BgWindow = Color.FromArgb(30, 30, 30);
        private static readonly Color BgCard = Color.FromArgb(37, 38, 41);
        private static readonly Color BorderColor = Color.FromArgb(56, 58, 62);
        private static readonly Color TextPrimary = Color.FromArgb(228, 232, 238);
        private static readonly Color TextMuted = Color.FromArgb(148, 155, 165);
        private static readonly Color ColorUp = Color.FromArgb(244, 78, 78);
        private static readonly Color ColorDown = Color.FromArgb(38, 200, 108);
        private static readonly Color AccentBlue = Color.FromArgb(0, 122, 204);

        public string CurrentSymbol { get { return _quote != null ? _quote.Symbol : null; } }

        public StockDetailPanel(AppConfig cfg, Action onBack, Action<string> onPinToBall)
        {
            _cfg = cfg;
            _onBack = onBack;
            _onPinToBall = onPinToBall;

            using (var g = CreateGraphics())
                _scale = Math.Max(1f, g.DpiX / 96f);

            Dock = DockStyle.Fill;
            BackColor = BgWindow;
            DoubleBuffered = true;
            BuildUi();
        }

        private void BuildUi()
        {
            // 1. Top Nav Bar
            var topBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = S(38),
                BackColor = BgCard,
                Padding = new Padding(S(8), S(5), S(8), S(5))
            };
            topBar.Paint += (s, e) =>
            {
                using (var pen = new Pen(BorderColor))
                    e.Graphics.DrawLine(pen, 0, topBar.Height - 1, topBar.Width, topBar.Height - 1);
            };

            var btnBack = new Button
            {
                Text = "← 返回",
                Dock = DockStyle.Left,
                Width = S(64),
                FlatStyle = FlatStyle.Flat,
                UseCompatibleTextRendering = false,
                BackColor = Color.FromArgb(52, 55, 62),
                ForeColor = TextPrimary,
                Font = new Font("Microsoft YaHei UI", 8.5f),
                Cursor = Cursors.Hand
            };
            btnBack.FlatAppearance.BorderSize = 0;
            btnBack.Click += (s, e) => _onBack();

            _lblName = new Label
            {
                Text = "",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(S(8), 0, 0, 0),
                Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold),
                ForeColor = TextPrimary
            };

            var btnWeb = new Button
            {
                Text = "网页",
                Dock = DockStyle.Right,
                Width = S(46),
                FlatStyle = FlatStyle.Flat,
                UseCompatibleTextRendering = false,
                BackColor = Color.FromArgb(48, 51, 56),
                ForeColor = TextMuted,
                Font = new Font("Microsoft YaHei UI", 8.5f),
                Cursor = Cursors.Hand
            };
            btnWeb.FlatAppearance.BorderSize = 0;
            btnWeb.Click += (s, e) => OpenQuoteWeb();

            var spacer = new Panel { Dock = DockStyle.Right, Width = S(6) };

            _btnPinBall = new Button
            {
                Text = "球显示",
                Dock = DockStyle.Right,
                Width = S(60),
                FlatStyle = FlatStyle.Flat,
                UseCompatibleTextRendering = false,
                BackColor = Color.FromArgb(48, 51, 56),
                ForeColor = Color.FromArgb(96, 195, 255),
                Font = new Font("Microsoft YaHei UI", 8.5f),
                Cursor = Cursors.Hand
            };
            _btnPinBall.FlatAppearance.BorderSize = 0;
            _btnPinBall.Click += (s, e) =>
            {
                if (_quote != null)
                {
                    _onPinToBall(_quote.Symbol);
                    UpdatePinBallText();
                }
            };

            topBar.Controls.Add(_lblName);
            topBar.Controls.Add(btnBack);
            topBar.Controls.Add(_btnPinBall);
            topBar.Controls.Add(spacer);
            topBar.Controls.Add(btnWeb);

            // 2. Price Hero
            var hero = new Panel
            {
                Dock = DockStyle.Top,
                Height = S(54),
                BackColor = BgWindow,
                Padding = new Padding(S(12), S(4), S(12), S(2))
            };
            _lblPrice = new Label
            {
                Text = "--",
                Location = new Point(S(12), S(3)),
                AutoSize = true,
                Font = new Font("Consolas", 17f, FontStyle.Bold),
                ForeColor = TextPrimary
            };
            _lblDelta = new Label
            {
                Text = "",
                Location = new Point(S(136), S(12)),
                AutoSize = true,
                Font = new Font("Consolas", 9.5f, FontStyle.Bold),
                ForeColor = TextMuted
            };
            _lblLimits = new Label
            {
                Text = "",
                Location = new Point(S(12), S(35)),
                AutoSize = true,
                Font = new Font("Consolas", 8f),
                ForeColor = TextMuted
            };
            hero.Controls.AddRange(new Control[] { _lblPrice, _lblDelta, _lblLimits });

            // 3. 3x3 Key Metrics Grid
            _statsGrid = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = S(68),
                ColumnCount = 3,
                RowCount = 3,
                BackColor = BgCard,
                Padding = new Padding(S(8), S(3), S(8), S(3))
            };
            for (int c = 0; c < 3; c++)
                _statsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
            for (int r = 0; r < 3; r++)
                _statsGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 33.33f));

            string[] labels = { "今开", "最高", "最低", "换手", "成交额", "振幅", "流通", "总市值", "市盈率" };
            for (int i = 0; i < 9; i++)
            {
                var cell = new Panel { Dock = DockStyle.Fill, Margin = new Padding(S(2), 0, S(2), 0) };
                var lKey = new Label
                {
                    Text = labels[i],
                    Dock = DockStyle.Left,
                    Width = S(42),
                    Font = new Font("Microsoft YaHei UI", 8f),
                    ForeColor = TextMuted,
                    TextAlign = ContentAlignment.MiddleLeft
                };
                var lVal = new Label
                {
                    Text = "--",
                    Dock = DockStyle.Fill,
                    Font = new Font("Consolas", 8.2f),
                    ForeColor = TextPrimary,
                    TextAlign = ContentAlignment.MiddleRight
                };
                _statVals[i] = lVal;
                cell.Controls.Add(lVal);
                cell.Controls.Add(lKey);
                _statsGrid.Controls.Add(cell, i % 3, i / 3);
            }

            // 3.5 Institutional Buy/Sell Probability Bar
            _instStrip = new InstFlowStrip(_cfg, _scale)
            {
                Dock = DockStyle.Top,
                Height = S(34)
            };

            // 4. Chart Tab Bar + Hover Info (Dock-based so it never clips off-screen)
            var tabRow = new Panel
            {
                Dock = DockStyle.Top,
                Height = S(32),
                BackColor = BgWindow,
                Padding = new Padding(S(10), S(4), S(10), S(2))
            };
            var tabLeft = new Panel
            {
                Dock = DockStyle.Left,
                Width = S(112),
                BackColor = BgWindow
            };
            _btnTabMin = MakeTabBtn("分时", 0);
            _btnTabMin.Click += (s, e) => SwitchChartMode(false);
            _btnTabDay = MakeTabBtn("日K", S(54));
            _btnTabDay.Click += (s, e) => SwitchChartMode(true);
            tabLeft.Controls.AddRange(new Control[] { _btnTabMin, _btnTabDay });

            _tabLeft = tabLeft;
            foreach (int range in _ranges)
            {
                int days = range;
                var option = MakeTabBtn(days + "日", S(112 + _rangeButtons.Count * 45));
                option.Width = S(days == 120 ? 54 : 44);
                option.Click += delegate { SelectRange(days); };
                tabLeft.Controls.Add(option);
                _rangeButtons.Add(option);
            }
            _lblHoverInfo = new Label
            {
                Text = "移动十字光标查看明细",
                Dock = DockStyle.Fill,
                AutoEllipsis = true,
                Font = new Font("Consolas", 8f),
                ForeColor = Color.FromArgb(170, 180, 192),
                TextAlign = ContentAlignment.MiddleRight
            };
            tabRow.Controls.Add(_lblHoverInfo);
            tabRow.Controls.Add(tabLeft);

            // 5. Compact 5-level Order Book at bottom
            _orderBook = new OrderBookCanvas(_cfg)
            {
                Dock = DockStyle.Bottom,
                Height = S(126)
            };

            // 6. Chart Canvas fills middle
            _chart = new StockChartCanvas(_cfg, _scale)
            {
                Dock = DockStyle.Fill
            };
            _chart.HoverTextChanged += text =>
            {
                _hovering = !string.IsNullOrEmpty(text);
                _lblHoverInfo.Text = _hovering ? text : _chartStatus;
            };

            Controls.Add(_chart);
            Controls.Add(_orderBook);
            Controls.Add(tabRow);
            Controls.Add(_instStrip);
            Controls.Add(_statsGrid);
            Controls.Add(hero);
            Controls.Add(topBar);

            _chart.MouseWheel += delegate(object sender, MouseEventArgs e) {
                if (!_isKLineMode || e.Delta == 0) return;
                int next = Array.IndexOf(_ranges, _chart.VisibleDays) - Math.Sign(e.Delta);
                SelectRange(_ranges[Math.Max(0, Math.Min(_ranges.Length - 1, next))]);
            };
            UpdateTabStyles();
        }

        private void SelectRange(int days)
        {
            _chart.SetRange(days);
            UpdateTabStyles();
        }

        private void SetChartStatus(string text)
        {
            _chartStatus = text;
            if (!_hovering) _lblHoverInfo.Text = text;
        }

        private Button MakeTabBtn(string text, int x)
        {
            var b = new Button
            {
                Text = text,
                Location = new Point(x, S(1)),
                Size = new Size(S(48), S(23)),
                FlatStyle = FlatStyle.Flat,
                UseCompatibleTextRendering = false,
                Font = new Font("Microsoft YaHei UI", 8.5f),
                Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderSize = 0;
            return b;
        }

        private void UpdateTabStyles()
        {
            _tabLeft.Width = S(_isKLineMode ? 258 : 112);
            for (int i = 0; i < _ranges.Length; i++)
            {
                var b = _rangeButtons[i];
                b.Visible = _isKLineMode;
                bool active = _chart.VisibleDays == _ranges[i];
                b.BackColor = active ? Color.FromArgb(40, 62, 84) : BgWindow;
                b.ForeColor = active ? Color.White : TextMuted;
            }
            _btnTabMin.BackColor = !_isKLineMode ? AccentBlue : Color.FromArgb(46, 48, 52);
            _btnTabMin.ForeColor = !_isKLineMode ? Color.White : TextMuted;
            _btnTabDay.BackColor = _isKLineMode ? AccentBlue : Color.FromArgb(46, 48, 52);
            _btnTabDay.ForeColor = _isKLineMode ? Color.White : TextMuted;
        }

        private void SwitchChartMode(bool kline)
        {
            if (_isKLineMode != kline)
            {
                ++_loadSeq;
                _chartBusy = false;
            }
            _isKLineMode = kline;
            UpdateTabStyles();
            _chart.SetMode(kline);
            if (_quote != null)
            {
                _chart.SetData(_quote, _minutes, _klines, false);
                SetChartStatus("");
                LoadChartDataAsync();
            }
        }

        public void ShowStock(StockQuote quote)
        {
            bool changed = _quote == null || !string.Equals(_quote.Symbol, quote.Symbol, StringComparison.OrdinalIgnoreCase);
            _quote = quote;
            UpdateQuoteDisplay();
            if (changed)
            {
                ++_loadSeq;
                _chartBusy = false;
                _chart.SetMode(_isKLineMode);
                SetChartStatus("");
                _minutes = new List<MinutePoint>();
                _klines = new List<KLineBar>();
                _instStrip.SetData(quote != null ? quote.InstFlow : null);
                _chart.SetData(quote, _minutes, _klines, true);
                LoadChartDataAsync();
                LoadInstFlowAsync(quote.Symbol, true);
            }
            else
            {
                LoadChartDataAsync();
                LoadInstFlowAsync(quote.Symbol, false);
            }
        }

        public void UpdateLiveQuote(StockQuote quote)
        {
            if (_quote == null || quote == null) return;
            if (!string.Equals(_quote.Symbol, quote.Symbol, StringComparison.OrdinalIgnoreCase)) return;
            _quote = quote;
            UpdateQuoteDisplay();
            if (QuoteService.IsTradingTimeNow())
            {
                if (DateTime.UtcNow >= (_isKLineMode ? _nextDayRefresh : _nextMinuteRefresh)) LoadChartDataAsync();
                LoadInstFlowAsync(quote.Symbol, false);
            }
        }

        private async void LoadInstFlowAsync(string symbol, bool force)
        {
            if (string.IsNullOrEmpty(symbol)) return;
            try
            {
                var qMap = new Dictionary<string, StockQuote>(StringComparer.OrdinalIgnoreCase);
                if (_quote != null) qMap[_quote.Symbol] = _quote;
                var map = await QuoteService.FetchInstFlowAsync(new[] { symbol }, qMap, force);
                if (IsDisposed || _quote == null || !string.Equals(_quote.Symbol, symbol, StringComparison.OrdinalIgnoreCase)) return;
                InstitutionalFlowInfo info;
                if (map != null && map.TryGetValue(symbol, out info))
                {
                    _quote.InstFlow = info;
                    _instStrip.SetData(info);
                }
            }
            catch { }
        }

        private async void LoadChartDataAsync()
        {
            if (_chartBusy || _quote == null || IsDisposed) return;
            _chartBusy = true;
            string symbol = _quote.Symbol;
            bool day = _isKLineMode;
            bool success = false;
            int seq = ++_loadSeq;
            _chart.SetData(_quote, _minutes, _klines, day ? _klines.Count == 0 : _minutes.Count == 0);
            try
            {
                if (day)
                {
                    // Extra history gives the first visible candle a full MA20 window.
                    var bars = await QuoteService.FetchDailyKLineAsync(symbol, _ranges.Last() + 19);
                    if (seq == _loadSeq && bars.Count > 0)
                    {
                        _klines = bars;
                        success = true;
                        SetChartStatus("截至 " + bars.Last().Date.Substring(5));
                    }
                }
                else
                {
                    var mins = await QuoteService.FetchMinuteAsync(symbol);
                    if (seq == _loadSeq && mins.Count > 0)
                    {
                        _minutes = mins;
                        success = true;
                        SetChartStatus("分时截至 " + mins.Last().Date + " " + mins.Last().Time);
                    }
                }
            }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex.Message); }
            finally
            {
                if (seq == _loadSeq && !IsDisposed)
                {
                    _chartBusy = false;
                    if (!success)
                    {
                        bool cached = day ? _klines.Count > 0 : _minutes.Count > 0;
                        SetChartStatus(cached ? "刷新失败 · 缓存" : "行情暂不可用");
                    }
                    if (day) _nextDayRefresh = DateTime.UtcNow.AddSeconds(success ? 60 : 15);
                    else _nextMinuteRefresh = DateTime.UtcNow.AddSeconds(success ? 3 : 12);
                    _chart.SetData(_quote, _minutes, _klines, false);
                }
            }
        }

        public void RefreshTheme()
        {
            UpdateQuoteDisplay();
            _instStrip.Invalidate();
            _chart.Invalidate();
            _orderBook.Invalidate();
        }

        private void UpdateQuoteDisplay()
        {
            if (_quote == null) return;
            var q = _quote;
            _lblName.Text = (string.IsNullOrEmpty(q.Name) ? q.Symbol : q.Name) + "  " + (q.Code ?? "");
            UpdatePinBallText();

            bool isUp = q.Loaded && q.Percent > 0.0001;
            bool isDown = q.Loaded && q.Percent < -0.0001;
            Color trend = _cfg.StealthMode
                ? TextPrimary
                : (isUp ? ColorUp : (isDown ? ColorDown : TextPrimary));

            _lblPrice.Text = q.Loaded ? q.Price.ToString("F2") : "--";
            _lblPrice.ForeColor = trend;
            string sign = q.Percent > 0 ? "+" : "";
            _lblDelta.Text = q.Loaded
                ? (sign + q.Change.ToString("F2") + "   " + sign + q.Percent.ToString("F2") + "%")
                : "加载中...";
            _lblDelta.ForeColor = trend;

            _lblLimits.Text = (q.LimitUp > 0 && q.LimitDown > 0)
                ? ("昨收 " + q.PrevClose.ToString("F2") + "   涨停 " + q.LimitUp.ToString("F2") + "   跌停 " + q.LimitDown.ToString("F2"))
                : ("昨收 " + (q.PrevClose > 0 ? q.PrevClose.ToString("F2") : "--"));

            _statVals[0].Text = q.Open > 0 ? q.Open.ToString("F2") : "--";
            _statVals[1].Text = q.High > 0 ? q.High.ToString("F2") : "--";
            _statVals[2].Text = q.Low > 0 ? q.Low.ToString("F2") : "--";
            _statVals[3].Text = q.TurnoverRate > 0 ? (q.TurnoverRate.ToString("F2") + "%") : "--";
            _statVals[4].Text = FormatAmount(q.AmountWan);
            _statVals[5].Text = q.Amplitude > 0 ? (q.Amplitude.ToString("F2") + "%") : "--";
            _statVals[6].Text = q.FloatCapYi > 0 ? (q.FloatCapYi.ToString("F1") + "亿") : "--";
            _statVals[7].Text = q.TotalCapYi > 0 ? (q.TotalCapYi.ToString("F1") + "亿") : "--";
            _statVals[8].Text = Math.Abs(q.PeRatio) > 0.001 ? q.PeRatio.ToString("F1") : "--";

            if (!_cfg.StealthMode && q.PrevClose > 0)
            {
                _statVals[0].ForeColor = PriceColor(q.Open, q.PrevClose);
                _statVals[1].ForeColor = PriceColor(q.High, q.PrevClose);
                _statVals[2].ForeColor = PriceColor(q.Low, q.PrevClose);
            }
            else
            {
                _statVals[0].ForeColor = TextPrimary;
                _statVals[1].ForeColor = TextPrimary;
                _statVals[2].ForeColor = TextPrimary;
            }

            _orderBook.SetQuote(q);
            _chart.UpdateQuote(q);
        }

        private void UpdatePinBallText()
        {
            bool pinned = _quote != null && string.Equals(_quote.Symbol, _cfg.BallSymbol, StringComparison.OrdinalIgnoreCase);
            _btnPinBall.Text = pinned ? "★球中" : "球显示";
            _btnPinBall.BackColor = pinned ? Color.FromArgb(40, 62, 84) : Color.FromArgb(46, 48, 52);
        }

        private Color PriceColor(double val, double prev)
        {
            if (val <= 0) return TextMuted;
            if (val > prev + 0.0001) return ColorUp;
            if (val < prev - 0.0001) return ColorDown;
            return TextPrimary;
        }

        private static string FormatAmount(double wan)
        {
            if (wan <= 0) return "--";
            if (wan >= 10000.0) return (wan / 10000.0).ToString("F2") + "亿";
            return wan.ToString("F0") + "万";
        }

        private void OpenQuoteWeb()
        {
            if (_quote == null || string.IsNullOrEmpty(_quote.Symbol)) return;
            try
            {
                string url = _quote.Symbol.StartsWith("hk")
                    ? "https://quote.eastmoney.com/hk/" + _quote.Code + ".html"
                    : "https://quote.eastmoney.com/" + _quote.Symbol + ".html";
                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            }
            catch { }
        }
    }

    internal class StockChartCanvas : Control
    {
        private readonly AppConfig _cfg;
        private readonly float _scale;
        private int S(int px) { return (int)Math.Round(px * _scale); }
        private StockQuote _quote;
        private List<MinutePoint> _minutes = new List<MinutePoint>();
        private List<KLineBar> _klines = new List<KLineBar>();
        private bool _isKLine;
        private bool _loading;
        private int _hoverIdx = -1;
        private Point _mousePos = new Point(-1, -1);

        public event Action<string> HoverTextChanged;

        private readonly Font _fontAxis = new Font("Consolas", 7.6f);
        private readonly Font _fontTip = new Font("Consolas", 8f);
        private readonly Font _fontTipTitle = new Font("Microsoft YaHei UI", 8f, FontStyle.Bold);
        private static readonly Color ColorUp = Color.FromArgb(244, 78, 78);
        private static readonly Color ColorDown = Color.FromArgb(38, 200, 108);

        public StockChartCanvas(AppConfig cfg, float scale)
        {
            _cfg = cfg;
            _scale = scale;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            BackColor = Color.FromArgb(24, 25, 28);
            VisibleDays = 60;
            Cursor = Cursors.Cross;
        }

        public int VisibleDays { get; private set; }
        private int FirstBar { get { return Math.Max(0, _klines.Count - VisibleDays); } }

        public void SetRange(int days)
        {
            VisibleDays = days;
            if (_mousePos.X >= 0) UpdateHoverIndex(_mousePos.X);
            Invalidate();
        }

        public void SetMode(bool kline)
        {
            _isKLine = kline;
            _hoverIdx = -1;
            _mousePos = new Point(-1, -1);
            RaiseHoverText("");
            Invalidate();
        }

        public void UpdateQuote(StockQuote q)
        {
            _quote = q;
            Invalidate();
        }

        public void SetData(StockQuote q, List<MinutePoint> mins, List<KLineBar> ks, bool loading)
        {
            _quote = q;
            _minutes = mins ?? new List<MinutePoint>();
            _klines = ks ?? new List<KLineBar>();
            _loading = loading;
            if (_mousePos.X >= 0) UpdateHoverIndex(_mousePos.X);
            Invalidate();
        }

        private void RaiseHoverText(string s)
        {
            if (HoverTextChanged != null) HoverTextChanged(s);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _mousePos = e.Location;
            int previous = _hoverIdx;
            UpdateHoverIndex(e.X);
            if (previous != _hoverIdx) Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hoverIdx = -1;
            _mousePos = new Point(-1, -1);
            RaiseHoverText("");
            Invalidate();
        }

        private void UpdateHoverIndex(int x)
        {
            int left = 10, right = Width - 10;
            int chartW = Math.Max(1, right - left);
            if (x < left || x > right) { _hoverIdx = -1; RaiseHoverText(""); return; }

            if (!_isKLine)
            {
                if (_minutes.Count == 0) { _hoverIdx = -1; return; }
                int totalSlots = Math.Max(241, _minutes.Count);
                int idx = (int)Math.Round(((double)(x - left) / chartW) * (totalSlots - 1));
                if (idx >= _minutes.Count)
                {
                    _hoverIdx = -1;
                    RaiseHoverText("");
                    return;
                }
                _hoverIdx = idx;
                var pt = _minutes[idx];
                double prev = _quote != null && _quote.PrevClose > 0 ? _quote.PrevClose : pt.Price;
                double pct = prev > 0 ? (pt.Price - prev) / prev * 100.0 : 0;
                string sign = pct > 0 ? "+" : "";
                RaiseHoverText(pt.Time + "  价" + pt.Price.ToString("F2") + " (" + sign + pct.ToString("F2") + "%)  均" + pt.AvgPrice.ToString("F2") + "  量" + pt.Volume);
            }
            else
            {
                if (_klines.Count == 0) { _hoverIdx = -1; return; }
                int idx = FirstBar + (int)Math.Floor(((double)(x - left) / chartW) * (_klines.Count - FirstBar));
                idx = Math.Max(0, Math.Min(_klines.Count - 1, idx));
                _hoverIdx = idx;
                var b = _klines[idx];
                double prev = idx > 0 ? _klines[idx - 1].Close : b.Open;
                double pct = prev > 0 ? (b.Close - prev) / prev * 100.0 : 0;
                string sign = pct > 0 ? "+" : "";
                RaiseHoverText(b.Date.Substring(5) + "  " + sign + pct.ToString("F2") + "%");
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(BackColor);

            int left = 10, right = Width - 10, top = 8, bottom = Height - S(18);
            if (right - left < 60 || bottom - top < 60) return;

            int priceH = (int)((bottom - top) * 0.72);
            int volTop = top + priceH + 8;
            int volH = Math.Max(20, bottom - volTop);
            var priceRect = new Rectangle(left, top, right - left, priceH);
            var volRect = new Rectangle(left, volTop, right - left, volH);

            // Grid frame
            using (var borderPen = new Pen(Color.FromArgb(46, 48, 54)))
            {
                g.DrawRectangle(borderPen, priceRect);
                g.DrawRectangle(borderPen, volRect);
            }

            if (_loading)
            {
                DrawCentered(g, "正在加载走势数据...", priceRect);
                return;
            }

            if (!_isKLine) PaintMinuteChart(g, priceRect, volRect);
            else PaintKLineChart(g, priceRect, volRect);
        }

        private void PaintMinuteChart(Graphics g, Rectangle priceRect, Rectangle volRect)
        {
            if (_minutes.Count == 0)
            {
                DrawCentered(g, "分时暂不可用，点击「分时」重试", priceRect);
                return;
            }

            double prev = (_quote != null && _quote.PrevClose > 0) ? _quote.PrevClose : _minutes[0].Price;
            double maxDev = 0.005 * prev;
            long maxVol = 1;
            foreach (var p in _minutes)
            {
                maxDev = Math.Max(maxDev, Math.Abs(p.Price - prev));
                if (p.AvgPrice > 0) maxDev = Math.Max(maxDev, Math.Abs(p.AvgPrice - prev));
                if (p.Volume > maxVol) maxVol = p.Volume;
            }
            maxDev *= 1.08;
            double yMax = prev + maxDev;
            double yMin = prev - maxDev;

            // Mid dashed prevClose line & quarter grid lines
            using (var gridPen = new Pen(Color.FromArgb(38, 40, 46)))
            {
                g.DrawLine(gridPen, priceRect.Left, priceRect.Top + priceRect.Height / 4, priceRect.Right, priceRect.Top + priceRect.Height / 4);
                g.DrawLine(gridPen, priceRect.Left, priceRect.Top + priceRect.Height * 3 / 4, priceRect.Right, priceRect.Top + priceRect.Height * 3 / 4);
                g.DrawLine(gridPen, priceRect.Left + priceRect.Width / 2, priceRect.Top, priceRect.Left + priceRect.Width / 2, priceRect.Bottom);
            }
            using (var dashPen = new Pen(Color.FromArgb(95, 102, 114)) { DashStyle = DashStyle.Dash })
            {
                int midY = priceRect.Top + priceRect.Height / 2;
                g.DrawLine(dashPen, priceRect.Left, midY, priceRect.Right, midY);
            }

            int totalSlots = Math.Max(241, _minutes.Count);
            var pricePts = new PointF[_minutes.Count];
            var avgPts = new PointF[_minutes.Count];

            for (int i = 0; i < _minutes.Count; i++)
            {
                float x = priceRect.Left + (float)i / (totalSlots - 1) * priceRect.Width;
                float y = priceRect.Top + (float)((yMax - _minutes[i].Price) / (yMax - yMin)) * priceRect.Height;
                float yAvg = priceRect.Top + (float)((yMax - _minutes[i].AvgPrice) / (yMax - yMin)) * priceRect.Height;
                pricePts[i] = new PointF(x, Clamp(y, priceRect.Top, priceRect.Bottom));
                avgPts[i] = new PointF(x, Clamp(yAvg, priceRect.Top, priceRect.Bottom));

                // Volume bar
                float vh = (float)_minutes[i].Volume / maxVol * (volRect.Height - 2);
                if (vh < 1f && _minutes[i].Volume > 0) vh = 1f;
                bool barUp = i == 0 ? (_minutes[i].Price >= prev) : (_minutes[i].Price >= _minutes[i - 1].Price);
                Color vc = _cfg.StealthMode ? Color.FromArgb(100, 106, 116) : (barUp ? Color.FromArgb(190, 244, 78, 78) : Color.FromArgb(190, 38, 200, 108));
                using (var pen = new Pen(vc, 1.2f))
                    g.DrawLine(pen, x, volRect.Bottom - 1, x, volRect.Bottom - 1 - vh);
            }

            // Area fill under price curve
            if (pricePts.Length > 1)
            {
                using (var path = new GraphicsPath())
                {
                    path.AddLines(pricePts);
                    path.AddLine(pricePts[pricePts.Length - 1].X, priceRect.Bottom, pricePts[0].X, priceRect.Bottom);
                    path.CloseFigure();
                    Color topFill = _cfg.StealthMode ? Color.FromArgb(42, 160, 170, 185) : Color.FromArgb(52, 56, 152, 236);
                    using (var br = new LinearGradientBrush(priceRect, topFill, Color.FromArgb(4, 56, 152, 236), LinearGradientMode.Vertical))
                        g.FillPath(br, path);
                }
                using (var avgPen = new Pen(_cfg.StealthMode ? Color.FromArgb(130, 138, 148) : Color.FromArgb(215, 245, 190, 66), 1.1f))
                    g.DrawLines(avgPen, avgPts);
                using (var linePen = new Pen(_cfg.StealthMode ? Color.FromArgb(205, 212, 220) : Color.FromArgb(96, 195, 255), 1.5f))
                    g.DrawLines(linePen, pricePts);
            }

            if (pricePts.Length > 0)
            {
                PointF last = pricePts[pricePts.Length - 1];
                float radius = S(3);
                using (var marker = new SolidBrush(_cfg.StealthMode ? Color.LightGray : Color.FromArgb(96,195,255)))
                    g.FillEllipse(marker, last.X - radius, last.Y - radius, radius * 2, radius * 2);
            }

            // Axis labels (price left, pct right)
            double maxPct = prev > 0 ? (maxDev / prev * 100.0) : 0;
            Color upTxt = _cfg.StealthMode ? Color.FromArgb(150, 156, 165) : ColorUp;
            Color dnTxt = _cfg.StealthMode ? Color.FromArgb(150, 156, 165) : ColorDown;
            DrawAxisText(g, yMax.ToString("F2"), upTxt, priceRect.Left + 3, priceRect.Top + 2, false);
            DrawAxisText(g, yMin.ToString("F2"), dnTxt, priceRect.Left + 3, priceRect.Bottom - 13, false);
            DrawAxisText(g, "+" + maxPct.ToString("F2") + "%", upTxt, priceRect.Right - 3, priceRect.Top + 2, true);
            DrawAxisText(g, "-" + maxPct.ToString("F2") + "%", dnTxt, priceRect.Right - 3, priceRect.Bottom - 13, true);

            // Time axis labels
            using (var br = new SolidBrush(Color.FromArgb(120, 128, 138)))
            {
                g.DrawString("09:30", _fontAxis, br, volRect.Left, volRect.Bottom + 2);
                g.DrawString("11:30/13:00", _fontAxis, br, volRect.Left + volRect.Width / 2 - 30, volRect.Bottom + 2);
                g.DrawString("15:00", _fontAxis, br, volRect.Right - 30, volRect.Bottom + 2);
            }

            // Crosshair + Axis Badges + Floating Info Tooltip Card
            if (_hoverIdx >= 0 && _hoverIdx < pricePts.Length)
            {
                var pt = pricePts[_hoverIdx];
                var mp = _minutes[_hoverIdx];
                double curPct = prev > 0 ? (mp.Price - prev) / prev * 100.0 : 0.0;
                string sign = curPct > 0 ? "+" : "";
                Color trendCol = _cfg.StealthMode
                    ? Color.FromArgb(220, 226, 234)
                    : (curPct > 0.0001 ? ColorUp : (curPct < -0.0001 ? ColorDown : Color.FromArgb(220, 226, 234)));

                using (var crossPen = new Pen(Color.FromArgb(165, 205, 220, 238)) { DashStyle = DashStyle.Dot })
                {
                    g.DrawLine(crossPen, pt.X, priceRect.Top, pt.X, volRect.Bottom);
                    g.DrawLine(crossPen, priceRect.Left, pt.Y, priceRect.Right, pt.Y);
                }
                using (var br = new SolidBrush(Color.White))
                    g.FillEllipse(br, pt.X - 3, pt.Y - 3, 6, 6);

                // Left price pill & right pct pill & bottom time pill
                DrawAxisBadge(g, mp.Price.ToString("F2"), priceRect.Left + 1, (int)pt.Y, false, Color.FromArgb(220, 34, 78, 128), Color.White);
                DrawAxisBadge(g, sign + curPct.ToString("F2") + "%", priceRect.Right - 1, (int)pt.Y, true, Color.FromArgb(220, 34, 78, 128), trendCol);
                DrawBottomBadge(g, mp.Time, (int)pt.X, volRect.Bottom + 1, volRect.Left, volRect.Right);

                // Floating tooltip card (flip to opposite side of cursor so it never blocks)
                string volStr = mp.Volume >= 10000 ? (mp.Volume / 10000.0).ToString("F2") + "万手" : (mp.Volume + "手");
                var rows = new[]
                {
                    new TipRow("时间", mp.Time, Color.FromArgb(220, 226, 234)),
                    new TipRow("价格", mp.Price.ToString("F2") + " (" + sign + curPct.ToString("F2") + "%)", trendCol),
                    new TipRow("均价", mp.AvgPrice.ToString("F2"), _cfg.StealthMode ? Color.FromArgb(190, 198, 208) : Color.FromArgb(245, 196, 72)),
                    new TipRow("成交", volStr, Color.FromArgb(185, 196, 208))
                };
                bool placeRight = pt.X < priceRect.Left + priceRect.Width * 0.5f;
                DrawTooltipCard(g, priceRect, rows, placeRight);
            }
        }

        private void PaintKLineChart(Graphics g, Rectangle priceRect, Rectangle volRect)
        {
            if (_klines.Count == 0)
            {
                DrawCentered(g, "日K暂不可用，点击「日K」重试", priceRect);
                return;
            }

            int first = FirstBar;
            double yMax = _klines.Skip(first).Max(b => b.High);
            double yMin = _klines.Skip(first).Min(b => b.Low);
            double maxVol = Math.Max(1.0, _klines.Skip(first).Max(b => b.Volume));
            if (!_cfg.StealthMode)
            {
                foreach (int period in new[] { 5, 10, 20 })
                    for (int i = Math.Max(first, period - 1); i < _klines.Count; i++)
                    {
                        double ma = CalcMa(i, period);
                        yMax = Math.Max(yMax, ma);
                        yMin = Math.Min(yMin, ma);
                    }
            }
            double span = Math.Max(0.01, yMax - yMin);
            yMax += span * 0.06;
            yMin -= span * 0.06;

            using (var gridPen = new Pen(Color.FromArgb(38, 40, 46)))
            {
                g.DrawLine(gridPen, priceRect.Left, priceRect.Top + priceRect.Height / 2, priceRect.Right, priceRect.Top + priceRect.Height / 2);
            }

            int n = _klines.Count;
            float step = (float)priceRect.Width / (n - first);
            float bodyW = Math.Max(2f, step * 0.65f);

            var ma5 = new List<PointF>();
            var ma10 = new List<PointF>();
            var ma20 = new List<PointF>();

            for (int i = first; i < n; i++)
            {
                var b = _klines[i];
                float cx = priceRect.Left + (i - first + 0.5f) * step;
                float yHigh = priceRect.Top + (float)((yMax - b.High) / (yMax - yMin)) * priceRect.Height;
                float yLow = priceRect.Top + (float)((yMax - b.Low) / (yMax - yMin)) * priceRect.Height;
                float yOpen = priceRect.Top + (float)((yMax - b.Open) / (yMax - yMin)) * priceRect.Height;
                float yClose = priceRect.Top + (float)((yMax - b.Close) / (yMax - yMin)) * priceRect.Height;

                bool up = b.Close >= b.Open;
                Color c = _cfg.StealthMode ? (up ? Color.FromArgb(185, 192, 202) : Color.FromArgb(100, 108, 118)) : (up ? ColorUp : ColorDown);

                using (var pen = new Pen(c, 1f))
                    g.DrawLine(pen, cx, yHigh, cx, yLow);

                float topY = Math.Min(yOpen, yClose);
                float h = Math.Max(1.2f, Math.Abs(yClose - yOpen));
                using (var br = new SolidBrush(c))
                    g.FillRectangle(br, cx - bodyW / 2f, topY, bodyW, h);

                // Volume
                float vh = (float)(b.Volume / maxVol) * (volRect.Height - 2);
                if (vh < 1f && b.Volume > 0) vh = 1f;
                using (var br = new SolidBrush(Color.FromArgb(185, c)))
                    g.FillRectangle(br, cx - bodyW / 2f, volRect.Bottom - 1 - vh, bodyW, vh);

                if (i >= 4) ma5.Add(new PointF(cx, priceRect.Top + (float)((yMax - CalcMa(i, 5)) / (yMax - yMin)) * priceRect.Height));
                if (i >= 9) ma10.Add(new PointF(cx, priceRect.Top + (float)((yMax - CalcMa(i, 10)) / (yMax - yMin)) * priceRect.Height));
                if (i >= 19) ma20.Add(new PointF(cx, priceRect.Top + (float)((yMax - CalcMa(i, 20)) / (yMax - yMin)) * priceRect.Height));
            }

            if (!_cfg.StealthMode)
            {
                if (ma5.Count > 1) using (var p = new Pen(Color.FromArgb(200, 235, 235, 235), 1f)) g.DrawLines(p, ma5.ToArray());
                if (ma10.Count > 1) using (var p = new Pen(Color.FromArgb(200, 245, 190, 66), 1f)) g.DrawLines(p, ma10.ToArray());
                if (ma20.Count > 1) using (var p = new Pen(Color.FromArgb(200, 192, 132, 252), 1f)) g.DrawLines(p, ma20.ToArray());
            }

            DrawAxisText(g, yMax.ToString("F2"), Color.FromArgb(148, 155, 165), priceRect.Left + 3, priceRect.Top + 2, false);
            DrawAxisText(g, yMin.ToString("F2"), Color.FromArgb(148, 155, 165), priceRect.Left + 3, priceRect.Bottom - 13, false);

            using (var br = new SolidBrush(Color.FromArgb(120, 128, 138)))
            {
                if (_hoverIdx < first)
                {
                    g.DrawString(_klines[first].Date.Substring(5), _fontAxis, br, volRect.Left, volRect.Bottom + 2);
                    DrawAxisText(g, _klines[n - 1].Date.Substring(5), br.Color, volRect.Right, volRect.Bottom + 2, true);
                }
                if (!_cfg.StealthMode)
                {
                    int at = _hoverIdx >= first && _hoverIdx < n ? _hoverIdx : n - 1;
                    int[] periods = { 5, 10, 20 };
                    Color[] colors = { Color.WhiteSmoke, Color.FromArgb(245,190,66), Color.FromArgb(192,132,252) };
                    int slot = (volRect.Width - S(72)) / 3;
                    for (int k = 0; k < periods.Length; k++)
                    {
                        int period = periods[k];
                        string caption = "MA" + period;
                        if (at + 1 >= period) caption += " " + CalcMa(at, period).ToString("F2");
                        if (g.MeasureString(caption, _fontAxis).Width > slot) caption = "MA" + period;
                        int x = volRect.Left + S(36) + k * slot;
                        DrawAxisText(g, caption, colors[k], x, volRect.Bottom + 2, false);
                    }
                }
            }

            if (_hoverIdx >= first && _hoverIdx < n)
            {
                var b = _klines[_hoverIdx];
                float cx = priceRect.Left + (_hoverIdx - first + 0.5f) * step;
                float cy = priceRect.Top + (float)((yMax - b.Close) / (yMax - yMin)) * priceRect.Height;
                double prevC = _hoverIdx > 0 ? _klines[_hoverIdx - 1].Close : b.Open;
                double pct = prevC > 0 ? (b.Close - prevC) / prevC * 100.0 : 0.0;
                string sign = pct > 0 ? "+" : "";
                Color trendCol = _cfg.StealthMode
                    ? Color.FromArgb(220, 226, 234)
                    : (pct > 0.0001 ? ColorUp : (pct < -0.0001 ? ColorDown : Color.FromArgb(220, 226, 234)));

                using (var crossPen = new Pen(Color.FromArgb(165, 205, 220, 238)) { DashStyle = DashStyle.Dot })
                {
                    g.DrawLine(crossPen, cx, priceRect.Top, cx, volRect.Bottom);
                    g.DrawLine(crossPen, priceRect.Left, cy, priceRect.Right, cy);
                }

                DrawAxisBadge(g, b.Close.ToString("F2"), priceRect.Left + 1, (int)cy, false, Color.FromArgb(220, 34, 78, 128), Color.White);


                string volStr = b.Volume >= 10000 ? (b.Volume / 10000.0).ToString("F1") + "万" : b.Volume.ToString("F0");
                var rows = new[]
                {
                    new TipRow("日期", b.Date, Color.FromArgb(220, 226, 234)),
                    new TipRow("开/收", b.Open.ToString("F2") + " / " + b.Close.ToString("F2"), trendCol),
                    new TipRow("高/低", b.High.ToString("F2") + " / " + b.Low.ToString("F2"), Color.FromArgb(204, 212, 222)),
                    new TipRow("涨/量", sign + pct.ToString("F2") + "%  " + volStr, trendCol)
                };
                bool placeRight = cx < priceRect.Left + priceRect.Width * 0.5f;
                DrawTooltipCard(g, priceRect, rows, placeRight);
            }
        }

        private struct TipRow
        {
            public string Key;
            public string Value;
            public Color ValColor;
            public TipRow(string k, string v, Color c) { Key = k; Value = v; ValColor = c; }
        }

        private void DrawTooltipCard(Graphics g, Rectangle priceRect, TipRow[] rows, bool placeRight)
        {
            int padX = S(7), padY = S(5), rowH = S(15), keyW = S(38);
            int maxValW = 0;
            foreach (var r in rows)
                maxValW = Math.Max(maxValW, (int)Math.Ceiling(g.MeasureString(r.Value, _fontTip).Width));

            int boxW = Math.Min(priceRect.Width - S(12), padX * 2 + keyW + maxValW + S(4));
            int boxH = padY * 2 + rows.Length * rowH;
            int bx = placeRight ? (priceRect.Right - boxW - S(6)) : (priceRect.Left + S(6));
            int by = priceRect.Top + S(6);
            var rect = new Rectangle(bx, by, boxW, boxH);

            using (var bg = new SolidBrush(Color.FromArgb(225, 22, 26, 33)))
                g.FillRectangle(bg, rect);
            using (var border = new Pen(Color.FromArgb(180, 74, 88, 108)))
                g.DrawRectangle(border, rect);

            var leftFmt = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center };
            var rightFmt = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
            for (int i = 0; i < rows.Length; i++)
            {
                int ry = by + padY + i * rowH;
                using (var brK = new SolidBrush(Color.FromArgb(148, 158, 172)))
                    g.DrawString(rows[i].Key, _fontTipTitle, brK, new Rectangle(bx + padX, ry, keyW, rowH), leftFmt);
                using (var brV = new SolidBrush(rows[i].ValColor))
                    g.DrawString(rows[i].Value, _fontTip, brV, new Rectangle(bx + padX + keyW, ry, boxW - padX * 2 - keyW, rowH), rightFmt);
            }
        }

        private void DrawAxisBadge(Graphics g, string text, int x, int centerY, bool alignRight, Color bgColor, Color fgColor)
        {
            var sz = g.MeasureString(text, _fontAxis);
            int w = (int)Math.Ceiling(sz.Width) + S(6);
            int h = (int)Math.Ceiling(sz.Height) + S(2);
            int bx = alignRight ? (x - w) : x;
            int by = centerY - h / 2;
            var r = new Rectangle(bx, by, w, h);
            using (var br = new SolidBrush(bgColor)) g.FillRectangle(br, r);
            using (var brT = new SolidBrush(fgColor))
            {
                var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(text, _fontAxis, brT, r, sf);
            }
        }

        private void DrawBottomBadge(Graphics g, string text, int centerX, int y, int minX, int maxX)
        {
            var sz = g.MeasureString(text, _fontAxis);
            int w = (int)Math.Ceiling(sz.Width) + S(8);
            int h = (int)Math.Ceiling(sz.Height) + S(1);
            int bx = Math.Max(minX, Math.Min(maxX - w, centerX - w / 2));
            var r = new Rectangle(bx, y, w, h);
            using (var br = new SolidBrush(Color.FromArgb(225, 34, 78, 128))) g.FillRectangle(br, r);
            using (var brT = new SolidBrush(Color.White))
            {
                var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(text, _fontAxis, brT, r, sf);
            }
        }

        private double CalcMa(int endIdx, int period)
        {
            double sum = 0;
            for (int i = endIdx - period + 1; i <= endIdx; i++) sum += _klines[i].Close;
            return sum / period;
        }

        private void DrawAxisText(Graphics g, string text, Color color, int x, int y, bool alignRight)
        {
            using (var br = new SolidBrush(color))
            {
                if (alignRight)
                {
                    var sz = g.MeasureString(text, _fontAxis);
                    g.DrawString(text, _fontAxis, br, x - sz.Width, y);
                }
                else
                {
                    g.DrawString(text, _fontAxis, br, x, y);
                }
            }
        }

        private void DrawCentered(Graphics g, string text, Rectangle rect)
        {
            using (var br = new SolidBrush(Color.FromArgb(135, 142, 152)))
            using (var f = new Font("Microsoft YaHei UI", 8.5f))
            {
                var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(text, f, br, rect, sf);
            }
        }

        private static float Clamp(float v, float min, float max)
        {
            return v < min ? min : (v > max ? max : v);
        }
    }

    internal class OrderBookCanvas : Control
    {
        private readonly AppConfig _cfg;
        private StockQuote _quote;
        private readonly Font _fontLabel = new Font("Microsoft YaHei UI", 7.8f);
        private readonly Font _fontNum = new Font("Consolas", 8.2f);
        private static readonly Color ColorUp = Color.FromArgb(244, 78, 78);
        private static readonly Color ColorDown = Color.FromArgb(38, 200, 108);

        public OrderBookCanvas(AppConfig cfg)
        {
            _cfg = cfg;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            BackColor = Color.FromArgb(34, 35, 38);
        }

        private readonly ToolTip _tip = new ToolTip { InitialDelay = 250, ReshowDelay = 50, AutoPopDelay = 8000 };
        private const TextFormatFlags Align = TextFormatFlags.Right | TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;

        public void SetQuote(StockQuote q)
        {
            _quote = q;
            if (IsHandleCreated && Visible) UpdateTip(PointToClient(Cursor.Position));
            Invalidate();
        }

        internal static string AmountText(double price, long volume, int lotSize, bool exactYuan)
        {
            if (price <= 0 || double.IsNaN(price) || double.IsInfinity(price) || volume <= 0 || lotSize <= 0)
                return "—";
            decimal amount = (decimal)price * volume * lotSize;
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            if (exactYuan) return amount.ToString("#,##0.##", culture);
            decimal yi = amount / 100000000m;
            if (yi < 0.00000001m) return "<0.00000001";
            return yi.ToString(yi >= 0.01m ? "F4" : yi >= 0.0001m ? "F6" : "F8", culture);
        }

        private string QuoteText(double price)
        {
            return price > 0 ? price.ToString("F" + _quote.BookPriceDigits,
                System.Globalization.CultureInfo.InvariantCulture) : "—";
        }

        private void UpdateTip(Point pt)
        {
            string text = "";
            if (_quote != null && _quote.Loaded && ClientRectangle.Contains(pt))
            {
                int index = ((pt.Y + 1) * 6 - 1) / Height - 1;
                if (index >= 0 && index < 5)
                {
                    bool bid = pt.X < Width / 2;
                    double price = bid ? _quote.BidPrice[index] : _quote.AskPrice[index];
                    long volume = bid ? _quote.BidVol[index] : _quote.AskVol[index];
                    text = (bid ? "买" : "卖") + (index + 1) + "  ";
                    if (price <= 0 || volume <= 0) text += "暂无有效挂单数据";
                    else if (_quote.BookLotSize <= 0) text += "数量单位未确认，暂不计算挂单额";
                    else text += QuoteText(price) + " 元 × " + volume + " 手 × " + _quote.BookLotSize +
                        " 股/份 = " + AmountText(price, volume, _quote.BookLotSize, true) + " 元";
                }
            }
            if (_tip.GetToolTip(this) != text) _tip.SetToolTip(this, text);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            UpdateTip(e.Location);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _tip.Dispose(); _fontLabel.Dispose(); _fontNum.Dispose(); }
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            if (Width < 100 || Height < 60) return;
            bool loaded = _quote != null && _quote.Loaded;
            int half = Width / 2;
            int lotSize = loaded ? _quote.BookLotSize : 0;
            Color muted = Color.FromArgb(166, 177, 192);
            using (var best = new SolidBrush(_cfg.StealthMode ? Color.FromArgb(48,50,54) : Color.FromArgb(39,52,66)))
                g.FillRectangle(best, 0, Height / 6, Width, Height * 2 / 6 - Height / 6);
            using (var pen = new Pen(Color.FromArgb(63, 68, 76)))
            {
                g.DrawLine(pen, 0, 0, Width, 0);
                g.DrawLine(pen, half, 0, half, Height);
            }

            for (int side = 0; side < 2; side++)
            {
                bool bid = side == 0;
                int origin = side * half;
                for (int row = 0; row <= 5; row++)
                {
                    int y = Height * row / 6;
                    int h = Height * (row + 1) / 6 - y;
                    int i = row - 1;
                    bool header = row == 0;
                    double price = header || !loaded ? 0 : (bid ? _quote.BidPrice[i] : _quote.AskPrice[i]);
                    long volume = header || !loaded ? 0 : (bid ? _quote.BidVol[i] : _quote.AskVol[i]);
                    Color main = header ? muted : (row == 1 ? Color.White : Color.FromArgb(203,211,222));
                    Color priceColor = main;
                    if (price > 0 && !_cfg.StealthMode && _quote.PrevClose > 0)
                    {
                        if (price > _quote.PrevClose) priceColor = ColorUp;
                        if (price < _quote.PrevClose) priceColor = ColorDown;
                    }

                    string label = (bid ? "买" : "卖") + (header ? "盘" : row.ToString());
                    string qty = volume > 0 ? volume.ToString() : "—";
                    string money = AmountText(price, volume, lotSize, false);
                    Font font = header ? _fontLabel : _fontNum;
                    // Both halves share proportional column boundaries, including at high DPI.
                    int x1 = origin + half * 15 / 100;
                    int x2 = origin + half * 40 / 100;
                    int x3 = origin + half * 61 / 100;
                    int end = origin + half - half / 32;
                    var amountBox = new Rectangle(x3 + 2, y, end - x3 - 2, h);
                    TextRenderer.DrawText(g, label, _fontLabel, new Rectangle(origin, y, x1-origin, h),
                        row == 1 ? main : muted, Align);
                    TextRenderer.DrawText(g, header ? "价格" : QuoteText(price), font,
                        new Rectangle(x1 + 1, y, x2 - x1 - 1, h), priceColor, Align);
                    TextRenderer.DrawText(g, header ? (lotSize > 0 ? "手数" : "数量") : qty, font,
                        new Rectangle(x2 + 1, y, x3 - x2 - 1, h), main, Align | TextFormatFlags.EndEllipsis);
                    TextRenderer.DrawText(g, header ? "挂单额(亿)" : money, font, amountBox, main,
                        Align | TextFormatFlags.EndEllipsis);
                }
            }
        }
    }

    internal class InstFlowStrip : Control
    {
        private readonly AppConfig _cfg;
        private readonly float _scale;
        private int S(int px) { return (int)Math.Round(px * _scale); }

        private InstitutionalFlowInfo _info;
        private readonly Font _fontText = new Font("Microsoft YaHei UI", 7.8f, FontStyle.Bold);
        private readonly Font _fontMono = new Font("Consolas", 7.8f);

        private static readonly Color ColorUp = Color.FromArgb(232, 68, 68);
        private static readonly Color ColorDown = Color.FromArgb(34, 186, 98);

        public InstFlowStrip(AppConfig cfg, float scale)
        {
            _cfg = cfg;
            _scale = scale;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            BackColor = Color.FromArgb(33, 35, 39);
        }

        public void SetData(InstitutionalFlowInfo info)
        {
            _info = info;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(BackColor);

            using (var pen = new Pen(Color.FromArgb(52, 56, 62)))
                g.DrawLine(pen, 0, Height - 1, Width, Height - 1);

            int padX = S(10);
            int w = Width - padX * 2;
            var leftFmt = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
            var rightFmt = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };

            if (_info == null)
            {
                using (var br = new SolidBrush(Color.FromArgb(136, 144, 156)))
                    g.DrawString("正在测算机构买卖概率与主力资金流...", _fontMono, br, new Rectangle(padX, 0, w, Height), leftFmt);
                return;
            }

            int buyP = _info.BuyProb;
            int sellP = _info.SellProb;
            Color buyCol = _cfg.StealthMode ? Color.FromArgb(156, 166, 178) : ColorUp;
            Color sellCol = _cfg.StealthMode ? Color.FromArgb(92, 98, 108) : ColorDown;

            // Row 1: Labels (机构买XX% | 主力/超大单净流 | 卖XX%)
            string leftTxt = "机构买 " + buyP + "% · " + (_info.SignalTag ?? "");
            string rightTxt = _info.HasFlowData
                ? ("主力" + _info.FormatNetWan(_info.MainNetWan) + " 超大" + _info.FormatNetWan(_info.SuperNetWan) + "  卖" + sellP + "%")
                : ("机构卖 " + sellP + "%");

            using (var brL = new SolidBrush(_cfg.StealthMode ? Color.FromArgb(212, 218, 226) : (buyP >= 55 ? Color.FromArgb(255, 134, 134) : (buyP <= 45 ? Color.FromArgb(108, 228, 160) : Color.FromArgb(212, 218, 226)))))
                g.DrawString(leftTxt, _fontText, brL, new Rectangle(padX, S(2), S(148), S(16)), leftFmt);

            using (var brR = new SolidBrush(Color.FromArgb(172, 182, 196)))
                g.DrawString(rightTxt, _fontMono, brR, new Rectangle(padX + S(142), S(2), Math.Max(S(60), w - S(142)), S(16)), rightFmt);

            // Row 2: Split probability bar
            int barY = S(21);
            int barH = S(7);
            int buyW = Math.Max(S(4), (int)Math.Round(w * (buyP / 100.0)));
            if (buyW > w - S(4)) buyW = w - S(4);

            using (var brBuy = new SolidBrush(buyCol))
                g.FillRectangle(brBuy, padX, barY, buyW, barH);
            using (var brSell = new SolidBrush(sellCol))
                g.FillRectangle(brSell, padX + buyW + 1, barY, Math.Max(0, w - buyW - 1), barH);
            // Mid 50% tick marker
            using (var penMid = new Pen(Color.FromArgb(220, 226, 234), 1f))
                g.DrawLine(penMid, padX + w / 2, barY - 1, padX + w / 2, barY + barH + 1);
        }
    }
}
