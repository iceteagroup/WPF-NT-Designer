// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using WpfNT.Designer.Core.Editing;
using WpfNT.Designer.Core.Hosting;
using WpfNT.Designer.Protocol;
using WpfNT.Designer.Protocol.JsonRpc;
using WpfNT.Designer.Protocol.Messages;
using WpfNT.Designer.Serialization.Xaml;
using WpfNT.Designer.Server.Documents;
using WpfNT.Designer.Server.Editing;
using WpfNT.Designer.Server.SurfaceHost;

namespace WpfNT.Designer.Server.Rpc;

/// <summary>Selection and editing requests (Phase 5). The server decides; the client only shows and drags.</summary>
internal sealed partial class DesignerSession
{
    private List<ClipboardItem>? clipboard;

    private async Task AttachEditorAsync(SurfaceDocument document, string path, CancellationToken cancellationToken)
    {
        if (!path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            document.Editor = new DocumentEditor(path, XamlDocument.Load(await File.ReadAllBytesAsync(path, cancellationToken)));
        }
        catch (Exception e) when (e is XamlSyntaxException or System.Text.DecoderFallbackException or IOException)
        {
            return; // shown with its diagnostics, but not editable until it parses
        }

        HostDocument host = document.Host;
        document.Editor.Host = edit => hosts.EditAsync(host, edit, CancellationToken.None);
        document.Editor.SetLayout(await hosts.LayoutAsync(document.Host, cancellationToken), document.Host.Inherited);
    }

    private DocumentEditor Editor(int documentId)
    {
        SurfaceDocument? document;
        lock (documents)
        {
            documents.TryGetValue(documentId, out document);
        }

        if (document is null)
        {
            throw new RpcException(RpcErrorCodes.DocumentNotFound, $"Document {documentId} is not open.");
        }

        return document.Editor ?? throw new RpcException(RpcErrorCodes.InvalidRequest, $"Document {documentId} cannot be edited (only well-formed XAML files can).");
    }

    private SurfaceDocument DocumentOf(DocumentEditor editor)
    {
        lock (documents)
        {
            return documents.Values.First(d => d.Editor == editor);
        }
    }

    private Task<JsonElement> HitTestAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (HitTestParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        int? index = editor.HitTest(p.Position.X, p.Position.Y);
        string[]? stack = p.Stack == true ? [.. editor.HitStack(p.Position.X, p.Position.Y).Select(ComponentIds.Of)] : null;
        return Json(new HitTestResult { ComponentId = index is int i ? ComponentIds.Of(i) : null, Stack = stack }, ProtocolJsonContext.Default.HitTestResult);
    }

    private async Task<JsonElement> SetSelectionAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (SelectionSetParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        if (editor.Select(p.ComponentIds.Select(ComponentIds.Parse), p.PrimaryId is null ? null : ComponentIds.Parse(p.PrimaryId)))
        {
            await SendSelectionAsync(p.DocumentId, editor);
        }

        return Empty();
    }

    // The moves whose elements the host hides while they last (drag session id → its document).
    private readonly ConcurrentDictionary<string, SurfaceDocument> hiddenDrags = new(StringComparer.Ordinal);

    private async Task<JsonElement> BeginDragAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (DragBeginParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        int[] indexes = [.. p.ComponentIds.Select(ComponentIds.Parse)];
        JsonElement package = await Guarded(() => Json(editor.BeginDrag(p.Kind, p.Handle, indexes, p.Pointer, registry.Settings.Current, p.ToolboxItemId), ProtocolJsonContext.Default.DragPackage));
        if (p.Kind == DragKind.Move && indexes.Length > 0)
        {
            // The moved elements are not drawn in their places while the drag lasts: the client draws their pictures
            // (from the frame as the drag began) where they go, so they are not seen twice.
            SurfaceDocument document = DocumentOf(editor);
            hiddenDrags[package.GetProperty("sessionId").GetString()!] = document;
            if (await hosts.HideForDragAsync(document.Host, indexes, cancellationToken))
            {
                document.Streamer.Invalidate();
            }
        }

        return package;
    }

    // Draws again the elements a move hid, before its drop changes them or after its cancel.
    private async Task ShowDraggedAsync(string sessionId, CancellationToken cancellationToken)
    {
        if (hiddenDrags.TryRemove(sessionId, out SurfaceDocument? document) && await hosts.HideForDragAsync(document.Host, [], cancellationToken))
        {
            document.Streamer.Invalidate();
        }
    }

