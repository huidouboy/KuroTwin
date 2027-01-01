using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

// ---------------------------------------------------------------------------
// 后台切服守护：跟随库洛启动器当前选中的入口（platform_ui_state.bin 中的
// activeGameScope），在游戏启动前把共享游戏目录里的登录组件切换成对应渠道。
// 只在需要下载/更新登录组件时才显示一个小进度窗口。
// ---------------------------------------------------------------------------
static class Guard {
    internal static void Log(string configPath, string message) {
        try {
            string dir = Path.GetDirectoryName(configPath);
            string file = Path.Combine(dir, "guard.log");
            if (File.Exists(file) && new FileInfo(file).Length > 768 * 1024) {
                string old = file + ".old";
                if (File.Exists(old)) File.Delete(old);
                File.Move(file, old);
            }
            File.AppendAllText(file, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + message + "\r\n", new UTF8Encoding(false));
        } catch { }
    }

    internal static int Run(string[] args) {
        string exeDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        string configPath = Path.Combine(exeDir, "channels", "config.json");
        for (int i = 0; i < args.Length - 1; i++) if (args[i] == "--config") configPath = args[i + 1];
        bool created;
        string mutexName = @"Local\KuroTwinGuard";
        try {
            using (var md5 = MD5.Create()) {
                byte[] h = md5.ComputeHash(Encoding.UTF8.GetBytes(Path.GetFullPath(configPath).ToLowerInvariant()));
                mutexName = @"Local\KuroTwinGuard_" + BitConverter.ToString(h, 0, 6).Replace("-", "");
            }
        } catch { }
        using (var mutex = new Mutex(true, mutexName, out created)) {
            if (!created) return 0;
            ChannelConfig cfg = null;
            try { if (File.Exists(configPath)) cfg = ChanFiles.ReadJson<ChannelConfig>(configPath); } catch { cfg = null; }
            if (cfg == null || cfg.games == null) return 0;
            try {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
            } catch { }
            var context = new GuardContext(cfg, configPath);
            Application.Run(context);
        }
        return 0;
    }
}

sealed class GuardProgressForm : Form {
    readonly Label label;
    readonly ProgressBar bar;
    public GuardProgressForm() {
        Text = "库洛双栖 · 正在准备登录组件";
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false; MinimizeBox = false;
        ShowInTaskbar = false;
        TopMost = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(500, 140);
        BackColor = Color.FromArgb(11, 19, 28);
        ForeColor = Color.FromArgb(235, 244, 250);
        Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Regular);
        label = new Label { AutoSize = false, Left = 22, Top = 18, Width = 456, Height = 42, Text = "正在准备登录组件…", ForeColor = Color.FromArgb(238, 246, 251), Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold) };
        bar = new ProgressBar { Left = 22, Top = 66, Width = 456, Height = 16, Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 26 };
        var hint = new Label { AutoSize = false, Left = 22, Top = 98, Width = 456, Height = 24, Text = "完成后即可在库洛启动器中正常进入游戏，无需手动操作。", ForeColor = Color.FromArgb(136, 164, 184), Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Regular) };
        Controls.Add(label); Controls.Add(bar); Controls.Add(hint);
        try {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("launcher.ico"))
                if (s != null) Icon = new Icon(s);
        } catch { }
    }
    public void UpdateState(string text, long done, long total) {
        label.Text = text ?? "";
        if (total > 0) {
            if (bar.Style != ProgressBarStyle.Continuous) bar.Style = ProgressBarStyle.Continuous;
            int pct = (int)Math.Max(0, Math.Min(100, done * 100 / total));
            bar.Value = pct;
        } else {
            if (bar.Style != ProgressBarStyle.Marquee) bar.Style = ProgressBarStyle.Marquee;
        }
    }
}

sealed class GuardContext : ApplicationContext {
    readonly ChannelConfig cfg;
    readonly string configPath;
    readonly Form hidden;
    readonly NotifyIcon notify;
    readonly System.Windows.Forms.Timer timer;
    readonly SynchronizationContext ui;
    GuardProgressForm progressForm;

