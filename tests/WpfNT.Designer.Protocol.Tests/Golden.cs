// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Reflection;

namespace WpfNT.Designer.Protocol.Tests;

/// <summary>
/// Golden files. They are compared byte for byte; set WPFNT_UPDATE_GOLDEN=1 to rewrite them after an intended
/// change, then review the diff.
/// </summary>
internal static class Golden
{
    public static readonly string RepoRoot = typeof(Golden).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(a => a.Key == "RepoRoot").Value!;

    public static readonly string Fixtures = Path.Combine(RepoRoot, "shared", "protocol-ts", "fixtures");

    private static bool Update => Environment.GetEnvironmentVariable("WPFNT_UPDATE_GOLDEN") == "1";

    public static void Check(string relativePath, byte[] actual)
    {
        string path = Path.Combine(Fixtures, relativePath);
        if (Update)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, actual);
            return;
        }

        Assert.True(File.Exists(path), $"Golden file {relativePath} is missing. Run the tests with WPFNT_UPDATE_GOLDEN=1 to create it.");
        byte[] expected = File.ReadAllBytes(path);
        Assert.True(
            expected.AsSpan().SequenceEqual(actual),
            $"{relativePath} differs from the golden file. If the change is intended, rerun with WPFNT_UPDATE_GOLDEN=1 and review the diff.\n"
            + $"Expected:\n{System.Text.Encoding.UTF8.GetString(expected)}\nActual:\n{System.Text.Encoding.UTF8.GetString(actual)}");
    }

    public static void Check(string relativePath, string actual) => Check(relativePath, System.Text.Encoding.UTF8.GetBytes(actual));
}
