// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Vb = Microsoft.CodeAnalysis.VisualBasic;
using VbSyntax = Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace WpfNT.Designer.Server.Editing;

/// <summary>The result of adding a handler: the edit to the code-behind (null when the handler exists) and its place.</summary>
/// <param name="Edit">The text edit, or null.</param>
/// <param name="NewText">The code-behind text after the edit.</param>
/// <param name="Line">The 1-based line of the handler.</param>
/// <param name="Column">The 1-based column of the handler's name.</param>
internal sealed record HandlerResult(Serialization.Xaml.SourceEdit? Edit, string NewText, int Line, int Column = 1);

/// <summary>
/// Event handler stubs in a XAML document's code-behind (the <c>x:Class</c> partial class): one minimal insertion before
/// the class's end, in the file's indentation and line endings; parameter types are shortened by the file's
/// <c>using</c> directives (Visual Basic: its <c>Imports</c> and the project's). An existing method of the same name
/// is reused. C# (<c>.xaml.cs</c>) and, since Phase 16q, Visual Basic (<c>.xaml.vb</c>).
/// </summary>
internal static class CodeBehind
{
    /// <summary>The code-behind of a XAML file: <c>.xaml.cs</c>, else <c>.xaml.vb</c>; null when there is neither.</summary>
    public static string? PathOf(string xamlPath)
    {
        foreach (string extension in new[] { ".cs", ".vb" })
        {
            if (File.Exists(xamlPath + extension))
            {
                return xamlPath + extension;
            }
        }

        return null;
    }

    /// <summary>Whether a code-behind file is Visual Basic.</summary>
    public static bool IsVisualBasic(string codePath) => codePath.EndsWith(".vb", StringComparison.OrdinalIgnoreCase);

    /// <summary>Adds (or finds) a handler in a C# code-behind.</summary>
    public static HandlerResult AddHandler(string text, string xClass, string handler, IReadOnlyList<string> parameters)
    {
        CompilationUnitSyntax root = CSharpSyntaxTree.ParseText(text).GetCompilationUnitRoot();
        (string ns, string name) = Split(xClass);
        ClassDeclarationSyntax type = FindClass(root, ns, name) ?? throw new EditException($"The code-behind has no class {xClass}.");

        if (type.Members.OfType<MethodDeclarationSyntax>().FirstOrDefault(m => m.Identifier.Text == handler) is { } existing)
        {
            (int line, int column) = Position(existing.Identifier.GetLocation());
            return new HandlerResult(null, text, line, column);
        }

        string nl = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        HashSet<string> usings = [.. root.Usings.Concat(root.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>().SelectMany(n => n.Usings))
            .Where(u => u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None) && u.Name is not null)
            .Select(u => u.Name!.ToString())];
        IEnumerable<string> shortened = parameters.Select(p =>
        {
            (string typeName, string parameter) = SplitParameter(p, usings, ns, visualBasic: false);
            return $"{typeName} {parameter}";
        });

        int closeLine = type.CloseBraceToken.GetLocation().GetLineSpan().StartLinePosition.Line;
        int insertAt = root.SyntaxTree.GetText().Lines[closeLine].Start;
        string classIndent = Indent(text, type.SpanStart);
        string memberIndent = type.Members.Count > 0 ? Indent(text, type.Members[0].SpanStart) : classIndent + "    ";
        var stub = new StringBuilder();
        if (type.Members.Count > 0)
        {
            stub.Append(nl);
        }

