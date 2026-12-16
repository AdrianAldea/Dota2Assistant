using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Net.Http.Json;
using System.Text.Json;
using Dota2Assistant.Core.Features;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Dota2Assistant.Overlay;

/// <summary>
/// Borderless, always-on-top, semi-transparent window that never takes focus from the game.
/// A thin bar on top moves it, the corner grip resizes it, and the tray icon and hotkeys control it.
/// </summary>
internal sealed class OverlayForm : Form
{
    const int HotkeyShow = 1, HotkeyClickThrough = 2, HotkeyAsk = 3;
    const string ShowKeys = "Ctrl+Alt+O", ClickThroughKeys = "Ctrl+Alt+C", AskKeys = "Ctrl+Alt+A";
    static readonly Color Bg = Color.FromArgb(12, 15, 20), Bar = Color.FromArgb(24, 29, 37),
        Muted = Color.FromArgb(139, 149, 163), Accent = Color.FromArgb(232, 180, 76);

    // Initialized here because the base Form constructor already reads CreateParams, before our constructor body runs.
    OverlaySettings settings = new();
    readonly WebView2 web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Bg };
    readonly Panel bar = new() { Dock = DockStyle.Top, Height = 18, BackColor = Bar, Cursor = Cursors.SizeAll };
    readonly Label barText = new() { Dock = DockStyle.Fill, ForeColor = Muted, TextAlign = ContentAlignment.MiddleLeft, Font = new Font("Segoe UI", 7.5f), Padding = new Padding(4, 0, 0, 0), Cursor = Cursors.SizeAll };
    readonly Label hideButton = new() { Dock = DockStyle.Right, Width = 20, Text = "–", ForeColor = Muted, TextAlign = ContentAlignment.MiddleCenter, Cursor = Cursors.Hand };
    readonly Panel grip = new() { Size = new Size(12, 12), BackColor = Bg, Cursor = Cursors.SizeNWSE, Anchor = AnchorStyles.Bottom | AnchorStyles.Right };
    readonly NotifyIcon tray = new();
    readonly IntPtr iconHandle;
    readonly System.Windows.Forms.Timer topmostTimer = new() { Interval = 2000 };
    readonly System.Windows.Forms.Timer retryTimer = new() { Interval = 3000 };
    // The screen readers follow the on/off switches on the assistant's Settings tab; checked every few seconds.
    readonly System.Windows.Forms.Timer featureTimer = new() { Interval = 5000 };
    readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(2) };
    readonly HeroScreenWatcher heroWatcher;
    readonly ItemScreenWatcher itemWatcher;
    ToolStripMenuItem showItem = null!, clickThroughItem = null!, opacityMenu = null!, readHeroesItem = null!, readItemsItem = null!;
    bool webReady;
    // While you type a question the overlay takes the keyboard; this is the window (Dota) to give it back to.
    IntPtr askReturnTo;

    public OverlayForm(OverlaySettings settings)
    {
        this.settings = settings;
        Text = "Dota2Assistant Overlay";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Bg;
        MinimumSize = new Size(200, 120);
        Bounds = InitialBounds(settings);

        using (var bmp = DrawIcon())
            iconHandle = bmp.GetHicon();
        Icon = Icon.FromHandle(iconHandle);

        bar.Controls.Add(barText);
        bar.Controls.Add(hideButton);
        Controls.Add(web);
        Controls.Add(bar);
        Controls.Add(grip);
        grip.Location = new Point(ClientSize.Width - grip.Width, ClientSize.Height - grip.Height);
        grip.BringToFront();
        grip.Paint += (_, e) =>
        {
            using var pen = new Pen(Muted);
            for (var i = 3; i <= 9; i += 3)
                e.Graphics.DrawLine(pen, grip.Width - 1, grip.Height - 1 - i, grip.Width - 1 - i, grip.Height - 1);
        };

        barText.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left) StartSizeMove(Win32.HTCAPTION); };
        bar.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left) StartSizeMove(Win32.HTCAPTION); };
        grip.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left) StartSizeMove(17 /* HTBOTTOMRIGHT */); };
        hideButton.Click += (_, _) => SetOverlayVisible(false);
        ResizeEnd += (_, _) => SaveBounds();

        BuildTray();
        UpdateBarText();

        topmostTimer.Tick += (_, _) =>
        {
            if (Visible)
                Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
        };
        retryTimer.Tick += async (_, _) => await TryLoadOverlayAsync();
        // Both start off and are turned on by SyncFeaturesAsync once the assistant says the feature is on.
        heroWatcher = new HeroScreenWatcher(settings);
        itemWatcher = new ItemScreenWatcher(settings);
        featureTimer.Tick += async (_, _) => await SyncFeaturesAsync();
    }

    // Never steal focus from the game, and stay out of the taskbar and Alt+Tab.
    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Win32.WS_EX_LAYERED | Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_NOACTIVATE;
            if (settings.ClickThrough)
                cp.ExStyle |= Win32.WS_EX_TRANSPARENT;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyOpacity();
        RegisterHotkey(HotkeyShow, 'O', ShowKeys);
        RegisterHotkey(HotkeyClickThrough, 'C', ClickThroughKeys);
        RegisterHotkey(HotkeyAsk, 'A', AskKeys);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        topmostTimer.Start();
        featureTimer.Start();
        await SyncFeaturesAsync();
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(userDataFolder: Path.Combine(OverlaySettings.Folder, "WebView2"));
            await web.EnsureCoreWebView2Async(env);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not start WebView2: {ex.Message}", Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
            return;
        }

        var s = web.CoreWebView2.Settings;
        s.AreDefaultContextMenusEnabled = false;
        s.AreDevToolsEnabled = Debugger.IsAttached;
        s.IsStatusBarEnabled = false;
        s.IsZoomControlEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false;
        // Links open in the normal browser, not inside the overlay.
        web.CoreWebView2.NewWindowRequested += (_, a) => { a.Handled = true; OpenInBrowser(a.Uri); };
        // The page says "ask-done" when you sent or closed a question: give the keyboard back to the game.
        web.CoreWebView2.WebMessageReceived += (_, a) => { if (a.TryGetWebMessageAsString() == "ask-done") EndAsk(); };
        webReady = true;
        await TryLoadOverlayAsync();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Win32.WM_HOTKEY)
        {
            switch ((int)m.WParam)
            {
                case HotkeyShow: SetOverlayVisible(!Visible); break;
                case HotkeyClickThrough: SetClickThrough(!settings.ClickThrough); break;
                case HotkeyAsk: BeginAsk(); break;
            }
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        Win32.UnregisterHotKey(Handle, HotkeyShow);
        Win32.UnregisterHotKey(Handle, HotkeyClickThrough);
        Win32.UnregisterHotKey(Handle, HotkeyAsk);
        tray.Visible = false;
        tray.Dispose();
        topmostTimer.Dispose();
        retryTimer.Dispose();
        featureTimer.Dispose();
        http.Dispose();
        heroWatcher.Dispose();
        itemWatcher.Dispose();
        Win32.DestroyIcon(iconHandle);
        base.OnFormClosed(e);
    }

    // ---- loading the page ----

    async Task TryLoadOverlayAsync()
    {
        if (!webReady) return;
        retryTimer.Stop();
        if (await ApiIsUpAsync())
        {
            web.CoreWebView2.Navigate(settings.BaseUrl + "/overlay.html");
            return;
        }
        web.CoreWebView2.NavigateToString(WaitingPage(settings.BaseUrl));
        retryTimer.Start();
    }

    async Task<bool> ApiIsUpAsync()
    {
        try { return (await http.GetAsync(settings.BaseUrl + "/health")).IsSuccessStatusCode; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or UriFormatException) { return false; }
    }

    static string WaitingPage(string baseUrl) => $$"""
        <!DOCTYPE html><html><body style="margin:0;background:#0c0f14;color:#8b95a3;font:13px 'Segoe UI',sans-serif;
        display:flex;align-items:center;justify-content:center;height:100vh;text-align:center;padding:12px;box-sizing:border-box">
        <div><b style="color:#e8b44c">D2A</b><br><br>Waiting for the assistant at {{System.Net.WebUtility.HtmlEncode(baseUrl)}}…<br><br>
        Start it with<br><code style="color:#e6e9ee">dotnet run --project src/Dota2Assistant.Api</code></div></body></html>
        """;

    // ---- show / hide, click-through, opacity ----

    void SetOverlayVisible(bool visible)
    {
        if (visible) { Show(); Win32.SetWindowPos(Handle, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE); }
        else Hide();
        showItem.Checked = visible;
    }

    // ---- asking a question (Ctrl+Alt+A) ----

    // The overlay normally never takes focus. To type a question it has to: it becomes a normal focusable window,
    // takes the keyboard, and the page opens its question box. EndAsk undoes this and returns focus to the game.
    async void BeginAsk()
    {
        if (!webReady) return;
        if (!Visible) SetOverlayVisible(true);
        askReturnTo = Win32.GetForegroundWindow();

        var style = (long)Win32.GetWindowLongPtr(Handle, Win32.GWL_EXSTYLE);
        style &= ~(long)(Win32.WS_EX_NOACTIVATE | Win32.WS_EX_TRANSPARENT);
        Win32.SetWindowLongPtr(Handle, Win32.GWL_EXSTYLE, new IntPtr(style));
        // Allowed right after our hotkey: Windows lets the app that got the last input take the foreground.
        Win32.SetForegroundWindow(Handle);
        Activate();
        web.Focus();
        await web.CoreWebView2.ExecuteScriptAsync("window.d2aAsk && window.d2aAsk.open()");
    }

    void EndAsk()
    {
        var style = (long)Win32.GetWindowLongPtr(Handle, Win32.GWL_EXSTYLE) | Win32.WS_EX_NOACTIVATE;
        if (settings.ClickThrough) style |= Win32.WS_EX_TRANSPARENT;
        Win32.SetWindowLongPtr(Handle, Win32.GWL_EXSTYLE, new IntPtr(style));
        if (askReturnTo != IntPtr.Zero) Win32.SetForegroundWindow(askReturnTo);
        askReturnTo = IntPtr.Zero;
    }

    void SetClickThrough(bool on)
    {
        settings = settings with { ClickThrough = on };
        var style = (long)Win32.GetWindowLongPtr(Handle, Win32.GWL_EXSTYLE);
        style = on ? style | Win32.WS_EX_TRANSPARENT : style & ~(long)Win32.WS_EX_TRANSPARENT;
        Win32.SetWindowLongPtr(Handle, Win32.GWL_EXSTYLE, new IntPtr(style));
        clickThroughItem.Checked = on;
        UpdateBarText();
        settings.Save();
        tray.ShowBalloonTip(1500, "Dota2Assistant Overlay",
            on ? $"Click-through on: clicks go to the game. {ClickThroughKeys} to turn off." : "Click-through off: you can move and resize the overlay.",
            ToolTipIcon.None);
    }

    // ---- feature switches (shared with the Settings tab on the draft page) ----

    sealed record FeatureRow(string Key, bool On);
    static readonly JsonSerializerOptions FeatureJson = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Reads the on/off switches from the assistant and starts or stops the two screen readers to match, so the
    /// Settings tab and this tray menu always agree. While the assistant isn't reachable nothing changes.
    /// </summary>
    async Task SyncFeaturesAsync()
    {
        try
        {
            var rows = await http.GetFromJsonAsync<List<FeatureRow>>(settings.BaseUrl + "/features", FeatureJson);
            if (rows is null) return;
            var on = rows.ToDictionary(r => r.Key, r => r.On);
            heroWatcher.Enabled = readHeroesItem.Checked = on.GetValueOrDefault(Feature.ScreenHeroes);
            itemWatcher.Enabled = readItemsItem.Checked = on.GetValueOrDefault(Feature.ScreenItems);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or UriFormatException)
        {
            // The assistant isn't running yet. Try again on the next tick.
        }
    }

    /// <summary>The tray menu's checkboxes change the switch on the assistant, then sync from it.</summary>
    async Task ToggleFeatureAsync(string key, ToolStripMenuItem item)
    {
        try
        {
            using var _ = await http.PutAsJsonAsync($"{settings.BaseUrl}/features/{key}", new { on = !item.Checked }, FeatureJson);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or UriFormatException)
        {
            tray.ShowBalloonTip(1500, "Dota2Assistant Overlay", "The assistant isn't running, so this can't be changed now.", ToolTipIcon.None);
        }
        await SyncFeaturesAsync();
    }

    void SetOpacity(double opacity)
    {
        settings = settings with { Opacity = Math.Clamp(opacity, 0.2, 1.0) };
        ApplyOpacity();
        settings.Save();
    }

    void ApplyOpacity()
    {
        Win32.SetLayeredWindowAttributes(Handle, 0, (byte)Math.Round(settings.Opacity * 255), Win32.LWA_ALPHA);
        UpdateOpacityChecks();
    }

    void UpdateOpacityChecks()
    {
        if (opacityMenu is null) return; // the window handle can exist before the tray menu is built
        foreach (ToolStripMenuItem item in opacityMenu.DropDownItems)
            item.Checked = Math.Abs((double)item.Tag! - settings.Opacity) < 0.01;
    }

    void UpdateBarText()
    {
        barText.Text = settings.ClickThrough
            ? $"Click-through on · {ClickThroughKeys} to edit"
            : $"Drag to move · {AskKeys} ask · {ShowKeys} hide · {ClickThroughKeys} click-through";
        barText.ForeColor = settings.ClickThrough ? Accent : Muted;
        tray.Text = settings.ClickThrough ? "Dota2Assistant Overlay (click-through)" : "Dota2Assistant Overlay";
    }

    // ---- moving and resizing ----

    void StartSizeMove(int hitTest)
    {
        Win32.ReleaseCapture();
        Win32.SendMessage(Handle, Win32.WM_NCLBUTTONDOWN, hitTest, IntPtr.Zero);
    }

    void SaveBounds()
    {
        settings = settings with { X = Left, Y = Top, Width = Width, Height = Height };
        settings.Save();
    }

    static Rectangle InitialBounds(OverlaySettings s)
    {
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        var bounds = new Rectangle(s.X ?? area.Right - s.Width - 20, s.Y, s.Width, s.Height);
        // If the saved spot is no longer on any screen (monitor unplugged), go back to the top-right corner.
        var titleBar = new Rectangle(bounds.X, bounds.Y, bounds.Width, 18);
        if (!Screen.AllScreens.Any(sc => sc.WorkingArea.IntersectsWith(titleBar)))
            bounds.Location = new Point(area.Right - s.Width - 20, area.Top + 120);
        return bounds;
    }

    // ---- tray icon and hotkeys ----

    void BuildTray()
    {
        var menu = new ContextMenuStrip();
        showItem = new ToolStripMenuItem($"Show overlay ({ShowKeys})", null, (_, _) => SetOverlayVisible(!Visible)) { Checked = true };
        clickThroughItem = new ToolStripMenuItem($"Click-through ({ClickThroughKeys})", null, (_, _) => SetClickThrough(!settings.ClickThrough)) { Checked = settings.ClickThrough };
        opacityMenu = new ToolStripMenuItem("Opacity");
        readHeroesItem = new ToolStripMenuItem("Recognize heroes on screen", null, async (_, _) => await ToggleFeatureAsync(Feature.ScreenHeroes, readHeroesItem));
        readItemsItem = new ToolStripMenuItem("Read enemy items on screen", null, async (_, _) => await ToggleFeatureAsync(Feature.ScreenItems, readItemsItem));
        foreach (var v in new[] { 1.0, 0.9, 0.75, 0.6, 0.45 })
            opacityMenu.DropDownItems.Add(new ToolStripMenuItem($"{v * 100:0}%", null, (_, _) => SetOpacity(v)) { Tag = v });

        menu.Items.AddRange(
        [
            showItem,
            clickThroughItem,
            new ToolStripMenuItem($"Ask the coach ({AskKeys})", null, (_, _) => BeginAsk()),
            opacityMenu,
            readHeroesItem,
            readItemsItem,
            new ToolStripSeparator(),
            new ToolStripMenuItem("Open draft page", null, (_, _) => OpenInBrowser(settings.BaseUrl)),
            new ToolStripMenuItem("Reload", null, async (_, _) => await TryLoadOverlayAsync()),
            new ToolStripMenuItem("Reset position and size", null, (_, _) => { settings = settings with { X = null, Y = 120, Width = 340, Height = 420 }; Bounds = InitialBounds(settings); settings.Save(); }),
            new ToolStripSeparator(),
            new ToolStripMenuItem("Exit", null, (_, _) => Close()),
        ]);

        tray.Icon = Icon;
        tray.ContextMenuStrip = menu;
        tray.Visible = true;
        tray.DoubleClick += (_, _) => SetOverlayVisible(!Visible);
        UpdateOpacityChecks();
    }

    void RegisterHotkey(int id, char key, string name)
    {
        if (!Win32.RegisterHotKey(Handle, id, Win32.MOD_CONTROL | Win32.MOD_ALT | Win32.MOD_NOREPEAT, key))
            tray.ShowBalloonTip(3000, "Dota2Assistant Overlay", $"{name} is already used by another app, so that hotkey won't work. Use the tray menu instead.", ToolTipIcon.Warning);
    }

    static void OpenInBrowser(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    static Bitmap DrawIcon()
    {
        var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using (var path = new GraphicsPath())
        {
            path.AddArc(0, 0, 10, 10, 180, 90);
            path.AddArc(21, 0, 10, 10, 270, 90);
            path.AddArc(21, 21, 10, 10, 0, 90);
            path.AddArc(0, 21, 10, 10, 90, 90);
            path.CloseFigure();
            using var fill = new SolidBrush(Accent);
            g.FillPath(fill, path);
        }
        using var font = new Font("Segoe UI", 13f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var text = new SolidBrush(Bg);
        var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString("D2", font, text, new RectangleF(0, 1, 32, 32), format);
        return bmp;
    }
}
