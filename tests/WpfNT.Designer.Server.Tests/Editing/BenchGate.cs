// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WpfNT.Designer.Server.Tests.Editing;

/// <summary>
/// The local benchmark regression gate. <c>eng/bench-baseline.json</c> holds one machine's medians by benchmark
/// name. With <c>WPFNT_BENCH_GATE=1</c> on that machine, a benchmark fails when its median is more than 20% slower than the
/// baseline; <c>WPFNT_BENCH_GATE=update</c> rewrites the benchmark's entry. Without the variable, on another machine, or for
/// a benchmark the baseline has no entry for, there is no gate (the benchmark keeps its own ceiling).
/// </summary>
public static class BenchGate
{
    /// <summary>How much slower than the baseline a median may be before the gate fails.</summary>
    public const double Tolerance = 0.20;

    /// <summary>How many times a gated benchmark is measured; the gate compares the median of those medians.</summary>
    public const int Runs = 3;

    public enum GateMode { Off, Check, Update }

    public static GateMode Mode => Environment.GetEnvironmentVariable("WPFNT_BENCH_GATE")?.Trim().ToLowerInvariant() switch
    {
        null or "" => GateMode.Off,
        "1" => GateMode.Check,
        "update" => GateMode.Update,
        string other => throw new InvalidOperationException($"WPFNT_BENCH_GATE is '{other}'; use 1 (check) or update."),
    };

    public static string BaselinePath => Path.Combine(
        typeof(BenchGate).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "RepoRoot").Value!,
        "eng", "bench-baseline.json");

    /// <summary>True when <paramref name="measuredMs"/> is more than <see cref="Tolerance"/> slower than the baseline.</summary>
    public static bool Regressed(double baselineMs, double measuredMs) => measuredMs > baselineMs * (1 + Tolerance);

    /// <summary>
    /// Measures a benchmark (<paramref name="measure"/> returns one run's median in milliseconds) and applies the gate.
    /// Gated or updating, it measures <see cref="Runs"/> times and uses the median; otherwise once. Returns the median, which
    /// the caller still checks against its own ceiling.
    /// </summary>
    public static async Task<double> MeasureAsync(string name, Func<Task<double>> measure, Action<string> log)
    {
        GateMode mode = Mode;
        int runs = mode == GateMode.Off ? 1 : Runs;
        var medians = new List<double>();
        for (int i = 0; i < runs; i++)
        {
            medians.Add(await measure());
        }

        double median = Median(medians);
        string? failure = Apply(BaselinePath, Environment.MachineName, name, median, mode, log);
        Assert.True(failure is null, failure);
        return median;
    }

    /// <summary>The gate against a baseline file: returns a failure message, or null. Logs which way it went and why.</summary>
    public static string? Apply(string baselinePath, string machine, string name, double medianMs, GateMode mode, Action<string> log)
    {
        if (mode == GateMode.Off)
        {
            log($"{name}: {medianMs:0.0} ms; no benchmark gate (WPFNT_BENCH_GATE is not set)");
            return null;
        }

        JsonObject? baseline = File.Exists(baselinePath) ? JsonNode.Parse(File.ReadAllText(baselinePath))?.AsObject() : null;
        string? baselineMachine = baseline?["machine"]?.GetValue<string>();
        if (mode == GateMode.Update)
        {
            // Another machine's numbers mean nothing here: start over rather than keep them next to this machine's.
            if (baseline is null || !string.Equals(baselineMachine, machine, StringComparison.OrdinalIgnoreCase))
            {
                baseline = new JsonObject { ["machine"] = machine, ["benchmarks"] = new JsonObject() };
            }

            JsonObject benchmarks = baseline["benchmarks"] as JsonObject ?? new JsonObject();
            baseline["benchmarks"] = benchmarks;
            benchmarks[name] = new JsonObject { ["medianMs"] = Math.Round(medianMs, 1) };
            string json = baseline.ToJsonString(new JsonSerializerOptions { WriteIndented = true }).ReplaceLineEndings("\n") + "\n";
            File.WriteAllText(baselinePath, json);
            log($"{name}: {medianMs:0.0} ms; wrote the baseline for {machine} to {baselinePath}");
            return null;
        }

        if (baseline is null)
        {
            log($"{name}: {medianMs:0.0} ms; no gate: {baselinePath} does not exist");
            return null;
        }

        if (!string.Equals(baselineMachine, machine, StringComparison.OrdinalIgnoreCase))
        {
            log($"{name}: {medianMs:0.0} ms; no gate: the baseline is for machine '{baselineMachine}', this is '{machine}'");
            return null;
        }

        if (baseline["benchmarks"]?[name]?["medianMs"] is not JsonValue entry)
        {
            log($"{name}: {medianMs:0.0} ms; no gate: the baseline has no entry for this benchmark");
            return null;
        }

        double baselineMs = entry.GetValue<double>();
        log($"{name}: {medianMs:0.0} ms against a baseline of {baselineMs:0.0} ms (gate: {baselineMs * (1 + Tolerance):0.0} ms)");
        return Regressed(baselineMs, medianMs)
            ? $"{name}: the median of {medianMs:0.0} ms is more than {Tolerance * 100:0}% slower than this machine's baseline of {baselineMs:0.0} ms ({baselinePath})."
            : null;
    }

    public static double Median(IReadOnlyCollection<double> values)
    {
        double[] sorted = [.. values.Order()];
        int middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }
}
