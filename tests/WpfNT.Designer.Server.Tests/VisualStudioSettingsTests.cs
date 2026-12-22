// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;
using System.Text.RegularExpressions;

namespace WpfNT.Designer.Server.Tests;

/// <summary>
/// The Visual Studio extension's options are written twice: the properties of DesignerOptions (the older Options dialog)
/// and registration.json (Visual Studio 2026's Options page). Both are read as text here: the extension needs Visual Studio.
/// </summary>
public sealed partial class VisualStudioSettingsTests
{
    private static readonly string Host = Path.Combine(Golden.RepoRoot, "hosts", "visualstudio", "WpfNT.Designer.VisualStudio");

    [GeneratedRegex("""\[DisplayName\("(?<title>[^"]+)"\)\]\s+\[Description\((?<description>"(?:[^"\\]|\\.)*")\)\]\s+\[Setting\("(?<moniker>[^"]+)"\)\]\s+\[DefaultValue\((?<default>[^)]+)\)\]\s+public (?<type>\w+) \w+""")]
    private static partial Regex Option();

    [Fact]
    public void TheOptionsPageHasTheOptionsOfTheOlderDialog()
    {
        using JsonDocument registration = JsonDocument.Parse(File.ReadAllText(Path.Combine(Host, "registration.json")));
        JsonElement settings = registration.RootElement.GetProperty("properties");
        string source = File.ReadAllText(Path.Combine(Host, "DesignerOptions.cs"));
        MatchCollection options = Option().Matches(source);

        Assert.Equal(source.Split("[DisplayName(").Length - 1, options.Count);
        Assert.Equal(options.Select(o => o.Groups["moniker"].Value).Order(), settings.EnumerateObject().Select(s => s.Name).Order());
        foreach (Match option in options)
        {
            JsonElement setting = settings.GetProperty(option.Groups["moniker"].Value);
            Assert.Equal(option.Groups["title"].Value, setting.GetProperty("title").GetString());
            Assert.Equal(JsonSerializer.Deserialize<string>(option.Groups["description"].Value), setting.GetProperty("description").GetString());
            Assert.Equal(option.Groups["type"].Value == "bool" ? "boolean" : "number", setting.GetProperty("type").GetString());
            using JsonDocument value = JsonDocument.Parse(option.Groups["default"].Value);
            Assert.True(JsonElement.DeepEquals(value.RootElement, setting.GetProperty("default")), option.Groups["moniker"].Value);
        }
    }

    [Fact]
    public void TheOptionsPageReplacesTheOlderDialogsPage()
    {
        using JsonDocument registration = JsonDocument.Parse(File.ReadAllText(Path.Combine(Host, "registration.json")));
        string? page = registration.RootElement.GetProperty("categories").GetProperty("wpfNTDesigner.general").GetProperty("legacyOptionPageId").GetString();
        Assert.Contains($"OptionsPageGuidString = \"{page}\"", File.ReadAllText(Path.Combine(Host, "PackageIds.cs")), StringComparison.Ordinal);
    }
}
