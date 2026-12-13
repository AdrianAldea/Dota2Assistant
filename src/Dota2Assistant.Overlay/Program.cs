using System.Diagnostics;
using Dota2Assistant.Overlay;

// Opens the overlay page (/overlay.html) in a borderless Microsoft Edge app window and keeps it above Dota 2.
// Dota 2 must run in "Borderless Window" mode: nothing can draw over exclusive fullscreen.
//
// Usage: Dota2Assistant.Overlay [--url http://localhost:5050] [--width 340] [--height 420]
//                               [--x <left>] [--y 120] [--opacity 0.9] [--click-through]

if (!OperatingSystem.IsWindows())
{
    Console.WriteLine("The overlay runs on Windows only. On other systems open http://localhost:5050/overlay.html in a browser.");
    return 1;
}

var options = OverlayOptions.Parse(args);
const string WindowTitle = "Dota2Assistant Overlay"; // must match <title> in overlay.html

if (!await ApiIsUpAsync(options.BaseUrl))
{
    Console.WriteLine($"Can't reach {options.BaseUrl}. Start the API first: dotnet run --project src/Dota2Assistant.Api");
    return 1;
}

var edge = FindEdge();
if (edge is null)
{
    Console.WriteLine("Microsoft Edge was not found. It is needed to show the overlay window.");
    return 1;
}

var screenWidth = Win32.GetSystemMetrics(Win32.SM_CXSCREEN);
var x = options.X ?? Math.Max(0, screenWidth - options.Width - 20);
var profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dota2Assistant", "overlay-profile");

// A separate profile makes Edge open a new window of its own instead of a tab in your normal browser.
Process.Start(new ProcessStartInfo(edge)
{
    ArgumentList =
    {
        $"--app={options.BaseUrl.TrimEnd('/')}/overlay.html",
        $"--window-size={options.Width},{options.Height}",
        $"--window-position={x},{options.Y}",
        $"--user-data-dir={profile}",
        "--no-first-run",
        "--no-default-browser-check",
    },
    UseShellExecute = false,
});

Console.WriteLine("Waiting for the overlay window...");
var hwnd = IntPtr.Zero;
for (var i = 0; i < 40 && hwnd == IntPtr.Zero; i++)
{
    await Task.Delay(250);
    hwnd = Win32.FindWindowByTitle(WindowTitle);
}

if (hwnd == IntPtr.Zero)
{
    Console.WriteLine("The overlay window did not appear. Is another Edge window using the same profile stuck?");
    return 1;
}

ApplyStyle(hwnd, options);
Console.WriteLine($"Overlay is on top at ({x}, {options.Y}). Press Ctrl+C here or close the window to stop.");

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };

// Games and other apps can push themselves above us, so re-assert "topmost" every couple of seconds.
while (!stop.IsCancellationRequested && Win32.IsWindow(hwnd))
{
    Win32.SetWindowPos(hwnd, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOACTIVATE);
    try { await Task.Delay(2000, stop.Token); } catch (OperationCanceledException) { }
}

if (Win32.IsWindow(hwnd))
    Win32.PostMessage(hwnd, Win32.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);

Console.WriteLine("Overlay closed.");
return 0;

static void ApplyStyle(IntPtr hwnd, OverlayOptions options)
{
    var style = (long)Win32.GetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE) | Win32.WS_EX_LAYERED;
    if (options.ClickThrough)
        style |= Win32.WS_EX_TRANSPARENT; // mouse clicks pass through to Dota
    Win32.SetWindowLongPtr(hwnd, Win32.GWL_EXSTYLE, new IntPtr(style));
    Win32.SetLayeredWindowAttributes(hwnd, 0, (byte)Math.Round(options.Opacity * 255), Win32.LWA_ALPHA);
    Win32.SetWindowPos(hwnd, Win32.HWND_TOPMOST, 0, 0, 0, 0, Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_SHOWWINDOW);
}

static async Task<bool> ApiIsUpAsync(string baseUrl)
{
    try
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        return (await http.GetAsync(baseUrl.TrimEnd('/') + "/health")).IsSuccessStatusCode;
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
    {
        return false;
    }
}

static string? FindEdge()
{
    string[] candidates =
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft\Edge\Application\msedge.exe"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Edge\Application\msedge.exe"),
    ];
    return candidates.FirstOrDefault(File.Exists);
}