    private async Task<JsonElement> CommitDragAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (DragCommitParams)parameters;
        DocumentEditor editor = FindDragEditor(p.SessionId);
        await ShowDraggedAsync(p.SessionId, cancellationToken);
        await ApplyAsync(editor, () => editor.CommitDragAsync(p.SessionId, p.Bounds, p.TargetParentId, p.Copy == true), cancellationToken);
        return Empty();
    }

    private async Task<JsonElement> CancelDragAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (DragCancelParams)parameters;
        FindDragEditor(p.SessionId).CancelDrag(p.SessionId);
        await ShowDraggedAsync(p.SessionId, cancellationToken);
        return Empty();
    }

    private async Task<JsonElement> AddComponentAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (ComponentAddParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        await ApplyAsync(editor, () => editor.AddAsync(p.ToolboxItemId, ComponentIds.Parse(p.ParentId), (p.Bounds.X, p.Bounds.Y, p.Bounds.Width, p.Bounds.Height), p.Index, p.Placed ?? true, Values(p.Properties), p.ReplaceContent == true), cancellationToken);
        return JsonSerializer.SerializeToElement(new ComponentAddResult { ComponentId = ComponentIds.Of(editor.Selection.FirstOrDefault()) }, ProtocolJsonContext.Default.ComponentAddResult);
    }

    private async Task<JsonElement> DeleteComponentsAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (ComponentDeleteParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        await ApplyAsync(editor, () => Task.FromResult(editor.Delete([.. p.ComponentIds.Select(ComponentIds.Parse)])), cancellationToken,
            linkedFor: await HandlesFollowAsync(editor, cancellationToken));
        return Empty();
    }

    // A VB code-behind's Handles items follow a removed or renamed element in the same step (review of PR 39): a Handles
    // item without its WithEvents field (the x:Name's) does not compile. Null for a C# code-behind.
    private async Task<Func<EditResult, FileChange?>?> HandlesFollowAsync(DocumentEditor editor, CancellationToken cancellationToken)
    {
        if (editor.XClass is not { } xClass || CodeBehind.PathOf(editor.Path) is not { } codePath || !CodeBehind.IsVisualBasic(codePath))
        {
            return null;
        }

        (string? code, _) = await TryReadOtherFileAsync(DocumentOf(editor), codePath, cancellationToken);
        return code is null ? null : result =>
            CodeBehind.FollowNames(code, xClass, CodeBehind.XamlNames(result.OldText), CodeBehind.XamlNames(result.NewText)) is { } text
                ? new FileChange(codePath, code, text, AffectsRendering: false)
                : null;
    }

    private Task<JsonElement> CopyAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (ClipboardCopyParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        try
        {
            editor.Copy([.. p.ComponentIds.Select(ComponentIds.Parse)]);
        }
        catch (EditException e)
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, e.Message);
        }

        clipboard = editor.Clipboard;
        return Task.FromResult(Empty());
    }

    private async Task<JsonElement> CutAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (ClipboardCutParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        await ApplyAsync(editor, () => Task.FromResult(editor.Cut([.. p.ComponentIds.Select(ComponentIds.Parse)])), cancellationToken,
            linkedFor: await HandlesFollowAsync(editor, cancellationToken));
        clipboard = editor.Clipboard;
        return Empty();
    }

    private async Task<JsonElement> PasteAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (ClipboardPasteParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        editor.Clipboard = clipboard;
        await ApplyAsync(editor, () => editor.PasteAsync(p.TargetParentId is null ? null : ComponentIds.Parse(p.TargetParentId)), cancellationToken);
        return Empty();
    }

    private Task<JsonElement> OutlineAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (DocumentOutlineParams)parameters;
        return Json(new DocumentOutlineResult { Nodes = Editor(p.DocumentId).Outline() }, ProtocolJsonContext.Default.DocumentOutlineResult);
    }

    // ---------------------------------------------------------------- extensions: smart tags, editors, adorners

    private async Task<JsonElement> ListActionsAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (ActionListParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        SurfaceDocument document = DocumentOf(editor);
        HostResponse response = await hosts.ActionsAsync(document.Host, ComponentIndex(editor, p.ComponentId), cancellationToken);
        await ReportFailuresAsync(document.Id, response.Failures ?? []);
        ActionItem[] items = [.. (response.Actions ?? []).Select(a => new ActionItem
        {
            Id = a.Id,
            Kind = a.Kind switch { "method" => ActionItemKind.Method, "property" => ActionItemKind.Property, "header" => ActionItemKind.Header, _ => ActionItemKind.Text },
            DisplayName = a.DisplayName,
            Category = a.Category,
            Description = a.Description,
        })];
        return JsonSerializer.SerializeToElement(new ActionListResult { Items = items }, ProtocolJsonContext.Default.ActionListResult);
    }

    private async Task<JsonElement> InvokeActionAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (ActionInvokeParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        int index = ComponentIndex(editor, p.ComponentId);
        await ApplyAsync(editor, () => editor.InvokeAsync(index, p.ActionId), cancellationToken);
        return Empty();
    }

    private async Task<JsonElement> OpenEditorAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (PropertyOpenEditorParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        if (p.ComponentIds.Length != 1)
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, "Open an editor for exactly one component.");
        }

        int index = ComponentIndex(editor, p.ComponentIds[0]);
        // The extended part of an extended editor (Phase 16d) is named with a prefix the surface host knows.
        return await OpenEditorSurfaceAsync(p.DocumentId, editor, index, p.Extended == true ? SurfaceHost.HostDesign.ExtendedEditorPrefix + p.Name : p.Name, p.Theme, cancellationToken);
    }

    // A category editor of one component (Phase 16d), streamed like a property editor.
    private async Task<JsonElement> OpenCategoryEditorAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (PropertyOpenCategoryEditorParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        int index = ComponentIndex(editor, p.ComponentId);
        return await OpenEditorSurfaceAsync(p.DocumentId, editor, index, SurfaceHost.HostDesign.CategoryEditorPrefix + p.EditorId, p.Theme, cancellationToken);
    }

    // The designer's theme changed: an open editor surface is drawn in the new colours (it keeps its state).
    private async Task<JsonElement> SetEditorThemeAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (EditorSetThemeParams)parameters;
        if (!IsEditorSurface(p.DocumentId))
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, "Only editor surfaces take a theme; the design surface is never re-themed.");
        }

        SurfaceDocument surface = Surface(p.DocumentId);
        await hosts.SetEditorThemeAsync(surface.Host, p.Theme, cancellationToken);
        surface.Streamer.Invalidate();
        return Empty();
    }

    private async Task<JsonElement> OpenEditorSurfaceAsync(int documentId, DocumentEditor editor, int index, string name, EditorTheme? theme, CancellationToken cancellationToken)
    {
        // "Add another item" (Phase 16e) offers the controls of this document's toolbox, with Choose Items' changes.
        (IEnumerable<Toolbox.Item> project, ToolboxSelection selection, HostToolboxType[] referenced) = await ToolboxSourcesAsync(DocumentOf(editor), cancellationToken);
        HostTypeRef[] toolbox = [.. Toolbox.Entries(project, selection, referenced).Select(Toolbox.TypeRef)];
        await hosts.QueryAsync(DocumentOf(editor).Host, new HostRequest { Id = 0, Operation = HostOperation.EditorTypes, Types = toolbox }, cancellationToken);

        int host = await hosts.HostIdAsync(DocumentOf(editor).Host, cancellationToken);
        (SurfaceDocument surface, int id) = await OpenSurfaceAsync($"{SurfaceHost.SurfaceHostMain.EditorPrefix}{host}:{index}:{name}", cancellationToken, theme);
        registry.SetEditorOwner(id, documentId);
        return JsonSerializer.SerializeToElement(
            new PropertyOpenEditorResult { EditorDocumentId = id, Size = new Size { Width = surface.Host.Width, Height = surface.Host.Height } },
            ProtocolJsonContext.Default.PropertyOpenEditorResult);
    }

    // ---------------------------------------------------------------- property grid and events

    private async Task<JsonElement> ListPropertiesAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (PropertyListParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        int[] indexes = [.. p.ComponentIds.Select(id => ComponentIndex(editor, id))];
        HostResponse response = await hosts.QueryAsync(DocumentOf(editor).Host, new HostRequest { Id = 0, Operation = HostOperation.Properties, Indexes = indexes, WithEvents = editor.XClass is not null }, cancellationToken);
        if (response.Error is not null)
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, response.Error);
        }

        var result = new PropertyListResult
        {
            Properties = [.. (response.Properties ?? []).Select(r => new Protocol.Messages.PropertyInfo
            {
                Name = r.Name,
                Category = r.Category,
                Type = r.Type,
                DisplayValue = r.DisplayValue,
                IsReadOnly = r.IsReadOnly,
                ValueSource = r.ValueSource switch
                {
                    "local" => PropertyValueSource.Local,
                    "style" => PropertyValueSource.Style,
                    "inherited" => PropertyValueSource.Inherited,
                    "expression" => PropertyValueSource.Expression,
                    _ => PropertyValueSource.Default,
                },
                HasEditor = r.HasEditor,
                StandardValues = r.StandardValues,
                IsBindable = r.IsBindable ? true : null,
                Markup = r.Markup,
                ObjectId = r.ObjectIndex >= 0 ? ComponentIds.Of(r.ObjectIndex) : null,
                ObjectType = r.ObjectIndex >= 0 ? r.ObjectType : null,
                CanCreate = r.CanCreate ? true : null,
                IsSet = r.IsSet ? true : null,
                // A d: value (Phase 16p) overrides the property on the surface: the grid marks it.
                DesignTimeValue = indexes.Length == 1 ? XamlLoader.DesignOverrideAttribute(editor.Model.Elements[indexes[0]], r.Name)?.Value : null,
                ExtendedEditor = r.ExtendedEditor ? true : null,
                CategoryEditor = r.CategoryEditor,
            })],
            Categories = response.CategoryEditors is { Length: > 0 } categoryEditors
                ? [.. categoryEditors.Select(c => new PropertyCategory { Name = c.Category, Editor = new CategoryEditorInfo { Id = c.Id, Title = c.Title } })]
                : null,
            Events = await EventsAsync(editor, indexes, response.Events ?? [], cancellationToken),
            Title = Title(editor, p.ComponentIds),
            TypeName = p.ComponentIds.Length == 1 ? editor.Outline().FirstOrDefault(n => n.ComponentId == p.ComponentIds[0])?.TypeName ?? editor.Model.Elements[indexes[0]].LocalName : null,
            ComponentName = p.ComponentIds.Length == 1 ? NameOf(editor.Model.Elements[indexes[0]]) : null,
        };
        return JsonSerializer.SerializeToElement(result, ProtocolJsonContext.Default.PropertyListResult);
    }

    // The events of the grid: the handler the XAML wires, else, in a Visual Basic code-behind, the method whose Handles
    // clause names the element's event.
    private async Task<EventInfo[]> EventsAsync(DocumentEditor editor, int[] indexes, IEnumerable<HostEvent> events, CancellationToken cancellationToken)
    {
        EventInfo[] result = [.. events.Select(e => new EventInfo { Name = e.Name, Category = e.Category, Handler = e.Handler })];
        if (indexes.Length != 1 || result.Length == 0 || editor.XClass is not { } xClass || CodeBehind.PathOf(editor.Path) is not { } codePath || !CodeBehind.IsVisualBasic(codePath))
        {
            return result;
        }

        (string? code, _) = await TryReadOtherFileAsync(DocumentOf(editor), codePath, cancellationToken);
        if (code is null)
        {
            return result;
        }

        XamlElement element = editor.Model.Elements[indexes[0]];
        bool isRoot = ReferenceEquals(element, editor.Model.Root);
        return [.. result.Select(e => e.Handler is null && CodeBehind.HandlesHandler(code, xClass, NameOf(element), isRoot, e.Name) is { } handles ? e with { Handler = handles } : e)];
    }

    private static string? NameOf(XamlElement element) =>
        element.Attributes.FirstOrDefault(a => a.Name.EndsWith(":Name", StringComparison.Ordinal) && !a.Name.StartsWith("xmlns:", StringComparison.Ordinal))?.Value is { Length: > 0 } x ? x
        : element.Attribute("Name")?.Value is { Length: > 0 } n ? n : null;

    // Convert to Local Value (Phase 16n): the surface host knows the current value.
    private async Task<JsonElement> ConvertToLocalAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (PropertyConvertToLocalParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        int[] indexes = [.. p.ComponentIds.Select(id => ComponentIndex(editor, id))];
        await ApplyAsync(editor, () => editor.PropertyCommandAsync(indexes, p.Name, "local"), cancellationToken);
        return Empty();
    }

    private async Task<JsonElement> NewTypesAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (PropertyNewTypesParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        int index = ComponentIndex(editor, p.ComponentId);
        HostResponse response = await hosts.QueryAsync(DocumentOf(editor).Host, new HostRequest { Id = 0, Operation = HostOperation.NewTypes, Index = index, Name = p.Name }, cancellationToken);
        if (!response.Ok)
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, response.Error ?? "The types could not be listed.");
        }

        return JsonSerializer.SerializeToElement(
            new PropertyNewTypesResult { Types = [.. (response.NewTypes ?? []).Select(t => new NewTypeInfo { TypeId = t.TypeId, Name = t.Name })] },
            ProtocolJsonContext.Default.PropertyNewTypesResult);
    }

    private async Task<JsonElement> NewObjectAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (PropertyNewParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        int[] indexes = [.. p.ComponentIds.Select(id => ComponentIndex(editor, id))];
        await ApplyAsync(editor, () => editor.PropertyCommandAsync(indexes, p.Name, "new", p.TypeId), cancellationToken);
        return Empty();
    }

    private async Task<JsonElement> SetTransformAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (PropertySetTransformParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        int[] indexes = [.. p.ComponentIds.Select(id => ComponentIndex(editor, id))];
        if (p.Values.Length == 0)
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, "Give at least one transform value.");
        }

        await ApplyAsync(editor, () => editor.PropertyCommandAsync(indexes, p.Name, "transform", values: Values(p.Values)), cancellationToken);
        return Empty();
    }

    // Go To Source and Edit Resource (Phase 16n): where a property is written, or where its resource is defined.
    private Task<JsonElement> LocatePropertyAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (PropertyLocateParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        XamlDocument model = editor.Model;
        XamlElement element = model.Elements[ComponentIndex(editor, p.ComponentId)];
        TextSpan span = PropertyLocator.Find(model, element, p.Name, p.Resource == true)
            ?? throw new RpcException(RpcErrorCodes.InvalidParams, p.Resource == true
                ? $"The resource {p.Name} refers to is not defined in this document."
                : $"{p.Name} is not set in the XAML.");
        (int line, int column) = model.Position(span.Start);
        return Task.FromResult(JsonSerializer.SerializeToElement(
            new PropertyLocateResult { Path = editor.Path, Line = line, Column = column, Start = span.Start, Length = span.Length },
            ProtocolJsonContext.Default.PropertyLocateResult));
    }

    private static string? Title(DocumentEditor editor, string[] componentIds)
    {
        if (componentIds.Length != 1)
        {
            return componentIds.Length == 0 ? null : $"{componentIds.Length} controls";
        }

        OutlineNode? node = editor.Outline().FirstOrDefault(n => n.ComponentId == componentIds[0]);
        return node is null ? null : node.Name is { } name ? $"{name} ({node.TypeName})" : node.TypeName;
    }

    private async Task<JsonElement> SetPropertyAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (PropertySetParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        int[] indexes = [.. p.ComponentIds.Select(id => ComponentIndex(editor, id))];
        string? text = p.Text ?? p.Value switch
        {
            { ValueKind: JsonValueKind.String } v => v.GetString(),
            { ValueKind: JsonValueKind.Number } v => v.GetRawText(),
            { ValueKind: JsonValueKind.True } => "True",
            { ValueKind: JsonValueKind.False } => "False",
            _ => null,
        };
        await ApplyAsync(editor, () => p.DesignTime == true ? editor.SetDesignTimeValueAsync(indexes, p.Name, text)
            : p.Markup is { } markup ? editor.SetPropertyMarkupAsync(indexes, p.Name, markup) : editor.SetPropertyAsync(indexes, p.Name, text), cancellationToken,
            linkedFor: p.Name is "Name" or "x:Name" && p.DesignTime != true ? await HandlesFollowAsync(editor, cancellationToken) : null);
        return Empty();
    }

    // Creates a handler stub in the code-behind and wires it, as one step: through the IDE's buffer of the code-behind in
    // an IDE host (Phase 16g), on disk standalone.
    private async Task<JsonElement> CreateEventAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (EventCreateParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        int index = ComponentIndex(editor, p.ComponentId);
        string xClass = editor.XClass ?? throw new RpcException(RpcErrorCodes.InvalidRequest, "The document has no x:Class, so it has no code-behind for handlers.");
        // C# or, since Phase 16q, Visual Basic.
        string codePath = CodeBehind.PathOf(editor.Path)
            ?? throw new RpcException(RpcErrorCodes.InvalidRequest, $"The code-behind {Path.GetFileName(editor.Path)}.cs does not exist.");

        XamlElement element = editor.Model.Elements[index];
        string owner = element.Attributes.FirstOrDefault(a => a.Name.EndsWith(":Name", StringComparison.Ordinal))?.Value
            ?? element.Attribute("Name")?.Value ?? element.LocalName;
        // Not asked for by name, the handler the XAML has is the one: a double-click on an element that is wired already opens
        // it, whatever it is called, and writes no other in its place.
        string handler = p.Handler ?? (element.Attribute(p.Name)?.Value is { Length: > 0 } wired ? wired.Trim() : $"{owner}_{p.Name}");
        if (!System.Text.RegularExpressions.Regex.IsMatch(handler, @"^[A-Za-z_][A-Za-z0-9_]*$"))
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, $"'{handler}' is not a valid method name.");
        }

        SurfaceDocument document = DocumentOf(editor);
        HostResponse signature = await hosts.QueryAsync(document.Host, new HostRequest { Id = 0, Operation = HostOperation.EventSignature, Index = index, Name = p.Name }, cancellationToken);
        if (signature.Error is not null)
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, signature.Error);
        }

        // The code-behind as the IDE has it (Phase 16g): its unsaved buffer when it is open there. C# or Visual Basic (Phase 16q).
        string code = await ReadOtherFileAsync(document, codePath, cancellationToken);
        if (CodeBehind.IsVisualBasic(codePath) && element.Attribute(p.Name) is null
            && CodeBehind.HandlesHandler(code, xClass, NameOf(element), ReferenceEquals(element, editor.Model.Root), p.Name) is { } handles)
        {
            // A VB handler wired by its Handles clause: the XAML gets no attribute, which would run it twice.
            if (p.Handler is not null && !string.Equals(p.Handler, handles, StringComparison.OrdinalIgnoreCase))
            {
                throw new RpcException(RpcErrorCodes.InvalidParams, $"{p.Name} is handled by {handles} (its Handles clause in {Path.GetFileName(codePath)}): remove the clause there to wire another handler.");
            }

            (int handlesLine, int handlesColumn) = CodeBehind.Locate(code, visualBasic: true, xClass, handles);
            return JsonSerializer.SerializeToElement(new EventCreateResult { Handler = handles, CodePath = codePath, Line = handlesLine, Column = handlesColumn }, ProtocolJsonContext.Default.EventCreateResult);
        }

        HandlerResult added = await Guarded(() => Task.FromResult(CodeBehind.IsVisualBasic(codePath)
            ? CodeBehind.AddVisualBasicHandler(code, xClass, handler, signature.Parameters ?? [], CodeBehind.ProjectImports(codePath))
            : CodeBehind.AddHandler(code, xClass, handler, signature.Parameters ?? [])));
        FileChange? stub = added.Edit is null ? null : new FileChange(codePath, code, added.NewText, AffectsRendering: false);
        if (element.Attribute(p.Name)?.Value != handler)
        {
            // One step: the attribute and the stub (one undo in the IDE, and in the designer's own history).
            await ApplyAsync(editor, () => editor.SetEventAsync(index, p.Name, handler), cancellationToken, linkedFor: _ => stub, label: $"Add {handler}");
        }
        else if (stub is not null)
        {
            // The attribute is there already: only the code-behind changes.
            FileOutcome outcome = await ApplyFileChangeAsync(document, stub, null, editor.Model.Text, $"Add {handler}", cancellationToken);
            if (!outcome.Done)
            {
                throw new RpcException(RpcErrorCodes.InvalidRequest, outcome.Problem!);
            }
        }

        return JsonSerializer.SerializeToElement(new EventCreateResult { Handler = handler, CodePath = codePath, Line = added.Line, Column = added.Column }, ProtocolJsonContext.Default.EventCreateResult);
    }

    // F2, Edit Text (Phase 16l): where the in-place box goes and what it holds; the commit is property/set.
    private async Task<JsonElement> TextEditAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (TextEditParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        int index = ComponentIndex(editor, p.ComponentId);
        if (editor.IsLocked(index))
        {
            throw new RpcException(RpcErrorCodes.InvalidRequest, $"{editor.Model.Elements[index].LocalName} is locked: unlock it in the Document Outline first.");
        }

        HostResponse answer = await hosts.QueryAsync(DocumentOf(editor).Host, new HostRequest { Id = 0, Operation = HostOperation.TextEdit, Index = index }, cancellationToken);
        if (answer.Error is not null || answer.TextEdit is not { } t)
        {
            throw new RpcException(RpcErrorCodes.InvalidRequest, answer.Error ?? "The text cannot be edited here.");
        }

        return JsonSerializer.SerializeToElement(new TextEditInfo
        {
            Property = t.Property,
            Text = t.Text,
            Bounds = new Rect { X = t.X, Y = t.Y, Width = t.Width, Height = t.Height },
            FontFamily = t.FontFamily,
            FontSize = t.FontSize,
            FontWeight = t.FontWeight,
            Italic = t.Italic,
        }, ProtocolJsonContext.Default.TextEditInfo);
    }

    // View Code (F7) and opening a handler (Phase 16q): the code-behind next to the document, never a path the client names.
    private async Task<JsonElement> LocateCodeAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (CodeLocateParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        string xClass = editor.XClass ?? throw new RpcException(RpcErrorCodes.InvalidRequest, "The document has no x:Class, so it has no code-behind.");
        string codePath = CodeBehind.PathOf(editor.Path)
            ?? throw new RpcException(RpcErrorCodes.InvalidRequest, "The document has no code-behind (.xaml.cs or .xaml.vb) next to it.");
        // As the IDE has it (its unsaved buffer, Phase 16g), so the line is the one the IDE shows.
        string code = await ReadOtherFileAsync(DocumentOf(editor), codePath, cancellationToken);
        (int line, int column) = CodeBehind.Locate(code, CodeBehind.IsVisualBasic(codePath), xClass, p.Handler);
        return JsonSerializer.SerializeToElement(
            new CodeLocateResult { Path = codePath, Line = line, Column = column, Text = p.IncludeText == true ? code : null },
            ProtocolJsonContext.Default.CodeLocateResult);
    }

    private async Task<JsonElement> GridTrackAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (GridTrackParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        int index = ComponentIndex(editor, p.ComponentId);
        var track = new HostTrack(
            p.Kind == GridTrackKind.Row,
            p.Action switch
            {
                GridTrackAction.Insert => "insert",
                GridTrackAction.Remove => "remove",
                GridTrackAction.SetKind => "setKind",
                GridTrackAction.Resize => "resize",
                GridTrackAction.InsertBefore => "insertBefore",
                GridTrackAction.InsertAfter => "insertAfter",
                GridTrackAction.MoveBefore => "moveBefore",
                GridTrackAction.MoveAfter => "moveAfter",
                GridTrackAction.Delete => "delete",
                _ => throw new RpcException(RpcErrorCodes.InvalidParams, $"Unknown Grid track action {p.Action}."),
            },
            p.Position ?? 0,
            p.Index ?? -1,
            p.Size ?? 0,
            p.SizeKind switch { GridTrackSizeKind.Pixel => "pixel", GridTrackSizeKind.Star => "star", GridTrackSizeKind.Auto => "auto", _ => null });
        if (p.Action == GridTrackAction.SetKind && p.SizeKind is null)
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, "setKind needs a sizeKind.");
        }

        if (p.Action != GridTrackAction.Insert && p.Index is null)
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, $"{track.Action} needs an index.");
        }

        await ApplyAsync(editor, () => editor.GridTrackAsync(index, track), cancellationToken);
        return Empty();
    }

    // The outline's eye and padlock (Phase 16m): d:IsHidden and d:IsLocked, one undo step for both.
    private async Task<JsonElement> SetDesignFlagsAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (ComponentSetDesignFlagsParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        int[] indexes = [.. p.ComponentIds.Select(id => ComponentIndex(editor, id))];
        if (indexes.Length == 0 || (p.IsHidden is null && p.IsLocked is null))
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, "Give at least one element and isHidden or isLocked.");
        }

        await ApplyAsync(editor, () => editor.SetDesignFlagsAsync(indexes, p.IsHidden, p.IsLocked), cancellationToken);
        return Empty();
    }

    private async Task<JsonElement> PinAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (LayoutPinParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        int index = ComponentIndex(editor, p.ComponentId);
        await ApplyAsync(editor, () => editor.PinAsync(index, p.Side), cancellationToken);
        return Empty();
    }

    private async Task<JsonElement> CreateResourceAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (ResourceCreateParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        int index = ComponentIndex(editor, p.ComponentId);
        string kind = p.Kind switch
        {
            ResourceCreateKind.StyleCopy => "styleCopy",
            ResourceCreateKind.StyleEmpty => "styleEmpty",
            ResourceCreateKind.TemplateCopy => "templateCopy",
            ResourceCreateKind.TemplateEmpty => "templateEmpty",
            _ => "convert",
        };
        if (p.Kind == ResourceCreateKind.Convert && string.IsNullOrEmpty(p.PropertyName))
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, "Convert needs a propertyName.");
        }

        // Edit a Copy of an additional template written in App.xaml or a dictionary (Phase 16q): its text there.
        string? sourceMarkup = p.Kind == ResourceCreateKind.TemplateCopy && p.TemplateProperty is { } property && property != "Template"
            ? await ExternalTemplateTextAsync(editor, index, property, cancellationToken)
            : null;
        if (!string.IsNullOrEmpty(p.TargetPath))
        {
            // Phase 15e: the application or a resource dictionary.
            string? key = await CreateExternalResourceAsync(editor, index, kind, p, cancellationToken, sourceMarkup);
            return JsonSerializer.SerializeToElement(new ResourceCreateResult { Key = key }, ProtocolJsonContext.Default.ResourceCreateResult);
        }

        int? owner = string.IsNullOrEmpty(p.OwnerId) ? null : ComponentIndex(editor, p.OwnerId);
        await ApplyAsync(editor, () => editor.CreateResourceAsync(index, kind, p.Key, p.Kind == ResourceCreateKind.Convert ? p.PropertyName : p.TemplateProperty, p.ApplyToAll == true, sourceMarkup: sourceMarkup, owner: owner), cancellationToken);
        return JsonSerializer.SerializeToElement(new ResourceCreateResult { Key = editor.LastResourceKey }, ProtocolJsonContext.Default.ResourceCreateResult);
    }

    private async Task<JsonElement> ArrangeAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (LayoutArrangeParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        int[] indexes = [.. p.ComponentIds.Select(id => ComponentIndex(editor, id))];
        if (indexes.Length == 0)
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, "Give at least one element.");
        }

        await ApplyAsync(editor, () => editor.ArrangeAsync(indexes, p.Command, p.ContainerType), cancellationToken);
        return Empty();
    }

    private async Task<JsonElement> ReparentAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (ComponentReparentParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        int[] indexes = [.. p.ComponentIds.Select(id => ComponentIndex(editor, id))];
        int parent = ComponentIndex(editor, p.ParentId);
        await ApplyAsync(editor, () => editor.ReparentAsync(indexes, parent, p.Index, Values(p.Properties)), cancellationToken);
        return Empty();
    }

    private static HostPropertyValue[] Values(PropertyValue[]? values) => [.. (values ?? []).Select(v => new HostPropertyValue(v.Name, v.Text))];

    // Several properties in one undo step (Phase 14).
    private async Task<JsonElement> SetPropertiesAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (PropertySetManyParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        int[] indexes = [.. p.ComponentIds.Select(id => ComponentIndex(editor, id))];
        if (p.Values.Length == 0)
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, "Give at least one property value.");
        }

        await ApplyAsync(editor, () => editor.SetPropertiesAsync(indexes, Values(p.Values)), cancellationToken);
        return Empty();
    }

    private static int ComponentIndex(DocumentEditor editor, string componentId)
    {
        int index = ComponentIds.Parse(componentId);
        return index >= 0 && index < editor.Model.Elements.Count ? index : throw new RpcException(RpcErrorCodes.InvalidParams, $"{componentId} does not exist.");
    }

    // The live view changed without a source change (a design-time view): measure, render and draw the glyphs again.
    private async Task RefreshViewAsync(SurfaceDocument document, DocumentEditor editor, CancellationToken cancellationToken)
    {
        editor.SetLayout(await hosts.LayoutAsync(document.Host, cancellationToken), document.Host.Inherited);
        document.Streamer.Invalidate();
        await NotifyAsync(document.Id, "glyphs/update", new GlyphsUpdateParams { DocumentId = document.Id, Glyphs = editor.Glyphs() }, ProtocolJsonContext.Default.GlyphsUpdateParams);
        await NotifyAsync(document.Id, "document/viewChanged", new DocumentViewChangedParams { DocumentId = document.Id }, ProtocolJsonContext.Default.DocumentViewChangedParams);
    }

    // Lays the document out again (after a reload or a surface host restart) and keeps the selection. An element of an
    // open menu (Phase 16q) is laid out only while the host shows that menu, which a new host, or a reload that carried
    // no menu over, does only once it is sent the selection: a selected menu element missing from the layout has the
    // host show the selection's menus first, then the layout is taken again.
    private async Task LayOutKeepingMenusAsync(SurfaceDocument document, DocumentEditor editor, CancellationToken cancellationToken)
    {
        int[] before = [.. editor.Selection];
        editor.SetLayout(await hosts.LayoutAsync(document.Host, cancellationToken), document.Host.Inherited);
        if (before.Length == editor.Selection.Count || document.Streamer.Viewport is not { } viewport
            || !before.Except(editor.Selection).Any(i => InMenu(editor.Model, i)))
        {
            return;
        }

        (HostResponse response, _) = await hosts.AdornersAsync(document.Host, before[0], viewport, (uint)document.Id, allowCompression, selectionChanged: false, cancellationToken, before);
        await ReportFailuresAsync(document.Id, response.Failures ?? []);
        if (!response.ViewChanged)
        {
            return;
        }

        editor.SetLayout(await hosts.LayoutAsync(document.Host, cancellationToken), document.Host.Inherited);
        editor.Select(before, before[0]);
        document.Streamer.Invalidate();
        await NotifyAsync(document.Id, "document/viewChanged", new DocumentViewChangedParams { DocumentId = document.Id }, ProtocolJsonContext.Default.DocumentViewChangedParams);

        static bool InMenu(XamlDocument model, int index)
        {
            for (XamlElement? e = index < model.Elements.Count ? model.Elements[index] : null; e is not null; e = e.Parent)
            {
                if (e.LocalName is "MenuItem" or "ContextMenu")
                {
                    return true;
                }
            }

            return false;
        }
    }

    // The server-rendered glyph layer (custom adorners) for the primary selection, sent as a frame when it changes.
    // Selection behaviors (the shown tab, an opened Expander, a ScrollViewer bringing the selection into view) run only
    // when the primary selection changed (Phase 16e): a refresh after an edit or a layout keeps what the user scrolled.
    private async Task SendAdornersAsync(SurfaceDocument document, DocumentEditor editor, bool selectionChanged)
    {
        int[] selection = [.. editor.Selection];
        if (document.Streamer.Viewport is not { } viewport)
        {
            // No surface shown yet: extensions still get the selection (the Selection context item; Phase 16r).
            HostResponse selected = await hosts.QueryAsync(document.Host, new HostRequest { Id = 0, Operation = HostOperation.ViewOptions, Selection = selection });
            await ReportFailuresAsync(document.Id, selected.Failures ?? []);
            return;
        }

        int primary = selection.Length > 0 ? selection[0] : -1;
        (HostResponse response, byte[] frame) = await hosts.AdornersAsync(document.Host, primary, viewport, (uint)document.Id, allowCompression, selectionChanged, selection: selection);
        await ReportFailuresAsync(document.Id, response.Failures ?? []);
        if (response.ViewChanged)
        {
            await RefreshViewAsync(document, editor, CancellationToken.None);
        }

        bool empty = frame.Length <= Protocol.Frames.FrameCodec.HeaderSize;
        if (empty && !document.HasGlyphLayer)
        {
            return;
        }

        document.HasGlyphLayer = !empty;
        await document.SendFrame(frame);
    }

    // WPF NT's controls, the project's own and its references' (listed by the surface host, which has the project's code).
    private async Task<JsonElement> ListToolboxAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (ToolboxListParams)parameters;
        SurfaceDocument? document = null;
        lock (documents)
        {
            if (p.DocumentId is int id)
            {
                documents.TryGetValue(id, out document);
            }
        }

        (IEnumerable<Toolbox.Item> project, ToolboxSelection selection, HostToolboxType[] referenced) = await ToolboxSourcesAsync(document, cancellationToken);
        ToolboxListResult result = Toolbox.List(project, selection, referenced);
        if (document?.Editor is { } editor && result.Items.Length > 0)
        {
            // What the selection's context takes (Visual Studio's [ToolboxItemFilter] matching): the rest is disabled.
            Toolbox.Item[] entries = [.. Toolbox.Entries(project, selection, referenced)];
            HostResponse support = await hosts.QueryAsync(document.Host, new HostRequest
            {
                Id = 0,
                Operation = HostOperation.ToolboxSupport,
                Indexes = [ToolboxContext(editor, p.ComponentId)],
                Types = [.. entries.Select(Toolbox.TypeRef)],
            }, cancellationToken);
            if (support.Supported is { } supported && supported.Length == result.Items.Length)
            {
                result = result with { Items = [.. result.Items.Select((item, i) => supported[i] ? item : item with { Disabled = true })] };
            }
        }

        return JsonSerializer.SerializeToElement(result, ProtocolJsonContext.Default.ToolboxListResult);
    }

    // The element toolbox items would be added to for a selection: the selected element when it takes children or
    // text, else the nearest one around it; the root without a selection.
    private static int ToolboxContext(DocumentEditor editor, string? componentId)
    {
        int start = componentId is null ? -1 : ComponentIds.Parse(componentId);
        for (int i = start; i >= 0 && editor.Layout[i] is { } element; i = element.ParentIndex)
        {
            if (element.AcceptsChildren || element.AcceptsInlines)
            {
                return i;
            }
        }

        return editor.Layout.Root?.Index ?? 0;
    }

    // What a document's toolbox is made of: the project's controls, the project's Choose Items selection, and the
    // controls of its references (its NuGet packages and referenced projects) (toolbox/list and XAML completion; Phase 16f).
    private async Task<(IEnumerable<Toolbox.Item> Project, ToolboxSelection Selection, HostToolboxType[] Referenced)> ToolboxSourcesAsync(SurfaceDocument? document, CancellationToken cancellationToken)
    {
        IEnumerable<Toolbox.Item> project = [];
        ToolboxSelection selection = server.Toolbox.For(hosts.ProjectPath ?? ToolboxSettings.NoProject);
        HostToolboxType[] referenced = [];
        if (document?.Editor is not null)
        {
            HostResponse response = await hosts.QueryAsync(document.Host, new HostRequest { Id = 0, Operation = HostOperation.ToolboxTypes }, cancellationToken);
            project = Toolbox.ProjectItems(response.ToolboxTypes ?? []);
            referenced = await ReferencedToolboxTypesAsync(document, cancellationToken);
        }

        return (project, selection, referenced);
    }

    // Choose Items (Phase 16o): adds and removes controls of the project's toolbox, kept in the designer's settings,
    // and lists what can be chosen. The caller reads its toolbox again; other toolboxes show it on their next refresh.
    private async Task<JsonElement> ChooseToolboxAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (ToolboxChooseParams)parameters;
        SurfaceDocument document = DocumentOf(Editor(p.DocumentId));
        HostToolboxType[] referenced = await ReferencedToolboxTypesAsync(document, cancellationToken);
        string project = hosts.ProjectPath ?? ToolboxSettings.NoProject;
        ToolboxSelection selection = server.Toolbox.For(project);
        string[] add = p.Add ?? [];
        string[] remove = p.Remove ?? [];
        if (add.Length > 0 || remove.Length > 0)
        {
            // Only offered controls can be added. A stored choice that is no longer offered (its assembly is not
            // referenced any more) can still be removed.
            HashSet<string> offered = [.. Toolbox.Choices(new ToolboxSelection(), referenced).Controls.Select(c => c.Id)];
            HashSet<string> removable = [.. offered, .. selection.Added, .. selection.Removed];
            if ((add.FirstOrDefault(id => !offered.Contains(id)) ?? remove.FirstOrDefault(id => !removable.Contains(id))) is { } unknown)
            {
                throw new RpcException(RpcErrorCodes.InvalidParams, $"'{unknown}' is not a control Choose Items offers.");
            }

            try
            {
                selection = server.Toolbox.Change(project, add, remove, id => Toolbox.IsListedByDefault(id, referenced));
            }
            catch (ToolboxSettingsException e)
            {
                throw new RpcException(RpcErrorCodes.InternalError, e.Message);
            }
        }

        return JsonSerializer.SerializeToElement(Toolbox.Choices(selection, referenced), ProtocolJsonContext.Default.ToolboxChooseResult);
    }

    private async Task<HostToolboxType[]> ReferencedToolboxTypesAsync(SurfaceDocument document, CancellationToken cancellationToken) =>
        (await hosts.QueryAsync(document.Host, new HostRequest { Id = 0, Operation = HostOperation.ToolboxTypes, Text = "references" }, cancellationToken)).ToolboxTypes ?? [];

    // ---------------------------------------------------------------- data binding (Phase 9d)

    private async Task<JsonElement> BindingMembersAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (BindingMembersParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        int index = p.ComponentId is null ? 0 : ComponentIndex(editor, p.ComponentId);
        int[]? source = p.SourceComponentId is null ? null : [ComponentIndex(editor, p.SourceComponentId)];
        HostResponse response;
        try
        {
            response = await hosts.QueryAsync(DocumentOf(editor).Host, new HostRequest
            {
                Id = 0,
                Operation = HostOperation.Binding,
                Text = "members",
                Index = index,
                Name = p.Path ?? string.Empty,
                Indexes = source,
                SourceKind = p.AncestorType is not null ? "ancestor" : p.ResourceKey is not null ? "resource" : null,
                SourceName = p.AncestorType ?? p.ResourceKey,
                SourceLevel = p.AncestorLevel,
            }, cancellationToken);
        }
        catch (SurfaceHostException e) when (p.AncestorType is not null || p.ResourceKey is not null)
        {
            // No such ancestor or resource (Phase 16q): the dialog says so and lets the path be typed.
            throw new RpcException(RpcErrorCodes.InvalidParams, e.Message);
        }

        if (!response.Ok || response.Binding is not { } b)
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, response.Error ?? "The data context could not be read.");
        }

        return JsonSerializer.SerializeToElement(new BindingMembersResult
        {
            ContextTypeName = b.ContextType,
            ContextSource = b.Source,
            DeclaredOnId = b.DeclaredOn >= 0 ? ComponentIds.Of(b.DeclaredOn) : null,
            PathTypeName = b.PathType,
            Members = [.. b.Members.Select(m => new Protocol.Messages.BindingMember
            {
                Name = m.Name,
                TypeName = m.TypeName,
                Kind = m.Kind switch { "collection" => BindingMemberKind.Collection, "object" => BindingMemberKind.Object, _ => BindingMemberKind.Scalar },
                ItemTypeName = m.ItemTypeName,
                IsReadOnly = m.IsReadOnly,
            })],
        }, ProtocolJsonContext.Default.BindingMembersResult);
    }

    private async Task<JsonElement> BindingResourcesAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (BindingResourcesParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        int index = p.ComponentId is null ? 0 : ComponentIndex(editor, p.ComponentId);
        HostResponse response = await hosts.QueryAsync(DocumentOf(editor).Host, new HostRequest { Id = 0, Operation = HostOperation.Binding, Text = p.IncludeSystem == true ? "resources+system" : "resources", Index = index, Name = p.PropertyName }, cancellationToken);
        if (!response.Ok)
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, response.Error ?? "The resources could not be read.");
        }

        return JsonSerializer.SerializeToElement(new BindingResourcesResult
        {
            Resources = [.. (response.Binding?.Resources ?? []).Select(r => new ResourceInfo { Key = r.Key, TypeName = r.TypeName, IsConverter = r.IsConverter, IsSystem = r.Markup is null ? null : true, Markup = r.Markup, Source = r.Source })],
        }, ProtocolJsonContext.Default.BindingResourcesResult);
    }

    // The design size (Phase 9e): read from the source; set through the surface host's model like any edit.
    private Task<JsonElement> DesignSizeAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (DesignSizeParams)parameters;
        (double? width, double? height, bool isFixed) = Model.DesignSize.Get(Editor(p.DocumentId).Model);
        return Task.FromResult(JsonSerializer.SerializeToElement(new DesignSizeResult { Width = width, Height = height, Fixed = isFixed }, ProtocolJsonContext.Default.DesignSizeResult));
    }

    private async Task<JsonElement> SetDesignSizeAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (SetDesignSizeParams)parameters;
        if ((p.Width is null) != (p.Height is null) || p.Width <= 0 || p.Height <= 0)
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, "Give a positive width and height, or neither to remove the design size.");
        }

        DocumentEditor editor = Editor(p.DocumentId);
        await ApplyAsync(editor, () => editor.SetDesignSizeAsync(p.Width, p.Height), cancellationToken);
        return Empty();
    }

    private Task<JsonElement> ListSnapLinesAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (SnapLinesListParams)parameters;
        UserSnapLine[] lines = [.. DocumentSnapLines.Get(Editor(p.DocumentId).Model).Select(l => new UserSnapLine
        {
            Orientation = l.Vertical ? SnapLineOrientation.Vertical : SnapLineOrientation.Horizontal,
            Position = l.Position,
        })];
        return Task.FromResult(JsonSerializer.SerializeToElement(new SnapLinesListResult { Lines = lines }, ProtocolJsonContext.Default.SnapLinesListResult));
    }

    private async Task<JsonElement> SetSnapLinesAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (SnapLinesSetParams)parameters;
        if (p.Lines.Any(l => !IsSnapLinePosition(l.Position)))
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, "A snap line's position must be a number on the design surface.");
        }

        DocumentEditor editor = Editor(p.DocumentId);
        await ApplyAsync(editor, () => editor.SetSnapLinesAsync(p.Lines.Select(l => (l.Orientation == SnapLineOrientation.Vertical, l.Position))), cancellationToken);
        return Empty();
    }

    private async Task<JsonElement> MoveSnapLineAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (SnapLinesMoveParams)parameters;
        if (!IsSnapLinePosition(p.To))
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, "A snap line's position must be a number on the design surface.");
        }

        DocumentEditor editor = Editor(p.DocumentId);
        await ApplyAsync(editor, () => editor.MoveSnapLineAsync(p.Line.Orientation == SnapLineOrientation.Vertical, p.Line.Position, p.To), cancellationToken);
        return Empty();
    }

    private static bool IsSnapLinePosition(double position) => double.IsFinite(position) && Math.Abs(position) <= 1_000_000;

    // The image files an image source can point at (Phase 9e); paths relative to the document.
    private Task<JsonElement> ProjectImagesAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (ProjectImagesParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        return Task.FromResult(JsonSerializer.SerializeToElement(ProjectImages.List(editor.Path, hosts.ProjectPath), ProtocolJsonContext.Default.ProjectImagesResult));
    }

    private async Task<JsonElement> BindingTypesAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (BindingTypesParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        HostResponse response = await hosts.QueryAsync(DocumentOf(editor).Host, new HostRequest { Id = 0, Operation = HostOperation.Binding, Text = "types" }, cancellationToken);
        return JsonSerializer.SerializeToElement(new BindingTypesResult
        {
            Types = [.. (response.Binding?.Types ?? []).Select(t => new DataTypeInfo
            {
                Id = $"{t.Assembly}:{t.FullName}",
                FullName = t.FullName,
                Name = t.FullName[(t.FullName.LastIndexOf('.') + 1)..],
                AssemblyName = t.Assembly,
                Description = t.Description,
            })],
        }, ProtocolJsonContext.Default.BindingTypesResult);
    }

    private async Task<JsonElement> SetDataContextAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (BindingSetContextParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        int index = p.ComponentId is null ? 0 : ComponentIndex(editor, p.ComponentId);
        await ApplyAsync(editor, () => editor.SetDataContextAsync(index, p.TypeId), cancellationToken);
        return Empty();
    }

    // Keys the server handles: arrow keys nudge the selection (Shift: by the standard spacing).
    // ---------------------------------------------------------------- editor surfaces

    private async Task<JsonElement> PointerAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (PointerInputParams)parameters;
        string kind = p.Kind switch { PointerEventKind.Down => "down", PointerEventKind.Up => "up", PointerEventKind.Wheel => "wheel", _ => "move" };
        await EditorInputAsync(p.DocumentId, new HostInput(kind, p.Position.X, p.Position.Y, p.ClickCount, p.DeltaY ?? 0, null, p.Modifiers.Shift, p.Modifiers.Ctrl, p.Modifiers.Alt), cancellationToken);
        return Empty();
    }

    private bool IsEditorSurface(int documentId)
    {
        return registry.TryGetEditorOwner(documentId, out _);
    }

    // Input to an editor surface; when the editor's handlers changed the edited document, that is one undo step there.
    private async Task EditorInputAsync(int documentId, HostInput input, CancellationToken cancellationToken)
    {
        if (!registry.TryGetEditorOwner(documentId, out int owner))
        {
            throw new RpcException(RpcErrorCodes.InvalidRequest, "Pointer input goes to editor surfaces; the design surface handles the pointer in the client.");
        }

        SurfaceDocument surface = Surface(documentId);
        HostResponse response = await hosts.InputAsync(surface.Host, input, cancellationToken);
        DocumentEditor editor = Editor(owner);
        await ReportFailuresAsync(owner, response.Failures ?? []);
        if (response.Text is { } text)
        {
            await ApplyAsync(editor, () => Task.FromResult(editor.CommitText(text)), cancellationToken);
        }

        surface.Streamer.Invalidate();
    }

    private SurfaceDocument Surface(int documentId)
    {
        lock (documents)
        {
            return documents.TryGetValue(documentId, out SurfaceDocument? d) ? d : throw new RpcException(RpcErrorCodes.DocumentNotFound, $"Document {documentId} is not open.");
        }
    }

    private async Task<JsonElement> KeyAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (KeyInputParams)parameters;
        if (IsEditorSurface(p.DocumentId))
        {
            if (p.Kind == KeyEventKind.Down)
            {
                await EditorInputAsync(p.DocumentId, new HostInput("key", 0, 0, 0, 0, p.Key, p.Modifiers.Shift, p.Modifiers.Ctrl, p.Modifiers.Alt), cancellationToken);
            }

            return Empty();
        }

        DocumentEditor editor = Editor(p.DocumentId);
        double step = p.Modifiers.Shift ? SnapLineBuilder.Spacing : 1;
        (double dx, double dy)? nudge = p.Kind != KeyEventKind.Down ? null : p.Key switch
        {
            "ArrowLeft" => (-step, 0),
            "ArrowRight" => (step, 0),
            "ArrowUp" => (0, -step),
            "ArrowDown" => (0, step),
            _ => null,
        };
        if (nudge is { } d)
        {
            await ApplyAsync(editor, () => editor.NudgeAsync(d.dx, d.dy), cancellationToken);
        }

        return Empty();
    }

    private async Task<JsonElement> UndoAsync(object parameters, CancellationToken cancellationToken)
    {
        DocumentEditor editor = Editor(((UndoParams)parameters).DocumentId);
        SurfaceDocument document = DocumentOf(editor);
        if (document.UnparsedText is { } broken)
        {
            // WPF-2: the last change is a text that did not parse (the designer keeps the last one that did): undoing
            // it brings that one back to every client, and redo brings the broken text again.
            await TakeTextAsync(editor, editor.Model.Text, cancellationToken, notifySender: true);
            document.UndoneUnparsedText = (broken, editor.Model.Text);
            return Empty();
        }

        document.UndoneUnparsedText = null;
        await ApplyAsync(editor, () => Task.FromResult(editor.Undo()), cancellationToken, whileInvalid: true);
        return Empty();
    }

    private async Task<JsonElement> RedoAsync(object parameters, CancellationToken cancellationToken)
    {
        DocumentEditor editor = Editor(((RedoParams)parameters).DocumentId);
        SurfaceDocument document = DocumentOf(editor);
        if (document.UndoneUnparsedText is ({ } broken, { } kept) && document.UnparsedText is null && kept == editor.Model.Text)
        {
            document.UndoneUnparsedText = null;
            await TakeTextAsync(editor, broken, cancellationToken, notifySender: true);
            return Empty();
        }

        document.UndoneUnparsedText = null;
        await ApplyAsync(editor, () => Task.FromResult(editor.Redo()), cancellationToken, whileInvalid: true);
        return Empty();
    }

    // Standalone mode writes the file itself. In an IDE host the IDE saves its buffers of the XAML and the code-behind
    // (host/saveFiles), so its dirty state follows (MCP wpf_save); a host without host/saveFiles gets the file written.
    private async Task<JsonElement> SaveAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (DocumentSaveParams)parameters;
        DocumentEditor editor = Editor(p.DocumentId);
        SurfaceDocument saved = DocumentOf(editor);
        if (FileHost(saved) is { } host && saved.TextError is null)
        {
            string[] paths = CodeBehind.PathOf(editor.Path) is { } code ? [editor.Path, code] : [editor.Path];
            try
            {
                await HostRequestAsync(saved, host, "host/saveFiles", new HostSaveFilesParams { Paths = paths }, ProtocolJsonContext.Default.HostSaveFilesParams, ProtocolJsonContext.Default.HostSaveFilesResult, cancellationToken);
                return Empty();
            }
            catch (RpcException)
            {
                // An IDE host from before host/saveFiles: the file is written here, as before.
            }
        }

        bool wasDirty = ClientsDirty(editor, saved);
        if (await DiskChangeAsync(editor, saved, cancellationToken) is { } disk)
        {
            // WPF-1: another editor wrote the file after the designer read or saved it. Without unsaved changes here
            // that text is the document's (nothing is written); with them, the save is refused once, so the other
            // editor's change is not lost without a word, and the same save again overwrites it.
            if (!wasDirty)
            {
                await TakeDiskTextAsync(saved, editor, disk, cancellationToken);
                return Empty();
            }

            if (saved.RefusedDiskText != disk)
            {
                saved.RefusedDiskText = disk;
                throw new RpcException(RpcErrorCodes.InvalidRequest,
                    $"{System.IO.Path.GetFileName(editor.Path)} was changed on disk by another program after the designer read it. Save again to overwrite that change with the designer's, or Reload designer after undoing the designer's changes to take it.");
            }
        }

        saved.RefusedDiskText = null;
        // While the XAML has errors the text the user typed is the document's: that is what is written.
        await File.WriteAllBytesAsync(editor.Path, editor.Save(saved.TextError is not null ? saved.UnparsedText : null), cancellationToken);
        if (wasDirty)
        {
            await NotifyAsync(p.DocumentId, "document/dirtyChanged", new DirtyChangedParams { DocumentId = p.DocumentId, IsDirty = false }, ProtocolJsonContext.Default.DirtyChangedParams);
        }

        return Empty();
    }

    // The file's text when another program changed it since the designer read or saved it (standalone mode), else null.
    private async Task<string?> DiskChangeAsync(DocumentEditor editor, SurfaceDocument document, CancellationToken cancellationToken)
    {
        if (clientHost != HostKind.Standalone || FileHost(document) is not null || !File.Exists(editor.Path))
        {
            return null;
        }

        try
        {
            string disk = await File.ReadAllTextAsync(editor.Path, cancellationToken);
            return disk == editor.SavedText || disk == editor.Model.Text ? null : disk;
        }
        catch (IOException)
        {
            return null; // being written: the watcher reads it again when the write ends
        }
    }

    // Takes the file's text as the document's, saved (standalone mode; WPF-1).
    private async Task TakeDiskTextAsync(SurfaceDocument document, DocumentEditor editor, string disk, CancellationToken cancellationToken)
    {
        await TakeTextAsync(editor, disk, cancellationToken);
        _ = editor.Save(document.UnparsedText);
        document.RefusedDiskText = null;
        await NotifyAsync(document.Id, "document/dirtyChanged", new DirtyChangedParams { DocumentId = document.Id, IsDirty = false }, ProtocolJsonContext.Default.DirtyChangedParams);
    }

    // WPF-1: standalone, the file is the document's only source. A write by another program (an editor, an agent, git)
    // is taken at once while the designer has no unsaved changes, as an IDE takes a file changed on disk; with unsaved
    // changes it is left for the next save to report.
    private void WatchFile(SurfaceDocument document)
    {
        if (clientHost != HostKind.Standalone || document.Editor is not { } editor || document.FileWatcher is not null
            || System.IO.Path.GetDirectoryName(editor.Path) is not { } directory || !Directory.Exists(directory))
        {
            return;
        }

        var watcher = new FileSystemWatcher(directory, System.IO.Path.GetFileName(editor.Path))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime,
        };
        CancellationTokenSource? pending = null;
        object gate = new();
        void Changed()
        {
            CancellationTokenSource next = new();
            lock (gate)
            {
                pending?.Cancel();
                pending = next;
            }

            // A burst of events (truncate, write, rename over) is read once it settles.
            _ = Task.Delay(150, next.Token).ContinueWith(t => t.IsCanceled ? Task.CompletedTask : TakeFileChangeAsync(document), TaskScheduler.Default).Unwrap();
        }

        watcher.Changed += (_, _) => Changed();
        watcher.Created += (_, _) => Changed();
        watcher.Renamed += (_, _) => Changed();
        watcher.EnableRaisingEvents = true;
        document.FileWatcher = watcher;
    }

    private async Task TakeFileChangeAsync(SurfaceDocument document)
    {
        await registry.Gate.WaitAsync();
        try
        {
            if (document.FileWatcher is null || document.Editor is not { } editor || ClientsDirty(editor, document)
                || await DiskChangeAsync(editor, document, CancellationToken.None) is not { } disk)
            {
                return;
            }

            await TakeDiskTextAsync(document, editor, disk, CancellationToken.None);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            LogIgnoredNotification(logger, sessionId, "taking the file's text changed on disk failed: " + e.Message);
        }
        finally
        {
            registry.Gate.Release();
        }
    }

    private async Task<JsonElement> DocumentTextAsync(object parameters, CancellationToken cancellationToken)
    {
        SurfaceDocument document = Surface(((DocumentTextParams)parameters).DocumentId);
        if (document.Editor is { } editor)
        {
            // While the XAML has errors the clients' text is the unparsed one: the split view's pane shows it.
            string current = document.TextError is not null && document.UnparsedText is { } typed ? typed : editor.Model.Text;
            return await Json(new DocumentTextResult { Path = editor.Path, Text = current }, ProtocolJsonContext.Default.DocumentTextResult);
        }

        // A file that does not parse has no editor (Phase 9f): its error page still shows the text at the error's line.
        string path = document.Host.Path;
        if (!path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, "This document has no XAML text.");
        }

        string text = document.Host.Text ?? await File.ReadAllTextAsync(path, cancellationToken);
        return await Json(new DocumentTextResult { Path = path, Text = text }, ProtocolJsonContext.Default.DocumentTextResult);
    }

    // XAML completion in the split view's pane (Phase 16f): the context from the text the pane shows (typing not
    // sent yet included), element names from the document's toolbox, types from the surface host.
    private async Task<JsonElement> CompleteAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (XamlCompleteParams)parameters;
        SurfaceDocument document = Surface(p.DocumentId);
        string text = p.Text ?? document.Editor?.Model.Text ?? document.Host.Text
            ?? throw new RpcException(RpcErrorCodes.InvalidParams, "This document has no XAML text.");
        if (p.Offset < 0 || p.Offset > text.Length)
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, "The offset is outside the text.");
        }

        CompletionContext context = XamlCompletion.Analyze(text, p.Offset);
        IEnumerable<Toolbox.Item> toolbox = [];
        if (context.Place == CompletionPlace.Element)
        {
            (IEnumerable<Toolbox.Item> project, ToolboxSelection selection, HostToolboxType[] referenced) = await ToolboxSourcesAsync(document, cancellationToken);
            toolbox = Toolbox.Entries(project, selection, referenced);
        }

        XamlCompleteResult result = await XamlCompletion.CompleteAsync(context, text, toolbox, async query =>
        {
            HostResponse response = await hosts.QueryAsync(document.Host, new HostRequest { Id = 0, Operation = HostOperation.Completion, Completion = query }, cancellationToken);
            return response.Completions ?? [];
        }, p.Explicit == true);
        return JsonSerializer.SerializeToElement(result, ProtocolJsonContext.Default.XamlCompleteResult);
    }

    // The server's snapping and grid options (Phase 16b): read them, or change the ones given.
    private Task<JsonElement> DesignerOptionsAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (DesignerOptionsParams)parameters;
        return Guarded(() => Json(registry.Settings.Update(p), ProtocolJsonContext.Default.DesignerOptions));
    }

    // Every session hears about a change of the options, the one that made it included (its other views follow).
    private void OnOptionsChanged(DesignerOptions options)
    {
        if (!initialized)
        {
            return;
        }

        byte[] message = RpcCodec.WriteNotification("designer/optionsChanged", JsonSerializer.SerializeToElement(new DesignerOptionsChangedParams { Options = options }, ProtocolJsonContext.Default.DesignerOptionsChangedParams));
        _ = SendToAsync(this, message);
    }

    // The Visibility shadow: show or hide the elements hidden in the source; the source is unchanged.
    private async Task<JsonElement> SetViewOptionsAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (ViewOptionsParams)parameters;
        SurfaceDocument document = Surface(p.DocumentId);
        bool changed = await hosts.ShowHiddenAsync(document.Host, p.ShowHiddenElements, cancellationToken);
        if (changed && document.Editor is { } editor)
        {
            await RefreshViewAsync(document, editor, cancellationToken);
        }
        else if (changed)
        {
            document.Streamer.Invalidate();
        }

        return Empty();
    }

    // The wheel over a ScrollViewer (Phase 16e): its content scrolls on the surface; the offset is view state.
    private async Task<JsonElement> ScrollViewAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (ViewScrollParams)parameters;
        SurfaceDocument document = Surface(p.DocumentId);
        DocumentEditor editor = document.Editor ?? throw new RpcException(RpcErrorCodes.InvalidParams, "Only XAML documents have ScrollViewers to scroll.");
        int index = ComponentIndex(editor, p.ComponentId);
        if (editor.Layout[index]?.IsScrollViewer != true || !double.IsFinite(p.DeltaX) || !double.IsFinite(p.DeltaY))
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, $"{p.ComponentId} is not a ScrollViewer on the surface.");
        }

        HostResponse response = await hosts.QueryAsync(document.Host, new HostRequest { Id = 0, Operation = HostOperation.Scroll, Index = index, Scroll = new HostScroll(p.DeltaX, p.DeltaY) }, cancellationToken);

        if (response.ViewChanged)
        {
            await RefreshViewAsync(document, editor, cancellationToken);
        }

        return JsonSerializer.SerializeToElement(new ViewScrollResult { Scrolled = response.ViewChanged }, ProtocolJsonContext.Default.ViewScrollResult);
    }

    // Template editing scope (Phase 15g): enter a control's template, selecting the template's root, or return to the
    // document, selecting the control.
    private async Task<JsonElement> SetTemplateScopeAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (TemplateScopeParams)parameters;
        SurfaceDocument document = Surface(p.DocumentId);
        DocumentEditor editor = document.Editor ?? throw new RpcException(RpcErrorCodes.InvalidParams, "Only XAML documents have templates to edit.");
        int? previous = editor.Layout.TemplateScope;
        int index = p.TemplateKey is { } key
            ? SurfaceHost.TemplateScope.TemplateByKey(editor.Model, key)?.Index ?? throw new RpcException(RpcErrorCodes.InvalidParams, $"This document has no template '{key}'.")
            : p.ComponentId is null ? -1 : ComponentIndex(editor, p.ComponentId);
        string? property = p.TemplateKey is null && p.TemplateProperty is { } named && named != "Template" ? named : null;
        if (await hosts.TemplateScopeAsync(document.Host, index, cancellationToken, property) is { } refusal)
        {
            // A template in App.xaml or a merged dictionary (Phase 15h): the client opens that file's designer on it.
            if (p.TemplateKey is null && property is null && index >= 0 && await ExternalTemplateAsync(editor, index, cancellationToken) is { } external)
            {
                return JsonSerializer.SerializeToElement(new TemplateScopeResult { Path = external.Path, TemplateKey = external.Key }, ProtocolJsonContext.Default.TemplateScopeResult);
            }

            throw new RpcException(RpcErrorCodes.InvalidParams, refusal);
        }

        await RefreshViewAsync(document, editor, cancellationToken);
        int? select = index >= 0
            ? editor.Layout.ChildrenOf(index).FirstOrDefault(e => e.TemplateOf == index)?.Index
            : previous;
        if (select is int selected && editor.Select([selected], selected))
        {
            await SendSelectionAsync(p.DocumentId, editor);
        }

        return JsonSerializer.SerializeToElement(new TemplateScopeResult(), ProtocolJsonContext.Default.TemplateScopeResult);
    }

    // The file and key of a control's template when it is a resource of App.xaml or of a dictionary merged into the
    // document or App.xaml (the places resource/targets lists), or null.
    private async Task<(string Path, string Key)?> ExternalTemplateAsync(DocumentEditor editor, int index, CancellationToken cancellationToken)
    {
        if (SurfaceHost.TemplateScope.ReferencedKey(editor.Model.Elements[index]) is not { } key)
        {
            return null;
        }

        foreach (ResourceTarget target in await ResourceTargetsOfAsync(editor, cancellationToken))
        {
            if (target.Path is { } file && await LoadAsync(file, cancellationToken) is { } other && SurfaceHost.TemplateScope.TemplateByKey(other, key) is not null)
            {
                return (file, key);
            }
        }

        return null;
    }

    // The IDE buffer changed outside the designer (Phase 10): take its text; the sender already has it.
    private async Task<JsonElement> UpdateDocumentAsync(object parameters, CancellationToken cancellationToken)
    {
        var p = (DocumentUpdateParams)parameters;
        if (UnparsedAtOpen(p.DocumentId) is { } brokenAtOpen)
        {
            await TakeFirstTextAsync(brokenAtOpen, p.Text, cancellationToken);
            return JsonSerializer.SerializeToElement(new DocumentUpdateResult(), ProtocolJsonContext.Default.DocumentUpdateResult);
        }

        DocumentEditor editor = Editor(p.DocumentId);
        SurfaceDocument document = DocumentOf(editor);
        TextHistory history = document.History;
        if (p.BaseHash is { } baseHash && baseHash != TextHash(editor.Model.Text) && p.Text != editor.Model.Text
            && !(document.TextError is not null && document.UnparsedText is { } unparsed && baseHash == TextHash(unparsed)))
        {
            // A buffer computed against a text the designer no longer has: designer edits went out after it left the IDE.
            if (history.IsRetransmission(baseHash, p.Text, editor.Model.Text))
            {
                // The same update again (a retransmission): the designer took it already, so what it has now is that
                // buffer with what the designer did since. Rebasing it again would count its own typing as a conflict.
                string current = editor.Model.Text;
                return JsonSerializer.SerializeToElement(new DocumentUpdateResult { Rebased = true, Text = current }, ProtocolJsonContext.Default.DocumentUpdateResult);
            }

            string? based = history.TextWithHash(baseHash);
            if (based is null || p.Text == based || history.WasHanded(p.Text))
            {
                // A base the designer does not know, or nothing new: the text of the base itself (Phase 16g: a
                // designer step reached the buffer through host/editFile after this resend left), or a buffer the IDE
                // handed over with a host/editFile refusal (Phase 16h), which the designer already took.
                // Taking it would undo the designer's edits here and not there, so it is refused with the designer's
                // text; the IDE agrees on that and sends its buffer again.
                return JsonSerializer.SerializeToElement(new DocumentUpdateResult { Stale = true, Text = editor.Model.Text }, ProtocolJsonContext.Default.DocumentUpdateResult);
            }

            // Phase 16h: the designer's changes since that base, one step at a time, are re-applied on the buffer
            // when none overlaps the typing; when one does, the buffer is taken and the edits are dropped, with a warning.
            string designer = editor.Model.Text;
            IReadOnlyList<(string Before, string After)> chain = history.Chain(based, designer) ?? [(based, designer)];
            history.AddTaken(baseHash, p.Text);
            if (TextRebase.Rebase(based, p.Text, chain) is { } rebased)
            {
                await TakeTextAsync(editor, rebased, cancellationToken);
                // An update the IDE sends against the text it sent (its buffer moved on again) is rebased from there.
                history.AddChange(p.Text, rebased);
                return JsonSerializer.SerializeToElement(new DocumentUpdateResult { Rebased = true, Text = rebased }, ProtocolJsonContext.Default.DocumentUpdateResult);
            }

            await TakeTextAsync(editor, p.Text, cancellationToken, EditConflict(editor.Path));
            return JsonSerializer.SerializeToElement(new DocumentUpdateResult { Dropped = true }, ProtocolJsonContext.Default.DocumentUpdateResult);
        }

        if (p.BaseHash is { } taken)
        {
            history.AddTaken(taken, p.Text);
        }

        await TakeTextAsync(editor, p.Text, cancellationToken);
        return JsonSerializer.SerializeToElement(new DocumentUpdateResult(), ProtocolJsonContext.Default.DocumentUpdateResult);
    }

    // Why a designer edit is refused while the XAML has errors.
    private const string InvalidXamlRefusal = "The XAML has errors: fix them in the XAML first. The design surface shows the last version that loaded and cannot be edited until then.";

    // A XAML file that did not parse when it opened: it is shown with its error, but has no editor, so neither
    // the IDE's buffer nor the designer's edits could reach it, and fixing the XAML in the IDE changed nothing. Null for
    // any other document, which the editing requests handle as before.
    private SurfaceDocument? UnparsedAtOpen(int documentId)
    {
        SurfaceDocument? document;
        lock (documents)
        {
            documents.TryGetValue(documentId, out document);
        }

        return document is { Editor: null } && document.Host.Path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)
            && !document.Host.Path.StartsWith("editor:", StringComparison.Ordinal) ? document : null;
    }

    // The IDE's buffer of a XAML file that did not parse at open: the surface host loads it, so the error page
    // follows the error as it is typed, and once the text parses the document gets its editor and is edited as any
    // other from then on (the IDE's next updates go through the usual path).
    private async Task TakeFirstTextAsync(SurfaceDocument document, string text, CancellationToken cancellationToken)
    {
        XamlDocument? model = null;
        try
        {
            model = XamlDocument.Parse(text);
        }
        catch (XamlSyntaxException)
        {
            // Still broken: loaded all the same, for the error where it is now.
        }

        await hosts.ReloadAsync(document.Host, text, cancellationToken);
        if (model is not null)
        {
            DocumentEditor editor = new(document.Host.Path, model);
            HostDocument host = document.Host;
            editor.Host = edit => hosts.EditAsync(host, edit, CancellationToken.None);
            document.Editor = editor;
            await RefreshViewAsync(document, editor, cancellationToken);
        }
        else
        {
            // No document/viewChanged: the clients would ask for the outline and properties, which need the editor.
            document.Streamer.Invalidate();
        }

        await SendDiagnosticsAsync(document);
    }

    // The warning when a designer edit conflicted with typing in the IDE and was dropped (Phase 16h).
    private static HostDiagnostic EditConflict(string path) => new()
    {
        Message = "Your edit conflicted with typing and was not applied.",
        Path = path,
        Code = "edit-conflict",
        IsError = false,
    };

    // Whether the clients' text (the unparsed one while the XAML has errors) differs from the text last saved.
    private static bool ClientsDirty(DocumentEditor editor, SurfaceDocument document) =>
        (document is { TextError: not null, UnparsedText: { } typed } ? typed : editor.Model.Text) != editor.SavedText;

    // Takes a text as the document's (the IDE buffer, or the designer's edits rebased on it): every client but the one
    // it came from (this one by default) gets document/sourceChanged. A text that does not parse is reported and remembered as the sender's agreed text,
    // the designer keeping the last text that did. With a warning, it is shown in the problems strip.
    private async Task TakeTextAsync(DocumentEditor editor, string text, CancellationToken cancellationToken, HostDiagnostic? warning = null, IDocumentClient? except = null, bool notifySender = false)
    {
        SurfaceDocument document = DocumentOf(editor);
        IDocumentClient? sender = notifySender ? null : except ?? this;
        bool unchanged = text == editor.Model.Text;
        string? unparsed = document.UnparsedText;
        bool dirtyBefore = ClientsDirty(editor, document);
        try
        {
            await ApplyAsync(editor, () => Task.FromResult(editor.ReplaceText(text, keepHistory: clientHost == HostKind.Standalone)), cancellationToken, sourceTo: client => client != sender, whileInvalid: true);
        }
        catch (XamlSyntaxException e)
        {
            document.TextError = new Diagnostic { Severity = DiagnosticSeverity.Error, Message = e.Message, Path = editor.Path, Line = e.Line, Column = e.Column, Code = "xaml-syntax" };
            // Every client's text is now this one, though the designer keeps the last text that parsed: the
            // typing goes on to the other clients (the IDE buffer gets it and is dirty, as when the user types there), so
            // it is never lost, and a save writes it.
            string before = unparsed ?? editor.Model.Text;
            document.UnparsedText = text;
            if (before != text)
            {
                SourceEdit typed = DocumentEditor.Diff(before, text);
                await NotifyAsync(document.Id, "document/sourceChanged", new SourceChangedParams
                {
                    DocumentId = document.Id,
                    Path = editor.Path,
                    Edits = [new TextEdit { Start = typed.Start, Length = typed.Length, NewText = typed.NewText }],
                    BaseHash = TextHash(before),
                }, ProtocolJsonContext.Default.SourceChangedParams, client => client != sender);
            }

            if (ClientsDirty(editor, document) is bool dirty && dirty != dirtyBefore)
            {
                await NotifyAsync(document.Id, "document/dirtyChanged", new DirtyChangedParams { DocumentId = document.Id, IsDirty = dirty }, ProtocolJsonContext.Default.DirtyChangedParams);
            }

            await SendDiagnosticsAsync(document, warning is null ? null : [warning]);
            return;
        }

        document.UnparsedText = null;
        if (unchanged && unparsed is not null && unparsed != text)
        {
            // A client's text that did not parse is replaced by the text the designer kept (an IDE's File: Revert to it,
            // or the pane's typing undone by hand): no step is made for an unchanged text, so the other clients get the
            // change from the unparsed text they have, and the web clients read the text again.
            SourceEdit back = DocumentEditor.Diff(unparsed, text);
            await NotifyAsync(document.Id, "document/sourceChanged", new SourceChangedParams
            {
                DocumentId = document.Id,
                Path = editor.Path,
                Edits = [new TextEdit { Start = back.Start, Length = back.Length, NewText = back.NewText }],
                BaseHash = TextHash(unparsed),
            }, ProtocolJsonContext.Default.SourceChangedParams, client => client != sender);
            if (ClientsDirty(editor, document) is bool dirty && dirty != dirtyBefore)
            {
                await NotifyAsync(document.Id, "document/dirtyChanged", new DirtyChangedParams { DocumentId = document.Id, IsDirty = dirty }, ProtocolJsonContext.Default.DirtyChangedParams);
            }
        }

        if (document.TextError is not null)
        {
            document.TextError = null;
            await SendDiagnosticsAsync(document, warning is null ? null : [warning]);
        }
        else if (warning is not null)
        {
            await SendDiagnosticsAsync(document, [warning]);
        }
    }

    // Runs one change; on success shows the new text in the surface host and tells the clients what changed
    // (document/sourceChanged only to the clients <paramref name="sourceTo"/> accepts, all by default). The change of
    // another file that belongs to the step (Phase 16g) is made with it: one <paramref name="linkedFor"/> computes from
    // the result (it is linked to the new undo step), or the one an undo or redo of a linked step carries.
    private async Task ApplyAsync(DocumentEditor editor, Func<Task<EditResult?>> change, CancellationToken cancellationToken, Func<IDocumentClient, bool>? sourceTo = null, Func<EditResult, FileChange?>? linkedFor = null, string label = "Designer edit", bool whileInvalid = false)
    {
        // The clients' text is the unparsed one while the XAML has errors: a designer edit made on the last text
        // that loaded would overwrite what the user typed, so it is refused;
        // a new text, undo and redo replace the typing on purpose, and their edit goes out against the clients' text.
        string? clientsText = DocumentOf(editor) is { TextError: not null, UnparsedText: { } typed } ? typed : null;
        if (clientsText is not null && !whileInvalid)
        {
            throw new RpcException(RpcErrorCodes.InvalidRequest, InvalidXamlRefusal);
        }

        bool wasDirty = ClientsDirty(editor, DocumentOf(editor));
        int[] selectionBefore = [.. editor.Selection];
        int? primaryBefore = PrimaryStart(editor);
        EditResult? result = await Guarded(change);
        SurfaceDocument document = DocumentOf(editor);
        HostDiagnostic[] failures = editor.LastFailures;
        if (result is null)
        {
            await ReportFailuresAsync(document.Id, failures);
            if (editor.LastViewChanged)
            {
                await RefreshViewAsync(document, editor, cancellationToken);
            }

            return;
        }

        // The other file's change of the step (Phase 16g), before anything shows the step: a new step whose other file
        // could not be changed is not made at all; an undo or redo goes on without the file, with a warning.
        SourceEdit edit = DocumentEditor.Diff(result.OldText, result.NewText);
        IDocumentClient? delivered = null;
        var warnings = new List<HostDiagnostic>();
        FileChange? linked = result.Linked;
        bool newStep = false;
        bool recorded = false;
        string? unparsedAfter = null;
        if (linked is null && linkedFor is not null)
        {
            try
            {
                linked = linkedFor(result);
            }
            catch
            {
                editor.RevertStep(result, selectionBefore);
                throw;
            }

            newStep = linked is not null;
        }

        if (linked is not null)
        {
            // A step that changes only the other file (Phase 16s: a resource of App.xaml) has no edit of the document.
            bool ownEdit = result.OldText != result.NewText;
            FileOutcome outcome = await ApplyFileChangeAsync(document, linked, ownEdit ? edit : null, result.OldText, label, cancellationToken);
            if (!outcome.Done && newStep)
            {
                editor.RevertStep(result, selectionBefore);
                if (outcome.Buffer is { } buffer && FileHost(document) is { } ide)
                {
                    // The IDE gave its moved buffer with the refusal and agreed on it (Phase 16h): the designer takes it.
                    await TakeTextAsync(editor, buffer, cancellationToken, EditConflict(editor.Path), except: ide);
                }
                else
                {
                    await SendDiagnosticsAsync(document, failures);
                }

                // The step was taken back and the selection is the one before it (Phase 16e: keep the view).
                await SendSelectionAsync(document.Id, editor, selectionChanged: false);
                throw new RpcException(RpcErrorCodes.InvalidRequest, outcome.Problem!);
            }

            string stepBefore = result.OldText;
            if (outcome.RebasedText is { } rebased && outcome.RebasedOn is { } moved)
            {
                // The step's edit went into the IDE re-applied on its moved buffer (Phase 16h): that is the text now, and
                // undoing the step goes back to the buffer (the typing kept), not to the text before it.
                result = editor.RebaseStep(result, rebased, moved, document);
                if (document.TextError is not null && ReferenceEquals(document.UnparsedText, rebased))
                {
                    // The buffer with the step does not parse (typing that does not parse yet): the IDE has it, and the
                    // other clients get it too, though the designer keeps the step's text.
                    unparsedAfter = rebased;
                }

                edit = DocumentEditor.Diff(result.OldText, result.NewText);
                stepBefore = moved;
                // The history has the typing (the text before the step to the buffer), then the step on the buffer: an
                // update against the text before gets both, one at a time; nothing records the two as one change.
                document.History.AddChange(result.OldText, moved);
                document.History.AddChange(moved, rebased);
                recorded = true;
            }

            if (!outcome.Done)
            {
                warnings.Add(Warning(outcome.Problem!, linked.Path));
            }
            else if (newStep && !editor.LinkLastStep(linked, stepBefore))
            {
                warnings.Add(Warning($"{Path.GetFileName(linked.Path)} was changed, but undo will not revert it: the step merged into an earlier one.", linked.Path));
            }

            if (outcome.Warning is { } afterwards)
            {
                // The file was changed, but something after it failed (the surface host's reload): the step stands.
                warnings.Add(Warning(afterwards, linked.Path));
            }

            delivered = outcome.DeliveredTo;
        }

        // An update the IDE computed against the text before this change can be rebased through it (Phase 16h).
        if (!recorded)
        {
            document.History.AddChange(result.OldText, result.NewText);
        }

        (double oldWidth, double oldHeight) = (document.Host.Width, document.Host.Height);
        // A designer edit that makes a control hang is taken back, or the next host would hang on it too and refuse every
        // edit after it (WPF-4). Not a text from the IDE, an undo or a redo (the user's own text), nor a step whose other
        // file has changed already.
        bool droppable = !whileInvalid && linked is null;
        try
        {
            await hosts.ReloadAsync(document.Host, result.NewText, cancellationToken, result.Removed, droppable ? result.OldText : null);
        }
        catch (SurfaceHostStuckException e) when (droppable)
        {
            document.History.RemoveLast(result.OldText, result.NewText);
            editor.RevertStep(result, selectionBefore);
            await SendSelectionAsync(document.Id, editor, selectionChanged: false);
            throw new SurfaceHostStuckException($"{e.Message} Your last change was not made.");
        }

        await LayOutKeepingMenusAsync(document, editor, cancellationToken);
        document.Streamer.Invalidate();
        await SendDiagnosticsAsync(document, failures);
        // Open property editor surfaces of this document, in any session, show the new state.
        foreach (SurfaceDocument surface in registry.EditorsOf(document.Id))
        {
            if (surface.Host.EditorOwner is not null && surface.Host.EditorElement is null)
            {
                // The element the editor edits is gone (Phase 16h): the editor is closed now, by the session that opened
                // it, and its clients are told.
                if (surface.Clients.FirstOrDefault() is DesignerSession opener)
                {
                    opener.CloseLostEditor(surface);
                }

                continue;
            }

            surface.Streamer.Invalidate(full: true);
        }

        // The same element is still the primary selection when its start moved only by the edit before it; a step that
        // changes only another file (Phase 16s) moves nothing, so the selection changed only if its primary did.
        bool ownText = result.OldText != result.NewText;
        int? primaryMoved = !ownText ? primaryBefore
            : primaryBefore is not int at ? null
            : at < edit.Start ? at
            : at >= edit.Start + edit.Length ? at + (edit.NewText.Length - edit.Length)
            : null;
        bool selectionChanged = ownText ? primaryMoved is null || PrimaryStart(editor) != primaryMoved : PrimaryStart(editor) != primaryMoved;
        if ((clientsText is not null && clientsText != result.OldText) || unparsedAfter is not null)
        {
            // The clients have the unparsed text: the change goes out from it, and the document parses again;
            // or the step rebased on the IDE's buffer does not parse: the clients get that text, not the step's.
            string from = clientsText ?? result.OldText;
            string to = unparsedAfter ?? result.NewText;
            edit = DocumentEditor.Diff(from, to);
            ownText = from != to;
            if (unparsedAfter is null)
            {
                document.UnparsedText = null;
                if (document.TextError is not null)
                {
                    document.TextError = null;
                    await SendDiagnosticsAsync(document, failures);
                }
            }
        }

        if (ownText)
        {
            await NotifyAsync(document.Id, "document/sourceChanged", new SourceChangedParams
            {
                DocumentId = document.Id,
                Path = editor.Path,
                Edits = [new TextEdit { Start = edit.Start, Length = edit.Length, NewText = edit.NewText }],
                BaseHash = TextHash(clientsText ?? result.OldText),
            }, ProtocolJsonContext.Default.SourceChangedParams, client => client != delivered && sourceTo?.Invoke(client) != false);
        }
        if (warnings.Count > 0)
        {
            await SendDiagnosticsAsync(document, [.. failures, .. warnings]);
        }

        if (ClientsDirty(editor, document) is bool dirty && dirty != wasDirty)
        {
            await NotifyAsync(document.Id, "document/dirtyChanged", new DirtyChangedParams { DocumentId = document.Id, IsDirty = dirty }, ProtocolJsonContext.Default.DirtyChangedParams);
        }

        if ((document.Host.Width, document.Host.Height) != (oldWidth, oldHeight))
        {
            document.LastBounds = (document.Host.Width, document.Host.Height);
            await NotifyAsync(document.Id, "surface/sizeChanged", new SurfaceSizeChangedParams
            {
                DocumentId = document.Id,
                RootBounds = new Protocol.Messages.Rect { X = 0, Y = 0, Width = document.Host.Width, Height = document.Host.Height },
            }, ProtocolJsonContext.Default.SurfaceSizeChangedParams);
        }

        await SendSelectionAsync(document.Id, editor, selectionChanged);
    }

    // Where the primary selection starts in the editor's current text, or null.
    private static int? PrimaryStart(DocumentEditor editor) =>
        editor.Selection.Count > 0 && editor.Selection[0] < editor.Model.Elements.Count ? editor.Model.Elements[editor.Selection[0]].Span.Start : null;

    // Extension code that failed during an edit (the edit fell back to the base behaviour): a warning per failure,
    // with the stack trace, so the vendor can see what went wrong.
    private async Task ReportFailuresAsync(int documentId, HostDiagnostic[] failures)
    {
        if (failures.Length == 0)
        {
            return;
        }

        if (registry.TryGet(documentId, out SurfaceDocument document))
        {
            await SendDiagnosticsAsync(document, failures);
        }
    }

    private async Task SendSelectionAsync(int documentId, DocumentEditor editor, bool selectionChanged = true)
    {
        string[] ids = [.. editor.Selection.Select(ComponentIds.Of)];
        await NotifyAsync(documentId, "selection/changed", new SelectionChangedParams { DocumentId = documentId, ComponentIds = ids, PrimaryId = ids.FirstOrDefault() }, ProtocolJsonContext.Default.SelectionChangedParams);
        await NotifyAsync(documentId, "glyphs/update", new GlyphsUpdateParams { DocumentId = documentId, Glyphs = editor.Glyphs() }, ProtocolJsonContext.Default.GlyphsUpdateParams);
        await SendAdornersAsync(DocumentOf(editor), editor, selectionChanged);
    }

    private DocumentEditor FindDragEditor(string sessionId)
    {
        lock (documents)
        {
            return documents.Values.Select(d => d.Editor).FirstOrDefault(e => e?.HasDrag(sessionId) == true)
                ?? throw new RpcException(RpcErrorCodes.InvalidParams, $"Unknown drag session '{sessionId}'.");
        }
    }

    // A document's notifications go to every client attached to it, so selection made in one reaches all.
    private async Task NotifyAsync<T>(int documentId, string method, T value, JsonTypeInfo<T> info, Func<IDocumentClient, bool>? to = null)
    {
        byte[] message = RpcCodec.WriteNotification(method, JsonSerializer.SerializeToElement(value, info));
        IDocumentClient[] clients = registry.TryGet(documentId, out SurfaceDocument document) ? document.Clients : [this];
        foreach (IDocumentClient client in clients.Where(c => to?.Invoke(c) != false))
        {
            await SendToAsync(client, message);
        }
    }

    private static Task<JsonElement> Json<T>(T value, JsonTypeInfo<T> info) => Task.FromResult(JsonSerializer.SerializeToElement(value, info));

    private static async Task<T> Guarded<T>(Func<Task<T>> work)
    {
        try
        {
            return await work();
        }
        catch (ConfirmationRequiredException e)
        {
            throw new RpcException(RpcErrorCodes.ConfirmationRequired, e.Message);
        }
        catch (EditException e)
        {
            throw new RpcException(RpcErrorCodes.InvalidParams, e.Message);
        }
    }
}
