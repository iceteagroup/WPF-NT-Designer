// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Reflection;

namespace WpfNT.Designer.Serialization.Tests;

internal static class TestFiles
{
    public static readonly string Root = Path.Combine(
        typeof(TestFiles).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "RepoRoot").Value!,
        "tests", "WpfNT.Designer.Serialization.Tests");

    public static string Corpus => Path.Combine(Root, "Corpus");

    public static IEnumerable<string> CorpusFiles() =>
        Directory.EnumerateFiles(Corpus, "*.xaml", SearchOption.AllDirectories).Order(StringComparer.Ordinal);

    public static string Relative(string path) => Path.GetRelativePath(Corpus, path).Replace('\\', '/');

    public static byte[] Read(string relative) => File.ReadAllBytes(Path.Combine(Corpus, relative));
}
