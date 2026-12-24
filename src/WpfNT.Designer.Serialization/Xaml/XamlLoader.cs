// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xaml;

namespace WpfNT.Designer.Serialization.Xaml;

/// <summary>A problem found while loading a document into live objects.</summary>
/// <param name="Message">A message for people (no file contents).</param>
/// <param name="Element">The element it concerns, if known.</param>
/// <param name="Line">The 1-based line, if known.</param>
/// <param name="Column">The 1-based column, if known.</param>
/// <param name="Exception">The exception code threw, when the problem comes from code (a constructor, a converter).</param>
/// <param name="Code">
/// The kind of problem: <c>xaml-syntax</c> (the text is not XAML), <c>document-load</c> (the document as a whole could
/// not be shown), <c>not-visual</c> (the root is not a visual, such as a ResourceDictionary), <c>element-load</c> (an element is shown as a placeholder), <c>app-resources</c> (App.xaml's
/// resources), <c>design-data</c> (design-time data not applied).
/// </param>
/// <param name="Path">The file it is in when that is another file the document loads (a merged dictionary; Phase 16r), else null.</param>
public sealed record LoadDiagnostic(string Message, XamlElement? Element, int? Line, int? Column, LoadException? Exception = null, string Code = "element-load", string? Path = null);

/// <summary>An exception thrown by code while a document loaded: its type, message and stack, innermost frame first.</summary>
/// <param name="Type">The exception's type name.</param>
/// <param name="Message">The exception's message.</param>
/// <param name="Frames">The stack frames, innermost first (at most 40).</param>
public sealed record LoadException(string Type, string Message, IReadOnlyList<LoadFrame> Frames)
{
    private const int MaxFrames = 40;

    // Assemblies that are not the user's code: the runtime, WPF NT and the designer.
    private static readonly string[] FrameworkPrefixes =
    [
        "System", "Microsoft.", "mscorlib", "netstandard", "WindowsBase", "PresentationCore", "PresentationFramework",
        "PresentationUI", "ReachFramework", "UIAutomation", "DirectWriteForwarder", "Accessibility", "WpfNt", "WpfNT.Designer",
    ];

    /// <summary>
    /// The exception code threw behind a load failure, or null when the failure is the XAML's own (a syntax error, an
    /// unknown type): XAML and reflection wrappers are unwrapped to the exception that was thrown.
    /// </summary>
    public static LoadException? From(Exception e)
    {
        Exception thrown = e;
        while (thrown.InnerException is { } inner && thrown is System.Reflection.TargetInvocationException or XamlException or TypeInitializationException)
        {
            thrown = inner;
        }

        if (thrown == e && e is XamlException)
        {
            return null;
        }

        var frames = new List<LoadFrame>();
        foreach (System.Diagnostics.StackFrame frame in new System.Diagnostics.StackTrace(thrown, fNeedFileInfo: true).GetFrames())
        {
            if (frames.Count == MaxFrames)
            {
                break;
            }

            System.Reflection.MethodBase? method = frame.GetMethod();
            if (method is null)
            {
                continue;
            }

            string? assembly = method.DeclaringType?.Assembly.GetName().Name ?? method.Module.Assembly.GetName().Name;
            bool user = assembly is not null && !FrameworkPrefixes.Any(p => assembly.StartsWith(p, StringComparison.Ordinal));
            string? path = frame.GetFileName();
            int line = frame.GetFileLineNumber();
            int column = frame.GetFileColumnNumber();
            frames.Add(new LoadFrame(
                $"{method.DeclaringType?.FullName ?? "?"}.{method.Name}",
                user,
                string.IsNullOrEmpty(path) ? null : path,
                line > 0 ? line : null,
                column > 0 ? column : null));
        }

        return new LoadException(thrown.GetType().FullName ?? thrown.GetType().Name, thrown.Message, frames);
    }
}

/// <summary>A stack frame of a <see cref="LoadException"/>.</summary>
/// <param name="Method">The method, as Namespace.Type.Method.</param>
/// <param name="User">Whether the frame is in the user's code (not the runtime's, WPF NT's or the designer's).</param>
/// <param name="Path">The source file, when debug symbols are available.</param>
/// <param name="Line">The 1-based line, when known.</param>
/// <param name="Column">The 1-based column, when known.</param>
public sealed record LoadFrame(string Method, bool User, string? Path, int? Line, int? Column);

/// <summary>The live tree of a document and the map back to its nodes.</summary>
public sealed class LoadResult
{
    internal LoadResult(FrameworkElement root, object rootInstance, IReadOnlyDictionary<object, XamlElement> nodes, IReadOnlyList<LoadDiagnostic> diagnostics)
    {
        Root = root;
        RootInstance = rootInstance;
        Nodes = nodes;
        Diagnostics = diagnostics;
    }

    /// <summary>Gets the element to put on the design surface (for a Window: the designer's frame showing its content).</summary>
    public FrameworkElement Root { get; }

    /// <summary>Gets the object created for the document's root element (for a Window: the Window itself).</summary>
    public object RootInstance { get; }

    /// <summary>Gets the node each created object came from (by reference).</summary>
    public IReadOnlyDictionary<object, XamlElement> Nodes { get; }

    /// <summary>Gets the problems found; elements that failed are shown as placeholders.</summary>
    public IReadOnlyList<LoadDiagnostic> Diagnostics { get; }

    /// <summary>
    /// The same live tree with another map back to the nodes: after the tree was changed in place to show another
    /// document (the designer's structural edits in place, Phase 16h).
    /// </summary>
    public LoadResult WithNodes(IReadOnlyDictionary<object, XamlElement> nodes) => new(Root, RootInstance, nodes, Diagnostics);
}

/// <summary>
/// Builds the live object tree of a <see cref="XamlDocument"/> with WPF NT's XAML stack, for the design surface:
/// <list type="bullet">
/// <item><c>x:Class</c> and event handlers are skipped, so the root is created as its base type and code-behind never runs;
/// an implicit style for that base type is not applied to it, as at run time;</item>
/// <item><c>mc:Ignorable</c> namespaces (such as <c>d:</c>) are ignored by the reader; <c>d:DesignWidth</c>/<c>d:DesignHeight</c> size the root;</item>
/// <item>a <c>Window</c> root is shown inside a frame the designer owns, since a Window cannot be a child;</item>
/// <item>an element that fails to load is replaced by an error placeholder with a diagnostic, and loading goes on.</item>
/// </list>
/// The document itself is never changed. Call on the UI thread.
/// </summary>
public static partial class XamlLoader
{
    /// <summary>The design-time namespace (<c>d:</c>).</summary>
    public const string DesignNamespace = "http://schemas.microsoft.com/expression/blend/2008";

