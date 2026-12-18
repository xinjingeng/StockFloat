using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace StockFloat
{
    public class FloatBallForm : Form
    {
        private const int WS_EX_LAYERED = 0x00080000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int ULW_ALPHA = 0x02;
        private const byte AC_SRC_OVER = 0x00;
        private const byte AC_SRC_ALPHA = 0x01;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int x, y; public POINT(int x, int y) { this.x = x; this.y = y; } }
        [StructLayout(LayoutKind.Sequential)]
        private struct SIZE { public int cx, cy; public SIZE(int cx, int cy) { this.cx = cx; this.cy = cy; } }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize,
            IntPtr hdcSrc, ref POINT pprSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr CreateCompatibleDC(IntPtr hDC);
        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);
        [DllImport("gdi32.dll", ExactSpelling = true, SetLastError = true)]
        private static extern bool DeleteObject(IntPtr hObject);

        private readonly string _baseDir = AppDomain.CurrentDomain.BaseDirectory;
        private readonly string _configPath;
        private readonly string _watchlistPath;
        private readonly string _simPortfolioPath;
        private readonly string _strategyBrainPath;

        private int _canvasSize = 78;
        private float _scale = 1f;

        private AppConfig _cfg;
        private SimPortfolioService _sim;
        private StrategyBrain _brain;
        private List<string> _symbols = new List<string>();
        private Dictionary<string, StockQuote> _quoteMap = new Dictionary<string, StockQuote>(StringComparer.OrdinalIgnoreCase);
        private StockPopupForm _popup;
        private NotifyIcon _tray;
        private Timer _quoteTimer;
        private Timer _simTimer;
        private Timer _memTimer;
        private Timer _animTimer;
        private Timer _singleClickTimer;
        private bool _fetching;
        private bool _pendingRefresh;
        private bool _initialSimChecked;

        // Memory booster visual state
        private MemoryStatusInfo _memInfo;
        private float _displayMemPct = 50f;
        private float _wavePhase = 0f;
        private bool _isBoosting;
        private string _boostBannerTop;
        private string _boostBannerSub;
        private DateTime _boostBannerUntil = DateTime.MinValue;

        // Pointer / drag / single-vs-double click state
        private bool _mouseDown;
        private bool _dragged;
        private bool _popupWasOpenOnDown;
        private Point _mouseDownScreen;
        private Point _formStartPos;
        private bool _hovered;
        private DateTime _lastClickUpAt = DateTime.MinValue;

        public FloatBallForm()
        {
            using (var g = CreateGraphics())
                _scale = Math.Max(1f, g.DpiX / 96f);
            _canvasSize = (int)Math.Round(76 * _scale);

            _configPath = Path.Combine(_baseDir, "config.ini");
            _watchlistPath = Path.Combine(_baseDir, "watchlist.txt");
            _simPortfolioPath = Path.Combine(_baseDir, "sim_portfolio.txt");
            _strategyBrainPath = Path.Combine(_baseDir, "strategy_brain.txt");
            _cfg = QuoteService.LoadConfig(_configPath);
            _sim = new SimPortfolioService(_simPortfolioPath);
            _brain = new StrategyBrain(_strategyBrainPath);
            _symbols = QuoteService.LoadWatchlist(_watchlistPath);
            _memInfo = MemoryBooster.GetMemoryStatus();
            _displayMemPct = _memInfo.LoadPercent;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(_canvasSize, _canvasSize);
            Cursor = Cursors.Hand;

            PlaceInitialPosition();
            InitPopup();
            InitTray();
            InitTimers();

            MouseDown += OnBallMouseDown;
            MouseMove += OnBallMouseMove;
            MouseUp += OnBallMouseUp;
            MouseEnter += (s, e) => { _hovered = true; RenderBall(); };
            MouseLeave += (s, e) => { _hovered = false; RenderBall(); };

            Load += (s, e) =>
            {
                RenderBall();
                RefreshQuotesAsync();
            };
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TOPMOST;
                return cp;
            }
        }

        private void PlaceInitialPosition()
        {
            var wa = Screen.PrimaryScreen.WorkingArea;
            if (_cfg.BallX >= 0 && _cfg.BallY >= 0 && IsVisibleOnAnyScreen(_cfg.BallX, _cfg.BallY))
            {
                Location = new Point(_cfg.BallX, _cfg.BallY);
            }
            else
            {
                Location = new Point(wa.Right - _canvasSize - 24, wa.Bottom - _canvasSize - 90);
            }
        }

        private bool IsVisibleOnAnyScreen(int x, int y)
        {
            var rect = new Rectangle(x, y, _canvasSize, _canvasSize);
            return Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(rect));
        }

        private void InitPopup()
        {
            _popup = new StockPopupForm(
                _cfg,
                _sim,
                _brain,
                () => RefreshQuotesAsync(),
                AddSymbol,
                RemoveSymbol,
                PinSymbolToBall,
                MoveSymbolToTop,
                SyncFromEditor,
                () => RunSimStrategyAsync(true),
                () => RunDailyEvolutionAsync(true),
                ManualSimSellAsync,
                () => QuoteService.SaveConfig(_configPath, _cfg));
            _popup.VisibleChanged += (s, e) => RenderBall();
        }

        private void InitTray()
        {
            _tray = new NotifyIcon
            {
                Icon = CreateTrayIcon(),
                Text = "电脑加速球 - 双击释放内存 / 单击查看",
                Visible = true,
                ContextMenuStrip = BuildContextMenu()
            };
            _tray.MouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    if (!Visible) Show();
                    TogglePopup();
                }
            };
        }

        private void InitTimers()
        {
            _quoteTimer = new Timer { Interval = 3000 };
            _quoteTimer.Tick += (s, e) =>
            {
                _quoteTimer.Interval = QuoteService.IsTradingTimeNow() ? 3000 : 30000;
                RefreshQuotesAsync();
            };
            _quoteTimer.Start();

            _simTimer = new Timer { Interval = 60000 };
            _simTimer.Tick += (s, e) =>
            {
                if (_brain.ShouldAutoEvolveToday())
                    RunDailyEvolutionAsync(false);
                else
                    RunSimStrategyAsync(false);
            };
            _simTimer.Start();

            _memTimer = new Timer { Interval = 1500 };
            _memTimer.Tick += (s, e) =>
            {
                if (_isBoosting) return;
                _memInfo = MemoryBooster.GetMemoryStatus();
                _displayMemPct = _memInfo.LoadPercent;
                _wavePhase += 0.45f;
                if (_wavePhase > 62.8f) _wavePhase = 0f;
                if (_boostBannerUntil != DateTime.MinValue && DateTime.UtcNow > _boostBannerUntil)
                {
                    _boostBannerUntil = DateTime.MinValue;
                    _boostBannerTop = null;
                    _boostBannerSub = null;
                }
                RenderBall();
            };
            _memTimer.Start();

            _animTimer = new Timer { Interval = 33 };
            _animTimer.Tick += (s, e) =>
            {
                _wavePhase += _isBoosting ? 0.52f : 0.16f;
                if (_isBoosting)
                {
                    // Drop wave level smoothly during boost animation
                    _displayMemPct = Math.Max(12f, _displayMemPct - 2.6f);
                }
                else
                {
                    float diff = _memInfo.LoadPercent - _displayMemPct;
                    if (Math.Abs(diff) < 0.6f)
                    {
                        _displayMemPct = _memInfo.LoadPercent;
                        if (DateTime.UtcNow > _boostBannerUntil)
                        {
                            _boostBannerTop = null;
                            _boostBannerSub = null;
                            _boostBannerUntil = DateTime.MinValue;
                            _animTimer.Stop();
                        }
                    }
                    else
                    {
                        _displayMemPct += diff * 0.22f;
                    }
                }
                RenderBall();
            };

            _singleClickTimer = new Timer { Interval = 210 };
            _singleClickTimer.Tick += (s, e) =>
            {
                _singleClickTimer.Stop();
                if (_popupWasOpenOnDown)
                {
                    _popup.Hide();
                    RenderBall();
                }
                else
                {
                    TogglePopup();
                }
            };
        }

        private void OnBallMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                _mouseDown = true;
                _dragged = false;
                // Record whether popup was already open (or just auto-closed by this click hitting the ball)
                _popupWasOpenOnDown = _popup.Visible || (DateTime.UtcNow - _popup.LastAutoHideAt).TotalMilliseconds < 450;
                _mouseDownScreen = Cursor.Position;
                _formStartPos = Location;
            }
            else if (e.Button == MouseButtons.Right)
            {
                var menu = BuildContextMenu();
                menu.Show(Cursor.Position);
            }
        }

        private void OnBallMouseMove(object sender, MouseEventArgs e)
        {
            if (!_mouseDown) return;
            var cur = Cursor.Position;
            int dx = cur.X - _mouseDownScreen.X;
            int dy = cur.Y - _mouseDownScreen.Y;
            if (!_dragged && (Math.Abs(dx) > 4 || Math.Abs(dy) > 4))
                _dragged = true;
            if (_dragged)
            {
                _singleClickTimer.Stop();
                Location = new Point(_formStartPos.X + dx, _formStartPos.Y + dy);
                if (_popup.Visible)
                    PositionPopupNearBall();
            }
        }

        private void OnBallMouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            bool wasDragged = _dragged;
            _mouseDown = false;
            _dragged = false;

            if (wasDragged)
            {
                _cfg.BallX = Location.X;
                _cfg.BallY = Location.Y;
                QuoteService.SaveConfig(_configPath, _cfg);
                return;
            }

            var now = DateTime.UtcNow;
            bool isDoubleClick = (now - _lastClickUpAt).TotalMilliseconds <= 280;
            _lastClickUpAt = now;

            if (isDoubleClick)
            {
                _singleClickTimer.Stop();
                if (_popup.Visible) _popup.Hide();
                RunMemoryBoostAsync();
            }
            else
            {
                // Delay single-click slightly so double-click won't flash the popup open
                _singleClickTimer.Stop();
                _singleClickTimer.Start();
            }
        }

        private async void RunMemoryBoostAsync()
        {
            if (_isBoosting) return;
            _isBoosting = true;
            _boostBannerTop = "加速中";
            _boostBannerSub = "释放内存";
            _boostBannerUntil = DateTime.UtcNow.AddSeconds(10);
            _animTimer.Start();
            RenderBall();

            try
            {
                var res = await MemoryBooster.BoostAsync();
                if (IsDisposed) return;

                _memInfo = MemoryBooster.GetMemoryStatus();
                _isBoosting = false;
                if (res.FreedMb >= 10)
                {
                    _boostBannerTop = "-" + res.FreedMb + "M";
                    _boostBannerSub = "已释放";
                }
                else
                {
                    int delta = Math.Max(0, res.BeforePercent - res.AfterPercent);
                    _boostBannerTop = delta > 0 ? ("-" + delta + "%") : "已优化";
                    _boostBannerSub = res.AfterPercent + "% 内存";
                }
                _boostBannerUntil = DateTime.UtcNow.AddMilliseconds(2200);
                RenderBall();
            }
            catch
            {
                _isBoosting = false;
                _boostBannerTop = null;
                _boostBannerSub = null;
                _boostBannerUntil = DateTime.MinValue;
                RenderBall();
            }
        }

        private void TogglePopup()
        {
            if (_popup.Visible)
            {
                _popup.Hide();
            }
            else
            {
                PositionPopupNearBall();
                _popup.Show();
                _popup.Activate();
                RefreshQuotesAsync();
            }
            RenderBall();
        }

        private void PositionPopupNearBall()
        {
            var wa = Screen.FromControl(this).WorkingArea;
            int gap = (int)Math.Round(6 * _scale);
            int x = Left - _popup.Width - gap;
            if (x < wa.Left + 8)
                x = Right + gap;
            if (x + _popup.Width > wa.Right - 8)
                x = wa.Right - _popup.Width - 8;

            int y = Top + (Height - _popup.Height) / 2;
            if (y < wa.Top + 8) y = wa.Top + 8;
            if (y + _popup.Height > wa.Bottom - 8) y = wa.Bottom - _popup.Height - 8;

            _popup.Location = new Point(x, y);
        }

        private async void RefreshQuotesAsync()
        {
            if (_fetching)
            {
                _pendingRefresh = true;
                return;
            }
            _fetching = true;
            try
            {
                do
                {
                    _pendingRefresh = false;
                    var querySet = new List<string>(_symbols);
                    if (!querySet.Contains("sh000001")) querySet.Add("sh000001");
                    if (!querySet.Contains("sz399006")) querySet.Add("sz399006");
                    if (!querySet.Contains("sh000300")) querySet.Add("sh000300");
                    if (!string.IsNullOrEmpty(_cfg.BallSymbol) && !querySet.Contains(_cfg.BallSymbol))
                        querySet.Add(_cfg.BallSymbol);
                    foreach (var hs in _sim.GetHeldSymbols())
                        if (!querySet.Contains(hs)) querySet.Add(hs);

                    string detail = _popup.VisibleDetailSymbol;
                    bool detailOnly = !string.IsNullOrEmpty(detail) && !querySet.Contains(detail);
                    if (detailOnly) querySet.Add(detail);
                    var fetched = await QuoteService.FetchQuotesAsync(querySet);
                    if (IsDisposed) return;

                    foreach (var kv in fetched)
                        if (!detailOnly || !string.Equals(kv.Key, detail, StringComparison.OrdinalIgnoreCase))
                            _quoteMap[kv.Key] = kv.Value;

                    // Only live responses can refresh the detail, including symbols outside the watchlist.
                    _popup.RefreshDetail(fetched);
                    PushDataToUi();
                    if (!_initialSimChecked)
                    {
                        _initialSimChecked = true;
                        RunSimStrategyAsync(false);
                    }
                } while (_pendingRefresh && !IsDisposed);
            }
            catch { }
            finally
            {
                _fetching = false;
            }
        }

        private void PushDataToUi()
        {
            var list = new List<StockQuote>();
            for (int i = 0; i < _symbols.Count; i++)
            {
                string sym = _symbols[i];
                StockQuote q;
                if (!_quoteMap.TryGetValue(sym, out q))
                {
                    q = new StockQuote
                    {
                        Symbol = sym,
                        Code = sym.Length > 2 ? sym.Substring(2) : sym,
                        Name = sym,
                        Loaded = false
                    };
                }
                q.OrderIndex = i;
                list.Add(q);
            }
            StockQuote idx = null;
            _quoteMap.TryGetValue("sh000001", out idx);

            _popup.UpdateData(list, idx, DateTime.Now);
            _popup.UpdateSimQuotes(_quoteMap);
        }

        private async void RunSimStrategyAsync(bool manual)
        {
            if (_popup != null) _popup.SetSimStrategyBusy(true);
            try
            {
                var wl = _symbols.Select(s => _quoteMap.ContainsKey(s) ? _quoteMap[s] : null).Where(q => q != null).ToList();
                await _sim.RunAutoStrategyAsync(_quoteMap, wl, _brain.SnapshotParams(), manual);
                if (IsDisposed) return;
                PushDataToUi();
            }
            finally
            {
                if (!IsDisposed && _popup != null) _popup.SetSimStrategyBusy(false);
            }
        }

        private async void RunDailyEvolutionAsync(bool manual)
        {
            if (_popup != null) _popup.SetSimStrategyBusy(true);
            try
            {
                StockQuote idx = null;
                _quoteMap.TryGetValue("sh000001", out idx);
                string msg = await _brain.EvolveDailyAsync(_sim.State, _quoteMap, idx);
                if (IsDisposed) return;
                _sim.SetLastActionSummary(DateTime.Now.ToString("HH:mm") + " " + msg);
                PushDataToUi();
                // Auto-restart cleanly after algorithm evolution so all modules reload fresh parameters
                RestartApp();
            }
            finally
            {
                if (!IsDisposed && _popup != null) _popup.SetSimStrategyBusy(false);
            }
        }

        private async void ManualSimSellAsync(string symbol)
        {
            StockQuote q = null;
            var fetched = await QuoteService.FetchQuotesAsync(new[] { symbol });
            if (IsDisposed) return;
            fetched.TryGetValue(symbol, out q);
            if (q != null) _quoteMap[symbol] = q;
            else _quoteMap.TryGetValue(symbol, out q);

            string msg;
            bool ok = _sim.TrySell(symbol, q, "手动平仓", out msg);
            PushDataToUi();
            if (!ok && _popup != null)
                _popup.NotifyUserMessage(msg);
        }

        private bool AddSymbol(string sym)
        {
            if (string.IsNullOrWhiteSpace(sym)) return false;
            sym = sym.Trim().ToLowerInvariant();
            if (_symbols.Any(s => string.Equals(s, sym, StringComparison.OrdinalIgnoreCase)))
                return false;

            _symbols.Insert(0, sym);
            QuoteService.SaveWatchlist(_watchlistPath, _symbols);
            PushDataToUi();
            FetchSingleQuoteAsync(sym);
            return true;
        }

        private async void FetchSingleQuoteAsync(string sym)
        {
            try
            {
                var fetched = await QuoteService.FetchQuotesAsync(new[] { sym });
                if (IsDisposed) return;
                foreach (var kv in fetched)
                    _quoteMap[kv.Key] = kv.Value;
                PushDataToUi();
            }
            catch { }
        }

        private void RemoveSymbol(string sym)
        {
            if (_symbols.Remove(sym))
            {
                QuoteService.SaveWatchlist(_watchlistPath, _symbols);
                PushDataToUi();
            }
        }

        private void PinSymbolToBall(string sym)
        {
            _cfg.BallSymbol = sym;
            QuoteService.SaveConfig(_configPath, _cfg);
            PushDataToUi();
        }

        private void MoveSymbolToTop(string sym)
        {
            if (_symbols.Remove(sym))
            {
                _symbols.Insert(0, sym);
                QuoteService.SaveWatchlist(_watchlistPath, _symbols);
                PushDataToUi();
            }
        }

        private void SyncFromEditor(string editorName)
        {
            var imported = QuoteService.ImportFromEditorSettings(editorName, true);
            if (imported.Count > 0)
            {
                _symbols = imported;
                _cfg.SourceEditor = editorName;
                QuoteService.SaveWatchlist(_watchlistPath, _symbols);
                QuoteService.SaveConfig(_configPath, _cfg);
                PushDataToUi();
                RefreshQuotesAsync();
            }
        }

        private ContextMenuStrip BuildContextMenu()
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("立即加速（释放内存）", null, (s, e) => RunMemoryBoostAsync());
            menu.Items.Add(_popup.Visible ? "收起自选列表" : "展开自选列表", null, (s, e) => TogglePopup());
            menu.Items.Add("立即刷新行情", null, (s, e) => RefreshQuotesAsync());
            menu.Items.Add(new ToolStripSeparator());

            var stealthItem = new ToolStripMenuItem("列表摸鱼模式（纯灰低调）") { Checked = _cfg.StealthMode };
            stealthItem.Click += (s, e) =>
            {
                _cfg.StealthMode = !_cfg.StealthMode;
                QuoteService.SaveConfig(_configPath, _cfg);
                _popup.RefreshTheme();
            };
            menu.Items.Add(stealthItem);

            var opMenu = new ToolStripMenuItem("透明度");
            foreach (double level in new[] { 1.0, 0.90, 0.78, 0.62 })
            {
                double captured = level;
                var item = new ToolStripMenuItem(((int)(level * 100)) + "%")
                {
                    Checked = Math.Abs(_cfg.Opacity - level) < 0.05
                };
                item.Click += (s, e) =>
                {
                    _cfg.Opacity = captured;
                    QuoteService.SaveConfig(_configPath, _cfg);
                    _popup.RefreshTheme();
                    RenderBall();
                };
                opMenu.DropDownItems.Add(item);
            }
            menu.Items.Add(opMenu);

            var syncMenu = new ToolStripMenuItem("同步编辑器自选");
            syncMenu.DropDownItems.Add("从 Qoder 同步（A股）", null, (s, e) => SyncFromEditor("Qoder"));
            syncMenu.DropDownItems.Add("从 VS Code 同步（A股）", null, (s, e) => SyncFromEditor("Code"));
            syncMenu.DropDownItems.Add("从 Antigravity 同步（A股）", null, (s, e) => SyncFromEditor("Antigravity"));
            menu.Items.Add(syncMenu);

            var autoStartItem = new ToolStripMenuItem("开机自动启动") { Checked = IsAutoStartEnabled() };
            autoStartItem.Click += (s, e) => SetAutoStart(!IsAutoStartEnabled());
            menu.Items.Add(autoStartItem);

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("重新启动", null, (s, e) => RestartApp());
            menu.Items.Add("退出", null, (s, e) => ExitApp());
            return menu;
        }

        private bool IsAutoStartEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false))
                    return key != null && key.GetValue("StockFloat") != null;
            }
            catch { return false; }
        }

        private void SetAutoStart(bool enable)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (key == null) return;
                    if (enable) key.SetValue("StockFloat", "\"" + Application.ExecutablePath + "\"");
                    else key.DeleteValue("StockFloat", false);
                }
            }
            catch { }
        }

        private void RestartApp()
        {
            try
            {
                QuoteService.SaveConfig(_configPath, _cfg);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = Application.ExecutablePath,
                    WorkingDirectory = _baseDir,
                    UseShellExecute = true
                });
            }
            catch { }
            ExitApp();
        }

        private void ExitApp()
        {
            QuoteService.SaveConfig(_configPath, _cfg);
            _quoteTimer.Stop();
            if (_simTimer != null) _simTimer.Stop();
            _memTimer.Stop();
            _animTimer.Stop();
            _singleClickTimer.Stop();
            _tray.Visible = false;
            _tray.Dispose();
            _popup.Close();
            Close();
            Application.Exit();
        }

        private void RenderBall()
        {
            if (!IsHandleCreated || IsDisposed) return;

            int pct = Math.Max(0, Math.Min(100, (int)Math.Round(_displayMemPct)));
            bool showBanner = !string.IsNullOrEmpty(_boostBannerTop) && (_isBoosting || DateTime.UtcNow <= _boostBannerUntil);

            // PC Manager classic color tiers: emerald green (<65%), cyan-blue (65-79%), amber (80-89%), coral red (>=90%)
            Color waveTop;
            Color waveBottom;
            Color ringColor;
            if (showBanner)
            {
                waveTop = Color.FromArgb(205, 38, 214, 148);
                waveBottom = Color.FromArgb(235, 16, 152, 118);
                ringColor = Color.FromArgb(52, 224, 160);
            }
            else if (pct >= 88)
            {
                waveTop = Color.FromArgb(205, 245, 92, 86);
                waveBottom = Color.FromArgb(235, 196, 46, 56);
                ringColor = Color.FromArgb(250, 104, 96);
            }
            else if (pct >= 75)
            {
                waveTop = Color.FromArgb(200, 248, 174, 52);
                waveBottom = Color.FromArgb(230, 212, 124, 24);
                ringColor = Color.FromArgb(250, 184, 62);
            }
            else
            {
                waveTop = Color.FromArgb(198, 34, 198, 134);
                waveBottom = Color.FromArgb(232, 14, 142, 118);
                ringColor = Color.FromArgb(46, 212, 148);
            }

            string topText = showBanner ? _boostBannerTop : (pct + "%");
            string subText = showBanner ? _boostBannerSub : "内存";

            using (var bmp = new Bitmap(_canvasSize, _canvasSize, PixelFormat.Format32bppPArgb))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                int pad = (int)Math.Round(7 * _scale);
                int dia = _canvasSize - pad * 2;
                var circleRect = new Rectangle(pad, pad, dia, dia);

                // Soft outer drop shadow
                for (int s = 5; s >= 1; s--)
                {
                    int alpha = 15 - s * 2;
                    using (var br = new SolidBrush(Color.FromArgb(alpha, 0, 0, 0)))
                        g.FillEllipse(br, pad - s + 1, pad - s + 2, dia + s * 2 - 2, dia + s * 2 - 2);
                }

                // Clip interior for glass sphere + animated water wave fill
                using (var clipPath = new GraphicsPath())
                {
                    clipPath.AddEllipse(circleRect);

                    // Deep translucent dark base
                    using (var baseBrush = new LinearGradientBrush(
                        circleRect,
                        Color.FromArgb(235, 28, 38, 48),
                        Color.FromArgb(245, 16, 22, 30),
                        LinearGradientMode.Vertical))
                    {
                        g.FillPath(baseBrush, clipPath);
                    }

                    var oldClip = g.Clip;
                    g.SetClip(clipPath);

                    // Liquid wave level
                    float levelRatio = Math.Max(0.08f, Math.Min(0.95f, _displayMemPct / 100f));
                    float waterY = pad + dia * (1f - levelRatio);
                    float amp = (_isBoosting ? 4.2f : 2.6f) * _scale;

                    // Back subtle wave
                    DrawWaveFill(g, pad, dia, waterY - 1.5f * _scale, amp * 0.85f, _wavePhase + 1.8f,
                        Color.FromArgb(115, waveTop), Color.FromArgb(160, waveBottom));
                    // Front main wave
                    DrawWaveFill(g, pad, dia, waterY, amp, _wavePhase, waveTop, waveBottom);

                    // Top subtle glass highlight (classic PC Manager orb sheen)
                    var glossRect = new Rectangle(pad + dia / 6, pad + 2, dia * 2 / 3, dia / 3);
                    using (var glossBrush = new LinearGradientBrush(
                        glossRect,
                        Color.FromArgb(62, 255, 255, 255),
                        Color.FromArgb(0, 255, 255, 255),
                        LinearGradientMode.Vertical))
                    {
                        g.FillEllipse(glossBrush, glossRect);
                    }

                    g.Clip = oldClip;
                }

                // Subtle dark track ring
                float ringWidth = 2.4f * _scale;
                using (var trackPen = new Pen(Color.FromArgb(110, 255, 255, 255), 1.0f * _scale))
                    g.DrawEllipse(trackPen, pad + 0.5f, pad + 0.5f, dia - 1f, dia - 1f);

                // Outer memory progress arc
                float sweep = _isBoosting ? 360f : (360f * Math.Max(4, pct) / 100f);
                using (var arcPen = new Pen(Color.FromArgb(_hovered ? 255 : 235, ringColor), ringWidth) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawArc(arcPen, pad + 0.5f, pad + 0.5f, dia - 1f, dia - 1f, -90f, sweep);

                // Crisp centered text with subtle drop shadow for legibility over wave
                var centerFmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                float topFontPt = topText.Length >= 5 ? 8.8f : 11.2f;
                var topRect = new RectangleF(pad, pad + dia * 0.22f, dia, dia * 0.36f);
                var subRect = new RectangleF(pad, pad + dia * 0.57f, dia, dia * 0.26f);

                using (var fTop = new Font("Microsoft YaHei UI", topFontPt, FontStyle.Bold))
                using (var fSub = new Font("Microsoft YaHei UI", 7.6f))
                using (var brShadow = new SolidBrush(Color.FromArgb(145, 0, 0, 0)))
                using (var brWhite = new SolidBrush(Color.White))
                using (var brSub = new SolidBrush(Color.FromArgb(235, 232, 244, 240)))
                {
                    g.DrawString(topText, fTop, brShadow, new RectangleF(topRect.X, topRect.Y + 1, topRect.Width, topRect.Height), centerFmt);
                    g.DrawString(topText, fTop, brWhite, topRect, centerFmt);
                    g.DrawString(subText, fSub, brShadow, new RectangleF(subRect.X, subRect.Y + 1, subRect.Width, subRect.Height), centerFmt);
                    g.DrawString(subText, fSub, brSub, subRect, centerFmt);
                }

                byte masterAlpha = (byte)Math.Max(95, Math.Min(255, (int)(_cfg.Opacity * 255)));
                ApplyLayeredBitmap(bmp, masterAlpha);
            }
        }

        private static void DrawWaveFill(Graphics g, int pad, int dia, float baseY, float amp, float phase, Color topColor, Color bottomColor)
        {
            using (var path = new GraphicsPath())
            {
                int steps = 28;
                var pts = new PointF[steps + 1];
                for (int i = 0; i <= steps; i++)
                {
                    float t = (float)i / steps;
                    float x = pad + t * dia;
                    float y = baseY + (float)Math.Sin(t * Math.PI * 2.0 + phase) * amp;
                    pts[i] = new PointF(x, y);
                }
                path.AddLines(pts);
                path.AddLine(pad + dia, pad + dia + 2, pad, pad + dia + 2);
                path.CloseFigure();

                var gradRect = new RectangleF(pad, Math.Max(pad, baseY - amp), dia, Math.Max(4, pad + dia - baseY + amp + 2));
                using (var br = new LinearGradientBrush(gradRect, topColor, bottomColor, LinearGradientMode.Vertical))
                    g.FillPath(br, path);
            }
        }

        private void ApplyLayeredBitmap(Bitmap bitmap, byte opacity)
        {
            IntPtr screenDc = GetDC(IntPtr.Zero);
            IntPtr memDc = CreateCompatibleDC(screenDc);
            IntPtr hBitmap = IntPtr.Zero;
            IntPtr oldBitmap = IntPtr.Zero;
            try
            {
                hBitmap = bitmap.GetHbitmap(Color.FromArgb(0));
                oldBitmap = SelectObject(memDc, hBitmap);
                var size = new SIZE(bitmap.Width, bitmap.Height);
                var src = new POINT(0, 0);
                var dst = new POINT(Left, Top);
                var blend = new BLENDFUNCTION
                {
                    BlendOp = AC_SRC_OVER,
                    BlendFlags = 0,
                    SourceConstantAlpha = opacity,
                    AlphaFormat = AC_SRC_ALPHA
                };
                UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, ULW_ALPHA);
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, screenDc);
                if (hBitmap != IntPtr.Zero)
                {
                    SelectObject(memDc, oldBitmap);
                    DeleteObject(hBitmap);
                }
                DeleteDC(memDc);
            }
        }

        private static Icon CreateTrayIcon()
        {
            using (var bmp = new Bitmap(32, 32, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var br = new SolidBrush(Color.FromArgb(20, 32, 40)))
                    g.FillEllipse(br, 1, 1, 30, 30);
                using (var brWave = new SolidBrush(Color.FromArgb(30, 196, 134)))
                    g.FillPie(brWave, 3, 3, 26, 26, 0, 180);
                using (var pen = new Pen(Color.FromArgb(46, 212, 148), 2.5f))
                    g.DrawEllipse(pen, 2, 2, 28, 28);
                return Icon.FromHandle(bmp.GetHicon());
            }
        }
    }
}
