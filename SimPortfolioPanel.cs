using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;

namespace StockFloat
{
    public class SimPortfolioPanel : UserControl
    {
        private readonly AppConfig _cfg;
        private readonly SimPortfolioService _sim;
        private readonly StrategyBrain _brain;
        private readonly Action _onRunStrategy;
        private readonly Action _onEvolveNow;
        private readonly Action<string> _onManualSell;
        private readonly Action<string> _onOpenDetail;
        private readonly Action _onStateChanged;

        private float _scale = 1f;
        private int S(int px) { return (int)Math.Round(px * _scale); }

        private Dictionary<string, StockQuote> _quotes = new Dictionary<string, StockQuote>(StringComparer.OrdinalIgnoreCase);
        private int _subMode; // 0=持仓, 1=成交记录, 2=算法进化

        private Label _lblTotalAsset;
        private Label _lblTotalReturn;
        private Label _lblTotalPnl;
        private Label _lblDayPnl;
        private Label _lblCash;
        private Label _lblMarketVal;
        private Label _lblLastAction;
        private Button _btnAutoToggle;
        private Button _btnRunNow;
        private Button _btnEvolve;
        private Button _btnReset;
        private Button _btnSubPos;
        private Button _btnSubTrades;
        private Button _btnSubEvo;
        private SimListCanvas _canvas;

        private static readonly Color BgWindow = Color.FromArgb(30, 30, 30);
        private static readonly Color BgCard = Color.FromArgb(37, 39, 44);
        private static readonly Color BorderColor = Color.FromArgb(54, 58, 64);
        private static readonly Color TextPrimary = Color.FromArgb(232, 236, 242);
        private static readonly Color TextMuted = Color.FromArgb(148, 156, 168);
        private static readonly Color ColorUp = Color.FromArgb(244, 78, 78);
        private static readonly Color ColorDown = Color.FromArgb(38, 200, 108);
        private static readonly Color AccentBlue = Color.FromArgb(14, 124, 232);

        public SimPortfolioPanel(
            AppConfig cfg,
            SimPortfolioService sim,
            StrategyBrain brain,
            Action onRunStrategy,
            Action onEvolveNow,
            Action<string> onManualSell,
            Action<string> onOpenDetail,
            Action onStateChanged)
        {
            _cfg = cfg;
            _sim = sim;
            _brain = brain;
            _onRunStrategy = onRunStrategy;
            _onEvolveNow = onEvolveNow;
            _onManualSell = onManualSell;
            _onOpenDetail = onOpenDetail;
            _onStateChanged = onStateChanged;

            using (var g = CreateGraphics())
                _scale = Math.Max(1f, g.DpiX / 96f);

            Dock = DockStyle.Fill;
            BackColor = BgWindow;
            DoubleBuffered = true;
            BuildUi();
            RefreshView();
        }

        private void BuildUi()
        {
            // 1. Account Summary Dashboard Card
            var summary = new Panel
            {
                Dock = DockStyle.Top,
                Height = S(104),
                BackColor = BgCard,
                Padding = new Padding(S(12), S(8), S(12), S(6))
            };
            summary.Paint += (s, e) =>
            {
                using (var pen = new Pen(BorderColor))
                    e.Graphics.DrawLine(pen, 0, summary.Height - 1, summary.Width, summary.Height - 1);
            };

            var lblAssetCap = new Label
            {
                Text = "模拟总资产 (初始 ¥100,000 · A股T+1)",
                Location = new Point(S(12), S(6)),
                AutoSize = true,
                Font = new Font("Microsoft YaHei UI", 7.8f),
                ForeColor = TextMuted
            };

            _lblTotalAsset = new Label
            {
                Text = "¥100,000.00",
                Location = new Point(S(12), S(23)),
                AutoSize = true,
                Font = new Font("Consolas", 15.5f, FontStyle.Bold),
                ForeColor = TextPrimary
            };

            _lblTotalReturn = new Label
            {
                Text = "+0.00%",
                Location = new Point(S(198), S(28)),
                Size = new Size(S(172), S(22)),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                TextAlign = ContentAlignment.MiddleRight,
                Font = new Font("Consolas", 11f, FontStyle.Bold),
                ForeColor = TextMuted
            };

            var metrics = new TableLayoutPanel
            {
                Location = new Point(S(10), S(54)),
                Size = new Size(S(366), S(44)),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                ColumnCount = 2,
                RowCount = 2,
                BackColor = BgCard
            };
            metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            metrics.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));
            metrics.RowStyles.Add(new RowStyle(SizeType.Percent, 50f));