    private const int MaxPlaceholders = 64;
    private const string Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    /// <summary>
    /// Loads a file. A file that is not well-formed or not valid text still gives a result: a placeholder root and
    /// an error diagnostic, so the designer can show what is wrong.
    /// </summary>
    /// <param name="bytes">The file's bytes.</param>
    /// <param name="path">The file's path: relative URIs (merged dictionary sources, images) resolve against it.</param>
    /// <returns>
    /// The document and what it shows. A document whose root inherits elements is extended with those it does not mention
    /// (<see cref="WithInheritedElements"/>).
    /// </returns>
    public static (XamlDocument? Document, LoadResult Result) LoadFile(byte[] bytes, string? path = null)
    {
        XamlDocument document;
        try
        {
            document = XamlDocument.Load(bytes);
        }
        catch (XamlSyntaxException e)
        {
            FrameworkElement placeholder = Placeholder("XAML", e.Message);
            return (null, new LoadResult(placeholder, placeholder, new Dictionary<object, XamlElement>(ReferenceEqualityComparer.Instance), [new LoadDiagnostic(e.Message, null, e.Line, e.Column, Code: "xaml-syntax")]));
        }
        catch (System.Text.DecoderFallbackException)
        {
            const string message = "The file is not valid UTF-8 or UTF-16 text.";
            FrameworkElement placeholder = Placeholder("XAML", message);
            return (null, new LoadResult(placeholder, placeholder, new Dictionary<object, XamlElement>(ReferenceEqualityComparer.Instance), [new LoadDiagnostic(message, null, null, null, Code: "xaml-syntax")]));
        }

        Uri? baseUri = path is null ? null : new Uri(Path.GetFullPath(path));
        document = WithInheritedElements(document, baseUri);
        return (document, Load(document, baseUri));
    }

