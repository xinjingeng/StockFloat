using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace StockFloat
{
    public class StockPopupForm : Form
    {
        private const int WS_EX_TOOLWINDOW = 0x00000080;

        [DllImport("Gdi32.dll", EntryPoint = "CreateRoundRectRgn")]
        private static extern IntPtr CreateRoundRectRgn(int l, int t, int r, int b, int w, int h);

        private readonly AppConfig _cfg;
        private readonly SimPortfolioService _sim;
        private readonly StrategyBrain _brain;
        private readonly Action _onRefreshRequested;
        private readonly Func<string, bool> _onAddSymbol;
        private readonly Action<string> _onRemoveSymbol;
        private readonly Action<string> _onPinToBall;
        private readonly Action<string> _onMoveToTop;
        private readonly Action<string> _onSyncEditor;
        private readonly Action _onRunSimStrategy;
        private readonly Action _onEvolveBrain;
        private readonly Action<string> _onManualSimSell;
        private readonly Action _onConfigChanged;

        private readonly List<StockQuote> _allQuotes = new List<StockQuote>();
        private List<StockQuote> _filteredQuotes = new List<StockQuote>();
        private StockQuote _indexQuote;
        private DateTime _lastUpdated = DateTime.MinValue;

        private Label _lblTitle;
        private Label _lblTopIndex;
        private Label _lblStats;
        private Button _btnPin;
        private Button _btnRefresh;
        private Button _btnClose;
        private TextBox _tbSearch;
        private Button _btnAdd;
        private Label _lblToast;
        private Panel _suggestPanel;
        private Timer _searchDebounceTimer;
        private Timer _toastTimer;
        private int _searchSeq;
        private List<StockSearchHit> _lastSearchHits = new List<StockSearchHit>();
        private Panel _tabBar;
        private Button _tabWatch;
        private Button _tabRec;
        private Button _tabSim;
        private int _activeTab; // 0=自选股, 1=建仓推荐, 2=模拟仓
        private Panel _listContainer;
        private RecommendPanel _recommendPanel;
        private SimPortfolioPanel _simPanel;
        private Panel _sortHeader;
        private Label _colPct;
        private Label _colPrice;
        private Label _colName;
        private Label _colReset;
        private StockListCanvas _listCanvas;
        private StockDetailPanel _detailPanel;
        private Label _lblFooterTime;
        private LinkLabel _lnkSync;

        private float _scale = 1f;
        private int S(int px) { return (int)Math.Round(px * _scale); }

        private bool _draggingHeader;
        private Point _dragStart;
        private bool _suppressAutoHide;
        public DateTime LastAutoHideAt { get; private set; }

        private static readonly Color BgWindow = Color.FromArgb(30, 30, 30);
        private static readonly Color BgHeader = Color.FromArgb(37, 37, 38);
        private static readonly Color BgInput = Color.FromArgb(45, 45, 48);
        private static readonly Color BorderColor = Color.FromArgb(62, 62, 66);
        private static readonly Color TextPrimary = Color.FromArgb(220, 224, 230);
        private static readonly Color TextMuted = Color.FromArgb(148, 155, 165);
        private static readonly Color AccentBlue = Color.FromArgb(0, 122, 204);

        public StockPopupForm(
            AppConfig cfg,
            SimPortfolioService sim,
            StrategyBrain brain,
            Action onRefreshRequested,
            Func<string, bool> onAddSymbol,
            Action<string> onRemoveSymbol,
            Action<string> onPinToBall,
            Action<string> onMoveToTop,
            Action<string> onSyncEditor,
            Action onRunSimStrategy,
            Action onEvolveBrain,
            Action<string> onManualSimSell,
            Action onConfigChanged)
        {
            _cfg = cfg;
            _sim = sim;
            _brain = brain;
            _onRefreshRequested = onRefreshRequested;
            _onAddSymbol = onAddSymbol;
            _onRemoveSymbol = onRemoveSymbol;
            _onPinToBall = onPinToBall;
            _onMoveToTop = onMoveToTop;
            _onSyncEditor = onSyncEditor;
            _onRunSimStrategy = onRunSimStrategy;
            _onEvolveBrain = onEvolveBrain;
            _onManualSimSell = onManualSimSell;
            _onConfigChanged = onConfigChanged;

            using (var g = CreateGraphics())
                _scale = Math.Max(1f, g.DpiX / 96f);

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            Width = S(390);
            Height = S(566);
            BackColor = BgWindow;
            Font = new Font("Microsoft YaHei UI", 9f);
            Opacity = _cfg.Opacity;
            DoubleBuffered = true;
            KeyPreview = true;

            BuildUi();
            ApplyRoundedRegion();

            KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape)
                {
                    if (_detailPanel.Visible)
                    {
                        ShowListView();
                        e.Handled = true;
                    }
                    else if (_tbSearch.Text.Length > 0)
                    {
                        _tbSearch.Clear();
                        e.Handled = true;
                    }
                    else
                    {
                        Hide();
                        e.Handled = true;
                    }
                }
            };

            Deactivate += (s, e) =>
            {
                if (!_cfg.Pinned && !_suppressAutoHide && Visible)
                {
                    LastAutoHideAt = DateTime.UtcNow;
                    Hide();
                }
            };
            Resize += (s, e) => ApplyRoundedRegion();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        private void ApplyRoundedRegion()
        {
            try { Region = Region.FromHrgn(CreateRoundRectRgn(0, 0, Width + 1, Height + 1, 14, 14)); }
            catch { }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(BorderColor, 1f))
                e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        private void BuildUi()
        {
            Padding = new Padding(1);

            // 1. Header: left title, right live 上证指数 + compact action icons
            var header = new Panel
            {
                Dock = DockStyle.Top,
                Height = S(40),
                BackColor = BgHeader,
                Padding = new Padding(S(10), S(6), S(6), S(5))
            };
            header.Paint += (s, e) =>
            {
                using (var pen = new Pen(BorderColor))
                    e.Graphics.DrawLine(pen, 0, header.Height - 1, header.Width, header.Height - 1);
            };
            AttachDrag(header);

            _lblTitle = new Label
            {
                Text = "▾ A Stock (0)",
                Dock = DockStyle.Left,
                AutoSize = true,
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold),
                ForeColor = TextPrimary
            };
            AttachDrag(_lblTitle);

            int iconW = S(24);
            int iconH = S(26);
            var rightIcons = new FlowLayoutPanel
            {
                Dock = DockStyle.Right,
                AutoSize = true,
                WrapContents = false,
                BackColor = BgHeader,
                Padding = new Padding(S(2), 0, 0, 0),
                Margin = Padding.Empty
            };

            _btnRefresh = MakeIconBtn("↻", "立即刷新行情", 0, 0, iconW, iconH);
            _btnRefresh.Margin = new Padding(S(2), 0, 0, 0);
            _btnRefresh.Click += (s, e) => _onRefreshRequested();

            _btnPin = MakeIconBtn("📌", "固定窗口（不自动收起）", 0, 0, iconW, iconH);
            _btnPin.Margin = new Padding(S(2), 0, 0, 0);
            _btnPin.Click += (s, e) =>
            {
                _cfg.Pinned = !_cfg.Pinned;
                UpdatePinVisual();
                _onConfigChanged();
            };

            _btnClose = MakeIconBtn("✕", "收起", 0, 0, iconW, iconH);
            _btnClose.Margin = new Padding(S(2), 0, 0, 0);
            _btnClose.Click += (s, e) => Hide();

            rightIcons.Controls.AddRange(new Control[] { _btnRefresh, _btnPin, _btnClose });

            _lblTopIndex = new Label
            {
                Text = "上证 --",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleRight,
                AutoEllipsis = true,
                Font = new Font("Consolas", 8.8f, FontStyle.Bold),
                ForeColor = TextMuted,
                Padding = new Padding(S(4), 0, S(4), 0),
                Cursor = Cursors.Hand
            };
            new ToolTip().SetToolTip(_lblTopIndex, "点击查看上证指数分时/日K走势");
            _lblTopIndex.Click += (s, e) =>
            {
                if (_indexQuote != null && _indexQuote.Loaded)
                    ShowDetailView(_indexQuote);
            };

            header.Controls.Add(_lblTopIndex);
            header.Controls.Add(_lblTitle);
            header.Controls.Add(rightIcons);

            // 1.5 Mode Switch Tab Bar: 自选股 | 建仓推荐 | 模拟仓
            _tabBar = new Panel
            {
                Dock = DockStyle.Top,
                Height = S(32),
                BackColor = Color.FromArgb(32, 34, 38),
                Padding = new Padding(S(10), S(4), S(10), S(4))
            };
            _tabBar.Paint += (s, e) =>
            {
                using (var pen = new Pen(BorderColor))
                    e.Graphics.DrawLine(pen, 0, _tabBar.Height - 1, _tabBar.Width, _tabBar.Height - 1);
            };
            var tabLayout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 3,
                RowCount = 1,
                BackColor = Color.FromArgb(32, 34, 38)
            };
            tabLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36f));
            tabLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32f));
            tabLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32f));

            _tabWatch = MakeModeTab("自选股");
            _tabWatch.Click += (s, e) => SwitchMainTab(0);
            _tabRec = MakeModeTab("建仓推荐");
            _tabRec.Click += (s, e) => SwitchMainTab(1);
            _tabSim = MakeModeTab("模拟仓");
            _tabSim.Click += (s, e) => SwitchMainTab(2);

            tabLayout.Controls.Add(_tabWatch, 0, 0);
            tabLayout.Controls.Add(_tabRec, 1, 0);
            tabLayout.Controls.Add(_tabSim, 2, 0);
            _tabBar.Controls.Add(tabLayout);

            // 2. Search / Quick Add Bar (crisp high-DPI sizing & contrast)
            var searchPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = S(44),
                BackColor = BgWindow,
                Padding = new Padding(S(10), S(7), S(10), S(5))
            };
            var searchBoxWrap = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = BgInput,
                Padding = new Padding(S(8), S(2), S(2), S(2))
            };
            searchBoxWrap.Paint += (s, e) =>
            {
                using (var pen = new Pen(Color.FromArgb(72, 76, 84)))
                    e.Graphics.DrawRectangle(pen, 0, 0, searchBoxWrap.Width - 1, searchBoxWrap.Height - 1);
            };

            _btnAdd = new Button
            {
                Text = "+ 添加",
                Dock = DockStyle.Right,
                Width = S(68),
                FlatStyle = FlatStyle.Flat,
                UseCompatibleTextRendering = false,
                BackColor = Color.FromArgb(14, 124, 232),
                ForeColor = Color.White,
                Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleCenter,
                Cursor = Cursors.Hand
            };
            _btnAdd.FlatAppearance.BorderSize = 0;
            _btnAdd.FlatAppearance.MouseOverBackColor = Color.FromArgb(30, 142, 248);
            _btnAdd.FlatAppearance.MouseDownBackColor = Color.FromArgb(10, 104, 198);
            _btnAdd.Click += (s, e) => TryAddFromInputAsync();

            var inputPad = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = BgInput,
                Padding = new Padding(0, S(4), S(6), 0)
            };
            _tbSearch = new TextBox
            {
                Dock = DockStyle.Fill,
                BorderStyle = BorderStyle.None,
                BackColor = BgInput,
                ForeColor = TextPrimary,
                Font = new Font("Microsoft YaHei UI", 9.5f),
                Text = ""
            };
            SetPlaceholder(_tbSearch, "搜名称 / 拼音 / 代码添加自选");
            _tbSearch.TextChanged += (s, e) =>
            {
                ApplyFilterAndSort();
                ScheduleOnlineSearch();
            };
            _tbSearch.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    TryAddFromInputAsync();
                }
                else if (e.KeyCode == Keys.Escape)
                {
                    if (_tbSearch.Text.Length > 0) _tbSearch.Clear();
                    else Hide();
                }
            };
            inputPad.Controls.Add(_tbSearch);
            searchBoxWrap.Controls.Add(inputPad);
            searchBoxWrap.Controls.Add(_btnAdd);
            searchPanel.Controls.Add(searchBoxWrap);

            // 2.2 Status Toast Banner (auto-hides after 2.5s)
            _lblToast = new Label
            {
                Dock = DockStyle.Top,
                Height = S(24),
                Visible = false,
                BackColor = Color.FromArgb(24, 62, 46),
                ForeColor = Color.FromArgb(134, 239, 172),
                Font = new Font("Microsoft YaHei UI", 8.2f),
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(S(12), 0, S(10), 0)
            };

            // 2.3 Online Search Suggestions Drawer
            _suggestPanel = new Panel
            {
                Dock = DockStyle.Top,
                Visible = false,
                BackColor = Color.FromArgb(37, 40, 46),
                Padding = new Padding(S(10), S(4), S(10), S(6))
            };
            _suggestPanel.Paint += (s, e) =>
            {
                using (var pen = new Pen(Color.FromArgb(62, 70, 82)))
                    e.Graphics.DrawLine(pen, 0, _suggestPanel.Height - 1, _suggestPanel.Width, _suggestPanel.Height - 1);
            };

            _searchDebounceTimer = new Timer { Interval = 240 };
            _searchDebounceTimer.Tick += (s, e) =>
            {
                _searchDebounceTimer.Stop();
                RunOnlineSearchAsync(_tbSearch.Text.Trim());
            };
            _toastTimer = new Timer { Interval = 2600 };
            _toastTimer.Tick += (s, e) =>
            {
                _toastTimer.Stop();
                _lblToast.Visible = false;
            };

            // 2.5 Clickable Column Sort Header
            _sortHeader = new Panel
            {
                Dock = DockStyle.Top,
                Height = S(26),
                BackColor = Color.FromArgb(34, 35, 38)
            };
            _sortHeader.Paint += (s, e) =>
            {
                using (var pen = new Pen(Color.FromArgb(50, 52, 58)))
                    e.Graphics.DrawLine(pen, 0, _sortHeader.Height - 1, _sortHeader.Width, _sortHeader.Height - 1);
            };
            _colPct = MakeSortCol("涨跌幅", S(36), S(74), ContentAlignment.MiddleRight, () =>
            {
                // 3-state cycle: 正序(跌幅↑ 0) → 倒序(涨幅↓ 1) → 不排序(8)
                int next = _cfg.SortMode == 0 ? 1 : (_cfg.SortMode == 1 ? 8 : 0);
                SetSortMode(next);
            });
            _colPrice = MakeSortCol("现价", S(114), S(64), ContentAlignment.MiddleRight, () =>
            {
                // 3-state cycle: 正序(现价↑ 3) → 倒序(现价↓ 2) → 不排序(8)
                int next = _cfg.SortMode == 3 ? 2 : (_cfg.SortMode == 2 ? 8 : 3);
                SetSortMode(next);
            });
            _colName = MakeSortCol("名称", S(188), S(106), ContentAlignment.MiddleLeft, () =>
            {
                // 3-state cycle: 正序(名称↑ 4) → 倒序(名称↓ 5) → 不排序(8)
                int next = _cfg.SortMode == 4 ? 5 : (_cfg.SortMode == 5 ? 8 : 4);
                SetSortMode(next);
            });
            _colReset = MakeSortCol("更多排序▾", Width - S(78), S(70), ContentAlignment.MiddleRight, () => ShowSortMenu());
            _colReset.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _sortHeader.Controls.AddRange(new Control[] { _colPct, _colPrice, _colName, _colReset });

            // 3. Footer
            var footer = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = S(34),
                BackColor = BgHeader,
                Padding = new Padding(S(10), S(6), S(10), S(4))
            };
            footer.Paint += (s, e) =>
            {
                using (var pen = new Pen(BorderColor))
                    e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
            };

            _lblStats = new Label
            {
                Text = "涨0 跌0",
                Dock = DockStyle.Left,
                AutoSize = true,
                Font = new Font("Consolas", 8.5f),
                ForeColor = TextMuted,
                Padding = new Padding(0, 2, 0, 0)
            };

            _lnkSync = new LinkLabel
            {
                Text = "同步自选",
                Dock = DockStyle.Right,
                AutoSize = true,
                LinkColor = Color.FromArgb(86, 156, 214),
                ActiveLinkColor = Color.White,
                LinkBehavior = LinkBehavior.HoverUnderline,
                Font = new Font("Microsoft YaHei UI", 8f),
                Padding = new Padding(6, 2, 0, 0)
            };
            _lnkSync.LinkClicked += (s, e) => ShowSyncMenu();

            _lblFooterTime = new Label
            {
                Text = "",
                Dock = DockStyle.Right,
                AutoSize = true,
                Font = new Font("Consolas", 8f),
                ForeColor = TextMuted,
                Padding = new Padding(0, 3, 4, 0)
            };

            footer.Controls.Add(_lblStats);
            footer.Controls.Add(_lblFooterTime);
            footer.Controls.Add(_lnkSync);

            // 4. List View container (Search + Stock List) & Detail View panel
            _listContainer = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = BgWindow
            };
            _listCanvas = new StockListCanvas(_cfg, _scale)
            {
                Dock = DockStyle.Fill
            };
            _listCanvas.ItemClicked += quote => ShowDetailView(quote);
            _listCanvas.ItemRightClicked += (quote, screenPt) => ShowRowMenu(quote, screenPt);
            _listCanvas.ItemDoubleClicked += quote => ShowDetailView(quote);

            _listContainer.Controls.Add(_listCanvas);
            _listContainer.Controls.Add(_sortHeader);
            _listContainer.Controls.Add(_suggestPanel);
            _listContainer.Controls.Add(_lblToast);
            _listContainer.Controls.Add(searchPanel);

            _recommendPanel = new RecommendPanel(
                _cfg,
                () => new List<StockQuote>(_allQuotes),
                () => _brain.SnapshotParams(),
                sym => _allQuotes.Any(q => string.Equals(q.Symbol, sym, StringComparison.OrdinalIgnoreCase)),
                sym => _onAddSymbol(sym),
                item => OpenRecommendedDetailAsync(item))
            {
                Visible = false
            };

            _simPanel = new SimPortfolioPanel(
                _cfg,
                _sim,
                _brain,
                () => { if (_onRunSimStrategy != null) _onRunSimStrategy(); },
                () => { if (_onEvolveBrain != null) _onEvolveBrain(); },
                sym => { if (_onManualSimSell != null) _onManualSimSell(sym); },
                sym => OpenSymbolDetailAsync(sym),
                () => _onRefreshRequested())
            {
                Visible = false
            };

            _detailPanel = new StockDetailPanel(
                _cfg,
                ShowListView,
                sym => _onPinToBall(sym))
            {
                Visible = false
            };

            Controls.Add(_detailPanel);
            Controls.Add(_simPanel);
            Controls.Add(_recommendPanel);
            Controls.Add(_listContainer);
            Controls.Add(_tabBar);
            Controls.Add(header);
            Controls.Add(footer);

            UpdatePinVisual();
            UpdateSortHeaders();
            UpdateMainTabStyles();
        }

        private void AttachDrag(Control c)
        {
            c.MouseDown += (s, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    _draggingHeader = true;
                    _dragStart = e.Location;
                }
            };
            c.MouseMove += (s, e) =>
            {
                if (_draggingHeader)
                {
                    Location = new Point(Location.X + e.X - _dragStart.X, Location.Y + e.Y - _dragStart.Y);
                }
            };
            c.MouseUp += (s, e) => _draggingHeader = false;
        }

        private Button MakeIconBtn(string text, string tooltip, int x, int y, int w, int h)
        {
            var b = new Button
            {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(w, h),
                FlatStyle = FlatStyle.Flat,
                UseCompatibleTextRendering = false,
                BackColor = Color.Transparent,
                ForeColor = TextMuted,
                Font = new Font("Segoe UI Symbol", 9.5f),
                Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(60, 64, 70);
            new ToolTip().SetToolTip(b, tooltip);
            return b;
        }

        private Label MakeSortCol(string text, int x, int w, ContentAlignment align, Action onClick)
        {
            var lbl = new Label
            {
                Text = text,
                Location = new Point(x, 0),
                Size = new Size(w, S(25)),
                TextAlign = align,
                Font = new Font("Microsoft YaHei UI", 8.2f),
                ForeColor = TextMuted,
                Cursor = Cursors.Hand
            };
            lbl.Click += (s, e) => onClick();
            lbl.MouseEnter += (s, e) => lbl.ForeColor = TextPrimary;
            lbl.MouseLeave += (s, e) => UpdateSortHeaders();
            return lbl;
        }

        private void SetSortMode(int mode)
        {
            _cfg.SortMode = mode;
            UpdateSortHeaders();
            ApplyFilterAndSort();
            _onConfigChanged();
        }

        private void ShowSortMenu()
        {
            _suppressAutoHide = true;
            var menu = new ContextMenuStrip();
            menu.Closed += (s, e) => _suppressAutoHide = false;

            AddSortMenuItem(menu, "不排序（自选默认顺序）", 8);
            menu.Items.Add(new ToolStripSeparator());
            AddSortMenuItem(menu, "涨跌幅 正序 (跌幅↑)", 0);
            AddSortMenuItem(menu, "涨跌幅 倒序 (涨幅↓)", 1);
            menu.Items.Add(new ToolStripSeparator());
            AddSortMenuItem(menu, "现价 正序 (低→高)", 3);
            AddSortMenuItem(menu, "现价 倒序 (高→低)", 2);
            menu.Items.Add(new ToolStripSeparator());
            AddSortMenuItem(menu, "名称 正序 (A→Z)", 4);
            AddSortMenuItem(menu, "名称 倒序 (Z→A)", 5);
            menu.Items.Add(new ToolStripSeparator());
            AddSortMenuItem(menu, "成交额 倒序 (高→低)", 6);
            AddSortMenuItem(menu, "换手率 倒序 (高→低)", 7);

            menu.Show(_colReset, new Point(_colReset.Width - menu.PreferredSize.Width, _colReset.Height + 2));
        }

        private void AddSortMenuItem(ContextMenuStrip menu, string text, int mode)
        {
            var item = new ToolStripMenuItem(text) { Checked = _cfg.SortMode == mode };
            item.Click += (s, e) => SetSortMode(mode);
            menu.Items.Add(item);
        }

        private void UpdateSortHeaders()
        {
            if (_colPct == null) return;
            Color activeCol = Color.FromArgb(96, 195, 255);

            _colPct.Text = _cfg.SortMode == 0 ? "涨跌幅 ▲" : (_cfg.SortMode == 1 ? "涨跌幅 ▼" : "涨跌幅");
            _colPct.ForeColor = (_cfg.SortMode == 0 || _cfg.SortMode == 1) ? activeCol : TextMuted;

            _colPrice.Text = _cfg.SortMode == 2 ? "现价 ▼" : (_cfg.SortMode == 3 ? "现价 ▲" : "现价");
            _colPrice.ForeColor = (_cfg.SortMode == 2 || _cfg.SortMode == 3) ? activeCol : TextMuted;

            _colName.Text = _cfg.SortMode == 4 ? "名称 ▲" : (_cfg.SortMode == 5 ? "名称 ▼" : "名称");
            _colName.ForeColor = (_cfg.SortMode == 4 || _cfg.SortMode == 5) ? activeCol : TextMuted;

            _colReset.Text = _cfg.SortMode == 6 ? "成交额▼" : (_cfg.SortMode == 7 ? "换手率▼" : (_cfg.SortMode == 8 ? "不排序" : "更多▾"));
            _colReset.ForeColor = (_cfg.SortMode == 6 || _cfg.SortMode == 7) ? activeCol : TextMuted;
        }

        private string GetSortLabel()
        {
            switch (_cfg.SortMode)
            {
                case 0: return "跌幅↑";
                case 1: return "涨幅↓";
                case 2: return "现价↓";
                case 3: return "现价↑";
                case 4: return "名称↑";
                case 5: return "名称↓";
                case 6: return "成交额";
                case 7: return "换手率";
                default: return "不排序";
            }
        }

        private void UpdatePinVisual()
        {
            _btnPin.ForeColor = _cfg.Pinned ? Color.FromArgb(86, 156, 214) : TextMuted;
            _btnPin.BackColor = _cfg.Pinned ? Color.FromArgb(45, 58, 72) : Color.Transparent;
        }

        private void ShowToast(string msg, bool isSuccess, bool isWarn = false)
        {
            _lblToast.Text = msg;
            if (isSuccess)
            {
                _lblToast.BackColor = Color.FromArgb(22, 62, 44);
                _lblToast.ForeColor = Color.FromArgb(134, 239, 172);
            }
            else if (isWarn)
            {
                _lblToast.BackColor = Color.FromArgb(68, 52, 22);
                _lblToast.ForeColor = Color.FromArgb(253, 224, 71);
            }
            else
            {
                _lblToast.BackColor = Color.FromArgb(72, 28, 32);
                _lblToast.ForeColor = Color.FromArgb(252, 165, 165);
            }
            _lblToast.Visible = true;
            _toastTimer.Stop();
            _toastTimer.Start();
        }

        private void ScheduleOnlineSearch()
        {
            string q = _tbSearch.Text.Trim();
            if (q.Length == 0)
            {
                _searchDebounceTimer.Stop();
                _searchSeq++;
                _lastSearchHits.Clear();
                _suggestPanel.Visible = false;
                return;
            }
            _searchDebounceTimer.Stop();
            _searchDebounceTimer.Start();
        }

        private async void RunOnlineSearchAsync(string query)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                _suggestPanel.Visible = false;
                return;
            }
            int seq = ++_searchSeq;
            var hits = await QuoteService.SearchStocksAsync(query);
            if (IsDisposed || seq != _searchSeq || !string.Equals(_tbSearch.Text.Trim(), query, StringComparison.Ordinal))
                return;

            _lastSearchHits = hits;
            RenderSuggestions(hits);
        }

        private void RenderSuggestions(List<StockSearchHit> hits)
        {
            _suggestPanel.SuspendLayout();
            _suggestPanel.Controls.Clear();
            if (hits == null || hits.Count == 0)
            {
                _suggestPanel.Visible = false;
                _suggestPanel.ResumeLayout(true);
                return;
            }

            int shown = Math.Min(5, hits.Count);
            int rowH = S(28);
            int headH = S(18);
            _suggestPanel.Height = headH + shown * rowH + S(10);

            var lblHead = new Label
            {
                Text = "在线匹配（点击直接加入自选）",
                Location = new Point(S(10), S(3)),
                AutoSize = true,
                Font = new Font("Microsoft YaHei UI", 7.8f),
                ForeColor = Color.FromArgb(140, 152, 168)
            };
            _suggestPanel.Controls.Add(lblHead);

            for (int i = 0; i < shown; i++)
            {
                var hit = hits[i];
                bool exists = _allQuotes.Any(q => string.Equals(q.Symbol, hit.Symbol, StringComparison.OrdinalIgnoreCase));
                int y = headH + i * rowH + S(2);

                var row = new Panel
                {
                    Location = new Point(S(8), y),
                    Size = new Size(_suggestPanel.Width - S(16), rowH - S(2)),
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                    BackColor = Color.FromArgb(44, 48, 56),
                    Cursor = Cursors.Hand
                };
                var lblName = new Label
                {
                    Text = hit.Name + "  (" + hit.Market + " " + hit.Code + ")",
                    Dock = DockStyle.Fill,
                    TextAlign = ContentAlignment.MiddleLeft,
                    Padding = new Padding(S(8), 0, 0, 0),
                    Font = new Font("Microsoft YaHei UI", 8.5f),
                    ForeColor = TextPrimary,
                    Cursor = Cursors.Hand
                };
                var btnPick = new Button
                {
                    Text = exists ? "已添加" : "+ 添加",
                    Dock = DockStyle.Right,
                    Width = S(58),
                    Enabled = !exists,
                    FlatStyle = FlatStyle.Flat,
                    UseCompatibleTextRendering = false,
                    BackColor = exists ? Color.FromArgb(56, 60, 68) : Color.FromArgb(14, 124, 232),
                    ForeColor = exists ? TextMuted : Color.White,
                    Font = new Font("Microsoft YaHei UI", 8f, FontStyle.Bold),
                    Cursor = Cursors.Hand
                };
                btnPick.FlatAppearance.BorderSize = 0;

                Action doPick = () => AddHitAndNotify(hit);
                btnPick.Click += (s, e) => doPick();
                lblName.Click += (s, e) => doPick();
                row.Click += (s, e) => doPick();

                row.Controls.Add(lblName);
                row.Controls.Add(btnPick);
                _suggestPanel.Controls.Add(row);
            }

            _suggestPanel.Visible = true;
            _suggestPanel.ResumeLayout(true);
        }

        private void AddHitAndNotify(StockSearchHit hit)
        {
            if (hit == null) return;
            bool added = _onAddSymbol(hit.Symbol);
            _tbSearch.Clear();
            _suggestPanel.Visible = false;
            if (added)
                ShowToast("✓ 已添加自选：" + hit.Name + " (" + hit.Code + ")", true);
            else
                ShowToast("「" + hit.Name + "」已在自选列表中", false, true);
        }

        private async void TryAddFromInputAsync()
        {
            string raw = _tbSearch.Text.Trim();
            if (string.IsNullOrEmpty(raw))
            {
                _tbSearch.Focus();
                ShowToast("请输入股票名称、拼音或 6 位代码后再点添加", false, true);
                return;
            }

            string sym = QuoteService.NormalizeSymbol(raw);
            if (sym != null)
            {
                bool added = _onAddSymbol(sym);
                _tbSearch.Clear();
                _suggestPanel.Visible = false;
                if (added)
                    ShowToast("✓ 已添加自选：" + sym.ToUpperInvariant() + "（正在刷新行情）", true);
                else
                    ShowToast(sym.ToUpperInvariant() + " 已在自选列表中", false, true);
                return;
            }

            // Name or pinyin: search online via Tencent smartbox
            _btnAdd.Enabled = false;
            try
            {
                var hits = await QuoteService.SearchStocksAsync(raw);
                if (IsDisposed) return;
                if (hits.Count == 0)
                {
                    ShowToast("未找到「" + raw + "」对应的 A股/港股，请检查输入", false);
                    return;
                }
                var exact = hits.FirstOrDefault(h => string.Equals(h.Name, raw, StringComparison.OrdinalIgnoreCase));
                if (exact != null || hits.Count == 1)
                {
                    AddHitAndNotify(exact ?? hits[0]);
                }
                else
                {
                    // Multiple candidates: add the first if suggestions were already visible, otherwise show picker
                    if (_suggestPanel.Visible && _lastSearchHits.Count > 0)
                    {
                        AddHitAndNotify(hits[0]);
                    }
                    else
                    {
                        _lastSearchHits = hits;
                        RenderSuggestions(hits);
                        ShowToast("找到 " + hits.Count + " 只匹配股票，请点击下方加入自选", false, true);
                    }
                }
            }
            finally
            {
                if (!IsDisposed) _btnAdd.Enabled = true;
            }
        }

        private Button MakeModeTab(string text)
        {
            var b = new Button
            {
                Text = text,
                Dock = DockStyle.Fill,
                Margin = new Padding(S(2), 0, S(2), 0),
                FlatStyle = FlatStyle.Flat,
                UseCompatibleTextRendering = false,
                Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderSize = 0;
            return b;
        }

        private void SwitchMainTab(int tabIdx)
        {
            _activeTab = tabIdx;
            _detailPanel.Visible = false;
            _tabBar.Visible = true;
            _listContainer.Visible = tabIdx == 0;
            _recommendPanel.Visible = tabIdx == 1;
            _simPanel.Visible = tabIdx == 2;
            if (tabIdx == 1)
            {
                _recommendPanel.BringToFront();
                _recommendPanel.EnsureLoaded();
            }
            else if (tabIdx == 2)
            {
                _simPanel.BringToFront();
                _simPanel.RefreshView();
            }
            else
            {
                _listContainer.BringToFront();
            }
            UpdateMainTabStyles();
        }

        private void UpdateMainTabStyles()
        {
            if (_tabWatch == null || _tabRec == null || _tabSim == null) return;
            _tabWatch.BackColor = _activeTab == 0 ? Color.FromArgb(14, 124, 232) : Color.FromArgb(44, 47, 53);
            _tabWatch.ForeColor = _activeTab == 0 ? Color.White : TextMuted;
            _tabRec.BackColor = _activeTab == 1 ? Color.FromArgb(14, 124, 232) : Color.FromArgb(44, 47, 53);
            _tabRec.ForeColor = _activeTab == 1 ? Color.White : Color.FromArgb(245, 204, 96);
            _tabSim.BackColor = _activeTab == 2 ? Color.FromArgb(14, 124, 232) : Color.FromArgb(44, 47, 53);
            _tabSim.ForeColor = _activeTab == 2 ? Color.White : Color.FromArgb(110, 231, 183);
        }

        private async void OpenSymbolDetailAsync(string symbol)
        {
            if (string.IsNullOrEmpty(symbol)) return;
            var existing = _allQuotes.FirstOrDefault(q => string.Equals(q.Symbol, symbol, StringComparison.OrdinalIgnoreCase));
            ShowDetailView(existing ?? new StockQuote { Symbol = symbol, Code = symbol.Length > 2 ? symbol.Substring(2) : symbol, Name = symbol });
            try
            {
                var fetched = await QuoteService.FetchQuotesAsync(new[] { symbol });
                StockQuote full;
                if (!IsDisposed && _detailPanel.Visible && fetched.TryGetValue(symbol, out full))
                    _detailPanel.UpdateLiveQuote(full);
            }
            catch { }
        }

        private async void OpenRecommendedDetailAsync(RecommendItem item)
        {
            if (item == null) return;
            ShowDetailView(item.Quote);
            try
            {
                var fetched = await QuoteService.FetchQuotesAsync(new[] { item.Symbol });
                StockQuote full;
                if (!IsDisposed && _detailPanel.Visible && fetched.TryGetValue(item.Symbol, out full))
                    _detailPanel.UpdateLiveQuote(full);
            }
            catch { }
        }

        public void ShowDetailView(StockQuote quote)
        {
            if (quote == null) return;
            _tabBar.Visible = false;
            _listContainer.Visible = false;
            _recommendPanel.Visible = false;
            _simPanel.Visible = false;
            _detailPanel.Visible = true;
            _detailPanel.BringToFront();
            _detailPanel.ShowStock(quote);
        }

        public void ShowListView()
        {
            _detailPanel.Visible = false;
            _tabBar.Visible = true;
            _listContainer.Visible = _activeTab == 0;
            _recommendPanel.Visible = _activeTab == 1;
            _simPanel.Visible = _activeTab == 2;
            if (_activeTab == 1) _recommendPanel.BringToFront();
            else if (_activeTab == 2) _simPanel.BringToFront();
            else _listContainer.BringToFront();
        }

        public void UpdateSimQuotes(Dictionary<string, StockQuote> quoteMap)
        {
            if (_simPanel != null) _simPanel.UpdateQuotes(quoteMap);
        }

        public void SetSimStrategyBusy(bool busy)
        {
            if (_simPanel != null) _simPanel.SetStrategyBusy(busy);
        }

        public void NotifyUserMessage(string msg)
        {
            if (_activeTab == 0) ShowToast(msg, false, true);
            else MessageBox.Show(this, msg, "模拟仓提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        public void UpdateData(List<StockQuote> quotes, StockQuote indexQuote, DateTime updatedAt)
        {
            _allQuotes.Clear();
            _allQuotes.AddRange(quotes);
            _indexQuote = indexQuote;
            _lastUpdated = updatedAt;

            int up = quotes.Count(q => q.Loaded && q.Percent > 0.0001);
            int down = quotes.Count(q => q.Loaded && q.Percent < -0.0001);
            _lblTitle.Text = "▾ A Stock (" + quotes.Count + ")";
            if (_tabWatch != null) _tabWatch.Text = "自选股 (" + quotes.Count + ")";
            _lblStats.Text = _cfg.StealthMode
                ? ("↑" + up + " ↓" + down)
                : ("涨" + up + " 跌" + down);

            if (indexQuote != null && indexQuote.Loaded)
            {
                string sign = indexQuote.Percent > 0 ? "+" : "";
                _lblTopIndex.Text = "上证 " + indexQuote.Price.ToString("F2") + " " + sign + indexQuote.Percent.ToString("F2") + "%";
                if (_cfg.StealthMode)
                    _lblTopIndex.ForeColor = TextMuted;
                else if (indexQuote.Percent > 0.0001)
                    _lblTopIndex.ForeColor = Color.FromArgb(244, 78, 78);
                else if (indexQuote.Percent < -0.0001)
                    _lblTopIndex.ForeColor = Color.FromArgb(46, 204, 113);
                else
                    _lblTopIndex.ForeColor = TextMuted;
            }

            string marketTag = QuoteService.IsTradingTimeNow() ? "交易中" : "已收盘";
            _lblFooterTime.Text = updatedAt.ToString("HH:mm:ss") + " " + marketTag;

            ApplyFilterAndSort();

            if (_detailPanel.Visible && !string.IsNullOrEmpty(_detailPanel.CurrentSymbol))
            {
                var updated = quotes.FirstOrDefault(x => string.Equals(x.Symbol, _detailPanel.CurrentSymbol, StringComparison.OrdinalIgnoreCase));
                if (updated == null && indexQuote != null && string.Equals(indexQuote.Symbol, _detailPanel.CurrentSymbol, StringComparison.OrdinalIgnoreCase))
                    updated = indexQuote;
                if (updated != null) _detailPanel.UpdateLiveQuote(updated);
            }
        }

        public void RefreshTheme()
        {
            Opacity = _cfg.Opacity;
            UpdatePinVisual();
            _listCanvas.Invalidate();
            _recommendPanel.RefreshTheme();
            _simPanel.RefreshView();
            _detailPanel.RefreshTheme();
            UpdateData(new List<StockQuote>(_allQuotes), _indexQuote, _lastUpdated == DateTime.MinValue ? DateTime.Now : _lastUpdated);
        }

        private void ApplyFilterAndSort()
        {
            string q = _tbSearch.Text.Trim();
            IEnumerable<StockQuote> list = _allQuotes;
            if (q.Length > 0)
            {
                list = list.Where(s =>
                    (s.Name != null && s.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    (s.Code != null && s.Code.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    (s.Symbol != null && s.Symbol.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0));
            }

            switch (_cfg.SortMode)
            {
                case 0:
                    list = list.OrderBy(s => s.Loaded ? s.Percent : 999.0).ThenBy(s => s.OrderIndex);
                    break;
                case 1:
                    list = list.OrderByDescending(s => s.Loaded ? s.Percent : -999.0).ThenBy(s => s.OrderIndex);
                    break;
                case 2:
                    list = list.OrderByDescending(s => s.Loaded ? s.Price : -1.0).ThenBy(s => s.OrderIndex);
                    break;
                case 3:
                    list = list.OrderBy(s => s.Loaded ? s.Price : 999999.0).ThenBy(s => s.OrderIndex);
                    break;
                case 4:
                    list = list.OrderBy(s => s.Name ?? s.Symbol, StringComparer.CurrentCultureIgnoreCase);
                    break;
                case 5:
                    list = list.OrderByDescending(s => s.Name ?? s.Symbol, StringComparer.CurrentCultureIgnoreCase);
                    break;
                case 6:
                    list = list.OrderByDescending(s => s.Loaded ? s.AmountWan : -1.0).ThenBy(s => s.OrderIndex);
                    break;
                case 7:
                    list = list.OrderByDescending(s => s.Loaded ? s.TurnoverRate : -1.0).ThenBy(s => s.OrderIndex);
                    break;
                default:
                    list = list.OrderBy(s => s.OrderIndex);
                    break;
            }

            _filteredQuotes = list.ToList();
            _listCanvas.SetItems(_filteredQuotes, _cfg.BallSymbol);
        }

        private void ShowRowMenu(StockQuote quote, Point screenPt)
        {
            _suppressAutoHide = true;
            var menu = new ContextMenuStrip();
            menu.Closed += (s, e) => _suppressAutoHide = false;

            menu.Items.Add("在悬浮球展示「" + quote.Name + "」", null, (s, e) => _onPinToBall(quote.Symbol));
            menu.Items.Add("在悬浮球恢复显示上证指数", null, (s, e) => _onPinToBall("sh000001"));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("查看分时行情（东方财富）", null, (s, e) => OpenQuoteWeb(quote));
            menu.Items.Add("置顶该股票（默认排序）", null, (s, e) => _onMoveToTop(quote.Symbol));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("删除自选「" + quote.Name + "」", null, (s, e) => _onRemoveSymbol(quote.Symbol));
            menu.Show(screenPt);
        }

        private void ShowSyncMenu()
        {
            _suppressAutoHide = true;
            var menu = new ContextMenuStrip();
            menu.Closed += (s, e) => _suppressAutoHide = false;
            menu.Items.Add("从 Qoder 自选同步（A股）", null, (s, e) => _onSyncEditor("Qoder"));
            menu.Items.Add("从 VS Code 自选同步（A股）", null, (s, e) => _onSyncEditor("Code"));
            menu.Items.Add("从 Antigravity 自选同步（A股）", null, (s, e) => _onSyncEditor("Antigravity"));
            menu.Show(_lnkSync, new Point(0, -menu.PreferredSize.Height));
        }

        private static void OpenQuoteWeb(StockQuote quote)
        {
            if (quote == null || string.IsNullOrEmpty(quote.Symbol)) return;
            try
            {
                string url = quote.Symbol.StartsWith("hk")
                    ? "https://quote.eastmoney.com/hk/" + quote.Code + ".html"
                    : "https://quote.eastmoney.com/" + quote.Symbol + ".html";
                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            }
            catch { }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        private static void SetPlaceholder(TextBox tb, string text)
        {
            tb.HandleCreated += (s, e) => SendMessage(tb.Handle, 0x1501, (IntPtr)1, text);
            if (tb.IsHandleCreated) SendMessage(tb.Handle, 0x1501, (IntPtr)1, text);
        }
    }

    internal class StockListCanvas : Control
    {
        private readonly AppConfig _cfg;
        private readonly float _scale;
        private int S(int px) { return (int)Math.Round(px * _scale); }
        private List<StockQuote> _items = new List<StockQuote>();
        private string _ballSymbol = "";
        private int _scrollOffset;
        private int _hoverIndex = -1;
        private int RowHeight { get { return S(29); } }

        public event Action<StockQuote> ItemClicked;
        public event Action<StockQuote, Point> ItemRightClicked;
        public event Action<StockQuote> ItemDoubleClicked;

        private readonly Font _fontNum = new Font("Consolas", 9.5f);
        private readonly Font _fontName = new Font("Microsoft YaHei UI", 9.5f);
        private readonly Font _fontCode = new Font("Consolas", 8f);

        public StockListCanvas(AppConfig cfg, float scale)
        {
            _cfg = cfg;
            _scale = scale;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            BackColor = Color.FromArgb(30, 30, 30);
            Cursor = Cursors.Hand;
        }

        public void SetItems(List<StockQuote> items, string ballSymbol)
        {
            _items = items ?? new List<StockQuote>();
            _ballSymbol = ballSymbol ?? "";
            ClampScroll();
            Invalidate();
        }

        private int MaxScroll
        {
            get { return Math.Max(0, _items.Count * RowHeight - Height + 8); }
        }

        private void ClampScroll()
        {
            if (_scrollOffset < 0) _scrollOffset = 0;
            if (_scrollOffset > MaxScroll) _scrollOffset = MaxScroll;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            _scrollOffset -= Math.Sign(e.Delta) * RowHeight * 3;
            ClampScroll();
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int idx = (e.Y + _scrollOffset) / RowHeight;
            int next = (idx >= 0 && idx < _items.Count) ? idx : -1;
            if (next != _hoverIndex)
            {
                _hoverIndex = next;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverIndex != -1) { _hoverIndex = -1; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            int idx = (e.Y + _scrollOffset) / RowHeight;
            if (idx < 0 || idx >= _items.Count) return;
            if (e.Button == MouseButtons.Right && ItemRightClicked != null)
            {
                ItemRightClicked(_items[idx], PointToScreen(e.Location));
            }
            else if (e.Button == MouseButtons.Left && ItemClicked != null)
            {
                ItemClicked(_items[idx]);
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            int idx = (e.Y + _scrollOffset) / RowHeight;
            if (idx >= 0 && idx < _items.Count && ItemDoubleClicked != null)
                ItemDoubleClicked(_items[idx]);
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

            if (_items.Count == 0)
            {
                using (var br = new SolidBrush(Color.FromArgb(130, 138, 148)))
                {
                    var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    g.DrawString("暂无匹配自选股", _fontName, br, ClientRectangle, sf);
                }
                return;
            }

            int first = Math.Max(0, _scrollOffset / RowHeight);
            int last = Math.Min(_items.Count - 1, (_scrollOffset + Height) / RowHeight + 1);

            for (int i = first; i <= last; i++)
            {
                var item = _items[i];
                int y = i * RowHeight - _scrollOffset;
                var rowRect = new Rectangle(0, y, Width - 8, RowHeight);

                if (i == _hoverIndex)
                {
                    using (var br = new SolidBrush(Color.FromArgb(44, 47, 51)))
                        g.FillRectangle(br, 4, y + 1, Width - 12, RowHeight - 2);
                }

                // Subtle left guide line like VS Code tree view
                using (var guidePen = new Pen(Color.FromArgb(52, 54, 58)))
                    g.DrawLine(guidePen, S(12), y, S(12), y + RowHeight);

                // Arrow color (Chinese A-share: red up, green down; stealth mode: muted gray)
                bool isUp = item.Loaded && item.Percent > 0.0001;
                bool isDown = item.Loaded && item.Percent < -0.0001;
                Color trendColor = _cfg.StealthMode
                    ? Color.FromArgb(150, 156, 164)
                    : (isUp ? Color.FromArgb(244, 71, 71) : (isDown ? Color.FromArgb(34, 197, 94) : Color.FromArgb(150, 156, 164)));

                DrawChevron(g, S(24), y + RowHeight / 2, isUp, isDown, Math.Abs(item.Percent) >= 2.0, trendColor);

                // Percentage column (right aligned)
                string pctStr = !item.Loaded ? "--" : ((item.Percent > 0 ? "+" : "") + item.Percent.ToString("F2") + "%");
                var pctRect = new Rectangle(S(36), y, S(74), RowHeight);
                var rightFmt = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
                var leftFmt = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };

                Color numColor = _cfg.StealthMode
                    ? Color.FromArgb(195, 200, 206)
                    : (isUp ? Color.FromArgb(250, 118, 118) : (isDown ? Color.FromArgb(212, 218, 224) : Color.FromArgb(180, 186, 194)));

                using (var br = new SolidBrush(numColor))
                    g.DrawString(pctStr, _fontNum, br, pctRect, rightFmt);

                // Price column
                string priceStr = !item.Loaded ? "--" : item.Price.ToString("F2");
                var priceRect = new Rectangle(S(114), y, S(64), RowHeight);
                using (var br = new SolidBrush(Color.FromArgb(204, 210, 216)))
                    g.DrawString(priceStr, _fontNum, br, priceRect, rightFmt);

                // Name column 「格尔软件」
                string nameText = "「" + (string.IsNullOrEmpty(item.Name) ? item.Symbol : item.Name) + "」";
                var nameRect = new Rectangle(S(186), y, Math.Max(S(70), Width - S(254)), RowHeight);
                bool pinnedToBall = string.Equals(item.Symbol, _ballSymbol, StringComparison.OrdinalIgnoreCase);
                using (var br = new SolidBrush(pinnedToBall ? Color.FromArgb(96, 195, 255) : Color.FromArgb(224, 228, 232)))
                    g.DrawString(nameText, _fontName, br, nameRect, leftFmt);

                // Right subtle code
                var codeRect = new Rectangle(Width - S(66), y, S(54), RowHeight);
                using (var br = new SolidBrush(Color.FromArgb(110, 118, 128)))
                    g.DrawString(item.Code ?? "", _fontCode, br, codeRect, rightFmt);
            }

            // Minimal dark scrollbar thumb
            if (MaxScroll > 0)
            {
                float ratio = (float)Height / (_items.Count * RowHeight);
                int thumbH = Math.Max(26, (int)(Height * ratio));
                int thumbY = (int)((Height - thumbH) * ((float)_scrollOffset / MaxScroll));
                using (var br = new SolidBrush(Color.FromArgb(85, 92, 102)))
                    g.FillRectangle(br, Width - 6, thumbY, 4, thumbH);
            }
        }

        private static void DrawChevron(Graphics g, int cx, int cy, bool up, bool down, bool strong, Color color)
        {
            using (var pen = new Pen(color, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                if (!up && !down)
                {
                    g.DrawLine(pen, cx - 4, cy, cx + 4, cy);
                    return;
                }
                if (up)
                {
                    int dy = strong ? -2 : 1;
                    g.DrawLines(pen, new[] { new Point(cx - 4, cy + 2 + dy), new Point(cx, cy - 2 + dy), new Point(cx + 4, cy + 2 + dy) });
                    if (strong)
                        g.DrawLines(pen, new[] { new Point(cx - 4, cy + 6 + dy), new Point(cx, cy + 2 + dy), new Point(cx + 4, cy + 6 + dy) });
                }
                else
                {
                    int dy = strong ? -2 : 0;
                    g.DrawLines(pen, new[] { new Point(cx - 4, cy - 2 + dy), new Point(cx, cy + 2 + dy), new Point(cx + 4, cy - 2 + dy) });
                    if (strong)
                        g.DrawLines(pen, new[] { new Point(cx - 4, cy + 2 + dy), new Point(cx, cy + 6 + dy), new Point(cx + 4, cy + 2 + dy) });
                }
            }
        }
    }
}
