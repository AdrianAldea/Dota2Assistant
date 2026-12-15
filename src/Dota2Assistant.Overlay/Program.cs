using Microsoft.Web.WebView2.Core;

namespace Dota2Assistant.Overlay;

// Native always-on-top overlay for Dota2Assistant: a small borderless window that shows /overlay.html from the
// assistant's API in WebView2, with a tray icon and global hotkeys. Dota 2 must run in "Borderless Window" mode:
// nothing can draw over exclusive fullscreen.
//
// Usage: Dota2Assistant.Overlay.exe [--url http://localhost:5050] [--width 340] [--height 420] [--x <left>] [--y 120]
//                                   [--opacity 0.9] [--click-through | --no-click-through] [--reset]

// WinForms and WebView2 need a single-threaded apartment (STA). Top-level statements run as MTA, so use an
// explicit Main with [STAThread]; otherwise WebView2 fails with RPC_E_CHANGED_MODE (0x80010106).
internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        using var single = new Mutex(initiallyOwned: true, @"Local\Dota2Assistant.Overlay", out var isFirst);
        if (!isFirst)
        {
            MessageBox.Show("The overlay is already running. Look for the D2 icon in the system tray.",
                "Dota2Assistant Overlay", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }

        ApplicationConfiguration.Initialize();

        OverlaySettings settings;
        try
        {
            settings = OverlaySettings.Load().WithArgs(args);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        {
            MessageBox.Show($"{ex.Message}\n\nOptions: --url, --width, --height, --x, --y, --opacity, --click-through, --no-click-through, --reset",
                "Dota2Assistant Overlay", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }

        try
        {
            CoreWebView2Environment.GetAvailableBrowserVersionString();
        }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show("The Microsoft Edge WebView2 Runtime is needed to show the overlay. It comes with Windows 10 and 11; " +
                "if it was removed, install it from https://developer.microsoft.com/microsoft-edge/webview2/",
                "Dota2Assistant Overlay", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }

        Application.Run(new OverlayForm(settings));
        return 0;
    }
}
