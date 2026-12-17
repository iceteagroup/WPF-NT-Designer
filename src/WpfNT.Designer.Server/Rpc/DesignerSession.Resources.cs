// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;
using WpfNT.Designer.Core.Editing;
using WpfNT.Designer.Model;
using WpfNT.Designer.Protocol;
using WpfNT.Designer.Protocol.JsonRpc;
using WpfNT.Designer.Protocol.Messages;
using WpfNT.Designer.Serialization.Xaml;
using WpfNT.Designer.Server.Documents;
using WpfNT.Designer.Server.Editing;

namespace WpfNT.Designer.Server.Rpc;

/// <summary>
/// Where resources can be defined (Visual Studio's "Define in", Phase 15e): this document, the application (the
/// project's App.xaml) or a resource dictionary merged into either. Resources for another file are written there as a
/// minimal text edit by the server, which then restarts the surface host so the new resource is in effect.
/// </summary>
internal sealed partial class DesignerSession
{
    private const string XamlLanguage = "http://schemas.microsoft.com/winfx/2006/xaml";

    private async Task<JsonElement> ResourceTargetsAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (ResourceTargetsParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        List<ResourceTarget> targets = await ResourceTargetsOfAsync(editor, cancellationToken);
        if (!string.IsNullOrEmpty(p.ComponentId))
        {
            // This document's elements that can hold it: the root first, then down to the element (Visual Studio).
            var owners = new List<ResourceOwner>();
            for (XamlElement? e = editor.Model.Elements[ComponentIndex(editor, p.ComponentId)]; e is not null; e = ResourcePanel.ObjectParent(e))
            {
                owners.Insert(0, new ResourceOwner { ComponentId = ComponentIds.Of(e.Index), Name = ElementName(e) });
            }

            targets[0] = targets[0] with { Owners = [.. owners] };
        }

        return JsonSerializer.SerializeToElement(new ResourceTargetsResult { Targets = [.. targets] }, ProtocolJsonContext.Default.ResourceTargetsResult);
    }

    private async Task<List<ResourceTarget>> ResourceTargetsOfAsync(DocumentEditor editor, CancellationToken cancellationToken)
    {
        var targets = new List<ResourceTarget> { new() { Kind = "document", Name = "This document" } };
        var seen = new HashSet<string>(WpfNT.Designer.Serialization.Xaml.PathRules.Comparer) { Path.GetFullPath(editor.Path) };
        var sources = new List<(string File, XamlDocument Document)> { (editor.Path, editor.Model) };
        if (hosts.Project?.ApplicationDefinition is { } app && File.Exists(app) && seen.Add(Path.GetFullPath(app)))
        {
            targets.Add(new ResourceTarget { Kind = "application", Path = Path.GetFullPath(app), Name = "Application" });
            if (await LoadAsync(app, cancellationToken) is { } application)
            {
                sources.Add((app, application));
            }
        }

        foreach ((string file, XamlDocument document) in sources)
        {
            foreach (string dictionary in MergedDictionaries(file, document))
            {
                if (seen.Add(dictionary))
                {
                    targets.Add(new ResourceTarget { Kind = "dictionary", Path = dictionary, Name = Path.GetFileName(dictionary) });
                }
            }
        }

        return targets;
    }

    // The files of the ResourceDictionary elements merged into a document (their Source): relative to the document, or
    // "/Assembly;component/Path.xaml" and "pack://application:,,,/Path.xaml" relative to the project folder.
    private IEnumerable<string> MergedDictionaries(string file, XamlDocument document)
    {
        foreach (XamlElement e in document.Elements)
        {
            if (e.LocalName != "ResourceDictionary" || e.Parent?.LocalName.EndsWith(".MergedDictionaries", StringComparison.Ordinal) != true
                || e.Attribute("Source")?.Value.Trim() is not { Length: > 0 } source)
            {
                continue;
            }

            if (ResolveSource(file, source) is { } path)
            {
                yield return path;
            }
        }
    }

