// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.ProtocolTsGen;

namespace WpfNT.Designer.Protocol.Tests;

public sealed class TsGeneratorTests
{
    [Fact]
    public void GeneratedTypeScriptIsUpToDate()
    {
        string path = Path.Combine(Golden.RepoRoot, "shared", "protocol-ts", "src", "protocol.ts");
        Assert.True(
            File.ReadAllText(path) == TsGenerator.Generate(),
            "shared/protocol-ts/src/protocol.ts is out of date. Run: dotnet run --project tools/WpfNT.Designer.ProtocolTsGen -- shared/protocol-ts/src/protocol.ts");
    }

    [Fact]
    public void OutputNamesNoCSharpNamespace()
    {
        // shared/ must be byte-identical across the WinForms and WPF designers.
        string ts = TsGenerator.Generate();
        Assert.DoesNotContain("WpfNT", ts, StringComparison.Ordinal);
        Assert.DoesNotContain("WinFormsNT", ts, StringComparison.Ordinal);
    }
}
