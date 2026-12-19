// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Controls;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Newtonsoft.Json.Linq;
using WpfNT.Designer.Hosts;

namespace WpfNT.Designer.VisualStudio;

/// <summary>
/// The web client in WebView2, loaded from the designer server (like Rider) with <c>host=vs</c> and the Visual
/// Studio theme and its colours in the URL. Messages from the client arrive through <c>chrome.webview.postMessage</c>;
/// theme changes go to <c>designerHostApi.setTheme</c>.
/// </summary>
internal sealed class DesignerView : Border, IDisposable
{
    private readonly ClippingWebView2 webView = new();
    private readonly TextBlock message = new() { Margin = new System.Windows.Thickness(8), TextWrapping = System.Windows.TextWrapping.Wrap };
    private Task? initialized;

    /// <summary>
    /// Creates the view. <paramref name="treeKeys"/>: the arrows and Delete stay the page's too, for the outline's tree
    /// (it moves the selection with the arrows and deletes it with Delete) instead of running Visual Studio's commands.
    /// </summary>
    public DesignerView(bool treeKeys = false)
    {
        webView.TreeKeys = treeKeys;
        // Messages ("Starting the designer…", errors) in the editor's theme colours, readable in Light, Dark and Blue.
        SetResourceReference(BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);
        message.SetResourceReference(TextBlock.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
        Child = message;
        VSColorTheme.ThemeChanged += OnThemeChanged;
    }

    /// <summary>Gets or sets where the view logs its start-up steps (the "WPF NT Designer" output pane).</summary>
    public Action<string>? Log { get; set; }

    /// <summary>Raised on the UI thread for each message the client posts (HostMessage in host.ts).</summary>
    public event Action<JObject>? MessageReceived;

    /// <summary>
    /// The theme's environment colours for the page (Phase 16j), as the JSON of the client's <c>HostColors</c>:
    /// the tool window background and text, the accent, the selection and the border. Tinted themes (Cool Breeze,
    /// Moonlight Glow, Juicy Plum) thus colour the designer's chrome; the client keeps a colour only when its text stays
    /// readable (4.5:1) and ignores them in high contrast.
    /// </summary>
    public static string Colors()
    {
        var colors = new JObject
        {
            ["background"] = Css(VSColorTheme.GetThemedColor(EnvironmentColors.ToolWindowBackgroundColorKey)),
            ["foreground"] = Css(VSColorTheme.GetThemedColor(EnvironmentColors.ToolWindowTextColorKey)),
            ["accent"] = Css(VSColorTheme.GetThemedColor(EnvironmentColors.AccentMediumColorKey)),
            ["selectionBackground"] = Css(VSColorTheme.GetThemedColor(EnvironmentColors.SystemHighlightColorKey)),
            ["selectionForeground"] = Css(VSColorTheme.GetThemedColor(EnvironmentColors.SystemHighlightTextColorKey)),
            ["border"] = Css(VSColorTheme.GetThemedColor(EnvironmentColors.ToolWindowBorderColorKey)),
        };
        return colors.ToString(Newtonsoft.Json.Formatting.None);
    }

    /// <summary>A colour as <c>#rrggbb</c>, or <c>#rrggbbaa</c> when it is translucent.</summary>
    internal static string Css(System.Drawing.Color c) =>
        c.A == 255 ? $"#{c.R:x2}{c.G:x2}{c.B:x2}" : $"#{c.R:x2}{c.G:x2}{c.B:x2}{c.A:x2}";

    /// <summary>
    /// "highContrast" when Windows runs a contrast theme (Visual Studio then follows it with its high-contrast colours;
    /// the client keeps its system colours, Phase 16j), else "dark" or "light" from the brightness of the tool window
    /// background.
    /// </summary>
    public static string Theme()
    {
        System.Drawing.Color c = VSColorTheme.GetThemedColor(EnvironmentColors.ToolWindowBackgroundColorKey);
        return ThemeKind(System.Windows.SystemParameters.HighContrast, c.R, c.G, c.B);
    }

    /// <summary>The client's theme kind for a contrast flag and a tool window background.</summary>
    internal static string ThemeKind(bool highContrast, int r, int g, int b) =>
        highContrast ? "highContrast" : (r * 299) + (g * 587) + (b * 114) < 128_000 ? "dark" : "light";

    public void ShowMessage(string text)
    {
        message.Text = text;
        Child = message;
    }

    /// <summary>Shows the client page of a server with the given extra query (<c>file</c>, or <c>panel</c> and <c>document</c>).</summary>
    public async Task LoadAsync(RunningServer server, IDictionary<string, string> query)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
        await (initialized ??= InitializeAsync());
        var parameters = new Dictionary<string, string> { ["token"] = server.Token, ["host"] = "vs", ["theme"] = Theme(), ["colors"] = Colors() };
        foreach (KeyValuePair<string, string> p in query)
        {
            parameters[p.Key] = p.Value;
        }

        string search = string.Join("&", parameters.Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value)}"));
        Child = webView;
        webView.Source = new Uri($"http://127.0.0.1:{server.Port}/?{search}");
    }

    public void Dispose()
    {
        VSColorTheme.ThemeChanged -= OnThemeChanged;
        webView.Dispose();
    }

    /// <summary>
    /// This Visual Studio instance's local data folder, with its root suffix, or null when the shell does not
    /// say: the pages' WebView2 data goes there, one browser process per instance.
    /// </summary>
    private static string? InstanceFolder()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try
        {
            return ServiceProvider.GlobalProvider.GetService(typeof(SVsShell)) is IVsShell shell
                && ErrorHandler.Succeeded(shell.GetProperty((int)__VSSPROPID4.VSSPROPID_LocalAppDataDir, out object value))
                ? value as string
                : null;
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            return null;
        }
    }

    private async Task InitializeAsync()
    {
        string data = WebViewFolder.For(InstanceFolder(), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        Log?.Invoke($"Creating the WebView2 environment in {data}.");
        CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(null, data);
        Log?.Invoke($"WebView2 {environment.BrowserVersionString}; creating the view.");

        // The WPF control creates its browser only once it is in the visual tree (it needs a window handle), so it goes
        // in before EnsureCoreWebView2Async, which otherwise never completes (Phase 15d).
        Child = webView;
        await webView.EnsureCoreWebView2Async(environment);
        // No Inspect in the page's context menu (the XAML pane's and the text boxes'), and no F12: the developer tools are
        // the browser's, not the designer's.
        webView.CoreWebView2.Settings.AreDevToolsEnabled = false;
        Log?.Invoke("WebView2 ready.");
        webView.CoreWebView2.WebMessageReceived += (_, e) =>
        {
            JObject? m;
            try
            {
                m = JObject.Parse(e.WebMessageAsJson);
            }
            catch (Newtonsoft.Json.JsonException)
            {
                m = null;
            }

            if (m is not null)
            {
                MessageReceived?.Invoke(m);
            }
        };
    }

    /// <summary>
    /// Runs a surface command of the page (Visual Studio's Layout toolbar and Format menu): <c>align:left</c>,
    /// <c>size:width</c>, <c>order:front</c>, ...
    /// </summary>
    public void RunCommand(string command)
    {
        if (webView.CoreWebView2 is { } core)
        {
            string json = Newtonsoft.Json.JsonConvert.ToString(command);
            _ = core.ExecuteScriptAsync($"window.designerHostApi && window.designerHostApi.runCommand && window.designerHostApi.runCommand({json})");
        }
    }

    /// <summary>Enters one of the document's templates (its key; Phase 15h), when another designer found it here.</summary>
    public void EnterTemplate(string key)
    {
        if (webView.CoreWebView2 is { } core)
        {
            string json = Newtonsoft.Json.JsonConvert.ToString(key);
            _ = core.ExecuteScriptAsync($"window.designerHostApi && window.designerHostApi.enterTemplate && window.designerHostApi.enterTemplate({json})");
        }
    }

    private void OnThemeChanged(ThemeChangedEventArgs e)
    {
        if (webView.CoreWebView2 is { } core)
        {
            // The theme with its colours (a JSON object literal, which is also a JavaScript one).
            _ = core.ExecuteScriptAsync($"window.designerHostApi && window.designerHostApi.setTheme('{Theme()}', {Colors()})");
        }
    }

    /// <summary>
    /// The WebView2 control, its window clipping the sibling windows above it. WebView2 makes its window without
    /// <c>WS_CLIPSIBLINGS</c>, and the page then drew over the windows Visual Studio shows above it: a tool window that
    /// slides out from a side of Visual Studio (an auto-hidden Toolbox) showed only its title bar over the designer or a
    /// panel. Visual Studio makes its own windows with <c>WS_CLIPSIBLINGS</c>, and brings such a tool window to the top.
    /// </summary>
    private sealed class ClippingWebView2 : WebView2
    {
        private const int GwlStyle = -16;
        private const int WsClipSiblings = 0x04000000;

        /// <summary>
        /// Home, End, Page Up and Page Down (alone, with Shift or with Ctrl) stay the page's. WebView2 hands them to WPF
        /// as accelerator keys, and Visual Studio ran them as its own commands (End showed the Toolbox and put the focus
        /// in its search box) instead of the XAML pane or a text box moving its caret. Raising no KeyDown leaves the key
        /// unhandled, so the browser takes it. Ctrl+Z, Ctrl+Y and Ctrl+Shift+Z too: the page sends undo and redo to the
        /// host itself, and Visual Studio's Undo (the pane's command target) would undo a second time.
        /// </summary>
        protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
        {
            if (!PageKey(e))
            {
                base.OnPreviewKeyDown(e);
            }
        }

        /// <summary>See <see cref="OnPreviewKeyDown"/>.</summary>
        protected override void OnPreviewKeyUp(System.Windows.Input.KeyEventArgs e)
        {
            if (!PageKey(e))
            {
                base.OnPreviewKeyUp(e);
            }
        }

        /// <summary>Gets or sets whether the arrows and Delete (without Ctrl) stay the page's too: the outline's.</summary>
        public bool TreeKeys { get; set; }

        private bool PageKey(System.Windows.Input.KeyEventArgs e)
        {
            System.Windows.Input.ModifierKeys modifiers = System.Windows.Input.Keyboard.Modifiers;
            if ((modifiers & System.Windows.Input.ModifierKeys.Alt) != 0)
            {
                return false;
            }

            if (TreeKeys && (modifiers & System.Windows.Input.ModifierKeys.Control) == 0
                && e.Key is System.Windows.Input.Key.Up or System.Windows.Input.Key.Down or System.Windows.Input.Key.Left or System.Windows.Input.Key.Right or System.Windows.Input.Key.Delete)
            {
                return true;
            }

            return e.Key is System.Windows.Input.Key.Home or System.Windows.Input.Key.End or System.Windows.Input.Key.PageUp or System.Windows.Input.Key.PageDown
                || ((modifiers & System.Windows.Input.ModifierKeys.Control) != 0 && e.Key is System.Windows.Input.Key.Z or System.Windows.Input.Key.Y);
        }

        protected override HandleRef BuildWindowCore(HandleRef hwndParent)
        {
            HandleRef window = base.BuildWindowCore(hwndParent);
            if (window.Handle != IntPtr.Zero)
            {
                _ = SetWindowLong(window.Handle, GwlStyle, GetWindowLong(window.Handle, GwlStyle) | WsClipSiblings);
            }

            return window;
        }

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        private static extern int GetWindowLong(IntPtr hwnd, int index);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
        private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    }
}
