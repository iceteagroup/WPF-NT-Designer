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
/// The Resources panel (Phase 16s): the resources a component sees by scope, and renaming, deleting, adding, applying
/// and editing them. This document's changes are one undo step each; other files of the scope (App.xaml, merged
/// dictionaries) are written through <see cref="WriteScopeFileAsync"/>.
/// </summary>
internal sealed partial class DesignerSession
{
    // A file of a document's resource scope: the application (App.xaml) or a merged dictionary.
    private sealed record ScopeFile(string Path, string Kind, string Name, XamlDocument Document);

    // A scope found by its id: its document (this one when Path is null), and the element whose resources it is (in a
    // file, the root).
    private sealed record ScopeTarget(string? Path, XamlDocument Document, int Owner);

    private async Task<JsonElement> ResourceTreeAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (ResourceTreeParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        XamlDocument model = editor.Model;
        int start = p.ComponentId is null ? 0 : ComponentIndex(editor, p.ComponentId);
        var scopes = new List<ResourceScope>();
        var seen = new HashSet<string>(WpfNT.Designer.Serialization.Xaml.PathRules.Comparer) { Path.GetFullPath(editor.Path) };

        async Task AddFileAsync(string path, string kind, string name)
        {
            if (!seen.Add(Path.GetFullPath(path)) || await LoadOtherAsync(DocumentOf(editor), path, cancellationToken) is not { } document)
            {
                return;
            }

            XamlElement? dictionary = ResourcePanel.Dictionary(document.Root);
            scopes.Add(Scope(Path.GetFullPath(path), kind, name, path, null, document, dictionary, inDocument: false));
            foreach (string merged in dictionary is null ? [] : ResourcePanel.MergedSources(dictionary))
            {
                if (ResolveSource(path, merged) is { } file)
                {
                    await AddFileAsync(file, "dictionary", System.IO.Path.GetFileName(file));
                }
            }
        }

        // The component, its ancestors and the root, each followed by the dictionaries merged into it: lookup order.
        for (XamlElement? e = model.Elements[start]; e is not null; e = ResourcePanel.ObjectParent(e))
        {
            bool root = e.Parent is null;
            XamlElement? dictionary = ResourcePanel.Dictionary(e);
            if (!root && dictionary is null)
            {
                continue;
            }

            string id = ComponentIds.Of(e.Index);
            scopes.Add(Scope(id, root ? "document" : "element", root ? "This document" : ElementName(e), editor.Path, id, model, dictionary, inDocument: true));
            foreach (string merged in dictionary is null ? [] : ResourcePanel.MergedSources(dictionary))
            {
                if (ResolveSource(editor.Path, merged) is { } file)
                {
                    await AddFileAsync(file, "dictionary", Path.GetFileName(file));
                }
            }
        }

        if (hosts.Project?.ApplicationDefinition is { } app && File.Exists(app))
        {
            await AddFileAsync(app, "application", "Application");
        }

        return JsonSerializer.SerializeToElement(new ResourceTreeResult { Scopes = [.. scopes] }, ProtocolJsonContext.Default.ResourceTreeResult);
    }

    private static ResourceScope Scope(string id, string kind, string name, string path, string? componentId, XamlDocument document, XamlElement? dictionary, bool inDocument) => new()
    {
        Id = id,
        Kind = kind,
        Name = name,
        Path = Path.GetFullPath(path),
        ComponentId = componentId,
        Resources = [.. (dictionary is null ? [] : ResourcePanel.Entries(dictionary)).Select(d =>
        {
            (string previewKind, string? preview) = ResourcePanel.PreviewOf(document, d.Element);
            (int line, int column) = document.Position(d.Element.Span.Start);
            return new ResourceItem
            {
                Key = d.Key,
                TypeName = d.Element.LocalName,
                IsImplicit = d.IsImplicit ? true : null,
                PreviewKind = previewKind,
                Preview = preview,
                ComponentId = inDocument ? ComponentIds.Of(d.Element.Index) : null,
                Definition = new PropertyLocateResult { Path = Path.GetFullPath(path), Line = line, Column = column, Start = d.Element.Span.Start, Length = d.Element.Span.Length },
            };
        })],
    };