    Task worker;
    CancellationTokenSource cts;
    string workGame, workTarget;
    DateTime workStartUtc;
    bool warnedRunning;
    bool progressDismissed;
    readonly Dictionary<string, DateTime> retryAfter = new Dictionary<string, DateTime>();
    readonly Dictionary<string, int> failures = new Dictionary<string, int>();
    string stateStamp;
    Dictionary<string, string> desiredCache;
    sealed class InstalledCache { public string version; public DateTime nextCheck; }
    sealed class SettledCache { public string target, installed; public bool settled; public DateTime nextCheck; }
    readonly Dictionary<string, InstalledCache> installedCache = new Dictionary<string, InstalledCache>();
    readonly Dictionary<string, SettledCache> settledCache = new Dictionary<string, SettledCache>();
    readonly object progressLock = new object();
    DateTime lastProgressPost = DateTime.MinValue;
    string lastStatus;

    internal GuardContext(ChannelConfig config, string path) {
        cfg = config; configPath = path; cfg.statePath = cfg.statePath ?? Path.Combine(cfg.launcherRoot ?? "", "kr_game_cache", "platform_ui_state.bin");
        hidden = new Form { ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000), Size = new Size(1, 1), Opacity = 0 };
        hidden.Show();
        MainForm = hidden;
        ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        var menu = new ContextMenuStrip();
        menu.Items.Add("打开库洛游戏", null, (s, e) => OpenLauncher());
        menu.Items.Add("立即同步当前入口", null, (s, e) => { retryAfter.Clear(); failures.Clear(); stateStamp = null; desiredCache = null; ClearCheckCaches(); OnTick(null, EventArgs.Empty); });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出切服守护（还原原版前请用助手还原）", null, (s, e) => ExitGuard());
        Icon icon = null;
        try {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("launcher.ico")) if (s != null) icon = new Icon(s);
        } catch { }
        if (icon == null) { try { icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { } }
        notify = new NotifyIcon { Icon = icon ?? SystemIcons.Application, Text = "库洛双栖 · 切服守护（按需添加 B 服）", ContextMenuStrip = menu, Visible = true };
        notify.DoubleClick += (s, e) => OpenLauncher();
        timer = new System.Windows.Forms.Timer { Interval = 1000 };
        timer.Tick += OnTick;
        timer.Start();
        Guard.Log(configPath, "守护已启动，监听 " + cfg.statePath);
    }

    void OpenLauncher() {
        try {
            string exe = Path.Combine(cfg.launcherRoot, "launcher.exe");
            if (File.Exists(exe)) Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = cfg.launcherRoot, UseShellExecute = true });
        } catch (Exception e) { Balloon("无法打开启动器：" + e.Message, ToolTipIcon.Warning); }
    }

    void Balloon(string text, ToolTipIcon icon) {
        try { notify.ShowBalloonTip(3500, "库洛双栖", text, icon); } catch { }
    }

    void ExitGuard() {
        try { if (cts != null) cts.Cancel(); } catch { }
        try { timer.Stop(); timer.Dispose(); } catch { }
        try { notify.Visible = false; notify.Dispose(); } catch { }
        try { if (progressForm != null) { progressForm.Close(); progressForm.Dispose(); } } catch { }
        try { hidden.Close(); } catch { }
        ExitThread();
    }

    Dictionary<string, string> ReadDesired() {
        try {
            var info = new FileInfo(cfg.statePath);
            if (!info.Exists) return null;
            string stamp = info.LastWriteTimeUtc.Ticks + ":" + info.Length;
            if (desiredCache != null && stamp == stateStamp) return desiredCache;
            var st = ChanFiles.ReadObf(cfg.statePath);
            var scope = ChanFiles.Map(st != null && st.ContainsKey("activeGameScope") ? st["activeGameScope"] : null);
            if (scope == null) return null;
            string identity = ChanFiles.S(scope, "gameIdentity"), gameId = ChanFiles.S(scope, "gameId");
            var desired = new Dictionary<string, string>();
            foreach (var kv in cfg.games) {
                var g = kv.Value; if (g == null) continue;
                foreach (var ch in ChanFiles.Channels) {
                    List<string> ids, gids;
                    if (g.identities != null && g.identities.TryGetValue(ch, out ids) && identity != null && ids.Any(x => String.Equals(x, identity, StringComparison.OrdinalIgnoreCase))) desired[kv.Key] = ch;
                    else if (g.gameIds != null && g.gameIds.TryGetValue(ch, out gids) && gameId != null && gids.Any(x => String.Equals(x, gameId, StringComparison.OrdinalIgnoreCase))) desired[kv.Key] = ch;
                }
            }
            desiredCache = desired; stateStamp = stamp;
            return desired;
        } catch { return null; }
    }

    bool IsSettled(GameState g, string target, string installedVer) {
        if (g.applied != target) return false;
        string partial = "partial:" + installedVer;
        if (g.classifiedVersion == partial) {
            return DateTime.UtcNow.Ticks < g.nextRefreshTicks;
        }
        if (g.classifiedVersion != installedVer) return false;
        if (g.paths == null || g.paths.Count == 0) return false;
        string rv = null; if (g.remoteVersion != null) g.remoteVersion.TryGetValue(target, out rv);
        if (rv != null && rv != installedVer) return true; // 游戏本体待更新
        ChannelVariant v;
        if (g.channels == null || !g.channels.TryGetValue(target, out v) || v == null || v.files == null) return false;
        if (v.version != installedVer) return false;
        return ChannelRuntime.StoreSizesMatch(g, target, v.files, false);
    }

    void StartWorker(string gameKey, string target) {
        cts = new CancellationTokenSource();
        workGame = gameKey; workTarget = target; workStartUtc = DateTime.UtcNow; warnedRunning = false;
        var token = cts.Token;
        var cfgRef = cfg; var path = configPath;
        lastProgressPost = DateTime.MinValue; lastStatus = null; progressDismissed = false;
        settledCache.Remove(gameKey); installedCache.Remove(gameKey);
        worker = Task.Run(() => {
            var runtime = new ChannelRuntime(cfgRef, path);
            runtime.EnsureReady(gameKey, target, PostProgress, token);
        });
        Guard.Log(configPath, "开始切换到 " + (target == ChanFiles.Bili ? "B 服" : "官服") + "：" + gameKey);
    }

    void PostProgress(string status, long done, long total) {
        lock (progressLock) {
            var now = DateTime.UtcNow;
            bool final = total > 0 && done >= total;
            if (status == lastStatus && !final && (now - lastProgressPost).TotalMilliseconds < 120) return;
            lastStatus = status; lastProgressPost = now;
        }
        ui.Post(_ => ShowProgress(status, done, total), null);
    }

    void ShowProgress(string status, long done, long total) {
        if (progressForm == null || progressForm.IsDisposed) {
            if (progressDismissed) return;
            progressForm = new GuardProgressForm();
            progressForm.FormClosed += (s, e) => progressDismissed = true;
        }
        string text = status;
        if (total > 0) text = String.Format(System.Globalization.CultureInfo.InvariantCulture, "{0}（{1:F0} / {2:F0} MB）", status, done / 1048576.0, total / 1048576.0);
        progressForm.UpdateState(text, done, total);
        if (!progressForm.Visible) progressForm.Show();
    }

    void HideProgress() {
        try { if (progressForm != null && !progressForm.IsDisposed) progressForm.Hide(); } catch { }
    }

    void ClearCheckCaches() { installedCache.Clear(); settledCache.Clear(); }

    void CheckEarlyLaunch() {
        GameState g; if (workGame == null || !cfg.games.TryGetValue(workGame, out g) || g == null) return;
        bool launched = false;
        foreach (var name in g.processNames ?? new List<string>()) {
            foreach (var p in Process.GetProcessesByName(name)) {
                using (p) {
                    try {
                        if (p.HasExited || !ProcessUtil.BelongsToGame(p, g.dir)) continue;
                        DateTime st = p.StartTime.ToUniversalTime();
                        if (st >= workStartUtc.AddSeconds(-2)) launched = true;
                    } catch { }
                }
            }
        }
        if (launched && !warnedRunning) {
            warnedRunning = true;
            try { if (cts != null) cts.Cancel(); } catch { }
            Balloon("检测到游戏已启动。为保护游戏文件，本次切换已暂停，退出游戏后会自动重试。", ToolTipIcon.Info);
        }
    }

    void OnTick(object sender, EventArgs e) {
        try {
            Tick();
        } catch (Exception ex) { Guard.Log(configPath, "Tick 异常：" + ex.Message); }
    }

    string InstalledForTick(string key, GameState g) {
        InstalledCache cached;
        if (installedCache.TryGetValue(key, out cached) && DateTime.UtcNow < cached.nextCheck) return cached.version;
        string installed = ChannelRuntime.InstalledVersion(g);
        installedCache[key] = new InstalledCache { version = installed, nextCheck = DateTime.UtcNow.AddSeconds(5) };
        return installed;
    }

    void Tick() {
        if (worker != null) {
            if (!worker.IsCompleted) {
                var desired = ReadDesired();
                if (desired != null && cts != null && !cts.IsCancellationRequested) {
                    string want; if (desired.TryGetValue(workGame, out want) && want != workTarget) {
                        Guard.Log(configPath, "入口已切换，取消当前同步：" + workGame);
                        cts.Cancel();
                    }
                }
                CheckEarlyLaunch();
                return;
            }
            var doneTask = worker; worker = null;
            string finishedGame = workGame, finishedTarget = workTarget;
            Exception error = null; bool canceled = false;
            try { doneTask.GetAwaiter().GetResult(); } catch (OperationCanceledException) { canceled = true; } catch (Exception ex) { error = ex; }
            if (cts != null) { try { cts.Dispose(); } catch { } cts = null; }
            HideProgress();
            settledCache.Remove(finishedGame); installedCache.Remove(finishedGame);
            if (error is GameBusy) {
                Guard.Log(configPath, "游戏正在运行，稍后继续切换：" + finishedGame);
            } else if (error != null) {
                int count = failures.ContainsKey(finishedGame) ? failures[finishedGame] + 1 : 1;
                failures[finishedGame] = count;
                int delay = Math.Min(60, 4 * (int)Math.Pow(2, Math.Min(count - 1, 4)));
                Guard.Log(configPath, "切换失败：" + error.Message + "（" + delay + " 秒后重试）");
                retryAfter[finishedGame] = DateTime.UtcNow.AddSeconds(delay);
                if (count == 1) Balloon((finishedTarget == ChanFiles.Bili ? "B 服" : "官服") + "登录组件准备失败：" + error.Message, ToolTipIcon.Warning);
            } else if (canceled) {
                Guard.Log(configPath, "同步已取消，稍后按当前入口重试：" + finishedGame);
            } else {
                failures.Remove(finishedGame); retryAfter.Remove(finishedGame);
                Guard.Log(configPath, "已切换到 " + (finishedTarget == ChanFiles.Bili ? "B 服" : "官服") + "：" + finishedGame);
            }
            workGame = null; workTarget = null;
        }
        var wantMap = ReadDesired();
        if (wantMap == null) return;
        foreach (var kv in cfg.games) {
            string target; if (!wantMap.TryGetValue(kv.Key, out target) || target == null) continue;
            var g = kv.Value; if (g == null) continue;
            DateTime until; if (retryAfter.TryGetValue(kv.Key, out until) && DateTime.UtcNow < until) continue;
            string installed = InstalledForTick(kv.Key, g);
            if (installed == null) continue;
            SettledCache cached;
            if (settledCache.TryGetValue(kv.Key, out cached) && cached.target == target && cached.installed == installed && DateTime.UtcNow < cached.nextCheck) continue;
            bool settled = IsSettled(g, target, installed);
            if (settled) {
                settledCache[kv.Key] = new SettledCache { target = target, installed = installed, settled = true, nextCheck = DateTime.UtcNow.AddSeconds(10) };
                continue;
            }
            if (ChannelRuntime.GameRunning(g)) {
                settledCache[kv.Key] = new SettledCache { target = target, installed = installed, settled = false, nextCheck = DateTime.UtcNow.AddSeconds(2) };
                continue;
            }
            StartWorker(kv.Key, target);
            return;
        }
    }
}
