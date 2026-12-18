// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Net;
using System.Text;

namespace WpfNT.Designer.Serialization.Xaml;

public static partial class XamlLoader
{
    private static readonly HashSet<string> RegisteredPrefixes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The text of a XAML document with every <c>clr-namespace</c> mapping without an assembly (on any element) naming
    /// <paramref name="local"/>, as the project's build reads it (Phase 16g). The text is unchanged when
    /// <paramref name="local"/> is null or no mapping needs it; only attribute values change, so lines stay where they were.
    /// </summary>
    /// <param name="document">The document.</param>
    /// <param name="local">The project's assembly, or null.</param>
    internal static string WithLocalAssemblies(XamlDocument document, System.Reflection.Assembly? local)
    {
        if (local is null)
        {
            return document.Text;
        }

        var edits = new List<(TextSpan Span, string Value)>();
        void Visit(XamlElement element)
        {
            foreach (XamlAttribute a in element.Attributes)
            {
                if ((a.Name == "xmlns" || a.Name.StartsWith("xmlns:", StringComparison.Ordinal))
                    && WithLocalAssembly(a.Value, local) is { } value && value != a.Value)
                {
                    edits.Add((a.ValueSpan, XamlEditor.EscapeAttribute(value, a.Quote)));
                }
            }

            foreach (XamlElement child in element.Elements)
            {
                Visit(child);
            }
        }

        Visit(document.Root);
        if (edits.Count == 0)
        {
            return document.Text;
        }

        var text = new StringBuilder(document.Text);
        foreach ((TextSpan span, string value) in edits.OrderByDescending(e => e.Span.Start))
        {
            text.Remove(span.Start, span.Length).Insert(span.Start, value);
        }

        return text.ToString();
    }

    /// <summary>
    /// A XAML file to load with WPF's reader: the file itself, or, when it is one of the project's (see
    /// <see cref="LocalAssemblyFor"/>), its text with the project's assembly written into its local clr-namespaces.
    /// </summary>
    /// <param name="path">The file.</param>
    internal static Stream OpenXaml(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        XamlDocument document;
        try
        {
            document = XamlDocument.Load(bytes);
        }
        catch (Exception e) when (e is XamlSyntaxException or DecoderFallbackException)
        {
            return new MemoryStream(bytes); // WPF's reader reports the problem
        }

        if (RefusedFile(document.Text, path) is { } refused)
        {
            // Markup that would run code the designer does not run (XamlLoader.MarkupPolicy): the file does not load.
            throw new System.Xaml.XamlException(refused);
        }

        string text = WithLocalAssemblies(document, LocalAssemblyFor(path));
        return ReferenceEquals(text, document.Text) ? new MemoryStream(bytes) : new MemoryStream(Encoding.UTF8.GetBytes(text));
    }

    private static int looseXamlChecked;

    /// <summary>
    /// Makes WPF read every loose XAML file (a <c>ResourceDictionary Source</c>, at any depth, in any folder) through
    /// <see cref="OpenXaml"/>, so its markup is checked as a document's is. A prefix for all file URIs, longer than
    /// <c>file:</c>, wins over the default file request.
    /// </summary>
    private static void EnsureLooseXamlChecked()
    {
        if (Interlocked.Exchange(ref looseXamlChecked, 1) == 0)
        {
#pragma warning disable SYSLIB0014 // WPF loads loose XAML through WebRequest
            WebRequest.RegisterPrefix("file:///", new LocalXamlRequestCreator());
#pragma warning restore SYSLIB0014
        }
    }

    /// <summary>
    /// Makes WPF read the project's loose XAML files (a <c>ResourceDictionary Source</c> in App.xaml, in a document or in
    /// another dictionary, at any depth) as the project's build does: a clr-namespace without an assembly names the
    /// project's assembly. WPF opens such files with a <see cref="WebRequest"/> on their file URI and its reader knows
    /// no local assembly, so <c>xmlns:c="clr-namespace:App.Controls"</c> found no type and the whole dictionary failed.
    /// A prefix for the project folder (longer than <c>file:</c>, so it wins) hands its .xaml files to
    /// <see cref="OpenXaml"/>; any other file is left to the default request.
    /// </summary>
    private static void RegisterLocalXamlPrefix(string folder)
    {
        lock (RegisteredPrefixes)
        {
            string prefix = new Uri(folder).AbsoluteUri;
            if (RegisteredPrefixes.Add(prefix))
            {
#pragma warning disable SYSLIB0014 // WPF loads loose XAML through WebRequest
                WebRequest.RegisterPrefix(prefix, new LocalXamlRequestCreator());
#pragma warning restore SYSLIB0014
            }
        }
    }

    private sealed class LocalXamlRequestCreator : IWebRequestCreate
    {
        public WebRequest Create(Uri uri)
        {
#pragma warning disable SYSLIB0014
            return uri.IsFile && uri.LocalPath.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)
                ? new LocalXamlRequest(uri)
                : WebRequest.CreateDefault(uri); // the default file request: registered prefixes are not consulted
#pragma warning restore SYSLIB0014
        }
    }

#pragma warning disable SYSLIB0014
    private sealed class LocalXamlRequest(Uri uri) : WebRequest
#pragma warning restore SYSLIB0014
    {
        public override Uri RequestUri => uri;

        public override WebResponse GetResponse()
        {
            try
            {
                return new LocalXamlResponse(uri, OpenXaml(uri.LocalPath));
            }
            catch (FileNotFoundException e)
            {
                throw new WebException(e.Message, e, WebExceptionStatus.ConnectFailure, null); // as the file request reports it
            }
            catch (DirectoryNotFoundException e)
            {
                throw new WebException(e.Message, e, WebExceptionStatus.ConnectFailure, null);
            }
        }
    }

    private sealed class LocalXamlResponse(Uri uri, Stream stream) : WebResponse
    {
        public override Uri ResponseUri => uri;

        public override string ContentType { get => "application/xaml+xml"; set { } }

        public override long ContentLength { get => stream.CanSeek ? stream.Length : -1; set { } }

        public override Stream GetResponseStream() => stream;

        public override void Close() => stream.Dispose();
    }
}
