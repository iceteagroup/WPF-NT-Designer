// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace WpfNT.Designer.Protocol.Tests;

/// <summary>
/// Every protocol type has golden JSON fixtures (shared/protocol-ts/fixtures/messages/&lt;Type&gt;.full.json and
/// .minimal.json). The .NET side writes and round-trips them here; the TypeScript tests validate the same files
/// against the generated schema, so both languages agree on every member name, type and optionality.
/// </summary>
public sealed class MessageFixtureTests
{
    private static readonly JsonSerializerOptions Indented = new(ProtocolJsonContext.Default.Options)
    {
        WriteIndented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static TheoryData<string, bool> Cases()
    {
        var data = new TheoryData<string, bool>();
        foreach (Type type in Samples.RecordTypes())
        {
            data.Add(type.Name, true);
            data.Add(type.Name, false);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void FixtureMatchesAndRoundTrips(string typeName, bool full)
    {
        Type type = Samples.RecordTypes().Single(t => t.Name == typeName);
        JsonTypeInfo info = Indented.GetTypeInfo(type);
        object sample = new Samples(full).Create(type);

        string json = JsonSerializer.Serialize(sample, info) + "\n";
        Golden.Check($"messages/{typeName}.{(full ? "full" : "minimal")}.json", json);

        // Round trip: the fixture deserializes to an equal object that serializes to the same text.
        object? back = JsonSerializer.Deserialize(json, info);
        Assert.NotNull(back);
        Assert.Equal(json, JsonSerializer.Serialize(back, info) + "\n");
    }

    [Fact]
    public void NoStaleFixtures()
    {
        string folder = Path.Combine(Golden.Fixtures, "messages");
        var expected = Samples.RecordTypes().SelectMany(t => new[] { $"{t.Name}.full.json", $"{t.Name}.minimal.json" }).ToHashSet();
        string[] stale = Directory.Exists(folder)
            ? Directory.GetFiles(folder).Select(f => Path.GetFileName(f)).Where(f => !expected.Contains(f)).ToArray()
            : [];
        Assert.True(stale.Length == 0, "Fixtures without a protocol type: " + string.Join(", ", stale));
    }

    [Fact]
    public void MissingRequiredMemberIsRejected()
    {
        // System.Text.Json enforces C# required members, so the server rejects incomplete messages.
        string json = """{"protocolVersion":1,"dpr":2,"theme":"dark"}""";
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(json, ProtocolJsonContext.Default.InitializeParams));
    }

    [Fact]
    public void EnumsUseTheirProtocolNames()
    {
        var p = new Messages.InitializeParams { ProtocolVersion = 1, Dpr = 1.5, Theme = Messages.ThemeKind.HighContrast, Host = Messages.HostKind.VSCode };
        Assert.Equal(
            """{"protocolVersion":1,"dpr":1.5,"theme":"highContrast","host":"vscode"}""",
            JsonSerializer.Serialize(p, ProtocolJsonContext.Default.InitializeParams));
    }

    [Fact]
    public void UnknownEnumValueIsRejected()
    {
        string json = """{"protocolVersion":1,"dpr":2,"theme":"sepia","host":"vscode"}""";
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(json, ProtocolJsonContext.Default.InitializeParams));
    }

    [Fact]
    public void NullOptionalMembersAreOmitted()
    {
        var r = new Messages.HitTestResult();
        Assert.Equal("{}", JsonSerializer.Serialize(r, ProtocolJsonContext.Default.HitTestResult));
        Assert.Equal("{}"u8.ToArray(), Encoding.UTF8.GetBytes(JsonSerializer.Serialize(Messages.EmptyResult.Instance, ProtocolJsonContext.Default.EmptyResult)));
    }
}
