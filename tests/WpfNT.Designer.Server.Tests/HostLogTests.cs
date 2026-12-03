// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.Hosts;

namespace WpfNT.Designer.Server.Tests;

/// <summary>
/// Phase 16r: how Visual Studio's Output pane writes the server's <c>log/entry</c> notifications (hosts/common
/// HostLog; Rider's ServerLog.kt and VS Code's logLine write the same lines).
/// </summary>
public sealed class HostLogTests
{
    [Fact]
    public void EntriesAreOneLineWithLevelAndCategory()
    {
        Assert.Equal(
            "[warning] WpfNT.Designer.Server.Rpc.DesignerSession: /p/View.xaml(3,1): load error xaml-syntax; the designer shows it.",
            HostLog.Line("warning", "WpfNT.Designer.Server.Rpc.DesignerSession", "/p/View.xaml(3,1): load error xaml-syntax; the designer shows it."));
        Assert.Equal("[information] C: one two", HostLog.Line(null, "C", "one\ntwo"));
        Assert.Equal("information", HostLog.SubscribeLevel("Information"));
        Assert.Equal("warning", HostLog.SubscribeLevel("nonsense"));
        Assert.True(HostLog.IsError("critical"));
        Assert.False(HostLog.IsError("warning"));
        Assert.Equal("log/subscribe", HostLog.SubscribeMethod);
    }
}