    // "Button ok", or the type alone for an element without a name.
    private static string ElementName(XamlElement e)
    {
        string? name = e.Attributes.FirstOrDefault(a => a.Name == "Name"
            || (a.Name.EndsWith(":Name", StringComparison.Ordinal) && ResourcePanel.NamespaceOf(e, a.Name[..a.Name.IndexOf(':', StringComparison.Ordinal)]) == ResourcePanel.XamlLanguage))?.Value;
        return string.IsNullOrEmpty(name) ? e.LocalName : $"{e.LocalName} {name}";
    }

    // The scope's files as a ResourceWorld, this document as it is now included. Read after ScopeFilesAsync's waits for
    // the IDE, so this document's text is the current one.
    private ResourceWorld WorldOf(DocumentEditor editor, List<ScopeFile> files)
    {
        var documents = new Dictionary<string, XamlDocument>(WpfNT.Designer.Serialization.Xaml.PathRules.Comparer) { [Path.GetFullPath(editor.Path)] = editor.Model };
        foreach (ScopeFile f in files)
        {
            documents[f.Path] = f.Document;
        }

        string? app = hosts.Project?.ApplicationDefinition is { } a ? Path.GetFullPath(a) : null;
        return new ResourceWorld(documents, app, ResolveSource);
    }

    // Every file of the document's resource scope: the dictionaries merged anywhere in it, and the application with its
    // dictionaries (each followed recursively, each once). Only these files are ever written by the panel. A file whose
    // disk read fails is left out, unless complete (a rename or delete, whose references in it could be neither updated
    // nor counted): then the request is refused naming it.
    private async Task<List<ScopeFile>> ScopeFilesAsync(DocumentEditor editor, CancellationToken cancellationToken, bool complete = false)
    {
        var files = new List<ScopeFile>();
        var unreadable = new List<string>();
        var seen = new HashSet<string>(WpfNT.Designer.Serialization.Xaml.PathRules.Comparer) { Path.GetFullPath(editor.Path) };

        async Task AddAsync(string path, string kind, string name)
        {
            if (!seen.Add(Path.GetFullPath(path)) || await LoadOtherAsync(DocumentOf(editor), path, cancellationToken, unreadable) is not { } document)
            {
                return;
            }

            files.Add(new ScopeFile(Path.GetFullPath(path), kind, name, document));
            foreach (string merged in MergedDictionaries(path, document))
            {
                await AddAsync(merged, "dictionary", Path.GetFileName(merged));
            }
        }

        foreach (string merged in MergedDictionaries(editor.Path, editor.Model))
        {
            await AddAsync(merged, "dictionary", Path.GetFileName(merged));
        }

        if (hosts.Project?.ApplicationDefinition is { } app && File.Exists(app))
        {
            await AddAsync(app, "application", "Application");
        }

        if (complete && unreadable.Count > 0)
        {
            throw new RpcException(RpcErrorCodes.InvalidRequest, $"{string.Join(" ", unreadable)} References in {(unreadable.Count == 1 ? "it" : "them")} could not be checked, so nothing was changed.");
        }

        return files;
    }

    // A scope by its id: an element of this document (e3) or one of the scope's files (its full path).
    private static ScopeTarget FindScope(DocumentEditor editor, List<ScopeFile> files, string id)
    {
        if (ComponentIds.Parse(id) is int index and >= 0)
        {
            return index < editor.Model.Elements.Count ? new ScopeTarget(null, editor.Model, index) : throw new RpcException(RpcErrorCodes.InvalidParams, $"{id} does not exist.");
        }

        string full;
        try
        {
            full = Path.GetFullPath(id);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, "The scope is not an element or a file of this document's resources.");
        }