        const string Prefix = "private void ";
        stub.Append(memberIndent).Append(Prefix).Append(handler).Append('(').Append(string.Join(", ", shortened)).Append(')').Append(nl)
            .Append(memberIndent).Append('{').Append(nl)
            .Append(memberIndent).Append('}').Append(nl);
        var edit = new Serialization.Xaml.SourceEdit(insertAt, 0, stub.ToString());
        int lineNumber = closeLine + 1 + (type.Members.Count > 0 ? 1 : 0);
        return new HandlerResult(edit, text.Insert(insertAt, edit.NewText), lineNumber, memberIndent.Length + Prefix.Length + 1);
    }

    /// <summary>
    /// Adds (or finds, ignoring case as Visual Basic does) a handler in a Visual Basic code-behind (Phase 16q), as Visual
    /// Studio writes one for WPF: <c>Private Sub ok_Click(sender As Object, e As RoutedEventArgs)</c>, an empty line and
    /// <c>End Sub</c>, wired by the XAML attribute (no <c>Handles</c> clause). The class is found by name; the project's
    /// root namespace is not written in the file.
    /// </summary>
    /// <param name="text">The code-behind's text.</param>
    /// <param name="xClass">The x:Class.</param>
    /// <param name="handler">The method name.</param>
    /// <param name="parameters">The handler's parameters, "FullTypeName name".</param>
    /// <param name="projectImports">The project's imported namespaces (<c>&lt;Import Include&gt;</c> of the .vbproj).</param>
    public static HandlerResult AddVisualBasicHandler(string text, string xClass, string handler, IReadOnlyList<string> parameters, IEnumerable<string> projectImports)
    {
        var root = (VbSyntax.CompilationUnitSyntax)Vb.VisualBasicSyntaxTree.ParseText(text).GetRoot();
        (string ns, string name) = Split(xClass);
        VbSyntax.ClassBlockSyntax type = FindVisualBasicClass(root, ns, name) ?? throw new EditException($"The code-behind has no class {xClass}.");
        if (type.Members.OfType<VbSyntax.MethodBlockSyntax>().FirstOrDefault(m => string.Equals(m.SubOrFunctionStatement.Identifier.ValueText, handler, StringComparison.OrdinalIgnoreCase)) is { } existing)
        {
            (int line, int column) = Position(existing.SubOrFunctionStatement.Identifier.GetLocation());
            return new HandlerResult(null, text, line, column);
        }

        string nl = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        HashSet<string> imports = new(StringComparer.OrdinalIgnoreCase);
        imports.UnionWith(projectImports);
        imports.UnionWith(root.Imports.SelectMany(i => i.ImportsClauses).OfType<VbSyntax.SimpleImportsClauseSyntax>()
            .Where(c => c.Alias is null).Select(c => c.Name.ToString()));
        IEnumerable<string> shortened = parameters.Select(p =>
        {
            (string typeName, string parameter) = SplitParameter(p, imports, ns, visualBasic: true);
            return $"{parameter} As {typeName}";
        });

        int endLine = type.EndClassStatement.GetLocation().GetLineSpan().StartLinePosition.Line;
        int insertAt = root.SyntaxTree.GetText().Lines[endLine].Start;
        string classIndent = Indent(text, type.ClassStatement.SpanStart);
        string memberIndent = type.Members.Count > 0 ? Indent(text, type.Members[0].SpanStart) : classIndent + "    ";
        var stub = new StringBuilder();
        if (type.Members.Count > 0)
        {
            stub.Append(nl);
        }

        const string Prefix = "Private Sub ";
        stub.Append(memberIndent).Append(Prefix).Append(handler).Append('(').Append(string.Join(", ", shortened)).Append(')').Append(nl)
            .Append(nl)
            .Append(memberIndent).Append("End Sub").Append(nl);
        var edit = new Serialization.Xaml.SourceEdit(insertAt, 0, stub.ToString());
        int lineNumber = endLine + 1 + (type.Members.Count > 0 ? 1 : 0);
        return new HandlerResult(edit, text.Insert(insertAt, edit.NewText), lineNumber, memberIndent.Length + Prefix.Length + 1);
    }

    /// <summary>
    /// Where View Code opens (Phase 16q): the handler's name when the class has it, else the class's name; (1, 1) when
    /// the class is not found.
    /// </summary>
    public static (int Line, int Column) Locate(string text, bool visualBasic, string xClass, string? handler)
    {
        (string ns, string name) = Split(xClass);
        if (visualBasic)
        {
            var root = (VbSyntax.CompilationUnitSyntax)Vb.VisualBasicSyntaxTree.ParseText(text).GetRoot();
            if (FindVisualBasicClass(root, ns, name) is not { } type)
            {
                return (1, 1);
            }

            return handler is not null && type.Members.OfType<VbSyntax.MethodBlockSyntax>().FirstOrDefault(m => string.Equals(m.SubOrFunctionStatement.Identifier.ValueText, handler, StringComparison.OrdinalIgnoreCase)) is { } method
                ? Position(method.SubOrFunctionStatement.Identifier.GetLocation())
                : Position(type.ClassStatement.Identifier.GetLocation());
        }

        CompilationUnitSyntax cs = CSharpSyntaxTree.ParseText(text).GetCompilationUnitRoot();
        if (FindClass(cs, ns, name) is not { } csType)
        {
            return (1, 1);
        }

        return handler is not null && csType.Members.OfType<MethodDeclarationSyntax>().FirstOrDefault(m => m.Identifier.Text == handler) is { } csMethod
            ? Position(csMethod.Identifier.GetLocation())
            : Position(csType.Identifier.GetLocation());
    }

    /// <summary>
    /// The handler a Visual Basic code-behind wires to an element's event with a <c>Handles</c> clause:
    /// <c>Handles okButton.Click</c> for the element named okButton, <c>Handles Me.Loaded</c> (or <c>MyBase</c>,
    /// <c>MyClass</c>) for the root. Names ignore case, as VB does. Null when no method of the class handles it.
    /// </summary>
    /// <param name="text">The code-behind's text.</param>
    /// <param name="xClass">The x:Class.</param>
    /// <param name="elementName">The element's x:Name, or null for an element without one.</param>
    /// <param name="isRoot">Whether the element is the document's root (the class itself).</param>
    /// <param name="eventName">The event.</param>
    public static string? HandlesHandler(string text, string xClass, string? elementName, bool isRoot, string eventName)
    {
        (string ns, string name) = Split(xClass);
        var root = (VbSyntax.CompilationUnitSyntax)Vb.VisualBasicSyntaxTree.ParseText(text).GetRoot();
        if (FindVisualBasicClass(root, ns, name) is not { } type)
        {
            return null;
        }

        foreach (VbSyntax.MethodBlockSyntax method in type.Members.OfType<VbSyntax.MethodBlockSyntax>())
        {
            if (method.SubOrFunctionStatement.HandlesClause is not { } handles)
            {
                continue;
            }

            foreach (VbSyntax.HandlesClauseItemSyntax item in handles.Events)
            {
                if (!string.Equals(item.EventMember.Identifier.ValueText, eventName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                bool matches = item.EventContainer switch
                {
                    VbSyntax.KeywordEventContainerSyntax => isRoot,
                    VbSyntax.WithEventsEventContainerSyntax field => elementName is not null && string.Equals(field.Identifier.ValueText, elementName, StringComparison.OrdinalIgnoreCase),
                    _ => false,
                };
                if (matches)
                {
                    return method.SubOrFunctionStatement.Identifier.ValueText;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The Visual Basic code-behind after a designer edit removed or renamed named elements (review of PR 39): a
    /// <c>Handles</c> item naming a removed element goes (the clause too when it was its last item), one naming a renamed
    /// element takes the new name, so the code-behind keeps compiling (a Handles item needs the WithEvents field that the
    /// x:Name makes). Names ignore case, as VB does. Null when nothing changes.
    /// </summary>
    /// <param name="text">The code-behind's text.</param>
    /// <param name="xClass">The x:Class.</param>
    /// <param name="namesBefore">The x:Names of the XAML before the edit.</param>
    /// <param name="namesAfter">The x:Names after it: one name gone and one new is a rename, any other name gone a removal.</param>
    public static string? FollowNames(string text, string xClass, IEnumerable<string> namesBefore, IEnumerable<string> namesAfter)
    {
        var before = new HashSet<string>(namesBefore, StringComparer.OrdinalIgnoreCase);
        var after = new HashSet<string>(namesAfter, StringComparer.OrdinalIgnoreCase);
        string[] gone = [.. before.Where(n => !after.Contains(n))];
        string[] added = [.. after.Where(n => !before.Contains(n))];
        if (gone.Length == 0)
        {
            return null;
        }

        string? renamedTo = gone.Length == 1 && added.Length == 1 ? added[0] : null;
        var goneSet = new HashSet<string>(gone, StringComparer.OrdinalIgnoreCase);
        (string ns, string name) = Split(xClass);
        var root = (VbSyntax.CompilationUnitSyntax)Vb.VisualBasicSyntaxTree.ParseText(text).GetRoot();
        if (FindVisualBasicClass(root, ns, name) is not { } type)
        {
            return null;
        }

        var edits = new List<(int Start, int End, string Text)>();
        foreach (VbSyntax.MethodBlockSyntax method in type.Members.OfType<VbSyntax.MethodBlockSyntax>())
        {
            if (method.SubOrFunctionStatement.HandlesClause is not { } handles)
            {
                continue;
            }

            bool Names(VbSyntax.HandlesClauseItemSyntax item) =>
                item.EventContainer is VbSyntax.WithEventsEventContainerSyntax field && goneSet.Contains(field.Identifier.ValueText);
            if (!handles.Events.Any(Names))
            {
                continue;
            }

            if (renamedTo is not null)
            {
                foreach (VbSyntax.HandlesClauseItemSyntax item in handles.Events.Where(Names))
                {
                    var field = (VbSyntax.WithEventsEventContainerSyntax)item.EventContainer;
                    edits.Add((field.Identifier.SpanStart, field.Identifier.Span.End, renamedTo));
                }

                continue;
            }

            string[] kept = [.. handles.Events.Where(i => !Names(i)).Select(i => i.ToString())];
            edits.Add(kept.Length == 0
                // The whole clause, from the end of what it follows (the parameter list or the As clause).
                ? (handles.GetFirstToken().GetPreviousToken().Span.End, handles.Span.End, "")
                : (handles.Span.Start, handles.Span.End, handles.HandlesKeyword.Text + " " + string.Join(", ", kept)));
        }

        if (edits.Count == 0)
        {
            return null;
        }

        var result = new System.Text.StringBuilder(text);
        foreach ((int start, int end, string replacement) in edits.OrderByDescending(e => e.Start))
        {
            result.Remove(start, end - start).Insert(start, replacement);
        }

        return result.ToString();
    }

    /// <summary>The x:Name (or Name) values of a XAML text.</summary>
    /// <param name="xaml">The XAML.</param>
    public static IEnumerable<string> XamlNames(string xaml) =>
        System.Text.RegularExpressions.Regex.Matches(xaml, @"(?<![\w.:])(?:x:)?Name\s*=\s*""([^""]+)""").Select(m => m.Groups[1].Value);

    /// <summary>
    /// The namespaces a Visual Basic project imports for every file (<c>&lt;Import Include="System.Windows"/&gt;</c>), from
    /// the .vbproj in the code-behind's folder or a folder above it; empty when there is none.
    /// </summary>
    public static IReadOnlyList<string> ProjectImports(string codePath)
    {
        for (DirectoryInfo? dir = new FileInfo(codePath).Directory; dir is not null; dir = dir.Parent)
        {
            FileInfo? project = dir.EnumerateFiles("*.vbproj").FirstOrDefault();
            if (project is null)
            {
                continue;
            }

            try
            {
                return [.. XDocument.Load(project.FullName).Descendants().Where(e => e.Name.LocalName == "Import")
                    .Select(e => e.Attribute("Include")?.Value).OfType<string>()];
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException)
            {
                return [];
            }
        }

        return [];
    }

    private static (string Namespace, string Name) Split(string xClass)
    {
        int dot = xClass.LastIndexOf('.');
        return (dot < 0 ? string.Empty : xClass[..dot], xClass[(dot + 1)..]);
    }

    // "System.Windows.RoutedEventArgs e" (generic arguments in angle brackets: "Ns.Args<System.Double> e") as the
    // language writes it: types shortened when their namespace is imported (or is the class's own), the language's
    // keywords for the built-in types, and VB's "(Of T)" for generics.
    private static (string TypeName, string Parameter) SplitParameter(string p, IReadOnlySet<string> imported, string ns, bool visualBasic)
    {
        int space = p.LastIndexOf(' ');
        return (TypeText(p[..space].Replace('+', '.'), imported, ns, visualBasic), p[(space + 1)..]);
    }

    private static string TypeText(string type, IReadOnlySet<string> imported, string ns, bool visualBasic)
    {
        type = type.Trim();
        int open = type.IndexOf('<', StringComparison.Ordinal);
        if (open > 0 && type.EndsWith('>'))
        {
            var arguments = new List<string>();
            int depth = 0;
            int start = open + 1;
            for (int i = start; i < type.Length - 1; i++)
            {
                depth += type[i] == '<' ? 1 : type[i] == '>' ? -1 : 0;
                if (type[i] == ',' && depth == 0)
                {
                    arguments.Add(type[start..i]);
                    start = i + 1;
                }
            }

            arguments.Add(type[start..^1]);
            string name = TypeText(type[..open], imported, ns, visualBasic);
            string list = string.Join(", ", arguments.Select(a => TypeText(a, imported, ns, visualBasic)));
            return visualBasic ? $"{name}(Of {list})" : $"{name}<{list}>";
        }

        if ((visualBasic ? VisualBasicKeywords : CSharpKeywords).TryGetValue(type, out string? keyword))
        {
            return keyword;
        }

        int lastDot = type.LastIndexOf('.');
        bool shorten = lastDot > 0 && (imported.Contains(type[..lastDot]) || type[..lastDot] == ns);
        return shorten ? type[(lastDot + 1)..] : type;
    }

    private static readonly Dictionary<string, string> CSharpKeywords = new(StringComparer.Ordinal)
    {
        ["object"] = "object", ["System.Object"] = "object", ["System.String"] = "string", ["System.Boolean"] = "bool",
        ["System.Double"] = "double", ["System.Single"] = "float", ["System.Int32"] = "int", ["System.Int64"] = "long",
        ["System.Int16"] = "short", ["System.Byte"] = "byte", ["System.Char"] = "char", ["System.Decimal"] = "decimal",
    };

    private static readonly Dictionary<string, string> VisualBasicKeywords = new(StringComparer.Ordinal)
    {
        ["object"] = "Object", ["System.Object"] = "Object", ["System.String"] = "String", ["System.Boolean"] = "Boolean",
        ["System.Double"] = "Double", ["System.Single"] = "Single", ["System.Int32"] = "Integer", ["System.Int64"] = "Long",
        ["System.Int16"] = "Short", ["System.Byte"] = "Byte", ["System.Char"] = "Char", ["System.Decimal"] = "Decimal",
    };

    private static ClassDeclarationSyntax? FindClass(CompilationUnitSyntax root, string ns, string name) =>
        root.DescendantNodes().OfType<ClassDeclarationSyntax>().FirstOrDefault(c => c.Identifier.Text == name && Namespace(c) == ns);

    // A VB file usually leaves the project's root namespace out: the class's written namespace is a suffix of the x:Class's.
    private static VbSyntax.ClassBlockSyntax? FindVisualBasicClass(VbSyntax.CompilationUnitSyntax root, string ns, string name)
    {
        VbSyntax.ClassBlockSyntax[] named = [.. root.DescendantNodes().OfType<VbSyntax.ClassBlockSyntax>()
            .Where(c => string.Equals(c.ClassStatement.Identifier.ValueText, name, StringComparison.OrdinalIgnoreCase))];
        string Written(SyntaxNode c) => string.Join('.', c.Ancestors().OfType<VbSyntax.NamespaceBlockSyntax>().Reverse().Select(n => n.NamespaceStatement.Name.ToString()));
        return named.FirstOrDefault(c => string.Equals(Written(c), ns, StringComparison.OrdinalIgnoreCase))
            ?? named.FirstOrDefault(c => Written(c) is { Length: > 0 } w && ns.EndsWith("." + w, StringComparison.OrdinalIgnoreCase))
            ?? named.FirstOrDefault(c => Written(c).Length == 0);
    }

    private static (int Line, int Column) Position(Location location)
    {
        LinePosition start = location.GetLineSpan().StartLinePosition;
        return (start.Line + 1, start.Character + 1);
    }

    private static string Namespace(SyntaxNode node) =>
        string.Join('.', node.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(n => n.Name.ToString()));

    private static string Indent(string text, int position)
    {
        int lineStart = text.LastIndexOf('\n', Math.Max(0, position - 1)) + 1;
        int end = lineStart;
        while (end < position && text[end] is ' ' or '\t')
        {
            end++;
        }

        return text[lineStart..end];
    }
}
