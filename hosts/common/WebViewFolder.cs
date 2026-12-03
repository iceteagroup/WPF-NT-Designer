// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.IO;

namespace WpfNT.Designer.Hosts;

/// <summary>
/// Where the designer pages keep their WebView2 data: in the Visual Studio instance's own local data
/// folder (<c>%LocalAppData%\Microsoft\VisualStudio\18.0_xxxxxxxx</c>, with the root suffix: <c>...Exp</c> for the
/// experimental instance), so each instance runs its own WebView2 browser process with its own options, as the WinForms
/// NT designer does. One folder for every instance made a second instance join the first one's browser
/// process, with the first one's options (a debugging port or other browser arguments were lost), and kept the
/// instances' WebView2 caches and settings together. Without the instance's folder, the user's folder as before.
/// </summary>
public static class WebViewFolder
{
    /// <summary>The WebView2 user-data folder of the designer's pages.</summary>
    /// <param name="instanceFolder">The Visual Studio instance's local data folder, or null when the shell did not say.</param>
    /// <param name="userLocalAppData">The user's local application data folder.</param>
    /// <returns><c>WpfNT.Designer\WebView2</c> in the instance's folder, else in the user's.</returns>
    public static string For(string? instanceFolder, string userLocalAppData) =>
        Path.Combine(string.IsNullOrWhiteSpace(instanceFolder) ? userLocalAppData : instanceFolder!, "WpfNT.Designer", "WebView2");
}