    // The existing file a ResourceDictionary's Source names (see MergedDictionaries), or null.
    private string? ResolveSource(string file, string source)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(file))!;
        string projectFolder = hosts.ProjectPath is { } project ? Path.GetDirectoryName(Path.GetFullPath(project))! : folder;
        string relative = source;
        string root = folder;
        int component = source.IndexOf(";component/", StringComparison.OrdinalIgnoreCase);
        if (component >= 0)
        {
            relative = source[(component + ";component/".Length)..];
            root = projectFolder;
        }
        else if (source.StartsWith("pack://application:,,,/", StringComparison.OrdinalIgnoreCase))
        {
            relative = source["pack://application:,,,/".Length..];
            root = projectFolder;
        }
        else if (source.StartsWith('/'))
        {
            relative = source.TrimStart('/');
            root = projectFolder;
        }
        else if (source.Contains("://", StringComparison.Ordinal))
        {
            return null;
        }

        string path = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        return File.Exists(path) ? path : null;
    }

    private static async Task<XamlDocument?> LoadAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            return XamlDocument.Load(await File.ReadAllBytesAsync(path, cancellationToken));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or XamlSyntaxException or System.Text.DecoderFallbackException)
        {
            return null;
        }
    }

    // Another XAML file as the IDE has it (its unsaved buffer in an IDE host, Phase 16g; else the disk), or null when it
    // does not parse or its disk cannot be read (a file the IDE does not have open, or standalone); that read's problem
    // goes to unreadable when given. A failure of the IDE host itself (refused, an error answer, no answer, the
    // connection closed) fails the request, so nothing is ever computed with a file the IDE has missing.
    private async Task<XamlDocument?> LoadOtherAsync(SurfaceDocument document, string path, CancellationToken cancellationToken, List<string>? unreadable = null)
    {
        (string? text, string? problem) = await TryReadOtherFileAsync(document, path, cancellationToken);
        if (text is null)
        {
            unreadable?.Add(problem!);
            return null;
        }

        try
        {
            return XamlDocument.Parse(text);
        }
        catch (XamlSyntaxException)
        {
            return null;
        }
    }

    // The x:Key values used in a document.
    private static HashSet<string> KeysOf(XamlDocument document)
    {
        var prefixes = document.Root.Attributes.Where(a => a.Name.StartsWith("xmlns:", StringComparison.Ordinal) && a.Value == XamlLanguage).Select(a => a.Name["xmlns:".Length..]).ToHashSet(StringComparer.Ordinal);
        return [.. document.Elements.SelectMany(e => e.Attributes).Where(a => a.Name.IndexOf(':', StringComparison.Ordinal) is int colon and > 0
            && a.Name[(colon + 1)..] == "Key" && prefixes.Contains(a.Name[..colon])).Select(a => a.Value)];
    }

    // Writes a resource's markup into another file: at the end of a ResourceDictionary root, or of the root's Resources
    // (created when missing; into the ResourceDictionary it holds when there is one). Returns the edit, or throws. The
    // Resources panel (Phase 16s) also adds to another element's Resources (owner, an element index).
    private static (string Before, XamlDocument After) AddResource(XamlDocument document, string markup, int owner = 0)
    {
        string before = document.Text;
        if (markup.Contains(DesignCommands.SystemPrefixMarker, StringComparison.Ordinal))
        {
            string prefix = SystemPrefix(document.Root);
            if (prefix.Length == 0)
            {
                prefix = "sys";
                for (int n = 2; document.Root.Attribute("xmlns:" + prefix) is not null; n++)
                {
                    prefix = "sys" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                document = document.Apply(XamlEditor.DeclareNamespace(document, document.Root, "xmlns:" + prefix, "clr-namespace:System;assembly=mscorlib"));
            }

            markup = markup.Replace(DesignCommands.SystemPrefixMarker, prefix, StringComparison.Ordinal);
        }

        if (document.Elements[owner].LocalName != "ResourceDictionary")
        {
            XamlElement element = document.Elements[owner];
            string local = element.LocalName + ".Resources";
            if (Holder(document) is null)
            {
                string name = (element.Prefix.Length == 0 ? string.Empty : element.Prefix + ":") + local;
                document = document.Apply(XamlEditor.InsertElement(document, element, 0, $"<{name}>\n</{name}>"));
            }

            XamlElement? Holder(XamlDocument d) => d.Elements[owner].Elements.FirstOrDefault(e => e.IsPropertyElement && e.LocalName == local);
            XamlElement holder = Holder(document)!;
            XamlElement[] content = [.. holder.Elements.Where(e => !e.IsPropertyElement)];
            XamlElement target = content is [{ LocalName: "ResourceDictionary" } dictionary] ? dictionary : holder;
            return (before, document.Apply(XamlEditor.InsertElement(document, target, target.Elements.Count(e => !e.IsPropertyElement), markup)));
        }

        XamlElement root = document.Elements[owner];
        return (before, document.Apply(XamlEditor.InsertElement(document, root, root.Elements.Count(e => !e.IsPropertyElement), markup)));
    }

    private static string SystemPrefix(XamlElement root)
    {
        foreach (XamlAttribute a in root.Attributes.Where(a => a.Name.StartsWith("xmlns:", StringComparison.Ordinal)))
        {
            string[] parts = a.Value.Split(';');
            if (parts[0] == "clr-namespace:System" && (parts.Length == 1 || parts[1] is "assembly=mscorlib" or "assembly=System.Runtime" or "assembly=System.Private.CoreLib"))
            {
                return a.Name["xmlns:".Length..];
            }
        }

        return string.Empty;
    }

    // Creates a resource in another file as one step (Phase 16g): the document gets the reference, the file the
    // resource (through the IDE's buffer of the file in an IDE host, on disk standalone; linked to the document's undo
    // step), and the surface host restarts so the application's resources are reread.
    private async Task<string?> CreateExternalResourceAsync(DocumentEditor editor, int index, string kind, ResourceCreateParams p, CancellationToken cancellationToken, string? sourceMarkup = null)
    {
        List<ResourceTarget> targets = await ResourceTargetsOfAsync(editor, cancellationToken);
        ResourceTarget target = targets.FirstOrDefault(t => t.Path is not null && string.Equals(t.Path, Path.GetFullPath(p.TargetPath!), WpfNT.Designer.Serialization.Xaml.PathRules.Comparison))
            ?? throw new RpcException(RpcErrorCodes.InvalidParams, $"{Path.GetFileName(p.TargetPath)} is not a place for this document's resources (see resource/targets).");
        string text = await ReadOtherFileAsync(DocumentOf(editor), target.Path!, cancellationToken);
        XamlDocument file;
        try
        {
            file = XamlDocument.Parse(text);
        }
        catch (XamlSyntaxException)
        {
            throw new RpcException(RpcErrorCodes.InvalidRequest, $"{target.Name} could not be read as XAML.");
        }

        if (file.Root.Attribute("xmlns")?.Value != "http://schemas.microsoft.com/winfx/2006/xaml/presentation" || file.Root.Attribute("xmlns:x")?.Value != XamlLanguage)
        {
            throw new RpcException(RpcErrorCodes.InvalidRequest, $"{target.Name} must declare the WPF namespace as its default and the XAML namespace as x.");
        }

        await ApplyAsync(
            editor,
            () => editor.CreateResourceAsync(index, kind, p.Key, p.Kind == ResourceCreateKind.Convert ? p.PropertyName : p.TemplateProperty, p.ApplyToAll == true, [.. KeysOf(file)], sourceMarkup),
            cancellationToken,
            linkedFor: _ =>
            {
                string markup = editor.LastResourceMarkup ?? throw new RpcException(RpcErrorCodes.InternalError, "The resource was not made.");
                (string before, XamlDocument after) = AddResource(file, markup);
                return new FileChange(target.Path!, before, after.Text, AffectsRendering: true);
            },
            label: "Define resource");
        return editor.LastResourceKey;
    }

    // The text of the template or style an element's property refers to by key when App.xaml or one of the dictionaries
    // resource/targets lists defines it and this document does not (Phase 16q); null otherwise. A copy that would not read
    // the same in this document (prefixes it does not declare) is refused.
    private async Task<string?> ExternalTemplateTextAsync(DocumentEditor editor, int index, string property, CancellationToken cancellationToken)
    {
        if (DesignCommands.ResourceKeyOf(editor.Model.Elements[index].Attribute(property)?.Value) is not { } key
            || editor.Model.Elements.Any(e => !e.IsPropertyElement && e.Attributes.Any(a => a.Name.EndsWith(":Key", StringComparison.Ordinal) && a.Value == key)))
        {
            return null;
        }

        foreach (ResourceTarget target in await ResourceTargetsOfAsync(editor, cancellationToken))
        {
            if (target.Path is { } file && await LoadOtherAsync(DocumentOf(editor), file, cancellationToken) is { } other)
            {
                (string? markup, string? problem) = DesignCommands.ExternalTemplateMarkup(other, key, editor.Model);
                if (problem is not null)
                {
                    throw new RpcException(RpcErrorCodes.InvalidParams, problem);
                }

                if (markup is not null)
                {
                    return markup;
                }
            }
        }

        return null;
    }
}
