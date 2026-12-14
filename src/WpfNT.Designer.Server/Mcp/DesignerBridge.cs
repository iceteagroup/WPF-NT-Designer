// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Globalization;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using WpfNT.Designer.Core.Editing;
using WpfNT.Designer.Core.Rendering;
using WpfNT.Designer.Protocol;
using WpfNT.Designer.Protocol.Frames;
using WpfNT.Designer.Protocol.Messages;
using WpfNT.Designer.Serialization.Xaml;
using WpfNT.Designer.Server.Documents;
using WpfNT.Designer.Server.SurfaceHost;

namespace WpfNT.Designer.Server.Mcp;

/// <summary>
/// What the MCP tools do (Phase 14). Writes are designer protocol requests sent by the endpoint's own session
/// (<see cref="LoopbackClient"/>), so they are the designer's own edit operations: checked against the live element
/// tree, written by the designer's serializer, one undo step each and visible at once in every open designer.
/// Elements are named by <c>x:Name</c> or outline id (<c>e3</c>), never by pixels; placement is panel-aware.
/// </summary>
internal sealed partial class DesignerBridge(
    DocumentRegistry registry,
    SurfaceHostManager hosts,
    Func<WebSocket, CancellationToken, Task> runSession,
    ILogger logger) : IAsyncDisposable
{
    private const string XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    private static readonly string[] LayoutNames = ["Width", "Height", "Margin", "HorizontalAlignment", "VerticalAlignment"];

    private readonly SemaphoreSlim connectLock = new(1, 1);
    private readonly HashSet<int> attached = [];
    private LoopbackClient? client;

    // ------------------------------------------------------------ read

    public string ListDocuments()
    {
        int? active = Active()?.Id;
        var list = new JsonArray();
        foreach (SurfaceDocument d in registry.Documents())
        {
            list.Add(new JsonObject
            {
                ["document"] = d.Id,
                ["active"] = d.Id == active ? true : null,
                ["activeAt"] = registry.ActiveAt(d.Id),
                ["path"] = d.Path,
                ["rootType"] = d.Editor?.Model.Root.LocalName,
                ["editable"] = d.Editor is not null,
                ["unsaved"] = d.Editor?.IsDirty ?? false,
                ["selection"] = d.Editor is { Selection.Count: > 0 } e ? new JsonArray([.. e.Selection.Select(i => (JsonNode?)ComponentIds.Of(i))]) : null,
            });
        }

        return new JsonObject { ["documents"] = list }.ToJsonString(Json);
    }

    public async Task<string> GetOutlineAsync(int document, CancellationToken cancellationToken)
    {
        (OutlineNode[] nodes, XamlDocument source) = await OutlineAndSourceAsync(document, cancellationToken);
        var elements = new JsonArray();
        foreach (OutlineNode n in nodes)
        {
            OutlineNode? parent = n.ParentId is null ? null : nodes.FirstOrDefault(p => p.ComponentId == n.ParentId);
            XamlElement element = source.Elements[ComponentIds.Parse(n.ComponentId)];
            var entry = new JsonObject
            {
                ["id"] = n.ComponentId,
                ["name"] = n.Name,
                ["type"] = n.TypeName,
                ["parent"] = n.ParentId,
                ["acceptsChildren"] = n.AcceptsChildren,
            };
            if (n.Bounds is { } b)
            {
                entry["bounds"] = new JsonObject { ["x"] = b.X, ["y"] = b.Y, ["width"] = b.Width, ["height"] = b.Height };
            }

            if (parent is not null)
            {
                entry["slot"] = Slot(element, parent, nodes.Where(s => s.ParentId == n.ParentId).ToList().FindIndex(s => s.ComponentId == n.ComponentId));
            }

            var layout = new JsonObject();
            foreach (string name in LayoutNames)
            {
                if (element.Attribute(name) is { } a)
                {
                    layout[name] = a.Value;
                }
            }

            if (layout.Count > 0)
            {
                entry["layout"] = layout;
            }

            if (n.Rows is { Length: > 0 } || n.Columns is { Length: > 0 })
            {
                // Rows and Columns are the track edges: one more than the tracks.
                entry["grid"] = new JsonObject { ["rows"] = Math.Max(1, (n.Rows?.Length ?? 2) - 1), ["columns"] = Math.Max(1, (n.Columns?.Length ?? 2) - 1) };
            }

            elements.Add(entry);
        }

        return new JsonObject { ["document"] = document, ["elements"] = elements }.ToJsonString(Json);
    }

    public async Task<string> GetPropertiesAsync(int document, string element, string? filter, bool changedOnly, CancellationToken cancellationToken)
    {
        LoopbackClient c = await AttachAsync(document, cancellationToken);
        string id = await ResolveAsync(document, element, cancellationToken);
        PropertyListResult result = await c.RequestAsync(
            "property/list",
            new PropertyListParams { DocumentId = document, ComponentIds = [id] },
            ProtocolJsonContext.Default.PropertyListParams,
            ProtocolJsonContext.Default.PropertyListResult,
            cancellationToken);
        string? f = string.IsNullOrWhiteSpace(filter) ? null : filter.Trim();
        var list = new JsonArray();
        foreach (PropertyInfo p in result.Properties.Where(p => (f is null || p.Name.Contains(f, StringComparison.OrdinalIgnoreCase) || p.Category.Contains(f, StringComparison.OrdinalIgnoreCase)) && (!changedOnly || p.ValueSource == PropertyValueSource.Local)))
        {
            list.Add(new JsonObject
            {
                ["name"] = p.Name,
                ["category"] = p.Category,
                ["type"] = p.Type,
                ["value"] = p.DisplayValue,
                ["source"] = JsonSerializer.SerializeToNode(p.ValueSource, ProtocolJsonContext.Default.PropertyValueSource),
                ["readOnly"] = p.IsReadOnly ? true : null,
                ["bindable"] = p.IsBindable == true ? true : null,
                ["allowedValues"] = p.StandardValues is { } values ? new JsonArray([.. values.Select(v => (JsonNode?)v)]) : null,
            });
        }

        return new JsonObject { ["element"] = id, ["title"] = result.Title, ["properties"] = list }.ToJsonString(Json);
    }

    public async Task<string> GetSourceAsync(int document, CancellationToken cancellationToken)
    {
        LoopbackClient c = await AttachAsync(document, cancellationToken);
        DocumentTextResult text = await c.RequestAsync("document/text", new DocumentTextParams { DocumentId = document }, ProtocolJsonContext.Default.DocumentTextParams, ProtocolJsonContext.Default.DocumentTextResult, cancellationToken);
        Read(document, text.Text);
        return text.Text;
    }

    public async Task<string> ListToolboxAsync(int? document, string? filter, CancellationToken cancellationToken)
    {
        ToolboxItem[] items = await ToolboxAsync(document, cancellationToken);
        var list = new JsonArray();
        foreach (ToolboxItem i in items.Where(i => string.IsNullOrWhiteSpace(filter) || i.DisplayName.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase) || (i.TypeName ?? i.Id).Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            list.Add(new JsonObject { ["id"] = i.Id, ["name"] = i.DisplayName, ["category"] = i.Category, ["type"] = i.TypeName, ["description"] = i.Description });
        }

        return new JsonObject { ["items"] = list }.ToJsonString(Json);
    }

    /// <summary>Renders the document's root at a zoom: premultiplied BGRA from the surface host, encoded as PNG.</summary>
    public async Task<(byte[] Png, int Width, int Height)> RenderAsync(int document, double zoom, CancellationToken cancellationToken)
    {
        SurfaceDocument d = Open(document);
        zoom = Math.Clamp(zoom, RenderViewport.MinZoom, 4);
        int width = Math.Clamp((int)Math.Ceiling(d.Host.Width * zoom), 1, 4096);
        int height = Math.Clamp((int)Math.Ceiling(d.Host.Height * zoom), 1, 4096);
        var viewport = new RenderViewport { Zoom = zoom, Dpr = 1, ScrollX = 0, ScrollY = 0, Width = width, Height = height };
        byte[]? encoded = await hosts.RenderFrameAsync(d.Host, (uint)d.Id, viewport, full: true, compression: false, cancellationToken);

        // The surface host now holds this render as the document's last frame: the designer's next frame is full.
        d.Streamer.Invalidate();
        if (encoded is null)
        {
            throw new McpException($"Document {document} could not be rendered.");
        }

        Frame frame = FrameCodec.Decode(encoded);
        int w = frame.Header.ViewportWidth;
        int h = frame.Header.ViewportHeight;
        byte[] pixels = new byte[w * h * 4];
        foreach (FrameRect r in frame.Rects)
        {
            for (int y = 0; y < r.Height && r.Y + y < h; y++)
            {
                int columns = Math.Min(r.Width, w - r.X);
                r.Payload.Span.Slice(y * r.Width * 4, columns * 4).CopyTo(pixels.AsSpan((((r.Y + y) * w) + r.X) * 4));
            }
        }

        return (Png.FromPremultipliedBgra(pixels, w, h), w, h);
    }

    // ------------------------------------------------------------ write

    public async Task<string> AddComponentAsync(int document, string type, string parent, JsonElement? placement, CancellationToken cancellationToken)
    {
        LoopbackClient c = await AttachAsync(document, cancellationToken);
        ToolboxItem item = ToolboxItemFor(await ToolboxAsync(document, cancellationToken), type);
        (OutlineNode[] nodes, _) = await OutlineAndSourceAsync(document, cancellationToken);
        OutlineNode parentNode = Node(nodes, parent);
        if (!parentNode.AcceptsChildren)
        {
            throw new McpException($"{Describe(parentNode)} cannot take a child element.");
        }

        Placement p = Placement.Parse(placement, parentNode.TypeName, allowParent: false);
        JsonElement result = await c.RequestAsync(
            "component/add",
            new ComponentAddParams
            {
                DocumentId = document,
                ToolboxItemId = item.Id,
                ParentId = parentNode.ComponentId,
                Bounds = new Protocol.Messages.Rect { X = 0, Y = 0, Width = 0, Height = 0 },
                Index = p.Index,
                Placed = false,
                Properties = p.Values.Count > 0 ? [.. p.Values] : null,
            },
            ProtocolJsonContext.Default.ComponentAddParams,
            cancellationToken);
        string id = result.Deserialize(ProtocolJsonContext.Default.ComponentAddResult)!.ComponentId;
        LogWrite(logger, "wpf_add_component", document);
        return At(new JsonObject { ["element"] = id, ["type"] = item.DisplayName, ["parent"] = parentNode.ComponentId }, document);
    }

    public async Task<string> SetPropertiesAsync(int document, string element, JsonElement values, CancellationToken cancellationToken)
    {
        if (values.ValueKind != JsonValueKind.Object || !values.EnumerateObject().Any())
        {
            throw new McpException("Give the properties as an object of name and XAML attribute text, for example {\"Content\": \"OK\", \"Grid.Row\": \"1\"}; null resets one.");
        }

        var list = new List<PropertyValue>();
        foreach (JsonProperty p in values.EnumerateObject())
        {
            string? text = p.Value.ValueKind switch
            {
                JsonValueKind.Null => null,
                JsonValueKind.String => p.Value.GetString(),
                JsonValueKind.Number => p.Value.GetRawText(),
                JsonValueKind.True => "True",
                JsonValueKind.False => "False",
                _ => throw new McpException($"The value of {p.Name} must be XAML attribute text (a string), a number, a Boolean or null."),
            };
            list.Add(new PropertyValue { Name = p.Name, Text = text });
        }

        await SetAsync(document, element, list, "wpf_set_properties", cancellationToken);
        string target = await ResolveAsync(document, element, cancellationToken);
        return At(new JsonObject { ["element"] = target, ["values"] = await ShownAsync(document, target, list.Select(v => v.Name), cancellationToken) }, document);
    }

    public async Task<string> MoveAsync(int document, string element, JsonElement to, CancellationToken cancellationToken)
    {
        LoopbackClient c = await AttachAsync(document, cancellationToken);
        (OutlineNode[] nodes, _) = await OutlineAndSourceAsync(document, cancellationToken);
        OutlineNode node = Node(nodes, element);
        if (node.ParentId is null)
        {
            throw new McpException("The root element cannot be moved.");
        }

        string? newParent = to.ValueKind == JsonValueKind.Object && to.TryGetProperty("parent", out JsonElement pe) && pe.ValueKind == JsonValueKind.String ? pe.GetString() : null;
        OutlineNode parent = Node(nodes, newParent ?? node.ParentId);
        Placement p = Placement.Parse(to, parent.TypeName, allowParent: true);
        if (newParent is not null || p.Index is not null)
        {
            if (!parent.AcceptsChildren)
            {
                throw new McpException($"{Describe(parent)} cannot take a child element.");
            }

            int index = p.Index ?? nodes.Count(n => n.ParentId == parent.ComponentId && n.ComponentId != node.ComponentId);
            await c.RequestAsync(
                "component/reparent",
                new ComponentReparentParams { DocumentId = document, ComponentIds = [node.ComponentId], ParentId = parent.ComponentId, Index = index, Properties = p.Values.Count > 0 ? [.. p.Values] : null },
                ProtocolJsonContext.Default.ComponentReparentParams,
                cancellationToken);
            LogWrite(logger, "wpf_move", document);
        }
        else if (p.Values.Count > 0)
        {
            await SetAsync(document, node.ComponentId, p.Values, "wpf_move", cancellationToken);
        }
        else
        {
            throw new McpException(Placement.Help(parent.TypeName, move: true));
        }

        return At(new JsonObject { ["element"] = node.ComponentId, ["parent"] = parent.ComponentId }, document);
    }

    public async Task<string> ResizeAsync(int document, string element, JsonElement size, CancellationToken cancellationToken)
    {
        if (size.ValueKind != JsonValueKind.Object)
        {
            throw new McpException("Give the size as {\"width\": 120, \"height\": 30}; \"Auto\" lets the layout size it.");
        }

        var values = new List<PropertyValue>();
        foreach (JsonProperty p in size.EnumerateObject())
        {
            string name = p.Name.ToLowerInvariant() switch
            {
                "width" => "Width",
                "height" => "Height",
                "size" or "bounds" or "clientsize" => throw new McpException($"'{p.Name}' is a WinForms concept; in WPF give width and height (design units, or \"Auto\")."),
                _ => throw new McpException($"Unknown size '{p.Name}': give width and/or height."),
            };
            values.Add(new PropertyValue { Name = name, Text = p.Value.ValueKind == JsonValueKind.Number ? p.Value.GetRawText() : p.Value.GetString() });
        }

        if (values.Count == 0)
        {
            throw new McpException("Give width and/or height.");
        }

        await SetAsync(document, element, values, "wpf_resize", cancellationToken);
        string resized = await ResolveAsync(document, element, cancellationToken);
        return At(new JsonObject { ["element"] = resized, ["values"] = await ShownAsync(document, resized, values.Select(v => v.Name), cancellationToken) }, document);
    }

    public async Task<string> DeleteAsync(int document, string[] elements, CancellationToken cancellationToken)
    {
        LoopbackClient c = await AttachAsync(document, cancellationToken);
        if (elements.Length == 0)
        {
            throw new McpException("Name at least one element.");
        }

        string[] ids = [.. await Task.WhenAll(elements.Select(e => ResolveAsync(document, e, cancellationToken)))];
        if (ids.Contains("e0"))
        {
            throw new McpException("The root element cannot be deleted.");
        }

        await c.RequestAsync("component/delete", new ComponentDeleteParams { DocumentId = document, ComponentIds = ids }, ProtocolJsonContext.Default.ComponentDeleteParams, cancellationToken);
        LogWrite(logger, "wpf_delete", document);
        return At(new JsonObject { ["deleted"] = new JsonArray([.. ids.Select(i => (JsonNode?)i)]) }, document);
    }

    public async Task<string> SetEventAsync(int document, string element, string name, string? handler, CancellationToken cancellationToken)
    {
        LoopbackClient c = await AttachAsync(document, cancellationToken);
        string id = await ResolveAsync(document, element, cancellationToken);
        EventCreateResult result = await c.RequestAsync(
            "event/create",
            new EventCreateParams { DocumentId = document, ComponentId = id, Name = name, Handler = string.IsNullOrWhiteSpace(handler) ? null : handler },
            ProtocolJsonContext.Default.EventCreateParams,
            ProtocolJsonContext.Default.EventCreateResult,
            cancellationToken);
        LogWrite(logger, "wpf_set_event", document);
        return At(new JsonObject { ["element"] = id, ["event"] = name, ["handler"] = result.Handler, ["codeBehind"] = result.CodePath, ["line"] = result.Line }, document);
    }

    public async Task<string> InvokeCommandAsync(int document, string command, string[]? elements, CancellationToken cancellationToken)
    {
        LoopbackClient c = await AttachAsync(document, cancellationToken);
        string key = command.Trim();
        switch (key.ToLowerInvariant())
        {
            case "undo":
                await c.RequestAsync("undo", new UndoParams { DocumentId = document }, ProtocolJsonContext.Default.UndoParams, cancellationToken);
                LogWrite(logger, "wpf_invoke_command", document);
                return At(new JsonObject { ["invoked"] = "undo" }, document);
            case "redo":
                await c.RequestAsync("redo", new RedoParams { DocumentId = document }, ProtocolJsonContext.Default.RedoParams, cancellationToken);
                LogWrite(logger, "wpf_invoke_command", document);
                return At(new JsonObject { ["invoked"] = "redo" }, document);
        }

        // The element it acts on: those named, else the user's selection.
        string[] ids = elements is { Length: > 0 }
            ? [.. await Task.WhenAll(elements.Select(e => ResolveAsync(document, e, cancellationToken)))]
            : [.. Open(document).Editor?.Selection.Select(ComponentIds.Of) ?? []];
        if (LayoutCommands.FirstOrDefault(l => string.Equals(l.Id, key, StringComparison.OrdinalIgnoreCase) || string.Equals(l.Label, key, StringComparison.OrdinalIgnoreCase)) is { Id: not null } layout)
        {
            if (ids.Length == 0)
            {
                throw new McpException($"{layout.Label} acts on elements: name them in elements (the first is the reference), or select them.");
            }

            await c.RequestAsync("layout/arrange", new LayoutArrangeParams { DocumentId = document, ComponentIds = ids, Command = layout.Id }, ProtocolJsonContext.Default.LayoutArrangeParams, cancellationToken);
            LogWrite(logger, "wpf_invoke_command", document);
            return At(new JsonObject { ["invoked"] = layout.Id, ["elements"] = new JsonArray([.. ids.Select(i => (JsonNode?)i)]) }, document);
        }

        ActionItem[] methods = ids.Length == 0 ? [] : await ActionsAsync(c, document, ids[0], cancellationToken);
        ActionItem? action = methods.FirstOrDefault(a => a.Id == key)
            ?? methods.FirstOrDefault(a => string.Equals(a.DisplayName, key, StringComparison.OrdinalIgnoreCase))
            ?? methods.FirstOrDefault(a => string.Equals(Plain(a.DisplayName), Plain(key), StringComparison.OrdinalIgnoreCase));
        if (action is null)
        {
            string available = methods.Length == 0 ? "" : $"; {ids[0]}'s actions: {string.Join(", ", methods.Select(a => $"\"{a.DisplayName}\""))}";
            throw new McpException($"Unknown command '{command}'. Commands: undo, redo, {string.Join(", ", LayoutCommands.Select(l => l.Id))}{available}. wpf_list_commands lists them.");
        }

        await c.RequestAsync("action/invoke", new ActionInvokeParams { DocumentId = document, ComponentId = ids[0], ActionId = action.Id }, ProtocolJsonContext.Default.ActionInvokeParams, cancellationToken);
        LogWrite(logger, "wpf_invoke_command", document);
        return At(new JsonObject { ["invoked"] = action.DisplayName, ["element"] = ids[0] }, document);
    }

    // The surface's layout commands (layout/arrange), as the context menu names them.
    private static readonly (string Id, string Label)[] LayoutCommands =
    [
        ("order:front", "Bring to Front"), ("order:forward", "Bring Forward"), ("order:backward", "Send Backward"), ("order:back", "Send to Back"),
        ("align:left", "Align Lefts"), ("align:center", "Align Centers"), ("align:right", "Align Rights"),
        ("align:top", "Align Tops"), ("align:middle", "Align Middles"), ("align:bottom", "Align Bottoms"),
        ("size:width", "Make Same Width"), ("size:height", "Make Same Height"), ("size:both", "Make Same Size"),
        ("reset:margin", "Reset Margin"), ("reset:alignment", "Reset Alignment"), ("reset:size", "Reset Size"), ("reset:all", "Reset Layout"),
        ("ungroup", "Ungroup"),
    ];

    private static async Task<ActionItem[]> ActionsAsync(LoopbackClient c, int document, string id, CancellationToken cancellationToken)
    {
        ActionListResult actions = await c.RequestAsync("action/list", new ActionListParams { DocumentId = document, ComponentId = id }, ProtocolJsonContext.Default.ActionListParams, ProtocolJsonContext.Default.ActionListResult, cancellationToken);
        return [.. actions.Items.Where(a => a.Kind == ActionItemKind.Method)];
    }

    // ------------------------------------------------------------ context

    /// <summary>The document the user worked in last (the tools act on it when they are given none), or null.</summary>
    public SurfaceDocument? Active() =>
        registry.Documents().OrderByDescending(d => registry.ActiveAt(d.Id) ?? DateTimeOffset.MinValue).ThenByDescending(d => d.Id).FirstOrDefault();

    /// <summary>The document a tool acts on: the one it names, else the one the user worked in last.</summary>
    public int Resolve(int? document) =>
        document ?? Active()?.Id ?? throw new McpException("No XAML document is open in the WPF NT designer. Open one with wpf_open_document (the path of a .xaml file), or ask the user to open it in the designer.");

    public async Task<string> GetContextAsync(CancellationToken cancellationToken)
    {
        SurfaceDocument[] open = registry.Documents();
        if (Active() is not { } d)
        {
            return new JsonObject { ["designer"] = "wpf", ["document"] = null, ["openDocuments"] = 0, ["hint"] = "No XAML document is open in the WPF NT designer." }.ToJsonString(Json);
        }

        var selection = new JsonArray();
        if (d.Editor is { Selection.Count: > 0 } editor)
        {
            (OutlineNode[] nodes, _) = await OutlineAndSourceAsync(d.Id, cancellationToken);
            bool first = true;
            foreach (string id in editor.Selection.Select(ComponentIds.Of))
            {
                if (nodes.FirstOrDefault(n => n.ComponentId == id) is not { } n)
                {
                    continue;
                }

                var entry = new JsonObject { ["element"] = n.ComponentId, ["name"] = n.Name, ["type"] = n.TypeName, ["parent"] = n.ParentId };
                if (n.Bounds is { } b)
                {
                    entry["bounds"] = new JsonObject { ["x"] = b.X, ["y"] = b.Y, ["width"] = b.Width, ["height"] = b.Height };
                }

                if (first)
                {
                    entry["primary"] = true;
                    first = false;
                }

                selection.Add(entry);
            }
        }

        return new JsonObject
        {
            ["designer"] = "wpf",
            ["document"] = new JsonObject
            {
                ["document"] = d.Id,
                ["activeAt"] = registry.ActiveAt(d.Id),
                ["path"] = d.Path,
                ["rootType"] = d.Editor?.Model.Root.LocalName,
                ["editable"] = d.Editor is not null,
                ["unsaved"] = d.Editor?.IsDirty ?? false,
            },
            ["selection"] = selection,
            ["openDocuments"] = open.Length,
        }.ToJsonString(Json);
    }

    public async Task<string> SetSelectionAsync(int document, string[] elements, CancellationToken cancellationToken)
    {
        LoopbackClient c = await AttachAsync(document, cancellationToken);
        string[] ids = [.. await Task.WhenAll(elements.Select(e => ResolveAsync(document, e, cancellationToken)))];
        await c.RequestAsync("selection/set", new SelectionSetParams { DocumentId = document, ComponentIds = ids, PrimaryId = ids.FirstOrDefault() }, ProtocolJsonContext.Default.SelectionSetParams, cancellationToken);
        return At(new JsonObject { ["selected"] = new JsonArray([.. ids.Select(i => (JsonNode?)i)]) }, document);
    }

    public async Task<string> ListEventsAsync(int document, string element, CancellationToken cancellationToken)
    {
        LoopbackClient c = await AttachAsync(document, cancellationToken);
        string id = await ResolveAsync(document, element, cancellationToken);
        PropertyListResult result = await c.RequestAsync("property/list", new PropertyListParams { DocumentId = document, ComponentIds = [id] }, ProtocolJsonContext.Default.PropertyListParams, ProtocolJsonContext.Default.PropertyListResult, cancellationToken);
        var list = new JsonArray();
        foreach (EventInfo e in result.Events)
        {
            list.Add(new JsonObject { ["name"] = e.Name, ["category"] = e.Category, ["handler"] = e.Handler });
        }

        return new JsonObject
        {
            ["element"] = id,
            ["events"] = list,
            ["hint"] = result.Events.Length == 0 ? "Events can be wired only in a document with an x:Class code-behind." : null,
        }.ToJsonString(Json);
    }

    public async Task<string> ListCommandsAsync(int document, string? element, CancellationToken cancellationToken)
    {
        LoopbackClient c = await AttachAsync(document, cancellationToken);
        string? id = string.IsNullOrWhiteSpace(element)
            ? Open(document).Editor?.Selection.Select(ComponentIds.Of).FirstOrDefault()
            : await ResolveAsync(document, element, cancellationToken);
        var commands = new JsonArray
        {
            new JsonObject { ["id"] = "undo", ["label"] = "Undo", ["group"] = "edit" },
            new JsonObject { ["id"] = "redo", ["label"] = "Redo", ["group"] = "edit" },
        };
        foreach ((string lid, string label) in LayoutCommands)
        {
            commands.Add(new JsonObject { ["id"] = lid, ["label"] = label, ["group"] = lid.Split(':')[0] });
        }

        var result = new JsonObject { ["commands"] = commands };
        if (id is not null && await ActionsAsync(c, document, id, cancellationToken) is { Length: > 0 } actions)
        {
            result["actions"] = new JsonObject
            {
                ["element"] = id,
                ["items"] = new JsonArray([.. actions.Select(a => (JsonNode?)new JsonObject { ["id"] = a.Id, ["name"] = a.DisplayName, ["kind"] = "method" })]),
            };
        }

        return result.ToJsonString(Json);
    }

    // The values the property grid shows now for some properties of an element (after the type converter).
    private async Task<JsonObject> ShownAsync(int document, string id, IEnumerable<string> names, CancellationToken cancellationToken)
    {
        LoopbackClient c = await AttachAsync(document, cancellationToken);
        PropertyListResult result = await c.RequestAsync("property/list", new PropertyListParams { DocumentId = document, ComponentIds = [id] }, ProtocolJsonContext.Default.PropertyListParams, ProtocolJsonContext.Default.PropertyListResult, cancellationToken);
        var shown = new JsonObject();
        foreach (string name in names)
        {
            shown[name] = result.Properties.FirstOrDefault(p => p.Name == name)?.DisplayValue;
        }

        return shown;
    }

    // A write's result names the document it acted on: the agent sees when the user switched documents.
    private string At(JsonObject result, int document)
    {
        registry.TryGet(document, out SurfaceDocument d);
        result["at"] = new JsonObject { ["document"] = document, ["path"] = d?.Path, ["rootType"] = d?.Editor?.Model.Root.LocalName };
        return result.ToJsonString(Json);
    }

    public async Task<string> SaveAsync(int document, CancellationToken cancellationToken)
    {
        LoopbackClient c = await AttachAsync(document, cancellationToken);
        await c.RequestAsync("document/save", new DocumentSaveParams { DocumentId = document }, ProtocolJsonContext.Default.DocumentSaveParams, cancellationToken);
        LogWrite(logger, "wpf_save", document);
        return At(new JsonObject { ["saved"] = Open(document).Path }, document);
    }

    public async ValueTask DisposeAsync()
    {
        if (client is not null)
        {
            await client.DisposeAsync();
        }

        connectLock.Dispose();
    }

    // ------------------------------------------------------------ helpers

    private async Task SetAsync(int document, string element, IReadOnlyList<PropertyValue> values, string tool, CancellationToken cancellationToken)
    {
        LoopbackClient c = await AttachAsync(document, cancellationToken);
        string id = await ResolveAsync(document, element, cancellationToken);
        await c.RequestAsync("property/setMany", new PropertySetManyParams { DocumentId = document, ComponentIds = [id], Values = [.. values] }, ProtocolJsonContext.Default.PropertySetManyParams, cancellationToken);
        LogWrite(logger, tool, document);
    }

    private SurfaceDocument Open(int document) =>
        registry.TryGet(document, out SurfaceDocument d) && registry.Documents().Contains(d)
            ? d
            : throw new McpException($"Document {document} is not open in a designer. wpf_list_documents lists the open ones; wpf_open_document opens a XAML file.");

    // The endpoint's session attaches to a document (as a panel client does) before addressing it.
    private async Task<LoopbackClient> AttachAsync(int document, CancellationToken cancellationToken)
    {
        SurfaceDocument d = Open(document);
        if (d.Editor is null)
        {
            throw new McpException($"Document {document} ({d.Path}) is shown but cannot be edited.");
        }

        await connectLock.WaitAsync(cancellationToken);
        try
        {
            client ??= await LoopbackClient.ConnectAsync(runSession, cancellationToken);
            if (!attached.Contains(document))
            {
                await client.RequestAsync("document/attach", new DocumentAttachParams { DocumentId = document }, ProtocolJsonContext.Default.DocumentAttachParams, cancellationToken);
                attached.Add(document);
            }

            return client;
        }
        finally
        {
            connectLock.Release();
        }
    }

    private async Task<(OutlineNode[] Nodes, XamlDocument Source)> OutlineAndSourceAsync(int document, CancellationToken cancellationToken)
    {
        LoopbackClient c = await AttachAsync(document, cancellationToken);
        DocumentOutlineResult outline = await c.RequestAsync("document/outline", new DocumentOutlineParams { DocumentId = document }, ProtocolJsonContext.Default.DocumentOutlineParams, ProtocolJsonContext.Default.DocumentOutlineResult, cancellationToken);
        DocumentTextResult text = await c.RequestAsync("document/text", new DocumentTextParams { DocumentId = document }, ProtocolJsonContext.Default.DocumentTextParams, ProtocolJsonContext.Default.DocumentTextResult, cancellationToken);
        return (outline.Nodes, XamlDocument.Parse(text.Text));
    }

    private async Task<string> ResolveAsync(int document, string element, CancellationToken cancellationToken)
    {
        (OutlineNode[] nodes, _) = await OutlineAndSourceAsync(document, cancellationToken);
        return Node(nodes, element).ComponentId;
    }

    private static OutlineNode Node(OutlineNode[] nodes, string element)
    {
        string e = element.Trim();
        OutlineNode? node = nodes.FirstOrDefault(n => n.ComponentId == e) ?? nodes.FirstOrDefault(n => n.Name == e);
        if (node is not null)
        {
            return node;
        }

        string names = string.Join(", ", nodes.Where(n => n.Name is not null).Select(n => n.Name).Take(30));
        throw new McpException($"No element '{element}'. Name an element by x:Name or by its outline id (e0 is the root); named elements: {(names.Length == 0 ? "none" : names)}. wpf_get_outline lists them all.");
    }

    private async Task<ToolboxItem[]> ToolboxAsync(int? document, CancellationToken cancellationToken)
    {
        if (document is int d)
        {
            LoopbackClient c = await AttachAsync(d, cancellationToken);
            return (await c.RequestAsync("toolbox/list", new ToolboxListParams { DocumentId = d }, ProtocolJsonContext.Default.ToolboxListParams, ProtocolJsonContext.Default.ToolboxListResult, cancellationToken)).Items;
        }

        await connectLock.WaitAsync(cancellationToken);
        try
        {
            client ??= await LoopbackClient.ConnectAsync(runSession, cancellationToken);
        }
        finally
        {
            connectLock.Release();
        }

        return (await client.RequestAsync("toolbox/list", new ToolboxListParams(), ProtocolJsonContext.Default.ToolboxListParams, ProtocolJsonContext.Default.ToolboxListResult, cancellationToken)).Items;
    }

    private static ToolboxItem ToolboxItemFor(ToolboxItem[] items, string type)
    {
        string t = type.Trim();
        ToolboxItem[] matches = items.FirstOrDefault(i => i.Id == t) is { } exact
            ? [exact]
            : [.. items.Where(i => string.Equals(i.DisplayName, t, StringComparison.OrdinalIgnoreCase) || string.Equals(i.TypeName, t, StringComparison.Ordinal))];
        return matches.Length switch
        {
            1 => matches[0],
            0 => throw new McpException($"No toolbox item '{type}'. wpf_list_toolbox lists them (ids like wpf:Button, project:Assembly:Namespace.Type)."),
            _ => throw new McpException($"'{type}' is ambiguous: {string.Join(", ", matches.Select(m => m.Id))}. Pass the id."),
        };
    }

    // Where an element sits in its parent, the way the parent's panel places it.
    private static JsonObject Slot(XamlElement element, OutlineNode parent, int index)
    {
        string? A(string name) => element.Attribute(name)?.Value;
        int Int(string name, int fallback) => int.TryParse(A(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : fallback;
        var slot = new JsonObject { ["panel"] = parent.TypeName, ["index"] = index };
        switch (parent.TypeName)
        {
            case "Grid":
                slot["row"] = Int("Grid.Row", 0);
                slot["column"] = Int("Grid.Column", 0);
                slot["rowSpan"] = Int("Grid.RowSpan", 1);
                slot["columnSpan"] = Int("Grid.ColumnSpan", 1);
                break;
            case "Canvas":
                slot["left"] = A("Canvas.Left");
                slot["top"] = A("Canvas.Top");
                if (A("Canvas.Right") is { } right)
                {
                    slot["right"] = right;
                }

                if (A("Canvas.Bottom") is { } bottom)
                {
                    slot["bottom"] = bottom;
                }

                break;
            case "DockPanel":
                slot["dock"] = A("DockPanel.Dock") ?? "Left";
                break;
        }

        return slot;
    }

    private static string Describe(OutlineNode n) => n.Name is null ? $"{n.TypeName} {n.ComponentId}" : $"{n.TypeName} '{n.Name}'";

    private static string Plain(string text) => NonLetters().Replace(text, string.Empty);

    [GeneratedRegex("[^A-Za-z0-9]")]
    private static partial Regex NonLetters();

    [LoggerMessage(Level = LogLevel.Information, Message = "MCP {Tool} wrote document {Document}.")]
    private static partial void LogWrite(ILogger logger, string tool, int document);

    /// <summary>A panel-aware placement: Grid cell, Canvas coordinates, DockPanel side, child index, size.</summary>
    internal sealed record Placement(List<PropertyValue> Values, int? Index)
    {
        public static Placement Parse(JsonElement? json, string panel, bool allowParent)
        {
            var values = new List<PropertyValue>();
            int? index = null;
            if (json is not { ValueKind: JsonValueKind.Object } p)
            {
                if (json is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) })
                {
                    throw new McpException(Help(panel, allowParent));
                }

                return new Placement(values, null);
            }

            foreach (JsonProperty prop in p.EnumerateObject())
            {
                string key = prop.Name;
                switch (key.ToLowerInvariant())
                {
                    case "parent" when allowParent:
                        break;
                    case "row" or "column" or "rowspan" or "columnspan":
                        Require(panel, "Grid", key);
                        values.Add(new PropertyValue { Name = "Grid." + Upper(key), Text = Integer(prop) });
                        break;
                    case "left" or "top" or "right" or "bottom":
                        Require(panel, "Canvas", key);
                        values.Add(new PropertyValue { Name = "Canvas." + Upper(key), Text = Number(prop) });
                        break;
                    case "dock":
                        Require(panel, "DockPanel", key);
                        string dock = prop.Value.GetString() ?? string.Empty;
                        if (dock.Equals("Fill", StringComparison.OrdinalIgnoreCase) || dock.Equals("None", StringComparison.OrdinalIgnoreCase))
                        {
                            throw new McpException($"Dock '{dock}' is a WinForms concept. In a WPF DockPanel the last child fills the rest (LastChildFill); dock is Left, Top, Right or Bottom, and the child index sets the order.");
                        }

                        values.Add(new PropertyValue { Name = "DockPanel.Dock", Text = Upper(dock) });
                        break;
                    case "index":
                        index = prop.Value.TryGetInt32(out int i) && i >= 0 ? i : throw new McpException("index must be a child position from 0.");
                        break;
                    case "width" or "height":
                        values.Add(new PropertyValue { Name = Upper(key), Text = prop.Value.ValueKind == JsonValueKind.Number ? prop.Value.GetRawText() : prop.Value.GetString() });
                        break;
                    case "location" or "x" or "y" or "point":
                        throw new McpException($"'{key}' is a WinForms concept (pixels). WPF places a child by its panel: {PanelHelp(panel)}");
                    case "anchor":
                        throw new McpException("'anchor' is a WinForms concept. In WPF set HorizontalAlignment, VerticalAlignment and Margin with wpf_set_properties.");
                    default:
                        throw new McpException($"Unknown placement '{key}'. {Help(panel, allowParent)}");
                }
            }

            return new Placement(values, index);
        }

        public static string Help(string panel, bool move) =>
            $"Placement in a {panel}: {PanelHelp(panel)}; also index (child position){(move ? ", parent (another container)" : string.Empty)}, width, height.";

        private static string PanelHelp(string panel) => panel switch
        {
            "Grid" => "{\"row\": 1, \"column\": 0, \"rowSpan\": 1, \"columnSpan\": 2}",
            "Canvas" => "{\"left\": 20, \"top\": 40}",
            "DockPanel" => "{\"dock\": \"Top\"} (Left, Top, Right, Bottom; the last child fills)",
            _ => "{\"index\": 0} (the child position; this panel arranges its children itself)",
        };

        private static void Require(string panel, string expected, string key)
        {
            if (panel != expected)
            {
                throw new McpException($"'{key}' places a child of a {expected}, but the parent is a {panel}. {Help(panel, move: false)}");
            }
        }

        private static string Upper(string key) => key.ToLowerInvariant() switch
        {
            "rowspan" => "RowSpan",
            "columnspan" => "ColumnSpan",
            _ => char.ToUpperInvariant(key[0]) + key[1..].ToLowerInvariant(),
        };

        private static string Integer(JsonProperty p) =>
            p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt32(out int v) && v >= 0
                ? v.ToString(CultureInfo.InvariantCulture)
                : throw new McpException($"{p.Name} must be a whole number from 0.");

        private static string Number(JsonProperty p) =>
            p.Value.ValueKind == JsonValueKind.Number ? p.Value.GetRawText() : throw new McpException($"{p.Name} must be a number (design units).");
    }
}
