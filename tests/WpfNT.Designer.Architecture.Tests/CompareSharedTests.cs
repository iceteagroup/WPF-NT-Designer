// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Diagnostics;
using System.Reflection;

namespace WpfNT.Designer.Architecture.Tests;

/// <summary>
/// <c>eng/compare-shared.sh</c>, run with bash against a copy of this repository's own tracked <c>shared/</c> files
/// in a temporary git working tree, standing in for a winforms-nt-designer clone. Needs bash and git; on Windows that is
/// Git for Windows' bash, found through <c>git --exec-path</c> (never WSL's <c>bash.exe</c>).
/// </summary>
public sealed class CompareSharedTests : IDisposable
{
    private static readonly string RepoRoot = typeof(CompareSharedTests).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(a => a.Key == "RepoRoot").Value!;

    private readonly string copy = Directory.CreateTempSubdirectory("compare-shared-").FullName;

    public CompareSharedTests()
    {
        // The tracked files only, as a clone of the other repository would have them (no node_modules, no dist).
        foreach (string file in Run("git", RepoRoot, "ls-files", "shared", "shared.sha256").Output
                     .Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string target = Path.Combine(copy, file);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(Path.Combine(RepoRoot, file), target);
        }

        Run("git", copy, "init", "-q");
        Run("git", copy, "add", "-A");
    }

    public void Dispose()
    {
        // git makes its object files read-only.
        foreach (string file in Directory.EnumerateFiles(copy, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(copy, recursive: true);
    }

    [Fact]
    public void ACopyOfThisRepositorysSharedHasNoDifference()
    {
        (int exitCode, string output) = Compare();

        Assert.True(exitCode == 0, output);
        Assert.Contains("no difference", output, StringComparison.Ordinal);
        Assert.DoesNotContain("differs:", output, StringComparison.Ordinal);
    }

    [Fact]
    public void OneChangedFileIsReportedByName()
    {
        File.AppendAllText(Path.Combine(copy, "shared", "README.md"), "\nA change on the other side.\n");

        (int exitCode, string output) = Compare();

        Assert.True(exitCode == 1, output);
        Assert.Contains("differs: shared/README.md", output, StringComparison.Ordinal);
        Assert.Contains("shared/ differs (1 files)", output, StringComparison.Ordinal);
    }

    private (int ExitCode, string Output) Compare() =>
        Run(Bash(), RepoRoot, [Path.Combine(RepoRoot, "eng", "compare-shared.sh").Replace('\\', '/'), copy.Replace('\\', '/')], check: false);

    private static string Bash()
    {
        if (!OperatingSystem.IsWindows())
        {
            return "bash";
        }

        // git --exec-path is e.g. C:/Program Files/Git/mingw64/libexec/git-core; bash.exe is in bin/ above it.
        for (DirectoryInfo? dir = new(Run("git", RepoRoot, "--exec-path").Output.Trim()); dir is not null; dir = dir.Parent)
        {
            foreach (string candidate in new[] { Path.Combine(dir.FullName, "bin", "bash.exe"), Path.Combine(dir.FullName, "usr", "bin", "bash.exe") })
            {
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        throw new InvalidOperationException("Git for Windows' bash.exe was not found next to git; eng/compare-shared.sh needs it.");
    }

    private static (int ExitCode, string Output) Run(string fileName, string workingDirectory, params string[] arguments) =>
        Run(fileName, workingDirectory, arguments, check: true);

    private static (int ExitCode, string Output) Run(string fileName, string workingDirectory, string[] arguments, bool check)
    {
        var start = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)!;
        Task<string> error = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        string all = output + error.Result;
        if (check && process.ExitCode != 0)
        {
            throw new InvalidOperationException($"{fileName} {string.Join(' ', arguments)} exited with {process.ExitCode}: {all}");
        }

        return (process.ExitCode, all);
    }
}