        ScopeFile file = files.FirstOrDefault(f => string.Equals(f.Path, full, WpfNT.Designer.Serialization.Xaml.PathRules.Comparison))
            ?? throw new RpcException(RpcErrorCodes.InvalidParams, $"{Path.GetFileName(full)} is not a file of this document's resources (see resource/tree).");
        return new ScopeTarget(file.Path, file.Document, 0);
    }

    // The keyed definition of a key in a scope.
    private static ResourceDefinition FindDefinition(ScopeTarget scope, string key)
    {
        XamlElement owner = scope.Document.Elements[scope.Owner];
        return (ResourcePanel.Dictionary(owner) is { } dictionary ? ResourcePanel.Entries(dictionary).FirstOrDefault(d => !d.IsImplicit && d.Key == key) : null)
            ?? throw new RpcException(RpcErrorCodes.InvalidParams, $"'{key}' is not defined there.");
    }

    private async Task<JsonElement> RenameResourceAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (ResourceRenameParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        string newKey = p.NewKey.Trim();
        if (!ResourcePanel.IsValidKey(newKey))
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, $"'{p.NewKey}' cannot be a key: use letters, digits and no spaces, braces, commas or quotes.");
        }

        List<ScopeFile> files = await ScopeFilesAsync(editor, cancellationToken, complete: true);
        ScopeTarget scope = FindScope(editor, files, p.Scope);
        ResourceDefinition definition = FindDefinition(scope, p.OldKey);
        if (newKey == p.OldKey)
        {
            return JsonSerializer.SerializeToElement(new ResourceRenameResult { References = 0, Files = [] }, ProtocolJsonContext.Default.ResourceRenameResult);
        }

        if (ResourcePanel.Entries(definition.Element.Parent!).Any(d => d.Key == newKey))
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, $"'{newKey}' is already a key of this dictionary.");
        }

        ResourceWorld world = WorldOf(editor, files);
        string documentPath = Path.GetFullPath(editor.Path);
        var id = new DefinitionId(scope.Path ?? documentPath, definition.Element.Index);
        XamlAttribute keyAttribute = ResourcePanel.KeyAttribute(definition.Element)!;
        var renamed = world.ReferencesTo(id, p.OldKey).GroupBy(r => r.Path, WpfNT.Designer.Serialization.Xaml.PathRules.Comparer).ToDictionary(g => g.Key, g => g.Select(r => r.Reference).ToList(), WpfNT.Designer.Serialization.Xaml.PathRules.Comparer);
        int count = renamed.Values.Sum(r => r.Count);
        renamed.TryAdd(id.Path, []);
        var changes = new List<(string Path, XamlDocument Before, XamlDocument After)>();
        foreach ((string path, List<ResourceReference> references) in renamed)
        {
            XamlDocument before = world.Get(path)!;
            IEnumerable<ResourceReference> spans = string.Equals(path, id.Path, WpfNT.Designer.Serialization.Xaml.PathRules.Comparison)
                ? [.. references, new ResourceReference(definition.Element, keyAttribute.ValueSpan.Start, keyAttribute.ValueSpan.Length)]
                : references;
            changes.Add((path, before, ResourcePanel.Rename(before, spans, newKey)));
        }

        // Nothing may find another resource afterwards (review of Phase 16s): every renamed reference still finds the
        // renamed resource, and every reference already written with the new key finds what it found before.
        ResourceWorld after = world.With(changes.Select(c => (c.Path, c.After)));
        foreach ((string path, List<ResourceReference> references) in renamed)
        {
            XamlDocument changed = after.Get(path)!;
            foreach (ResourceReference r in references)
            {
                if (after.Find(path, changed.Elements[r.Element.Index], newKey) != id)
                {
                    throw Captured(path, world.Get(path)!, r, $"would find another '{newKey}' than the renamed resource");
                }
            }
        }

        foreach ((string path, XamlDocument document) in world.Documents)
        {
            foreach (ResourceReference r in ResourcePanel.References(document, newKey))
            {
                if (world.Find(path, r.Element, newKey) != after.Find(path, after.Get(path)!.Elements[r.Element.Index], newKey))
                {
                    throw Captured(path, document, r, "would find the renamed resource instead of the one it finds now");
                }
            }
        }

        string[] written = await CommitScopeAsync(editor, [.. changes.Select(c => (string.Equals(c.Path, documentPath, WpfNT.Designer.Serialization.Xaml.PathRules.Comparison) ? null : c.Path, c.Before, c.After))], $"Rename resource {p.OldKey}", cancellationToken);
        return JsonSerializer.SerializeToElement(new ResourceRenameResult { References = count, Files = written }, ProtocolJsonContext.Default.ResourceRenameResult);

        RpcException Captured(string path, XamlDocument document, ResourceReference r, string what) =>
            new(RpcErrorCodes.InvalidParams, $"Renaming '{p.OldKey}' to '{newKey}' is refused: the reference in {Path.GetFileName(path)} at line {document.Position(r.Start).Line} {what}.");
    }

    private async Task<JsonElement> DeleteResourceAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (ResourceDeleteParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        List<ScopeFile> files = await ScopeFilesAsync(editor, cancellationToken, complete: true);
        ScopeTarget scope = FindScope(editor, files, p.Scope);
        ResourceDefinition definition = FindDefinition(scope, p.Key);
        var id = new DefinitionId(scope.Path ?? Path.GetFullPath(editor.Path), definition.Element.Index);
        int references = WorldOf(editor, files).ReferencesTo(id, p.Key).Count();
        if (references > 0 && p.Force != true)
        {
            return JsonSerializer.SerializeToElement(new ResourceDeleteResult { Deleted = false, References = references }, ProtocolJsonContext.Default.ResourceDeleteResult);
        }

        XamlDocument after = scope.Document.Apply(XamlEditor.RemoveElement(scope.Document, definition.Element));
        await CommitScopeAsync(editor, [(scope.Path, scope.Document, after)], $"Delete resource {p.Key}", cancellationToken);
        return JsonSerializer.SerializeToElement(new ResourceDeleteResult { Deleted = true, References = references }, ProtocolJsonContext.Default.ResourceDeleteResult);
    }

    private async Task<JsonElement> ApplyResourceAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (ResourceApplyParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        int index = ComponentIndex(editor, p.ComponentId);
        if (editor.IsLocked(index))
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, $"{p.ComponentId} is locked (d:IsLocked) and cannot be changed.");
        }

        await ApplyAsync(editor, () => editor.ApplyResourceAsync(index, p.Key), cancellationToken);
        return JsonSerializer.SerializeToElement(new ResourceApplyResult { PropertyName = editor.LastResourceKey ?? string.Empty }, ProtocolJsonContext.Default.ResourceApplyResult);
    }

    private async Task<JsonElement> AddResourceAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (ResourceAddParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        List<ScopeFile> files = await ScopeFilesAsync(editor, cancellationToken);
        ScopeTarget scope = FindScope(editor, files, p.Scope);
        XamlElement owner = scope.Document.Elements[scope.Owner];
        string x = ResourcePanel.XamlPrefix(owner)
            ?? throw new RpcException(RpcErrorCodes.InvalidRequest, "The file does not declare the XAML namespace (xmlns:x), so its resources cannot have keys.");

        // Keys taken anywhere in scope, so a new key never hides or is hidden by another.
        var taken = new HashSet<string>(StringComparer.Ordinal);
        foreach (XamlDocument d in files.Select(f => f.Document).Prepend(editor.Model))
        {
            foreach (XamlElement e in d.Elements)
            {
                if (ResourcePanel.KeyAttribute(e) is { } k)
                {
                    taken.Add(k.Value);
                }
            }
        }

        string Unique(string stem)
        {
            for (int n = 1; ; n++)
            {
                string candidate = stem + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (!taken.Contains(candidate))
                {
                    return candidate;
                }
            }
        }

        // WPF's names with the file's prefix for WPF's namespace when it is not the default (Phase 16r).
        string w = ResourcePanel.WpfQualifier(owner);
        string key;
        string markup;
        switch (p.Kind)
        {
            case ResourceAddKind.SolidColorBrush:
                key = Unique("Brush");
                markup = $"<{w}SolidColorBrush {x}:Key=\"{key}\" Color=\"#FF808080\"/>";
                break;
            case ResourceAddKind.LinearGradientBrush:
                key = Unique("GradientBrush");
                markup = $"<{w}LinearGradientBrush {x}:Key=\"{key}\" StartPoint=\"0,0\" EndPoint=\"1,1\">\n    <{w}GradientStop Color=\"#FFFFFFFF\" Offset=\"0\"/>\n    <{w}GradientStop Color=\"#FF000000\" Offset=\"1\"/>\n</{w}LinearGradientBrush>";
                break;
            case ResourceAddKind.Style:
            {
                XamlElement target = editor.Model.Elements[ComponentIndex(editor, p.ComponentId ?? throw new RpcException(RpcErrorCodes.InvalidParams, "A style needs the componentId of an element of its type."))];
                if (scope.Path is not null && target.Prefix.Length > 0 && ResourcePanel.NamespaceOf(owner, target.Prefix) != ResourcePanel.NamespaceOf(target, target.Prefix))
                {
                    throw new RpcException(RpcErrorCodes.InvalidRequest, $"{Path.GetFileName(scope.Path)} does not declare the {target.Prefix} namespace of {target.LocalName}.");
                }

                key = Unique(target.LocalName + "Style");
                markup = $"<{w}Style {x}:Key=\"{key}\" TargetType=\"{{{x}:Type {target.Name}}}\"/>";
                break;
            }

            default:
                key = Unique("String");
                markup = $"<{DesignCommands.SystemPrefixMarker}:String {x}:Key=\"{key}\">Text</{DesignCommands.SystemPrefixMarker}:String>";
                break;
        }

        (_, XamlDocument after) = Guard(() => AddResource(scope.Document, markup, scope.Owner));
        await CommitScopeAsync(editor, [(scope.Path, scope.Document, after)], $"Add resource {key}", cancellationToken);
        return JsonSerializer.SerializeToElement(new ResourceAddResult { Key = key }, ProtocolJsonContext.Default.ResourceAddResult);
    }

    private async Task<JsonElement> SetResourceValueAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (ResourceSetValueParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        List<ScopeFile> files = await ScopeFilesAsync(editor, cancellationToken);
        ScopeTarget scope = FindScope(editor, files, p.Scope);
        ResourceDefinition definition = FindDefinition(scope, p.Key);
        XamlDocument document = scope.Document;
        XamlElement element = definition.Element;
        bool brush = element.LocalName is "SolidColorBrush" or "LinearGradientBrush" or "RadialGradientBrush";
        string keyAttribute = ResourcePanel.KeyAttribute(element)!.Name;
        string prefix = element.Prefix.Length == 0 ? string.Empty : element.Prefix + ":";
        XamlDocument after;
        if (p.Text is { } text)
        {
            text = text.Trim();
            if (text.Length == 0 || text.StartsWith('{') || !ResourcePanel.IsValidKey(text))
            {
                throw new RpcException(RpcErrorCodes.InvalidParams, "A brush resource takes a colour (#AARRGGBB or a named colour).");
            }

            if (element.LocalName == "Color")
            {
                if (element.IsEmpty || element.EndTag is not { } end || element.Elements.Any())
                {
                    throw new RpcException(RpcErrorCodes.InvalidRequest, $"The colour '{p.Key}' is not written as text.");
                }

                after = document.Apply([new SourceEdit(element.StartTag.End, end.Start - element.StartTag.End, text)]);
            }
            else if (element.LocalName == "SolidColorBrush" && element.Attribute("Color") is not null)
            {
                after = document.Apply(XamlEditor.SetAttribute(document, element, "Color", text));
            }
            else if (brush)
            {
                after = Replace(document, element, $"<{prefix}SolidColorBrush {keyAttribute}=\"{p.Key}\" Color=\"{text}\"/>");
            }
            else
            {
                throw new RpcException(RpcErrorCodes.InvalidRequest, $"'{p.Key}' is a {element.LocalName}, not a brush or a colour.");
            }
        }
        else if (p.Markup is { } markup)
        {
            System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(markup, @"^\s*<(Linear|Radial)GradientBrush\b");
            if (!brush || !m.Success)
            {
                throw new RpcException(RpcErrorCodes.InvalidParams, "Only a brush resource can become a gradient brush.");
            }

            string trimmed = markup.Trim();
            int nameEnd = trimmed.IndexOf("GradientBrush", StringComparison.Ordinal) + "GradientBrush".Length;
            after = Replace(document, element, $"<{prefix}{trimmed[1..nameEnd]} {keyAttribute}=\"{p.Key}\"{trimmed[nameEnd..]}");
        }
        else
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, "Give a colour (text) or a gradient (markup).");
        }

        await CommitScopeAsync(editor, [(scope.Path, document, after)], $"Edit resource {p.Key}", cancellationToken);
        return Empty();
    }

    // Replaces an element with new markup at the same place, indented as its siblings.
    private static XamlDocument Replace(XamlDocument document, XamlElement element, string markup)
    {
        XamlElement parent = element.Parent!;
        int position = parent.Elements.Where(e => !e.IsPropertyElement).TakeWhile(e => e.Index != element.Index).Count();
        XamlDocument removed = document.Apply(XamlEditor.RemoveElement(document, element));
        try
        {
            XamlDocument after = removed.Apply(XamlEditor.InsertElement(removed, removed.Elements[parent.Index], position, markup));
            return after;
        }
        catch (XamlSyntaxException e)
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, $"The brush is not valid XAML: {e.Message}");
        }
    }

    private static T Guard<T>(Func<T> work)
    {
        try
        {
            return work();
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or XamlSyntaxException)
        {
            throw new RpcException(RpcErrorCodes.InvalidRequest, e.Message);
        }
    }

    /// <summary>
    /// Commits the panel's changes as one designer step: this document's part (null path) and at most one other
    /// file of the scope, which Phase 16g's <see cref="ApplyAsync"/> makes with it: in an IDE host through
    /// <c>host/editFile</c>, both as one IDE undo step; standalone on disk, linked to the step for undo and redo. If the
    /// other file cannot be changed, the document's part is taken back. A change of another file only is still a
    /// step of this document, with no text change of its own. A step that would change two other files is refused.
    /// Returns the other file changed, if any.
    /// </summary>
    private async Task<string[]> CommitScopeAsync(DocumentEditor editor, IReadOnlyList<(string? Path, XamlDocument Before, XamlDocument After)> changes, string label, CancellationToken cancellationToken)
    {
        (string? Path, XamlDocument Before, XamlDocument After)[] others = [.. changes.Where(c => c.Path is not null && c.After.Text != c.Before.Text)];
        if (others.Length > 1)
        {
            throw new RpcException(RpcErrorCodes.InvalidRequest,
                $"This changes {string.Join(" and ", others.Select(o => Path.GetFileName(o.Path)))}: the designer changes one other file per step. Change the key in the files' text instead.");
        }

        FileChange? linked = others.Length == 1 ? new FileChange(others[0].Path!, others[0].Before.Text, others[0].After.Text, AffectsRendering: true) : null;
        int ownIndex = changes.ToList().FindIndex(c => c.Path is null);
        XamlDocument? ownBefore = ownIndex >= 0 ? changes[ownIndex].Before : null;
        XamlDocument? ownAfter = ownIndex >= 0 ? changes[ownIndex].After : null;
        if (linked is null && (ownAfter is null || ownAfter.Text == ownBefore!.Text))
        {
            return [];
        }

        // The document's part was computed from its text before any wait for the IDE; it must still be that text.
        string expected = ownBefore?.Text ?? editor.Model.Text;
        XamlDocument target = ownAfter ?? editor.Model;
        await ApplyAsync(
            editor,
            () => editor.Model.Text == expected
                ? Task.FromResult(editor.CommitSource(target, allowEmpty: linked is not null))
                : throw new EditException("The document changed while the resources were read; try again."),
            cancellationToken,
            linkedFor: linked is null ? null : _ => linked,
            label: label);
        return linked is null ? [] : [linked.Path];
    }
}