    /// <summary>
    /// Loads the <c>Application.Resources</c> of an application definition (App.xaml) as a resource dictionary,
    /// without creating the application class or running its code. Relative <c>Source</c> URIs of merged
    /// dictionaries resolve against the file. Returns null and a diagnostic when it cannot be loaded.
    /// </summary>
    public static (ResourceDictionary? Resources, LoadDiagnostic? Problem) LoadApplicationResources(string path)
    {
        XamlDocument document;
        try
        {
            document = XamlDocument.Load(File.ReadAllBytes(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or XamlSyntaxException or System.Text.DecoderFallbackException)
        {
            return (null, new LoadDiagnostic($"The resources of {Path.GetFileName(path)} could not be loaded: {Describe(e)}", null, null, null, LoadException.From(e), "app-resources"));
        }

        return LoadApplicationResources(document, path);
    }

    /// <summary>
    /// Loads the <c>Application.Resources</c> of an application definition from its text (an edited App.xaml, for the
    /// template preview of Phase 15h); relative URIs resolve against <paramref name="path"/>.
    /// </summary>
    public static (ResourceDictionary? Resources, LoadDiagnostic? Problem) LoadApplicationResources(XamlDocument document, string path)
    {
        try
        {
            if (document.Root.LocalName != "Application")
            {
                return (null, new LoadDiagnostic($"{Path.GetFileName(path)} is not an Application definition.", document.Root, 1, 1, Code: "app-resources"));
            }

            XamlElement? resources = document.Root.Elements.FirstOrDefault(e => e.LocalName == "Application.Resources");
            if (resources is null)
            {
                return (new ResourceDictionary(), null);
            }

            // The root's namespace declarations, so the resources can be read on their own. A clr-namespace without an
            // assembly names the project's own (Phase 16g), as in the project's build: the reader here has no local
            // assembly, so it is written out.
            string namespaces = string.Concat(document.Root.Attributes
                .Where(a => a.Name == "xmlns" || a.Name.StartsWith("xmlns:", StringComparison.Ordinal))
                .Select(a => $" {a.Name}=\"{XamlEditor.EscapeAttribute(WithLocalAssembly(a.Value, LocalAssemblyFor(path)), '"')}\""));
            XamlElement[] content = resources.Elements.ToArray();
            string xaml;
            if (content is [{ LocalName: "ResourceDictionary" } single])
            {
                string text = document.Text.Substring(single.Span.Start, single.Span.Length);
                int nameEnd = single.NameSpan.End - single.Span.Start;
                xaml = text[..nameEnd] + namespaces + text[nameEnd..];
            }
            else
            {
                int start = resources.StartTag.End;
                int end = resources.EndTag?.Start ?? start;
                xaml = $"<ResourceDictionary{namespaces}>{document.Text[start..end]}</ResourceDictionary>";
            }

            if (RefusedMarkup(xaml, path) is [{ } refusal, ..])
            {
                return (null, new LoadDiagnostic($"The resources of {Path.GetFileName(path)} were not loaded: {refusal.Message}", resources, null, null, Code: "app-resources"));
            }

            EnsureLooseXamlChecked();
            var context = new System.Windows.Markup.ParserContext { BaseUri = new Uri(Path.GetFullPath(path)) };
            using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(xaml));
            object loaded = System.Windows.Markup.XamlReader.Load(stream, context);
            return loaded is ResourceDictionary dictionary
                ? (dictionary, null)
                : (null, new LoadDiagnostic("Application.Resources is not a resource dictionary.", resources, null, null, Code: "app-resources"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or XamlSyntaxException or XamlException
            or System.Windows.Markup.XamlParseException or InvalidOperationException or ArgumentException or System.Text.DecoderFallbackException)
        {
            return (null, new LoadDiagnostic($"The resources of {Path.GetFileName(path)} could not be loaded: {Describe(e)}", null, null, null, LoadException.From(e), "app-resources"));
        }
    }

    private static System.Reflection.Assembly? localAssembly;
    private static string? localFolder;

    /// <summary>
    /// Sets the project's assembly and folder (Phase 16g): in the project's XAML files (those under its folder), a
    /// <c>clr-namespace</c> without an assembly, or with an empty <c>;assembly=</c>, names the project's assembly, as
    /// in the project's own build. Files elsewhere (a referenced project's) keep their mappings. Set once by the surface
    /// host after it loaded the project.
    /// </summary>
    /// <param name="assembly">The project's assembly, or null outside a project.</param>
    /// <param name="projectFolder">The project's folder.</param>
    public static void SetLocalAssembly(System.Reflection.Assembly? assembly, string? projectFolder)
    {
        localAssembly = assembly;
        localFolder = projectFolder is null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectFolder)) + Path.DirectorySeparatorChar;
        if (assembly is not null && localFolder is not null)
        {
            RegisterLocalXamlPrefix(localFolder); // merged dictionaries and other loose XAML of the project
        }
    }

    /// <summary>The project's assembly when the file is the project's own (see <see cref="SetLocalAssembly"/>), else null.</summary>
    /// <param name="path">The XAML file.</param>
    public static System.Reflection.Assembly? LocalAssemblyFor(string? path) =>
        localAssembly is not null && localFolder is not null && path is not null
            && Path.GetFullPath(path).StartsWith(localFolder, PathRules.Comparison)
            ? localAssembly
            : null;

    /// <summary>A clr-namespace mapping without an assembly (or with an empty one), with the project's assembly written out.</summary>
    /// <param name="ns">The XAML namespace.</param>
    /// <param name="local">The project's assembly, or null (the namespace is returned as it is).</param>
    public static string WithLocalAssembly(string ns, System.Reflection.Assembly? local)
    {
        if (local is null || !ns.StartsWith("clr-namespace:", StringComparison.Ordinal))
        {
            return ns;
        }

        int assembly = ns.IndexOf(";assembly=", StringComparison.Ordinal);
        string name = local.GetName().Name!;
        return assembly < 0 ? $"{ns};assembly={name}"
            : ns[(assembly + ";assembly=".Length)..].Trim().Length == 0 ? $"{ns[..assembly]};assembly={name}"
            : ns;
    }

    /// <summary>Loads a document.</summary>
    /// <param name="document">The document.</param>
    /// <param name="baseUri">The document's location, for relative URIs; null when it has none.</param>
    public static LoadResult Load(XamlDocument document, Uri? baseUri = null)
    {
        var diagnostics = new List<LoadDiagnostic>();
        if (document.Root.LocalName == "Application" && document.Root.NamespaceUri == "http://schemas.microsoft.com/winfx/2006/xaml/presentation")
        {
            // App.xaml: the designer never creates an Application (there is one per process, and it would run the
            // application's code); it reads Application.Resources, like a resource dictionary (Phase 15h).
            ResourceDictionary? resources = baseUri is { IsFile: true } ? LoadApplicationResources(document, baseUri.LocalPath).Resources : null;
            diagnostics.Add(new LoadDiagnostic("The root is an Application, which cannot be shown on the design surface.", document.Root, null, null, Code: "not-visual"));
            FrameworkElement application = Placeholder(document.Root.Name, "Application is not a visual element.");
            return new LoadResult(application, (object?)resources ?? application, new Dictionary<object, XamlElement>(ReferenceEqualityComparer.Instance) { [application] = document.Root }, diagnostics);
        }

        var replaced = new Dictionary<XamlElement, string>(); // element → error message, shown as placeholders
        EnsureLooseXamlChecked();
        var refusedElements = new HashSet<XamlElement>();
        int[] documentOffsets = LineOffsets(document.Text);
        foreach (MarkupRefusal refusal in RefusedMarkup(document.Text, baseUri is { IsFile: true } ? baseUri.LocalPath : null))
        {
            // Markup that would run code the designer does not run: a placeholder that says why, never the object.
            if (ElementAt(document, Offset(documentOffsets, refusal.Line, refusal.Column)) is { } refused)
            {
                replaced.TryAdd(refused, $"{refused.Name} was not created: {refusal.Message}");
                refusedElements.Add(refused);
            }
        }

        var thrown = new Dictionary<XamlElement, LoadException>(); // element → what its code threw
        IReadOnlyList<DesignOverride> overrides = DesignOverrides(document, LocalAssemblyFor(baseUri is { IsFile: true } ? baseUri.LocalPath : null)); // d:Text and the like (Phase 16p)
        var withoutOverrides = new HashSet<XamlElement>(); // elements whose d: values made them fail: loaded without
        var overrideWarnings = new Dictionary<XamlElement, LoadDiagnostic>(); // their warnings, dropped if they fail anyway
        for (int attempt = 0; attempt <= MaxPlaceholders + overrides.Count; attempt++)
        {
            string text = LoadText(document, replaced, overrides, withoutOverrides, refusedElements);
            var nodes = new Dictionary<object, XamlElement>(ReferenceEqualityComparer.Instance);
            int[] offsets = LineOffsets(text);
            XamlElement? current = null;
            try
            {
                object instance = Build(document, text, offsets, replaced, nodes, baseUri, e => current = e, diagnostics);
                FrameworkElement root = Present(document, instance, nodes, diagnostics, baseUri);
                foreach ((XamlElement element, string message) in replaced)
                {
                    (int line, int column) = document.Position(element.Span.Start);
                    diagnostics.Insert(0, new LoadDiagnostic(message, element, line, column, thrown.GetValueOrDefault(element)));
                }

                return new LoadResult(root, instance, nodes, diagnostics);
            }
            catch (Exception e) when (e is XamlException or InvalidOperationException or ArgumentException or NotSupportedException or FormatException
                or InvalidCastException or NullReferenceException or System.Reflection.TargetInvocationException or MissingMemberException
                || IsMissingResource(e))
            {
                XamlElement? failed = ObjectElement(current) ?? document.Root;
                if ((NestedFile(e, baseUri) is { } nested ? nested with { Message = $"{System.IO.Path.GetFileName(nested.Path)} could not be loaded: {nested.Message}" } : MergedDictionaryProblem(document, failed, baseUri)) is { } inFile)
                {
                    // Another file the document loads failed (a merged dictionary's Source; Phase 16r), or does not
                    // exist: as in WPF the document does not load, and the problem is reported in that file, at
                    // its line, or at the Source that names the missing file.
                    diagnostics.Add(new LoadDiagnostic(inFile.Message, document.Root, inFile.Line, inFile.Column, LoadException.From(e), "document-load", inFile.Path));
                    FrameworkElement failedRoot = Placeholder(document.Root.Name, Describe(e));
                    return new LoadResult(failedRoot, failedRoot, new Dictionary<object, XamlElement>(ReferenceEqualityComparer.Instance) { [failedRoot] = document.Root }, diagnostics);
                }

                if (!withoutOverrides.Contains(failed) && overrides.Any(o => o.Element == failed))
                {
                    // A design-time value that does not fit (a bad value, a property also set as content): the element
                    // loads with its real values, and the problem is reported.
                    withoutOverrides.Add(failed);
                    (int line, int column) = document.Position(failed.Span.Start);
                    LoadException? overrideException = LoadException.From(e);
                    var warning = new LoadDiagnostic(
                        $"The design-time values of {failed.Name} were not applied: {(overrideException is null ? Describe(e) : overrideException.Message)}",
                        failed, line, column, overrideException, "design-data");
                    diagnostics.Add(warning);
                    overrideWarnings[failed] = warning;
                    continue;
                }

                if (overrideWarnings.Remove(failed, out LoadDiagnostic? misleading))
                {
                    // It fails without its d: values too: the placeholder's message says why, not the d: values.
                    diagnostics.Remove(misleading);
                }

                while (failed is not null && replaced.ContainsKey(failed))
                {
                    // The placeholder itself does not fit here (for example inside Grid.RowDefinitions): go up.
                    failed = ObjectElement(failed.Parent);
                }

                if (failed is null || failed == document.Root)
                {
                    (int line, int column) = document.Position(document.Root.Span.Start);
                    LoadException? rootException = LoadException.From(e);
                    // What failed first says more than the placeholder that did not fit after it (a missing resource's key).
                    string first = replaced.Count > 0 ? $" It started with: {replaced.Values.First()}" : string.Empty;
                    diagnostics.Add(new LoadDiagnostic($"The document could not be loaded: {(rootException is null ? Describe(e) : rootException.Message)}{first}", document.Root, line, column, rootException, "document-load"));
                    FrameworkElement placeholder = Placeholder(document.Root.Name, Describe(e));
                    return new LoadResult(placeholder, placeholder, new Dictionary<object, XamlElement>(ReferenceEqualityComparer.Instance) { [placeholder] = document.Root }, diagnostics);
                }

                // When code threw, its message says what is wrong; XAML's wrapper only says that it threw.
                LoadException? exception = LoadException.From(e);
                // A name used twice fails with a message that does not say so: the duplicate's own message instead.
                replaced[failed] = DuplicateName(document, failed) is { } duplicate
                    ? $"{failed.Name} could not be loaded: {duplicate}"
                    : $"{failed.Name} could not be loaded: {(exception is null ? Describe(e) : exception.Message)}";

                if (exception is not null)
                {
                    thrown[failed] = exception;
                }
            }
        }

        throw new InvalidOperationException("Too many elements failed to load.");
    }

    /// <summary>
    /// The other XAML file a load failed in (Phase 16r): the innermost XAML exception whose base URI is a file other than
    /// the document, such as a merged dictionary's Source; its line and column, and its message.
    /// </summary>
    internal static (string Path, int? Line, int? Column, string Message)? NestedFile(Exception e, Uri? document)
    {
        (string, int?, int?, string)? found = null;
        for (Exception? at = e; at is not null; at = at.InnerException)
        {
            if (at is System.Windows.Markup.XamlParseException { BaseUri: { IsFile: true } uri } parse
                && (document is null || !string.Equals(System.IO.Path.GetFullPath(uri.LocalPath), System.IO.Path.GetFullPath(document.LocalPath), WpfNT.Designer.Serialization.Xaml.PathRules.Comparison)))
            {
                found = (uri.LocalPath, parse.LineNumber > 0 ? parse.LineNumber : null, parse.LinePosition > 0 ? parse.LinePosition : null, Describe(parse));
            }
        }

        return found;
    }

    /// <summary>
    /// When the element a load failed on is a merged dictionary (<c>&lt;ResourceDictionary Source="…"/&gt;</c>, a file next
    /// to the document) or holds one, the first such dictionary that does not load on its own (Phase 16r): its path, and
    /// the line and message of its problem. WPF's object writer reports such a failure on the document's own elements,
    /// without the file. A dictionary whose file does not exist is reported at its Source in the document, with the
    /// file it looked for. Failures of other elements are left to the usual placeholders.
    /// </summary>
    internal static (string Path, int? Line, int? Column, string Message)? MergedDictionaryProblem(XamlDocument document, XamlElement failed, Uri? baseUri)
    {
        if (baseUri is not { IsFile: true } || failed.LocalName != "ResourceDictionary")
        {
            return null;
        }

        IEnumerable<XamlElement> Dictionaries(XamlElement e) =>
            e.Elements.SelectMany(c => c.IsPropertyElement ? c.Elements : [c]).SelectMany(c => (IEnumerable<XamlElement>)[c, .. Dictionaries(c)]);

        foreach (XamlElement element in Dictionaries(failed).Prepend(failed).Where(e => e.LocalName == "ResourceDictionary" && e.Attribute("Source") is not null))
        {
            XamlAttribute sourceAttribute = element.Attribute("Source")!;
            string source = sourceAttribute.Value;
            if (source.Contains(';', StringComparison.Ordinal) || !Uri.TryCreate(baseUri, source, out Uri? file) || !file.IsFile)
            {
                continue; // pack URIs into other assemblies are reported by the document's own load
            }

            if (!File.Exists(file.LocalPath))
            {
                // Loaded, the dictionary became a placeholder, which failed in turn ("Missing key value on 'Border'
                // object") at the document's root: the missing file came last, if at all.
                (int line, int column) = document.Position(sourceAttribute.NameSpan.Start);
                return (baseUri.LocalPath, line, column, $"{source} could not be loaded: the file {file.LocalPath} does not exist.");
            }

            try
            {
                using Stream stream = OpenXaml(file.LocalPath);
                System.Windows.Markup.XamlReader.Load(stream, new System.Windows.Markup.ParserContext { BaseUri = file });
            }
            catch (Exception e) when (e is XamlException or System.Windows.Markup.XamlParseException or InvalidOperationException or ArgumentException or NotSupportedException or FormatException or IOException)
            {
                (string Path, int? Line, int? Column, string Message) found = NestedFile(e, baseUri) ?? (file.LocalPath, null, null, Describe(e));
                return found with { Message = $"{System.IO.Path.GetFileName(found.Path)} could not be loaded: {found.Message}" };
            }
        }

        return null;
    }

    /// <summary>
    /// Whether an exception is WPF NT's report of a StaticResource it cannot find (Phase 16s): a plain
    /// <see cref="Exception"/> (WPF throws a XamlParseException) thrown in WPF NT's own StaticResourceExtension. Only that
    /// one is a load problem; any other plain Exception still escapes, as before.
    /// </summary>
    private static bool IsMissingResource(Exception e) =>
        e.GetType() == typeof(Exception) && e.TargetSite?.DeclaringType?.Assembly == typeof(System.Windows.StaticResourceExtension).Assembly;

    private static object Build(XamlDocument document, string text, int[] offsets, IReadOnlyDictionary<XamlElement, string> replaced,
        Dictionary<object, XamlElement> nodes, Uri? baseUri, Action<XamlElement?> setCurrent, List<LoadDiagnostic> diagnostics)
    {
        XamlSchemaContext schema = System.Windows.Markup.XamlReader.GetWpfSchemaContext();
        using var textReader = new StringReader(text);
        using var reader = new XamlXmlReader(textReader, schema, new XamlXmlReaderSettings { ProvideLineInfo = true, BaseUri = baseUri, LocalAssembly = LocalAssemblyFor(baseUri is { IsFile: true } ? baseUri.LocalPath : null) });
        var lineInfo = (IXamlLineInfo)reader;

        // Placeholders shift offsets in the loaded text; map them back by element order instead (document order
        // of start tags is unchanged, placeholders only drop descendants).
        XamlDocument loaded = text == document.Text ? document : XamlDocument.Parse(text);
        XamlElement[] originals = OriginalsFor(document, loaded, replaced);

        XamlElement? OriginalAt(int line, int position) => ElementAt(loaded, Offset(offsets, line, position)) is { } element ? originals[element.Index] : null;

        if (document.Inherited.Count > 0)
        {
            return BuildInherited(reader, schema, document, OriginalAt, nodes, baseUri, setCurrent, diagnostics);
        }

        XamlElement? pending = null;
        var settings = new XamlObjectWriterSettings
        {
            SourceBamlUri = baseUri,
            AfterBeginInitHandler = (_, e) =>
            {
                if (pending is not null && e.Instance is not null)
                {
                    nodes[e.Instance] = pending;
                    if (pending == document.Root && e.Instance is FrameworkElement root && HasClass(pending))
                    {
                        // At run time the root is its x:Class, and an implicit style matches the exact type: one for
                        // the base type created here does not apply. A null Style turns the lookup off, as in WPF; the
                        // theme's style stays, and a Style the document sets comes after this and wins.
                        root.Style = null;
                    }
                }
            },
        };
        // Not disposed when a node fails: disposing a writer closes the objects still open, which throws again ("Missing
        // CurrentObject before EndObject") and that exception hid the one that said what is wrong.
        var writer = new XamlObjectWriter(schema, settings);
        var lineConsumer = (IXamlLineInfoConsumer)writer;
        int skipDepth = 0;
        while (reader.Read())
        {
            if (skipDepth > 0)
            {
                skipDepth += reader.NodeType switch
                {
                    XamlNodeType.StartMember or XamlNodeType.StartObject or XamlNodeType.GetObject => 1,
                    XamlNodeType.EndMember or XamlNodeType.EndObject => -1,
                    _ => 0,
                };
                continue;
            }

            if (reader.NodeType == XamlNodeType.StartMember && Skip(reader.Member))
            {
                skipDepth = 1;
                continue;
            }

            if (reader.NodeType == XamlNodeType.StartObject && lineInfo.HasLineInfo)
            {
                pending = OriginalAt(lineInfo.LineNumber, lineInfo.LinePosition);
                setCurrent(pending);
            }

            if (lineInfo.HasLineInfo)
            {
                lineConsumer.SetLineInfo(lineInfo.LineNumber, lineInfo.LinePosition);
            }

            writer.WriteNode(reader);
        }

        object? result = writer.Result;
        writer.Close();
        return result ?? throw new InvalidOperationException("The document produced no object.");
    }

    // x:Class (and its modifiers) and event handlers need the code-behind, which the designer never runs.
    private static bool Skip(XamlMember member) =>
        member.IsEvent
        || member == XamlLanguage.Class || member == XamlLanguage.ClassModifier || member == XamlLanguage.Subclass
        || member == XamlLanguage.Code || member == XamlLanguage.FieldModifier;

    // Whether an element has an x:Class, whatever the prefix.
    private static bool HasClass(XamlElement element) => element.Attributes.Any(a =>
        a.Name.IndexOf(':', StringComparison.Ordinal) is > 0 and var colon && a.Name[(colon + 1)..] == "Class"
        && NamespaceOf(element, a.Name[..colon]) == XamlLanguage.Xaml2006Namespace);

    private static FrameworkElement Present(XamlDocument document, object instance, Dictionary<object, XamlElement> nodes, List<LoadDiagnostic> diagnostics, Uri? baseUri)
    {
        FrameworkElement root;
        if (instance is Window window)
        {
            // A Window cannot be a child: show its content in a frame the designer draws (Phase 16p).
            root = WindowFrame(window);
            nodes[root] = document.Root;
        }
        else if (instance is Page page)
        {
            // A Page's parent can only be a Window or a Frame: its content is shown in a page area the
            // designer draws, as Visual Studio shows a page.
            root = PageFrame(page);
            nodes[root] = document.Root;
        }
        else if (instance is FrameworkElement element)
        {
            root = element;
        }
        else
        {
            diagnostics.Add(new LoadDiagnostic($"The root is a {instance.GetType().Name}, which cannot be shown on the design surface.", document.Root, null, null, Code: "not-visual"));
            root = Placeholder(document.Root.Name, $"{instance.GetType().Name} is not a visual element.");
            nodes[root] = document.Root;
        }

        // d:DesignWidth / d:DesignHeight size the root when it has no size of its own.
        if (double.IsNaN(root.Width) && DesignValue(document.Root, "DesignWidth") is double width)
        {
            root.Width = width;
        }

        if (double.IsNaN(root.Height) && DesignValue(document.Root, "DesignHeight") is double height)
        {
            root.Height = height;
        }

        ApplyDesignData(nodes, diagnostics, baseUri);
        ApplyDesignTimeValues(nodes, diagnostics, baseUri);
        ApplyDesignHidden(nodes, document.Root);
        return root;
    }

    /// <summary>
    /// Whether an element sets a design-time flag to true (<c>d:IsHidden="True"</c>, <c>d:IsLocked="True"</c>; Phase
    /// 16m): an attribute of that name in the design-time namespace, whatever its prefix.
    /// </summary>
    /// <param name="element">The element.</param>
    /// <param name="name">The flag's local name: IsHidden or IsLocked.</param>
    /// <returns>True when the flag is set to True on the element itself.</returns>
    public static bool IsDesignFlagSet(XamlElement element, string name)
    {
        ArgumentNullException.ThrowIfNull(element);
        return DesignFlagAttribute(element, name) is { } a && bool.TryParse(a.Value.Trim(), out bool on) && on;
    }

    /// <summary>Whether an element or one of its ancestors sets a design-time flag (a hidden panel hides its children).</summary>
    /// <param name="element">The element.</param>
    /// <param name="name">The flag's local name: IsHidden or IsLocked.</param>
    /// <returns>True when the element or an ancestor sets the flag.</returns>
    public static bool IsDesignFlagInherited(XamlElement element, string name)
    {
        for (XamlElement? e = element; e is not null; e = e.Parent)
        {
            if (IsDesignFlagSet(e, name))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The attribute of a design-time flag on an element (any prefix bound to the design namespace), or null.</summary>
    /// <param name="element">The element.</param>
    /// <param name="name">The flag's local name.</param>
    /// <returns>The attribute, or null.</returns>
    public static XamlAttribute? DesignFlagAttribute(XamlElement element, string name)
    {
        ArgumentNullException.ThrowIfNull(element);
        return element.Attributes.FirstOrDefault(a =>
        {
            int colon = a.Name.IndexOf(':', StringComparison.Ordinal);
            return colon > 0 && a.Name[(colon + 1)..] == name && !a.Name.StartsWith("xmlns", StringComparison.Ordinal)
                && NamespaceOf(element, a.Name[..colon]) == DesignNamespace;
        });
    }

    // d:IsHidden="True" (Phase 16m): the element is collapsed on the surface only, as Visual Studio's outline eye does;
    // its children go with it. The root stays shown.
    private static void ApplyDesignHidden(Dictionary<object, XamlElement> nodes, XamlElement documentRoot)
    {
        foreach ((object instance, XamlElement element) in nodes)
        {
            if (instance is UIElement ui && element != documentRoot && IsDesignFlagSet(element, "IsHidden"))
            {
                ui.Visibility = Visibility.Collapsed;
            }
        }
    }

    // d:DataContext="{d:DesignInstance Type=local:Vm, IsDesignTimeCreatable=True}" (Phase 9d): an instance of the type
    // becomes the element's data context on the surface, so bindings show its values. Its constructor runs in the
    // surface host like a control's; one that fails leaves the bindings empty and reports a warning.
    private static void ApplyDesignData(Dictionary<object, XamlElement> nodes, List<LoadDiagnostic> diagnostics, Uri? baseUri)
    {
        var created = new Dictionary<XamlElement, object?>();
        foreach ((object instance, XamlElement element) in nodes.ToArray())
        {
            // <CollectionViewSource d:DesignSource="{d:DesignInstance local:Order, CreateList=True, IsDesignTimeCreatable=True}">
            if (instance is System.Windows.Data.CollectionViewSource view && view.Source is null)
            {
                if (DesignInstance(element, diagnostics, baseUri, "DesignSource") is { } source)
                {
                    view.Source = source;
                }

                continue;
            }

            if (instance is not FrameworkElement fe || element.Attribute("DataContext") is not null)
            {
                continue;
            }

            if (!created.TryGetValue(element, out object? data))
            {
                data = DesignInstance(element, diagnostics, baseUri, "DataContext");
                created[element] = data;
            }

            if (data is not null)
            {
                try
                {
                    fe.DataContext = data;
                }
                catch (Exception e) when (e is InvalidOperationException or ArgumentException or FormatException or NotSupportedException)
                {
                    // A binding that cannot work against the data (two-way to a read-only property) throws while it
                    // attaches; the element shows without design data and the problem is reported.
                    fe.ClearValue(FrameworkElement.DataContextProperty);
                    created[element] = null;
                    diagnostics.Add(new LoadDiagnostic($"Design-time data was not applied: {e.Message}", element, null, null, LoadException.From(e), "design-data"));
                }
            }
        }
    }

    private static object? DesignInstance(XamlElement element, List<LoadDiagnostic> diagnostics, Uri? baseUri, string property)
    {
        XamlAttribute? attribute = element.Attributes.FirstOrDefault(a =>
        {
            int colon = a.Name.IndexOf(':', StringComparison.Ordinal);
            return colon > 0 && a.Name[(colon + 1)..] == property && NamespaceOf(element, a.Name[..colon]) == DesignNamespace;
        });
        if (attribute is null)
        {
            return null;
        }

        if (DesignDataPattern().Match(attribute.Value) is { Success: true } data)
        {
            return DesignData(element, data.Groups["source"].Value, baseUri, diagnostics);
        }

        System.Text.RegularExpressions.Match match = DesignInstancePattern().Match(attribute.Value);
        if (!match.Success || !DesignTimeCreatablePattern().IsMatch(attribute.Value))
        {
            return null;
        }

        string reference = match.Groups["type"].Value;
        int colon = reference.IndexOf(':', StringComparison.Ordinal);
        string? ns = NamespaceOf(element, colon < 0 ? string.Empty : reference[..colon]);
        string name = colon < 0 ? reference : reference[(colon + 1)..];
        // xmlns:local="clr-namespace:App" (no assembly) names the project's assembly, as for the elements.
        if (ns is not null)
        {
            ns = WithLocalAssembly(ns, LocalAssemblyFor(baseUri is { IsFile: true } ? baseUri.LocalPath : null));
        }

        try
        {
            Type? type = ns is null ? null : System.Windows.Markup.XamlReader.GetWpfSchemaContext().GetXamlType(new System.Xaml.Schema.XamlTypeName(ns, name))?.UnderlyingType;
            if (type is null)
            {
                diagnostics.Add(new LoadDiagnostic($"The design-time data type '{reference}' was not found.", element, null, null, Code: "design-data"));
                return null;
            }

            if (CreateListPattern().IsMatch(attribute.Value))
            {
                // A list of two instances, as design-time lists are.
                var list = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(type))!;
                list.Add(Activator.CreateInstance(type));
                list.Add(Activator.CreateInstance(type));
                return list;
            }

            return Activator.CreateInstance(type);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Exception inner = e is System.Reflection.TargetInvocationException { InnerException: { } i } ? i : e;
            diagnostics.Add(new LoadDiagnostic($"The design-time data '{reference}' could not be created: {inner.Message}", element, null, null, LoadException.From(inner), "design-data"));
            return null;
        }
    }

    // d:DesignData Source=SampleData/Order.xaml: the sample file (relative to the document) loaded with WPF's reader.
    private static object? DesignData(XamlElement element, string source, Uri? baseUri, List<LoadDiagnostic> diagnostics)
    {
        try
        {
            if (baseUri is null || !baseUri.IsFile)
            {
                diagnostics.Add(new LoadDiagnostic($"The design-time data '{source}' needs the document's location.", element, null, null, Code: "design-data"));
                return null;
            }

            var file = new Uri(baseUri, source);
            using Stream stream = OpenXaml(file.LocalPath);
            return System.Windows.Markup.XamlReader.Load(stream, new System.Windows.Markup.ParserContext { BaseUri = file });
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Exception inner = e is System.Reflection.TargetInvocationException { InnerException: { } i } ? i : e;
            diagnostics.Add(new LoadDiagnostic($"The design-time data '{source}' could not be loaded: {inner.Message}", element, null, null, LoadException.From(inner), "design-data"));
            return null;
        }
    }

    private static string? NamespaceOf(XamlElement element, string prefix)
    {
        string name = prefix.Length == 0 ? "xmlns" : "xmlns:" + prefix;
        for (XamlElement? e = element; e is not null; e = e.Parent)
        {
            if (e.Attribute(name) is { } a)
            {
                return a.Value;
            }
        }

        return null;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^\s*\{\s*[\w.]+:DesignInstance\s+(?:Type\s*=\s*)?(?:\{\s*[\w.]+:Type\s+(?:TypeName\s*=\s*)?)?(?<type>[\w.]+(?::[\w.]+)?)")]
    private static partial System.Text.RegularExpressions.Regex DesignInstancePattern();

    [System.Text.RegularExpressions.GeneratedRegex(@"^\s*\{\s*[\w.]+:DesignData\s+(?:Source\s*=\s*)?(?<source>[^,}\s]+)")]
    private static partial System.Text.RegularExpressions.Regex DesignDataPattern();

    [System.Text.RegularExpressions.GeneratedRegex(@"CreateList\s*=\s*True", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex CreateListPattern();

    [System.Text.RegularExpressions.GeneratedRegex(@"IsDesignTimeCreatable\s*=\s*True", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex DesignTimeCreatablePattern();

    private static double? DesignValue(XamlElement element, string name)
    {
        foreach (XamlAttribute attribute in element.Attributes)
        {
            int colon = attribute.Name.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0 && attribute.Name[(colon + 1)..] == name
                && element.Attributes.Any(a => a.Name == "xmlns:" + attribute.Name[..colon] && a.Value == DesignNamespace)
                && double.TryParse(attribute.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double value))
            {
                return value;
            }
        }

        return null;
    }

    // The text WPF NT's reader loads: the document with the failed elements replaced by placeholders and the d: values
    // in place of the real ones. The document itself never changes.
    private static string LoadText(XamlDocument document, IReadOnlyDictionary<XamlElement, string> replaced, IReadOnlyList<DesignOverride> overrides, HashSet<XamlElement> withoutOverrides, HashSet<XamlElement>? refused = null)
    {
        if (replaced.Count == 0 && overrides.Count == 0)
        {
            return document.Text;
        }

        // Replace only the outermost failed elements; nested ones disappear with their ancestor.
        var edits = new List<SourceEdit>();
        foreach (DesignOverride o in overrides)
        {
            bool inside = withoutOverrides.Contains(o.Element);
            for (XamlElement? p = o.Element; p is not null && !inside; p = p.Parent)
            {
                inside |= replaced.ContainsKey(p);
            }

            if (!inside)
            {
                edits.AddRange(o.Edits);
            }
        }

        foreach ((XamlElement element, string message) in replaced)
        {
            bool nested = false;
            for (XamlElement? p = element.Parent; p is not null; p = p.Parent)
            {
                nested |= replaced.ContainsKey(p);
            }

            if (!nested && IsMergedDictionary(element))
            {
                // A merged dictionary that does not load (a missing file or assembly) is left out, as an empty one: the
                // document loads without its resources, and the problem is reported at its element (a placeholder
                // Border is not a dictionary, so the whole document would fail with a message about the Border).
                edits.Add(new SourceEdit(element.Span.Start, element.Span.Length, $"<ResourceDictionary xmlns=\"{Presentation}\"/>"));
            }
            else if (!nested && document.InheritedBy(element) is { } inherited)
            {
                // An inherited element whose changes fail is shown as the base class has it.
                edits.Add(new SourceEdit(element.Span.Start, element.Span.Length, InheritedElements.Markup(document, inherited)));
            }
            else if (!nested)
            {
                string escaped = XamlEditor.EscapeAttribute(message, '"');
                // The element's name, so the surface says what is missing; the designer page lists why.
                string label = XamlEditor.EscapeAttribute($"{element.Name[(element.Name.IndexOf(':') + 1)..]} (not loaded)", '"');
                // A refused resource keeps its key, so the dictionary it is in still loads (markup policy).
                string key = refused?.Contains(element) == true && element.Attributes.FirstOrDefault(a => a.Name.EndsWith(":Key", StringComparison.Ordinal) && !a.Name.Contains('.', StringComparison.Ordinal)) is { } keyAttribute
                    ? $" xmlns:{keyAttribute.Name[..keyAttribute.Name.IndexOf(':')]}=\"http://schemas.microsoft.com/winfx/2006/xaml\" {keyAttribute.Name}=\"{XamlEditor.EscapeAttribute(keyAttribute.Value, '"')}\""
                    : string.Empty;
                edits.Add(new SourceEdit(element.Span.Start, element.Span.Length,
                    $"<Border xmlns=\"{Presentation}\"{key}{PlaceholderLayout(element)} Background=\"#33FF0000\" BorderBrush=\"Red\" BorderThickness=\"1\" MinWidth=\"24\" MinHeight=\"24\" ToolTip=\"{escaped}\"><TextBlock Text=\"{label}\" Foreground=\"#B3261E\" Margin=\"6,2\" TextTrimming=\"CharacterEllipsis\" HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\"/></Border>"));
            }
        }

        return document.Apply(edits).Text;
    }

    // A ResourceDictionary in a MergedDictionaries list.
    private static bool IsMergedDictionary(XamlElement element) =>
        element.LocalName == "ResourceDictionary" && element.Parent is { IsPropertyElement: true } list && list.Name.EndsWith(".MergedDictionaries", StringComparison.Ordinal);

    // The layout attributes of an element that a placeholder takes over, so it stands where the element would (at its
    // Canvas.Left and Top, in its Grid cell, docked the same way) and as large: WPF's own layout properties and the
    // attached ones of WPF's panels, written without a prefix and with a plain value (a markup extension could fail too).
    private static readonly HashSet<string> PlaceholderLayoutNames = new(StringComparer.Ordinal)
    {
        "Width", "Height", "MinWidth", "MinHeight", "MaxWidth", "MaxHeight", "Margin", "HorizontalAlignment", "VerticalAlignment",
        "Canvas.Left", "Canvas.Top", "Canvas.Right", "Canvas.Bottom", "Grid.Row", "Grid.Column", "Grid.RowSpan", "Grid.ColumnSpan",
        "DockPanel.Dock", "Panel.ZIndex",
    };

    private static string PlaceholderLayout(XamlElement element) =>
        string.Concat(element.Attributes
            .Where(a => PlaceholderLayoutNames.Contains(a.Name) && IsLayoutValue(a.Name, a.Value))
            .Select(a => $" {a.Name}=\"{XamlEditor.EscapeAttribute(a.Value, '"')}\""));

    // Whether a layout value is valid as written, so the placeholder does not fail on the value that failed the element.
    private static bool IsLayoutValue(string name, string value)
    {
        string v = value.Trim();
        static bool Length(string t) =>
            t.Equals("Auto", StringComparison.OrdinalIgnoreCase) || double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && !double.IsInfinity(d);
        return name switch
        {
            "Margin" => v.Split(',', ' ').Where(p => p.Length > 0).ToArray() is { Length: 1 or 2 or 4 } parts && parts.All(p => double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out _)),
            "HorizontalAlignment" => Enum.TryParse<HorizontalAlignment>(v, ignoreCase: true, out _) && !int.TryParse(v, out _),
            "VerticalAlignment" => Enum.TryParse<VerticalAlignment>(v, ignoreCase: true, out _) && !int.TryParse(v, out _),
            "DockPanel.Dock" => Enum.TryParse<Dock>(v, ignoreCase: true, out _) && !int.TryParse(v, out _),
            "Grid.Row" or "Grid.Column" or "Grid.RowSpan" or "Grid.ColumnSpan" or "Panel.ZIndex" => int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out _),
            "Canvas.Left" or "Canvas.Top" or "Canvas.Right" or "Canvas.Bottom" => Length(v),
            _ => Length(v) && (!double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double size) || size >= 0),
        };
    }

    // Maps each element of the loaded text (with placeholders) to the original element it stands for.
    private static XamlElement[] OriginalsFor(XamlDocument document, XamlDocument loaded, IReadOnlyDictionary<XamlElement, string> replaced)
    {
        var result = new XamlElement[loaded.Elements.Count];
        int j = 0;
        for (int i = 0; i < document.Elements.Count && j < result.Length; i++)
        {
            XamlElement original = document.Elements[i];
            bool insideReplaced = false;
            for (XamlElement? p = original.Parent; p is not null; p = p.Parent)
            {
                insideReplaced |= replaced.ContainsKey(p);
            }

            if (insideReplaced)
            {
                continue;
            }

            result[j++] = original;
            if (replaced.ContainsKey(original) && document.InheritedBy(original) is null)
            {
                // The placeholder's own two elements (Border, TextBlock) stand for the failed element.
                if (j < result.Length)
                {
                    result[j++] = original;
                }
            }
        }

        return result;
    }

    private static XamlElement? ObjectElement(XamlElement? element)
    {
        while (element is not null && element.IsPropertyElement)
        {
            element = element.Parent;
        }

        return element;
    }

    private static XamlElement? ElementAt(XamlDocument document, int offset)
    {
        XamlElement? best = null;
        foreach (XamlElement element in document.Elements)
        {
            if (element.StartTag.Start <= offset && offset < element.StartTag.End)
            {
                best = element;
            }
        }

        return best;
    }

    private static int[] LineOffsets(string text)
    {
        var offsets = new List<int> { 0 };
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                offsets.Add(i + 1);
            }
        }

        return [.. offsets];
    }

    private static int Offset(int[] lineOffsets, int line, int column) =>
        line >= 1 && line <= lineOffsets.Length ? lineOffsets[line - 1] + Math.Max(0, column - 1) : 0;

    private static string Describe(Exception e)
    {
        while (e is System.Reflection.TargetInvocationException { InnerException: { } inner })
        {
            e = inner;
        }

        string message = e.Message.Split('\n')[0].Trim();
        return message.Length > 300 ? message[..300] + "…" : message;
    }

    /// <summary>The element shown in place of something that failed to load (the designer page explains it).</summary>
    public static FrameworkElement ErrorPlaceholder(string name, string message) => Placeholder(name, message);

    private static FrameworkElement Placeholder(string name, string message) => new Border
    {
        Background = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0, 0)),
        BorderBrush = Brushes.Red,
        BorderThickness = new Thickness(1),
        MinWidth = 200,
        MinHeight = 80,
        Child = new TextBlock { Text = $"{name}: {message}", Foreground = Brushes.Red, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8) },
    };
}
