// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using WpfNT.Designer.ProtocolTsGen;

// ProtocolTsGen <output.ts> [--check]
//   Writes the TypeScript protocol module; with --check, only compares and exits 1 when the file is out of date.
if (args.Length is < 1 or > 2 || (args.Length == 2 && args[1] != "--check"))
{
    Console.Error.WriteLine("usage: ProtocolTsGen <output.ts> [--check]");
    return 2;
}

string output = Path.GetFullPath(args[0]);
string generated = TsGenerator.Generate();
if (args.Length == 2)
{
    string current = File.Exists(output) ? File.ReadAllText(output) : string.Empty;
    if (current != generated)
    {
        Console.Error.WriteLine($"{output} is out of date. Run: dotnet run --project tools/<Prefix>.Designer.ProtocolTsGen -- {args[0]}");
        return 1;
    }

    Console.WriteLine($"{output} is up to date.");
    return 0;
}

Directory.CreateDirectory(Path.GetDirectoryName(output)!);
File.WriteAllText(output, generated);
Console.WriteLine($"Wrote {output}");
return 0;
