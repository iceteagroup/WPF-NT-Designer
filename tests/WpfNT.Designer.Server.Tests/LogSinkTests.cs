// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;
using Microsoft.Extensions.Logging;
using WpfNT.Designer.Server.Hosting;
using WpfNT.Designer.Server.Tests.Editing;

namespace WpfNT.Designer.Server.Tests;

/// <summary>
/// Phase 16r: the host adapter's log sink. A connection that sends <c>log/subscribe</c> gets the server's warnings and
/// errors as <c>log/entry</c> notifications, for the IDE's output window; an entry names the file, position and kind of
/// a load error, never the file's text or an exception's message.
/// </summary>
public sealed class LogSinkTests : IDisposable
{
    private const string Secret = "SECRET-SENTINEL-7f3a";
    private readonly string dir = Directory.CreateTempSubdirectory("designer-log-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task ASubscribedConnectionGetsALoadErrorWithNoSourceText()
    {
        string file = Path.Combine(dir, "Broken.xaml");
        await File.WriteAllTextAsync(file, $"<Grid xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">\n  <Button Content=\"{Secret}\"\n</Grid>\n");
        await using TestServer server = await TestServer.StartAsync();
        using Peer ide = await Peer.ConnectAsync(server, "vscode");
        await ide.Notify("log/subscribe", "{}");
        using Peer designer = await Peer.ConnectAsync(server);
        JsonElement opened = await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""");
        Assert.Equal("xaml-syntax", opened.GetProperty("diagnostics")[0].GetProperty("code").GetString());

        JsonElement entry = await ide.WaitFor("log/entry", e => e.GetProperty("message").GetString()!.Contains("Broken.xaml", StringComparison.Ordinal));
        Assert.Equal("warning", entry.GetProperty("level").GetString());
        string message = entry.GetProperty("message").GetString()!;
        Assert.Equal($"{file}(3,1): load error xaml-syntax; the designer shows it.", message);
        Assert.DoesNotContain(Secret, entry.ToString(), StringComparison.Ordinal);
        Assert.False(designer.Received("log/entry")); // only the connection that subscribed
    }

    [Fact]
    public void TheSinkSendsFromTheSubscribersLevelAndAnExceptionOnlyByItsType()
    {
        var sink = new SubscribedLogSink();
        var got = new List<string>();
        sink.Subscribe(this, SubscribedLogSink.Parse("error"), (level, category, message, _) => got.Add($"{SubscribedLogSink.Name(level)} {category}: {message}"));
        using var provider = new LogSinkProvider(sink);
        ILogger logger = provider.CreateLogger("Test");
        logger.LogWarning("not sent");
        logger.LogError(new InvalidOperationException($"quotes the file: {Secret}"), "Opening {Path} failed.", "View.xaml");
        Assert.Equal(["error Test: Opening View.xaml failed. (System.InvalidOperationException)"], got);
        Assert.Equal(LogLevel.Warning, SubscribedLogSink.Parse(null));
        Assert.Same(NullTelemetrySink.Instance, ((IHostAdapter)new VSCodeHostAdapter()).Telemetry);

        sink.Unsubscribe(this);
        logger.LogError("after");
        Assert.Single(got);
    }

    // The surface host's stderr reaches the IDE's output window only as the host's safe summaries (operation and
    // exception type); an exception's message or stack, which can quote the XAML, stays at debug.
    [Fact]
    public void AHostFailureThatQuotesTheSourceNeverReachesASinkAtWarning()
    {
        var sink = new SubscribedLogSink();
        var got = new List<string>();
        sink.Subscribe(this, Microsoft.Extensions.Logging.LogLevel.Warning, (level, _, message, _) => got.Add($"{SubscribedLogSink.Name(level)} {message}"));
        using var provider = new LogSinkProvider(sink);
        ILogger logger = provider.CreateLogger("WpfNT.Designer.Server.SurfaceHost.SurfaceHostProcess");

        // What HostLog.Write prints for a failed Edit whose exception quotes the document, then the runtime's own output.
        WpfNT.Designer.Server.SurfaceHost.SurfaceHostProcess.RelayHostOutput(logger, WpfNT.Designer.Server.SurfaceHost.HostStderr.SafePrefix + "surface host: Edit failed (XamlParseException)");
        WpfNT.Designer.Server.SurfaceHost.SurfaceHostProcess.RelayHostOutput(logger, $"surface host detail: System.Windows.Markup.XamlParseException: '<Button Content=\"{Secret}\"' is not valid");
        WpfNT.Designer.Server.SurfaceHost.SurfaceHostProcess.RelayHostOutput(logger, $"Unhandled exception. System.InvalidOperationException: {Secret}");

        Assert.Equal(["warning Surface host: surface host: Edit failed (XamlParseException)"], got);
        Assert.DoesNotContain(got, l => l.Contains(Secret, StringComparison.Ordinal));
    }

    // A project that cannot be read is reported at warning by kind and error count only: MSBuild's errors can quote the
    // project file (here an import's value); they go to debug.
    [Fact]
    public async Task AProjectThatCannotBeReadIsReportedWithoutItsErrorsText()
    {
        string project = Path.Combine(dir, "Broken.csproj");
        await File.WriteAllTextAsync(project, $"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <Import Project=\"{Secret}.props\" />\n</Project>\n");
        string file = Path.Combine(dir, "View.xaml");
        await File.WriteAllTextAsync(file, "<Grid xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"/>\n");
        await using TestServer server = await TestServer.StartAsync(project);
        using Peer ide = await Peer.ConnectAsync(server, "vscode");
        await ide.Notify("log/subscribe", "{}");
        using Peer designer = await Peer.ConnectAsync(server);
        int documentId = (await designer.Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""")).GetProperty("documentId").GetInt32();
        Assert.Contains(Secret, server.Server.Hosts.ProjectProblem, StringComparison.Ordinal); // what the designer shows

