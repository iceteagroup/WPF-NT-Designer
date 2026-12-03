// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Xunit.Abstractions;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// Phase 13's performance pass: the plan's budget is under 100 ms from a drag's commit to the updated frame for a form with
/// 200 controls. This measures it on a real server and surface host and logs the numbers; it fails on a gross regression
/// (a second), since test machines vary, and, with <c>WPFNT_BENCH_GATE=1</c> on the machine of
/// <c>eng/bench-baseline.json</c>, when the median is more than 20% slower than that baseline (<see cref="BenchGate"/>).
/// </summary>
public sealed class PerformanceTests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly string dir = Directory.CreateTempSubdirectory("designer-perf-").FullName;
    private TestServer server = null!;
    private TestClient client = null!;
    private int documentId;
    private int nextId = 100;
    private readonly Stopwatch time = Stopwatch.StartNew();
    private int frames;
    private TimeSpan lastFrameAt;
    private int framesAtMark = -1;
    private TimeSpan firstFrameAfter;
    private int dropMeasurements;

    public async Task InitializeAsync()
    {
        // 200 buttons on a Canvas, 20 columns by 10 rows.
        var xaml = new StringBuilder("""
            <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Width="1600" Height="600" Background="White">

            """);
        for (int i = 0; i < 200; i++)
        {
            xaml.Append(CultureInfo.InvariantCulture, $"    <Button x:Name=\"b{i}\" Canvas.Left=\"{(i % 20) * 80}\" Canvas.Top=\"{(i / 20) * 60}\" Width=\"70\" Height=\"40\" Content=\"B{i}\"/>\n");
        }

        xaml.Append("</Canvas>\n");
        string file = Path.Combine(dir, "Form.xaml");
        await File.WriteAllTextAsync(file, xaml.ToString());
        server = await TestServer.StartAsync();
        client = await server.ConnectAsync();
        await client.InitializeAsync();
        documentId = (await Request("document/open", $$$"""{"path":{{{JsonSerializer.Serialize(file)}}}}""")).GetProperty("documentId").GetInt32();
        await Request("viewport/set", $$$"""{"documentId":{{{documentId}}},"zoom":1,"dpr":1,"scrollX":0,"scrollY":0,"width":1600,"height":600}""");
        await NextFrame(TimeSpan.FromSeconds(30));
    }

    public async Task DisposeAsync()
    {
        client.Dispose();
        await server.DisposeAsync();
        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public async Task ACommitReachesTheNextFrameQuicklyWith200Controls()
    {
        double median = await BenchGate.MeasureAsync("commitToFrame200", MeasureCommitToFrame, output.WriteLine);
        Assert.True(median < 1000, $"Commit to frame took {median:0} ms (median), far over the 100 ms budget.");
    }

    // One run: six attribute-edit commits (drag moves), the median of the last five in milliseconds.
    private async Task<double> MeasureCommitToFrame()
    {
        var times = new List<double>();
        for (int run = 0; run < 6; run++)
        {
            string id = "e" + (run + 1).ToString(CultureInfo.InvariantCulture);
            JsonElement package = await Request("drag/begin", $$$"""{"documentId":{{{documentId}}},"kind":"move","componentIds":["{{{id}}}"],"pointer":{"x":0,"y":0}}""");
            JsonElement bounds = package.GetProperty("preview").GetProperty("bounds");
            double x = bounds.GetProperty("x").GetDouble() + 3;
            double y = bounds.GetProperty("y").GetDouble();
            // The frame may arrive before the commit's response: time to the first frame after sending the commit.
            int before = frames;
            framesAtMark = frames;
            TimeSpan sent = time.Elapsed;
            await Request("drag/commit", $$$"""{"sessionId":"{{{package.GetProperty("sessionId").GetString()}}}","bounds":[{"componentId":"{{{id}}}","bounds":{"x":{{{x}}},"y":{{{y}}},"width":70,"height":40}}]}""");
            if (frames == before)
            {
                await NextFrame(TimeSpan.FromSeconds(10));
            }

            times.Add((firstFrameAfter - sent).TotalMilliseconds);
        }

        // The first commit warms the paths up; the budget is about the steady state.
        double[] steady = [.. times.Skip(1).Order()];
        double median = steady[steady.Length / 2];
        output.WriteLine($"commit to frame, 200 controls: {string.Join(", ", times.Select(t => t.ToString("0", CultureInfo.InvariantCulture)))} ms; median {median:0} ms (budget 100 ms)");
        return median;
    }

    // Phase 16h: dropping a control from the toolbox is a structural edit, applied in place in the live tree.
    [Fact]
    public async Task DroppingAControlReachesTheNextFrameQuicklyWith200Controls()
    {
        double median = await BenchGate.MeasureAsync("dropToFrame200", MeasureDropToFrame, output.WriteLine);
        Assert.True(median < 1000, $"Drop to frame took {median:0} ms (median), far over the 100 ms budget.");
    }

    // One run: six toolbox drops of a Button on the Canvas, the median of the last five in milliseconds; each one is
    // checked to have been applied in place (the reload path is what the attribute benchmark measures).
    private async Task<double> MeasureDropToFrame()
    {
        Assert.True(server.Server.Documents.TryGet(documentId, out WpfNT.Designer.Server.Documents.SurfaceDocument document));
        var times = new List<double>();
        // Gated, the measurement runs several times (BenchGate.Runs): each one drops a little to the right of the last,
        // since a Button dropped exactly on an earlier one draws the same pixels and so sends no frame.
        int shift = 15 * dropMeasurements++;
        for (int run = 0; run < 6; run++)
        {
            int before = frames;
            framesAtMark = frames;
            TimeSpan sent = time.Elapsed;
            await Request("component/add", $$$"""{"documentId":{{{documentId}}},"toolboxItemId":"wpf:Button","parentId":"e0","bounds":{"x":{{{20 + (run * 90) + shift}}},"y":560,"width":0,"height":0}}""");
            if (frames == before)
            {
                await NextFrame(TimeSpan.FromSeconds(10));
            }

            times.Add((firstFrameAfter - sent).TotalMilliseconds);
            Assert.True(document.Host.ReloadedInPlace, $"drop {run} was not applied in place");
        }

        double[] steady = [.. times.Skip(1).Order()];
        double median = steady[steady.Length / 2];
        output.WriteLine($"drop to frame, 200 controls: {string.Join(", ", times.Select(t => t.ToString("0", CultureInfo.InvariantCulture)))} ms; median {median:0} ms (budget 100 ms)");
        return median;
    }

    private async Task<JsonElement> Request(string method, string parameters)
    {
        int id = nextId++;
        await client.SendAsync($$$"""{"jsonrpc":"2.0","id":{{{id}}},"method":"{{{method}}}","params":{{{parameters}}}}""");
        while (true)
        {
            (WebSocketMessageType type, byte[] data) = await client.ReceiveRawAsync(TimeSpan.FromSeconds(60));
            if (type != WebSocketMessageType.Text)
            {
                await Ack(data);
                continue;
            }

            JsonElement message = JsonDocument.Parse(data).RootElement.Clone();
            if (message.TryGetProperty("id", out JsonElement responseId) && responseId.GetInt32() == id)
            {
                return message.TryGetProperty("error", out JsonElement error) ? throw new InvalidOperationException(error.ToString()) : message.GetProperty("result");
            }
        }
    }

    // Waits for the next frame of the document (acknowledged, so the server keeps streaming).
    private async Task NextFrame(TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < timeout)
        {
            (WebSocketMessageType type, byte[] data) = await client.ReceiveRawAsync(timeout - clock.Elapsed);
            if (type != WebSocketMessageType.Text)
            {
                await Ack(data);
                return;
            }
        }

        throw new TimeoutException("No frame arrived.");
    }

    // frame/ack with the frame's sequence number (header: magic, version, flags, documentId, frameSeq).
    private Task Ack(byte[] frame)
    {
        lastFrameAt = time.Elapsed;
        if (frames++ == framesAtMark)
        {
            firstFrameAfter = lastFrameAt;
        }

        return client.SendAsync($$$"""{"jsonrpc":"2.0","method":"frame/ack","params":{"documentId":{{{documentId}}},"seq":{{{BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(12))}}}}}""");
    }
}