            _lblTotalPnl = MakeMetricLabel("总盈亏: ¥0.00");
            _lblDayPnl = MakeMetricLabel("当日浮盈: ¥0.00");
            _lblCash = MakeMetricLabel("可用资金: ¥100,000");
            _lblMarketVal = MakeMetricLabel("持仓市值: ¥0 (0%)");

            metrics.Controls.Add(_lblTotalPnl, 0, 0);
            metrics.Controls.Add(_lblDayPnl, 1, 0);
            metrics.Controls.Add(_lblCash, 0, 1);
            metrics.Controls.Add(_lblMarketVal, 1, 1);

            summary.Controls.AddRange(new Control[] { lblAssetCap, _lblTotalAsset, _lblTotalReturn, metrics });

            // 2. Controls + Last Strategy Action Strip
            var ctrlBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = S(52),
                BackColor = Color.FromArgb(32, 34, 38),
                Padding = new Padding(S(10), S(5), S(10), S(4))
            };
            ctrlBar.Paint += (s, e) =>
            {
                using (var pen = new Pen(BorderColor))
                    e.Graphics.DrawLine(pen, 0, ctrlBar.Height - 1, ctrlBar.Width, ctrlBar.Height - 1);
            };

            _btnAutoToggle = MakeActionBtn("自动:开", S(10), S(62), Color.FromArgb(24, 118, 74), Color.White);
            _btnAutoToggle.Click += (s, e) =>
            {
                _sim.SetAutoTrade(!_sim.State.AutoTradeEnabled);
                RefreshView();
            };

            _btnRunNow = MakeActionBtn("⚡执行", S(76), S(60), AccentBlue, Color.White);
            _btnRunNow.Click += (s, e) =>
            {
                if (_onRunStrategy != null) _onRunStrategy();
            };

            _btnEvolve = MakeActionBtn("🧬复盘进化", S(140), S(78), Color.FromArgb(108, 66, 178), Color.White);
            _btnEvolve.Click += (s, e) =>
            {
                if (_onEvolveNow != null) _onEvolveNow();
            };

            _btnReset = MakeActionBtn("重置10万", S(222), S(64), Color.FromArgb(52, 55, 62), Color.FromArgb(210, 216, 224));
            _btnReset.Click += (s, e) =>
            {
                if (MessageBox.Show("确认将模拟账户重置为 ¥100,000.00 并清空持仓与记录？", "重置模拟仓",
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK)
                {
                    _sim.ResetAccount();
                    if (_onStateChanged != null) _onStateChanged();
                    RefreshView();
                }
            };

            _lblLastAction = new Label
            {
                Text = "",
                Location = new Point(S(10), S(31)),
                Size = new Size(S(364), S(17)),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                AutoEllipsis = true,
                Font = new Font("Microsoft YaHei UI", 7.6f),
                ForeColor = Color.FromArgb(146, 158, 174)
            };

            ctrlBar.Controls.AddRange(new Control[] { _btnAutoToggle, _btnRunNow, _btnEvolve, _btnReset, _lblLastAction });

            // 3. Sub-tab Switcher: 当前持仓 | 成交记录 | 算法进化
            var subTab = new Panel
            {
                Dock = DockStyle.Top,
                Height = S(28),
                BackColor = BgWindow,
                Padding = new Padding(S(10), S(3), S(10), S(2))
            };
            subTab.Paint += (s, e) =>
            {
                using (var pen = new Pen(Color.FromArgb(48, 50, 56)))
                    e.Graphics.DrawLine(pen, 0, subTab.Height - 1, subTab.Width, subTab.Height - 1);
            };
            _btnSubPos = MakeActionBtn("持仓 (0)", S(10), S(82), Color.FromArgb(46, 52, 62), TextPrimary);
            _btnSubPos.Top = S(3);
            _btnSubPos.Height = S(22);
            _btnSubPos.Click += (s, e) => { _subMode = 0; UpdateSubTabStyles(); _canvas.SetMode(0); };

            _btnSubTrades = MakeActionBtn("成交 (0)", S(96), S(82), Color.Transparent, TextMuted);
            _btnSubTrades.Top = S(3);
            _btnSubTrades.Height = S(22);
            _btnSubTrades.Click += (s, e) => { _subMode = 1; UpdateSubTabStyles(); _canvas.SetMode(1); };

            _btnSubEvo = MakeActionBtn("算法 v1", S(182), S(96), Color.Transparent, TextMuted);
            _btnSubEvo.Top = S(3);
            _btnSubEvo.Height = S(22);
            _btnSubEvo.Click += (s, e) => { _subMode = 2; UpdateSubTabStyles(); _canvas.SetMode(2); };

            subTab.Controls.AddRange(new Control[] { _btnSubPos, _btnSubTrades, _btnSubEvo });

            // 4. List Canvas
            _canvas = new SimListCanvas(_cfg, _sim, _scale)
            {
                Dock = DockStyle.Fill
            };
            _canvas.PositionClicked += sym => { if (_onOpenDetail != null) _onOpenDetail(sym); };
            _canvas.SellClicked += sym => { if (_onManualSell != null) _onManualSell(sym); };

            Controls.Add(_canvas);
            Controls.Add(subTab);
            Controls.Add(ctrlBar);
            Controls.Add(summary);
            UpdateSubTabStyles();
        }

        private Label MakeMetricLabel(string text)
        {
            return new Label
            {
                Text = text,
                Dock = DockStyle.Fill,
                Font = new Font("Consolas", 8.2f),
                ForeColor = TextPrimary,
                TextAlign = ContentAlignment.MiddleLeft
            };
        }

        private Button MakeActionBtn(string text, int x, int w, Color bg, Color fg)
        {
            var b = new Button
            {
                Text = text,
                Location = new Point(x, S(4)),
                Size = new Size(w, S(23)),
                FlatStyle = FlatStyle.Flat,
                UseCompatibleTextRendering = false,
                BackColor = bg,
                ForeColor = fg,
                Font = new Font("Microsoft YaHei UI", 8f),
                Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderSize = 0;
            return b;
        }

        private void UpdateSubTabStyles()
        {
            _btnSubPos.BackColor = _subMode == 0 ? Color.FromArgb(48, 56, 68) : Color.Transparent;
            _btnSubPos.ForeColor = _subMode == 0 ? Color.White : TextMuted;
            _btnSubTrades.BackColor = _subMode == 1 ? Color.FromArgb(48, 56, 68) : Color.Transparent;
            _btnSubTrades.ForeColor = _subMode == 1 ? Color.White : TextMuted;
            _btnSubEvo.BackColor = _subMode == 2 ? Color.FromArgb(62, 48, 86) : Color.Transparent;
            _btnSubEvo.ForeColor = _subMode == 2 ? Color.FromArgb(216, 180, 254) : TextMuted;
        }

        public void SetStrategyBusy(bool busy)
        {
            _btnRunNow.Enabled = !busy;
            _btnRunNow.Text = busy ? "执行中" : "⚡执行";
            _btnEvolve.Enabled = !busy;
        }

        public void UpdateQuotes(Dictionary<string, StockQuote> quotes)
        {
            if (quotes != null) _quotes = quotes;
            RefreshView();
        }

        public void RefreshView()
        {
            _sim.RefreshDailyUnlock();
            var st = _sim.State;

            double marketVal = 0.0;
            double dayPnl = 0.0;
            foreach (var p in st.Positions)
            {
                StockQuote q;
                double price = (_quotes.TryGetValue(p.Symbol, out q) && q.Loaded && q.Price > 0) ? q.Price : p.CostPrice;
                marketVal += price * p.TotalShares;
                if (q != null && q.Loaded && q.Price > 0)
                {
                    if (string.Equals(p.BuyDate, DateTime.Now.ToString("yyyy-MM-dd"), StringComparison.Ordinal))
                        dayPnl += (q.Price - p.CostPrice) * p.TotalShares;
                    else if (q.PrevClose > 0)
                        dayPnl += (q.Price - q.PrevClose) * p.TotalShares;
                }
            }

            double totalAsset = st.Cash + marketVal;
            double totalPnl = totalAsset - st.InitialCapital;
            double totalRetPct = st.InitialCapital > 0 ? (totalPnl / st.InitialCapital * 100.0) : 0.0;
            double posRatio = totalAsset > 0 ? (marketVal / totalAsset * 100.0) : 0.0;

            _lblTotalAsset.Text = "¥" + totalAsset.ToString("N2");
            string retSign = totalRetPct > 0 ? "+" : "";
            _lblTotalReturn.Text = retSign + totalRetPct.ToString("F2") + "%";
            _lblTotalReturn.ForeColor = TrendColor(totalPnl);

            string pnlSign = totalPnl > 0 ? "+" : "";
            _lblTotalPnl.Text = "总盈亏: " + pnlSign + "¥" + totalPnl.ToString("N2");
            _lblTotalPnl.ForeColor = TrendColor(totalPnl);

            string daySign = dayPnl > 0 ? "+" : "";
            _lblDayPnl.Text = "当日浮盈: " + daySign + "¥" + dayPnl.ToString("N2");
            _lblDayPnl.ForeColor = TrendColor(dayPnl);

            _lblCash.Text = "可用资金: ¥" + st.Cash.ToString("N0");
            _lblMarketVal.Text = "持仓市值: ¥" + marketVal.ToString("N0") + " (" + posRatio.ToString("F0") + "%)";

            _btnAutoToggle.Text = st.AutoTradeEnabled ? "自动:开" : "自动:关";
            _btnAutoToggle.BackColor = st.AutoTradeEnabled ? Color.FromArgb(24, 118, 74) : Color.FromArgb(72, 52, 52);
            _lblLastAction.Text = st.LastActionSummary ?? "";

            var bp = _brain != null ? _brain.SnapshotParams() : new StrategyParams();
            var evoHist = _brain != null ? _brain.History.ToList() : new List<DailyEvoRecord>();
            _btnSubPos.Text = "持仓 (" + st.Positions.Count + ")";
            _btnSubTrades.Text = "成交 (" + st.Trades.Count + ")";
            _btnSubEvo.Text = "算法 v" + bp.Generation;

            _canvas.SetData(st.Positions.ToList(), st.Trades.ToList(), _quotes, bp, evoHist);
        }

        private Color TrendColor(double val)
        {
            if (_cfg.StealthMode) return TextPrimary;
            if (val > 0.005) return ColorUp;
            if (val < -0.005) return ColorDown;
            return TextMuted;
        }
    }

    internal class SimListCanvas : Control
    {
        private readonly AppConfig _cfg;
        private readonly SimPortfolioService _sim;
        private readonly float _scale;
        private int S(int px) { return (int)Math.Round(px * _scale); }

        private int _mode; // 0=持仓, 1=成交, 2=算法进化
        private List<SimPosition> _positions = new List<SimPosition>();
        private List<SimTradeRecord> _trades = new List<SimTradeRecord>();
        private Dictionary<string, StockQuote> _quotes = new Dictionary<string, StockQuote>(StringComparer.OrdinalIgnoreCase);
        private StrategyParams _brainParams = new StrategyParams();
        private List<DailyEvoRecord> _evoHistory = new List<DailyEvoRecord>();
        private int _scrollOffset;
        private int _hoverIdx = -1;
        private readonly Dictionary<int, Rectangle> _sellRects = new Dictionary<int, Rectangle>();

        public event Action<string> PositionClicked;
        public event Action<string> SellClicked;

        private readonly Font _fontTitle = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
        private readonly Font _fontNum = new Font("Consolas", 8.8f, FontStyle.Bold);
        private readonly Font _fontMono = new Font("Consolas", 8f);
        private readonly Font _fontSmall = new Font("Microsoft YaHei UI", 7.8f);
        private readonly Font _fontBadge = new Font("Microsoft YaHei UI", 7.5f, FontStyle.Bold);

        private static readonly Color ColorUp = Color.FromArgb(244, 78, 78);
        private static readonly Color ColorDown = Color.FromArgb(38, 200, 108);

        public SimListCanvas(AppConfig cfg, SimPortfolioService sim, float scale)
        {
            _cfg = cfg;
            _sim = sim;
            _scale = scale;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            BackColor = Color.FromArgb(30, 30, 30);
            Cursor = Cursors.Hand;
        }

        public void SetMode(int mode)
        {
            _mode = mode;
            _scrollOffset = 0;
            _hoverIdx = -1;
            Invalidate();
        }

        public void SetData(List<SimPosition> pos, List<SimTradeRecord> trades, Dictionary<string, StockQuote> quotes, StrategyParams bp, List<DailyEvoRecord> evo)
        {
            _positions = pos ?? new List<SimPosition>();
            _trades = trades ?? new List<SimTradeRecord>();
            _quotes = quotes ?? new Dictionary<string, StockQuote>(StringComparer.OrdinalIgnoreCase);
            _brainParams = bp ?? new StrategyParams();
            _evoHistory = evo ?? new List<DailyEvoRecord>();
            ClampScroll();
            Invalidate();
        }

        private int ItemStride { get { return _mode == 0 ? S(88) : (_mode == 1 ? S(50) : S(54)); } }
        private int ItemCount { get { return _mode == 0 ? _positions.Count : (_mode == 1 ? _trades.Count : _evoHistory.Count); } }
        private int MaxScroll
        {
            get
            {
                int extraTop = _mode == 2 ? S(112) : 0;
                return Math.Max(0, extraTop + ItemCount * ItemStride + S(12) - Height);
            }
        }

        private void ClampScroll()
        {
            if (_scrollOffset < 0) _scrollOffset = 0;
            if (_scrollOffset > MaxScroll) _scrollOffset = MaxScroll;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            _scrollOffset -= Math.Sign(e.Delta) * S(48);
            ClampScroll();
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int idx = (e.Y + _scrollOffset - S(6)) / ItemStride;
            int next = (idx >= 0 && idx < ItemCount) ? idx : -1;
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
            if (e.Button != MouseButtons.Left) return;

            if (_mode == 0)
            {
                foreach (var kv in _sellRects)
                {
                    if (kv.Value.Contains(e.Location) && kv.Key >= 0 && kv.Key < _positions.Count)
                    {
                        if (SellClicked != null) SellClicked(_positions[kv.Key].Symbol);
                        return;
                    }
                }
                int idx = (e.Y + _scrollOffset - S(6)) / ItemStride;
                if (idx >= 0 && idx < _positions.Count && PositionClicked != null)
                    PositionClicked(_positions[idx].Symbol);
            }
            else if (_mode == 1)
            {
                int idx = (e.Y + _scrollOffset - S(6)) / ItemStride;
                if (idx >= 0 && idx < _trades.Count && PositionClicked != null)
                    PositionClicked(_trades[idx].Symbol);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(BackColor);
            _sellRects.Clear();

            if (_mode == 2)
            {
                PaintEvolution(g);
                return;
            }

            if (ItemCount == 0)
            {
                string msg = _mode == 1
                    ? "暂无成交记录"
                    : "当前空仓（¥100,000 可用）\n交易时段会自动择机建仓，或点击「⚡执行」";
                using (var br = new SolidBrush(Color.FromArgb(140, 150, 162)))
                {
                    var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    g.DrawString(msg, _fontSmall, br, ClientRectangle, sf);
                }
                return;
            }

            if (_mode == 0) PaintPositions(g);
            else PaintTrades(g);
        }

        private void PaintEvolution(Graphics g)
        {
            int padX = S(10);
            int cardW = Width - padX * 2 - S(5);
            int y = S(6) - _scrollOffset;
            var leftFmt = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
            var rightFmt = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };

            // Top live genome card
            int genomeH = S(100);
            var gRect = new Rectangle(padX, y, cardW, genomeH);
            using (var bg = new SolidBrush(Color.FromArgb(39, 36, 52))) g.FillRectangle(bg, gRect);
            using (var pen = new Pen(Color.FromArgb(98, 72, 148))) g.DrawRectangle(pen, gRect);

            var bp = _brainParams;
            using (var brTitle = new SolidBrush(Color.FromArgb(216, 180, 254)))
                g.DrawString("2-3日短线自进化算法  v" + bp.Generation + "  (实时市场+机构流)", _fontTitle, brTitle,
                    new Rectangle(padX + S(8), y + S(5), cardW - S(16), S(20)), leftFmt);

            string wLine = "短线形态  回踩×" + bp.WPullback.ToString("F2") + "  突破×" + bp.WBreakout.ToString("F2") +
                           "  蓄势×" + bp.WSupport.ToString("F2") + "  反包×" + bp.WRebound.ToString("F2");
            using (var br1 = new SolidBrush(Color.FromArgb(212, 220, 232)))
                g.DrawString(wLine, _fontMono, br1, new Rectangle(padX + S(8), y + S(27), cardW - S(16), S(16)), leftFmt);

            string fLine = "因子权重  动量×" + bp.WMomentum.ToString("F2") + "  量能×" + bp.WLiquidity.ToString("F2") +
                           "  估值×" + bp.WValuation.ToString("F2") + "  机构×" + bp.WInstFlow.ToString("F2");
            using (var br2 = new SolidBrush(Color.FromArgb(180, 192, 208)))
                g.DrawString(fLine, _fontMono, br2, new Rectangle(padX + S(8), y + S(44), cardW - S(16), S(16)), leftFmt);

            string rLine = "基准风控  止损" + bp.StopLossPct.ToString("F1") + "%  止盈+" + bp.TakeProfitPct.ToString("F1") +
                           "%  回撤" + bp.TrailDrawdownPct.ToString("F1") + "%  门槛" + bp.MinEntryScore + "分";
            using (var br3 = new SolidBrush(Color.FromArgb(148, 212, 190)))
                g.DrawString(rLine, _fontMono, br3, new Rectangle(padX + S(8), y + S(61), cardW - S(16), S(16)), leftFmt);

            var rg = (_sim != null && _sim.CurrentRegime != null) ? _sim.CurrentRegime : new MarketRegimeSnapshot();
            string mLine = "实时市场[" + rg.Label + "]  止损×" + rg.SlScale.ToString("F2") +
                           "  止盈×" + rg.TpScale.ToString("F2") + "  回撤×" + rg.TrailScale.ToString("F2") +
                           "  保本+" + rg.BreakevenTriggerPct.ToString("F1") + "%";
            using (var br4 = new SolidBrush(Color.FromArgb(245, 204, 122)))
                g.DrawString(mLine, _fontMono, br4, new Rectangle(padX + S(8), y + S(78), cardW - S(16), S(16)), leftFmt);

            y += genomeH + S(8);

            if (_evoHistory.Count == 0)
            {
                using (var br = new SolidBrush(Color.FromArgb(142, 152, 166)))
                    g.DrawString("暂无每日进化日志，可点击上方「🧬复盘进化」立即运行首轮归因与回测校准",
                        _fontSmall, br, new Rectangle(padX + S(4), y + S(12), cardW - S(8), S(38)), leftFmt);
                return;
            }

            int rowH = S(48);
            for (int i = 0; i < _evoHistory.Count; i++)
            {
                int ry = y + i * ItemStride;
                if (ry + rowH < 0 || ry > Height) continue;
                var h = _evoHistory[i];
                var r = new Rectangle(padX, ry, cardW, rowH);
                using (var bg = new SolidBrush(Color.FromArgb(35, 37, 42))) g.FillRectangle(bg, r);
                using (var pen = new Pen(Color.FromArgb(52, 56, 62))) g.DrawRectangle(pen, r);

                string head = h.Date + "  v" + h.Generation + "  资产 ¥" + h.Equity.ToString("N0");
                using (var brH = new SolidBrush(Color.FromArgb(228, 232, 238)))
                    g.DrawString(head, _fontMono, brH, new Rectangle(padX + S(8), ry + S(5), cardW - S(100), S(18)), leftFmt);

                string sign = h.CumReturnPct > 0 ? "+" : "";
                Color cCol = _cfg.StealthMode ? Color.FromArgb(205, 212, 220) : (h.CumReturnPct > 0.005 ? ColorUp : (h.CumReturnPct < -0.005 ? ColorDown : Color.FromArgb(180, 188, 198)));
                using (var brR = new SolidBrush(cCol))
                    g.DrawString("累计 " + sign + h.CumReturnPct.ToString("F2") + "%", _fontNum, brR,
                        new Rectangle(r.Right - S(96), ry + S(5), S(88), S(18)), rightFmt);

                using (var brS = new SolidBrush(Color.FromArgb(152, 164, 178)))
                    g.DrawString(h.Summary ?? "", _fontSmall, brS, new Rectangle(padX + S(8), ry + S(25), cardW - S(16), S(18)), leftFmt);
            }
        }

        private void PaintPositions(Graphics g)
        {
            int padX = S(10);
            int cardW = Width - padX * 2 - S(5);
            int cardH = S(82);
            var leftFmt = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
            var rightFmt = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
            var centerFmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

            for (int i = 0; i < _positions.Count; i++)
            {
                int y = S(6) + i * ItemStride - _scrollOffset;
                if (y + cardH < 0 || y > Height) continue;

                var p = _positions[i];
                StockQuote q;
                double price = (_quotes.TryGetValue(p.Symbol, out q) && q.Loaded && q.Price > 0) ? q.Price : p.CostPrice;
                double mv = price * p.TotalShares;
                double pnl = (price - p.CostPrice) * p.TotalShares;
                double pnlPct = p.CostPrice > 0 ? (price - p.CostPrice) / p.CostPrice * 100.0 : 0.0;
                int sellable = p.SellableShares;

                var rect = new Rectangle(padX, y, cardW, cardH);
                bool hovered = i == _hoverIdx;
                using (var bg = new SolidBrush(hovered ? Color.FromArgb(44, 48, 56) : Color.FromArgb(36, 38, 43)))
                    g.FillRectangle(bg, rect);
                using (var pen = new Pen(hovered ? Color.FromArgb(80, 128, 180) : Color.FromArgb(52, 56, 64)))
                    g.DrawRectangle(pen, rect);

                // Sell / T+1 button
                int btnW = S(44);
                var btnRect = new Rectangle(rect.Right - S(8) - btnW, y + S(7), btnW, S(20));
                _sellRects[i] = btnRect;
                Color btnBg = sellable > 0 ? Color.FromArgb(180, 56, 56) : Color.FromArgb(54, 58, 66);
                Color btnFg = sellable > 0 ? Color.White : Color.FromArgb(148, 156, 168);
                using (var br = new SolidBrush(btnBg)) g.FillRectangle(br, btnRect);
                using (var br = new SolidBrush(btnFg)) g.DrawString(sellable > 0 ? "卖出" : "T+1", _fontBadge, br, btnRect, centerFmt);

                // P&L right of name
                Color pnlCol = _cfg.StealthMode ? Color.FromArgb(215, 220, 226) : (pnl > 0.01 ? ColorUp : (pnl < -0.01 ? ColorDown : Color.FromArgb(200, 206, 214)));
                string sign = pnl > 0 ? "+" : "";
                string pnlStr = sign + pnl.ToString("F0") + " (" + sign + pnlPct.ToString("F2") + "%)";
                var pnlRect = new Rectangle(btnRect.Left - S(124), y + S(6), S(118), S(22));
                using (var br = new SolidBrush(pnlCol))
                    g.DrawString(pnlStr, _fontNum, br, pnlRect, rightFmt);

                // Name + Code
                var nameRect = new Rectangle(padX + S(8), y + S(6), Math.Max(S(70), pnlRect.Left - padX - S(12)), S(22));
                using (var br = new SolidBrush(Color.FromArgb(234, 238, 244)))
                    g.DrawString(p.Name + " " + p.Code, _fontTitle, br, nameRect, leftFmt);

                // Row 2: Cost / Current / MarketVal / Shares
                string row2 = "成本 " + p.CostPrice.ToString("F2") + "  现价 " + price.ToString("F2") +
                              "  " + p.TotalShares + "股  市值 ¥" + mv.ToString("N0");
                using (var br = new SolidBrush(Color.FromArgb(196, 204, 214)))
                    g.DrawString(row2, _fontMono, br, new Rectangle(padX + S(8), y + S(28), cardW - S(16), S(16)), leftFmt);

                // Row 3: Live Institutional Buy/Sell Probability badge + Dynamic Exit Plan
                int instBuy = p.InstBuyProb > 0 ? p.InstBuyProb : 50;
                int instSell = 100 - instBuy;
                bool instBull = instBuy >= 56;
                bool instBear = instBuy <= 44;
                string instBadgeTxt = instBuy >= 50 ? ("机构买" + instBuy + "%") : ("机构卖" + instSell + "%");
                var instRect = new Rectangle(padX + S(8), y + S(45), S(62), S(15));
                Color iBg = _cfg.StealthMode
                    ? Color.FromArgb(52, 56, 64)
                    : (instBull ? Color.FromArgb(92, 34, 38) : (instBear ? Color.FromArgb(26, 78, 52) : Color.FromArgb(50, 54, 62)));
                Color iFg = _cfg.StealthMode
                    ? Color.FromArgb(205, 212, 220)
                    : (instBull ? Color.FromArgb(255, 138, 138) : (instBear ? Color.FromArgb(110, 232, 165) : Color.FromArgb(182, 190, 202)));
                using (var br = new SolidBrush(iBg)) g.FillRectangle(br, instRect);
                using (var br = new SolidBrush(iFg)) g.DrawString(instBadgeTxt, _fontBadge, br, instRect, centerFmt);

                string riskLine = p.RiskBrief;
                if (string.IsNullOrEmpty(riskLine) && _sim != null)
                {
                    var plan = _sim.ComputeLiveExitPlan(p, q, _brainParams);
                    string slTxt = plan.BreakevenActive ? "保本+0.3%" : ("损" + plan.EffectiveStopLossPct.ToString("F1") + "%");
                    string tpTxt = plan.NearLimitUp
                        ? "涨停豁免"
                        : (p.PartialSold ? ("已减半·撤" + plan.EffectiveTrailPct.ToString("F1") + "%")
                            : ("减半+" + plan.Stage1TakeProfitPct.ToString("F1") + "%·盈+" + plan.EffectiveTakeProfitPct.ToString("F1") + "%"));
                    riskLine = slTxt + " · " + tpTxt;
                }
                else if (!string.IsNullOrEmpty(riskLine) && riskLine.StartsWith("机构"))
                {
                    int sep = riskLine.IndexOf(" · ");
                    if (sep > 0) riskLine = riskLine.Substring(sep + 3);
                }
                using (var br = new SolidBrush(Color.FromArgb(132, 208, 188)))
                    g.DrawString(riskLine ?? "", _fontSmall, br, new Rectangle(instRect.Right + S(5), y + S(44), Math.Max(S(60), cardW - instRect.Width - S(22)), S(17)), leftFmt);

                // Row 4: T+1 status + Reason
                string t1 = sellable > 0 ? ("可卖 " + sellable + "股") : "今日建仓(T+1次日可卖)";
                string row4 = t1 + (string.IsNullOrEmpty(p.EntryReason) ? "" : (" · " + p.EntryReason));
                using (var br = new SolidBrush(Color.FromArgb(138, 148, 162)))
                    g.DrawString(row4, _fontSmall, br, new Rectangle(padX + S(8), y + S(62), cardW - S(16), S(16)), leftFmt);
            }
        }

        private void PaintTrades(Graphics g)
        {
            int padX = S(10);
            int cardW = Width - padX * 2 - S(5);
            int cardH = S(44);
            var leftFmt = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
            var rightFmt = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
            var centerFmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

            for (int i = 0; i < _trades.Count; i++)
            {
                int y = S(6) + i * ItemStride - _scrollOffset;
                if (y + cardH < 0 || y > Height) continue;

                var t = _trades[i];
                var rect = new Rectangle(padX, y, cardW, cardH);
                using (var bg = new SolidBrush(Color.FromArgb(35, 37, 42))) g.FillRectangle(bg, rect);
                using (var pen = new Pen(Color.FromArgb(50, 54, 60))) g.DrawRectangle(pen, rect);

                bool isBuy = t.Action == "买入";
                var actRect = new Rectangle(padX + S(8), y + S(6), S(34), S(17));
                using (var br = new SolidBrush(isBuy ? Color.FromArgb(170, 48, 48) : Color.FromArgb(30, 102, 168)))
                    g.FillRectangle(br, actRect);
                using (var br = new SolidBrush(Color.White))
                    g.DrawString(t.Action, _fontBadge, br, actRect, centerFmt);

                string mainTxt = t.Name + " (" + t.Code + ")  " + t.Price.ToString("F2") + " × " + t.Shares + "股";
                using (var br = new SolidBrush(Color.FromArgb(226, 232, 238)))
                    g.DrawString(mainTxt, _fontMono, br, new Rectangle(actRect.Right + S(6), y + S(5), cardW - S(128), S(19)), leftFmt);

                using (var br = new SolidBrush(Color.FromArgb(140, 148, 160)))
                    g.DrawString(t.Time, _fontMono, br, new Rectangle(rect.Right - S(82), y + S(5), S(74), S(19)), rightFmt);

                string sub = "费¥" + t.Fee.ToString("F2") + (isBuy ? "" : ("  盈亏 " + (t.RealizedPnl >= 0 ? "+" : "") + "¥" + t.RealizedPnl.ToString("F2"))) +
                             (string.IsNullOrEmpty(t.Reason) ? "" : (" · " + t.Reason));
                using (var br = new SolidBrush(Color.FromArgb(142, 152, 166)))
                    g.DrawString(sub, _fontSmall, br, new Rectangle(padX + S(8), y + S(24), cardW - S(16), S(16)), leftFmt);
            }
        }
    }
}