        // "Reload designer" starts a new surface host, which reads the project again (after the subscription).
        await designer.Request("document/reload", $$$"""{"documentId":{{{documentId}}}}""");
        JsonElement entry = await ide.WaitFor("log/entry", e => e.GetProperty("message").GetString()!.StartsWith("Project code is not loaded", StringComparison.Ordinal));
        Assert.Equal("warning", entry.GetProperty("level").GetString());
        Assert.Matches(@"^Project code is not loaded: the project could not be read \(\d+ errors?\)\.$", entry.GetProperty("message").GetString());
        await designer.Request("document/text", $$$"""{"documentId":{{{documentId}}}}"""); // let any later entry arrive
        while (ide.Received("log/entry"))
        {
            JsonElement later = await ide.WaitFor("log/entry", _ => true);
            Assert.DoesNotContain(Secret, later.ToString(), StringComparison.Ordinal);
        }

        Assert.DoesNotContain(Secret, entry.ToString(), StringComparison.Ordinal);

        // At debug the errors are there, for a person who turned the level up.
        var sink = new SubscribedLogSink();
        var got = new List<string>();
        sink.Subscribe(this, LogLevel.Debug, (level, _, message, _) => got.Add($"{SubscribedLogSink.Name(level)} {message}"));
        using var provider = new LogSinkProvider(sink);
        WpfNT.Designer.Server.SurfaceHost.SurfaceHostManager.ReportProjectUnavailable(provider.CreateLogger("Test"), [$"The imported project \"{Secret}.props\" was not found."]);
        Assert.Equal("warning Project code is not loaded: the project could not be read (1 error).", got[0]);
        Assert.Contains(got.Skip(1), l => l.StartsWith("debug ", StringComparison.Ordinal) && l.Contains(Secret, StringComparison.Ordinal));
    }

    // A connection that does not keep up does not make the server's memory grow: the queue is bounded, and what was
    // dropped is counted and said before the next entry.
    [Fact]
    public async Task ASlowConnectionsQueueIsBoundedAndSaysWhatItDropped()
    {
        var sent = new List<string>();
        var first = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var queue = new LogQueue(4, async m =>
        {
            sent.Add(System.Text.Encoding.UTF8.GetString(m));
            first.TrySetResult();
            await release.Task;
        }, lost => System.Text.Encoding.UTF8.GetBytes($"dropped {lost}"));
        queue.Post("m0"u8.ToArray());
        await first.Task; // m0 is being sent; the queue is empty
        for (int i = 1; i <= 10; i++)
        {
            queue.Post(System.Text.Encoding.UTF8.GetBytes($"m{i}"));
        }

        Assert.Equal(6, queue.Dropped);
        release.SetResult();
        queue.Complete();
        await queue.Sending;
        Assert.Equal(["m0", "dropped 6", "m1", "m2", "m3", "m4"], sent);
    }
}
