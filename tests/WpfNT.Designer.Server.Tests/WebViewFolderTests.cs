// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.Hosts;

namespace WpfNT.Designer.Server.Tests;

/// <summary>hosts/common's <see cref="WebViewFolder"/>: the Visual Studio pages' WebView2 data, one folder per instance.</summary>
public sealed class WebViewFolderTests
{
    private static readonly string User = Path.Combine("Users", "dev", "AppData", "Local");

    [Fact]
    public void TheInstancesOwnFolderHoldsThePagesData()
    {
        string instance = Path.Combine(User, "Microsoft", "VisualStudio", "18.0_6d227a52Exp");
        Assert.Equal(Path.Combine(instance, "WpfNT.Designer", "WebView2"), WebViewFolder.For(instance, User));
    }

    [Fact]
    public void TwoRootSuffixesOfOneInstallationGetTwoFolders()
    {
        string vs = Path.Combine(User, "Microsoft", "VisualStudio");
        Assert.NotEqual(WebViewFolder.For(Path.Combine(vs, "18.0_6d227a52"), User), WebViewFolder.For(Path.Combine(vs, "18.0_6d227a52Exp"), User));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void WithoutTheInstancesFolderTheUsersFolderAsBefore(string? instance) =>
        Assert.Equal(Path.Combine(User, "WpfNT.Designer", "WebView2"), WebViewFolder.For(instance, User));
}
