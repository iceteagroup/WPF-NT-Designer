// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json.Nodes;
using static WpfNT.Designer.Server.Tests.Editing.BenchGate;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>The benchmark gate's comparison and baseline handling, without running a benchmark.</summary>
public sealed class BenchGateTests : IDisposable
{
    private readonly string dir = Directory.CreateTempSubdirectory("bench-gate-").FullName;
    private readonly List<string> log = [];

    private string Baseline => Path.Combine(dir, "bench-baseline.json");

    public void Dispose() => Directory.Delete(dir, recursive: true);

    [Fact]
    public void ABaselineOf30MsFailsAt37AndPassesAt35()
    {
        Assert.True(Regressed(30, 37));
        Assert.False(Regressed(30, 35));
        Assert.False(Regressed(30, 36));
    }

    [Fact]
    public void TheGateFailsOnlyAboveTwentyPercentOnTheBaselinesMachine()
    {
        WriteBaseline("perf-box", ("commitToFrame200", 30));

        Assert.NotNull(Apply(Baseline, "perf-box", "commitToFrame200", 37, GateMode.Check, log.Add));
        Assert.Null(Apply(Baseline, "perf-box", "commitToFrame200", 35, GateMode.Check, log.Add));
        // Machine names compare without case (Windows reports them in upper case).
        Assert.NotNull(Apply(Baseline, "PERF-BOX", "commitToFrame200", 37, GateMode.Check, log.Add));
    }

    [Fact]
    public void NoGateOnAnotherMachineForAMissingEntryOrWithoutTheVariable()
    {
        WriteBaseline("perf-box", ("commitToFrame200", 30));

        Assert.Null(Apply(Baseline, "other-box", "commitToFrame200", 500, GateMode.Check, log.Add));
        Assert.Contains("'perf-box', this is 'other-box'", log[^1], StringComparison.Ordinal);
        Assert.Null(Apply(Baseline, "perf-box", "structuralEdit200", 500, GateMode.Check, log.Add));
        Assert.Contains("no entry", log[^1], StringComparison.Ordinal);
        Assert.Null(Apply(Baseline, "perf-box", "commitToFrame200", 500, GateMode.Off, log.Add));
        Assert.Null(Apply(Path.Combine(dir, "missing.json"), "perf-box", "commitToFrame200", 500, GateMode.Check, log.Add));
    }

    [Fact]
    public void UpdateKeepsTheOtherBenchmarksOfTheSameMachine()
    {
        WriteBaseline("perf-box", ("commitToFrame200", 30), ("structuralEdit200", 50));

        Assert.Null(Apply(Baseline, "perf-box", "commitToFrame200", 41.26, GateMode.Update, log.Add));

        JsonNode saved = JsonNode.Parse(File.ReadAllText(Baseline))!;
        Assert.Equal("perf-box", saved["machine"]!.GetValue<string>());
        Assert.Equal(41.3, saved["benchmarks"]!["commitToFrame200"]!["medianMs"]!.GetValue<double>());
        Assert.Equal(50, saved["benchmarks"]!["structuralEdit200"]!["medianMs"]!.GetValue<double>());
        Assert.EndsWith("}\n", File.ReadAllText(Baseline), StringComparison.Ordinal);
    }

    [Fact]
    public void UpdateOnAnotherMachineDropsTheOldMachinesNumbers()
    {
        WriteBaseline("perf-box", ("commitToFrame200", 30), ("structuralEdit200", 50));

        Assert.Null(Apply(Baseline, "new-box", "commitToFrame200", 20, GateMode.Update, log.Add));

        JsonNode saved = JsonNode.Parse(File.ReadAllText(Baseline))!;
        Assert.Equal("new-box", saved["machine"]!.GetValue<string>());
        Assert.Equal(20, saved["benchmarks"]!["commitToFrame200"]!["medianMs"]!.GetValue<double>());
        Assert.Null(saved["benchmarks"]!["structuralEdit200"]);
    }

    [Fact]
    public void TheMedianOfThreeRunsIsTheMiddleOne() => Assert.Equal(31, Median([45, 31, 29]));

    private void WriteBaseline(string machine, params (string Name, double Ms)[] entries)
    {
        var benchmarks = new JsonObject();
        foreach ((string name, double ms) in entries)
        {
            benchmarks[name] = new JsonObject { ["medianMs"] = ms };
        }

        File.WriteAllText(Baseline, new JsonObject { ["machine"] = machine, ["benchmarks"] = benchmarks }.ToJsonString());
    }
}
