// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using WpfNT.Designer.Protocol;
using WpfNT.Designer.Protocol.Messages;
using WpfNT.Designer.Server.Documents;

namespace WpfNT.Designer.Server.Mcp;

/// <summary>
/// The bulk writes and the feedback: <c>apply</c> (a list of operations as one undo step), <c>write_source</c> (the
/// XAML itself, checked by the designer) and <c>check</c> (what the designer and a layout lint find wrong; part of
/// every bulk write's result).
/// </summary>
internal sealed partial class DesignerBridge
{
    // The hash of the text each document had when the agent last read it (get_source): write_source sends it as its
    // base, so a change the user made since is rebased or refused, never overwritten.
    private readonly ConcurrentDictionary<int, string> lastRead = new();

    public static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>Records the text the agent read.</summary>
    private void Read(int document, string text) => lastRead[document] = Hash(text);

    public async Task<string> ApplyAsync(int document, JsonElement[] operations, CancellationToken cancellationToken)
    {
        if (operations.Length == 0)
        {
            throw new McpException("No operations.");
        }

        await AttachAsync(document, cancellationToken);
        var editor = Open(document).Editor!;
        int depth = editor.UndoDepth;
        var refs = new Dictionary<string, string>(StringComparer.Ordinal);
        var results = new JsonArray();
        for (int i = 0; i < operations.Length; i++)
        {
            JsonElement op = operations[i];
            string kind = op.ValueKind == JsonValueKind.Object && op.TryGetProperty("op", out JsonElement o) && o.ValueKind == JsonValueKind.String ? o.GetString()! : "";
            try
            {
                results.Add(await ApplyOneAsync(document, kind, op, refs, cancellationToken));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                await RollBackAsync(document, depth, cancellationToken);
                throw new McpException($"Operation {i + 1} ({(kind.Length > 0 ? kind : "no op")}): {e.Message} Nothing was changed.");
            }
        }

        editor.MergeUndo(depth);
        return At(new JsonObject
        {
            ["results"] = results,
            ["refs"] = refs.Count > 0 ? new JsonObject([.. refs.Select(r => new KeyValuePair<string, JsonNode?>(r.Key, r.Value))]) : null,
            ["problems"] = await ProblemsAsync(document, cancellationToken),
        }, document);
    }

    // The steps an apply made are undone as one (or one by one when they changed several other files).
    private async Task RollBackAsync(int document, int depth, CancellationToken cancellationToken)
    {
        var editor = Open(document).Editor!;
        LoopbackClient c = await AttachAsync(document, cancellationToken);
        int steps = editor.UndoDepth - depth;
        if (steps <= 0)
        {
            return;
        }

        if (editor.MergeUndo(depth))
        {
            steps = 1;
        }

        for (int s = 0; s < steps; s++)
        {
            await c.RequestAsync("undo", new UndoParams { DocumentId = document }, ProtocolJsonContext.Default.UndoParams, cancellationToken);
        }

        editor.ClearRedo();
    }

    private async Task<JsonNode?> ApplyOneAsync(int document, string kind, JsonElement op, Dictionary<string, string> refs, CancellationToken cancellationToken)
    {
        string Ref(string name) => name.StartsWith('$') ? refs.TryGetValue(name[1..], out string? real) ? real : throw new McpException($"No earlier add has ref \"{name[1..]}\".") : name;
        string? Str(string name) => op.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        string Need(string name) => Str(name) ?? throw new McpException($"\"{name}\" is missing.");
        JsonElement? Obj(string name) => op.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Object ? v : null;
        string[] Elements()
        {
            if (op.TryGetProperty("elements", out JsonElement v) && v.ValueKind == JsonValueKind.Array)
            {
                return [.. v.EnumerateArray().Select(e => Ref(e.GetString() ?? ""))];
            }

            return Str("element") is { } one ? [Ref(one)] : throw new McpException("\"elements\" is missing.");
        }

        JsonNode Strip(string json, string name)
        {
            JsonNode node = JsonNode.Parse(json)!;
            node.AsObject().Remove("at");
            node["op"] = name;
            return node;
        }

        switch (kind)
        {
            case "add":
            {
                JsonNode added = Strip(await AddComponentAsync(document, Need("type"), Str("parent") is { } p ? Ref(p) : "e0", Obj("placement"), cancellationToken), "add");
                string id = added["element"]!.GetValue<string>();

                // A ref names the element by x:Name: outline ids move when elements are added or removed before it.
                JsonElement? values = Obj("values");
                string? name = values is { } vs && vs.TryGetProperty("x:Name", out JsonElement n) && n.ValueKind == JsonValueKind.String ? n.GetString()
                    : values is { } vs2 && vs2.TryGetProperty("Name", out JsonElement n2) && n2.ValueKind == JsonValueKind.String ? n2.GetString()
                    : null;
                string? reference = Str("ref") is { Length: > 0 } r ? r : null;
                if (values is { } set && set.EnumerateObject().Any())
                {
                    JsonNode written = JsonNode.Parse(await SetPropertiesAsync(document, id, set, cancellationToken))!;
                    added["values"] = written["values"]?.DeepClone();
                }

                if (reference is not null && name is null)
                {
                    name = reference;
                    await SetAsync(document, id, [new PropertyValue { Name = "x:Name", Text = name }], "wpf_apply", cancellationToken);
                }

                if (reference is not null)
                {
                    refs[reference] = name!;
                }

                if (name is not null)
                {
                    added["name"] = name;
                }

                return added;
            }

            case "set":
            {
                string element = Ref(Need("element"));
                JsonNode set = Strip(await SetPropertiesAsync(document, element, Obj("values") ?? throw new McpException("\"values\" is missing."), cancellationToken), "set");
                if (Obj("values") is { } v && (v.TryGetProperty("x:Name", out JsonElement renamed) || v.TryGetProperty("Name", out renamed)) && renamed.ValueKind == JsonValueKind.String)
                {
                    foreach (string key in refs.Where(r => r.Value == element).Select(r => r.Key).ToList())
                    {
                        refs[key] = renamed.GetString()!;
                    }
                }

                return set;
            }

            case "move":
                return Strip(await MoveAsync(document, Ref(Need("element")), WithRefs(Obj("to") ?? throw new McpException("\"to\" is missing."), Ref), cancellationToken), "move");

            case "resize":
                return Strip(await ResizeAsync(document, Ref(Need("element")), Obj("size") ?? throw new McpException("\"size\" is missing."), cancellationToken), "resize");

            case "delete":
            {
                string[] elements = Elements();
                foreach (string key in refs.Where(r => elements.Contains(r.Value)).Select(r => r.Key).ToList())
                {
                    refs.Remove(key);
                }

                return Strip(await DeleteAsync(document, elements, cancellationToken), "delete");
            }

            case "set_event":
                return Strip(await SetEventAsync(document, Ref(Need("element")), Need("event"), Str("handler"), cancellationToken), "set_event");

            case "command":
            {
                string command = Need("command");
                if (command.Trim().Equals("undo", StringComparison.OrdinalIgnoreCase) || command.Trim().Equals("redo", StringComparison.OrdinalIgnoreCase))
                {
                    throw new McpException("undo and redo cannot be part of an apply; call wpf_invoke_command after it.");
                }

                string[]? elements = op.TryGetProperty("elements", out _) || op.TryGetProperty("element", out _) ? Elements() : null;
                return Strip(await InvokeCommandAsync(document, command, elements, cancellationToken), "command");
            }

            case "set_binding":
                return await SetBindingAsync(document, Ref(Need("element")), op, Ref, cancellationToken);

            case "set_data_context":
                return await SetDataContextAsync(document, Str("element") is { } dc ? Ref(dc) : null, Need("type"), cancellationToken);

            case "create_resource":
                return await CreateResourceAsync(document, Ref(Need("element")), op, cancellationToken);

            case "apply_resource":
                return await ApplyResourceAsync(document, Ref(Need("element")), Need("key"), cancellationToken);

            default:
                throw new McpException("\"op\" must be add, set, move, resize, delete, set_event, command, set_binding, set_data_context, create_resource or apply_resource.");
        }
    }

    // A move's "parent" may name an element added earlier in the apply.
    private static JsonElement WithRefs(JsonElement to, Func<string, string> resolve)
    {
        if (!to.TryGetProperty("parent", out JsonElement parent) || parent.ValueKind != JsonValueKind.String || !parent.GetString()!.StartsWith('$'))
        {
            return to;
        }

        JsonObject copy = JsonNode.Parse(to.GetRawText())!.AsObject();
        copy["parent"] = resolve(parent.GetString()!);
        return JsonSerializer.SerializeToElement(copy);
    }

    public async Task<string> WriteSourceAsync(int document, string? text, JsonElement? edits, CancellationToken cancellationToken)
    {
        LoopbackClient c = await AttachAsync(document, cancellationToken);
        string current = (await c.RequestAsync("document/text", new DocumentTextParams { DocumentId = document }, ProtocolJsonContext.Default.DocumentTextParams, ProtocolJsonContext.Default.DocumentTextResult, cancellationToken)).Text;
        string? baseHash;
        string updated;
        if (edits is { ValueKind: JsonValueKind.Array } list && text is null)
        {
            // Replacements of text the agent quotes: each must be found exactly once in the designer's text now.
            updated = current;
            int i = 0;
            foreach (JsonElement edit in list.EnumerateArray())
            {
                i++;
                string? oldText = edit.TryGetProperty("oldText", out JsonElement o) ? o.GetString() : null;
                string? newText = edit.TryGetProperty("newText", out JsonElement n) ? n.GetString() : null;
                if (string.IsNullOrEmpty(oldText) || newText is null)
                {
                    throw new McpException($"Edit {i}: give oldText (text of the XAML now) and newText. Nothing was changed.");
                }

                int at = updated.IndexOf(oldText, StringComparison.Ordinal);
                if (at < 0 || updated.IndexOf(oldText, at + 1, StringComparison.Ordinal) >= 0)
                {
                    throw new McpException($"Edit {i}: oldText is {(at < 0 ? "not in" : "more than once in")} the XAML now; quote it exactly, with enough around it to be unique (wpf_get_source). Nothing was changed.");
                }

                updated = string.Concat(updated.AsSpan(0, at), newText, updated.AsSpan(at + oldText.Length));
            }

            baseHash = Hash(current);
        }
        else if (text is not null && edits is null or { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
        {
            if (!lastRead.TryGetValue(document, out baseHash))
            {
                throw new McpException("Read the XAML with wpf_get_source before replacing it: the designer rebases your text on any change the user made since. Nothing was changed.");
            }

            updated = text;
        }
        else
        {
            throw new McpException("Give either text (the whole XAML) or edits ([{\"oldText\": ..., \"newText\": ...}]).");
        }

        DocumentUpdateResult result = await c.RequestAsync(
            "document/update",
            new DocumentUpdateParams { DocumentId = document, Text = updated, BaseHash = baseHash },
            ProtocolJsonContext.Default.DocumentUpdateParams,
            ProtocolJsonContext.Default.DocumentUpdateResult,
            cancellationToken);
        if (result.Stale == true)
        {
            throw new McpException("The XAML changed since you read it and your text could not be rebased on it: read it again with wpf_get_source and redo the change. Nothing was changed.");
        }

        string written = (await c.RequestAsync("document/text", new DocumentTextParams { DocumentId = document }, ProtocolJsonContext.Default.DocumentTextParams, ProtocolJsonContext.Default.DocumentTextResult, cancellationToken)).Text;
        if (text is not null && written == updated)
        {
            // The agent knows this text: it wrote all of it.
            Read(document, written);
        }
        LogWrite(logger, "wpf_write_source", document);
        return At(new JsonObject
        {
            ["written"] = written == updated ? true : null,
            ["rebased"] = result.Rebased == true ? true : null,
            ["length"] = written.Length,
            ["problems"] = await ProblemsAsync(document, cancellationToken),
        }, document);
    }

    public async Task<string> CheckAsync(int document, CancellationToken cancellationToken)
    {
        await AttachAsync(document, cancellationToken);
        return At(new JsonObject { ["problems"] = await ProblemsAsync(document, cancellationToken) }, document);
    }

    // What check reports: the designer's diagnostics (load errors, unknown types and properties, failed bindings and
    // resources, designer failures) and a layout lint over the element tree.
    private async Task<JsonArray> ProblemsAsync(int document, CancellationToken cancellationToken)
    {
        SurfaceDocument d = Open(document);
        var problems = new JsonArray();
        Diagnostic[] diagnostics = d.LastDiagnostics is { } json ? JsonSerializer.Deserialize(json, ProtocolJsonContext.Default.DiagnosticArray) ?? [] : [];
        foreach (Diagnostic diagnostic in diagnostics)
        {
            problems.Add(new JsonObject
            {
                ["severity"] = diagnostic.Severity.ToString().ToLowerInvariant(),
                ["code"] = diagnostic.Code,
                ["message"] = diagnostic.Message,
                ["element"] = diagnostic.ComponentId,
                ["line"] = diagnostic.Line,
            });
        }

        if (d.LastStale)
        {
            problems.Add(new JsonObject { ["severity"] = "error", ["code"] = "not-loaded", ["message"] = "The designer shows the last XAML that loaded: the current text does not load (see the errors above)." });
        }

        // The outline of the last XAML that loaded (the text itself may not parse now).
        LoopbackClient c = await AttachAsync(document, cancellationToken);
        OutlineNode[] nodes = (await c.RequestAsync("document/outline", new DocumentOutlineParams { DocumentId = document }, ProtocolJsonContext.Default.DocumentOutlineParams, ProtocolJsonContext.Default.DocumentOutlineResult, cancellationToken)).Nodes;
        Dictionary<string, OutlineNode> byId = nodes.ToDictionary(n => n.ComponentId);
        string Label(OutlineNode n) => n.Name ?? $"{n.ComponentId} ({n.TypeName})";
        foreach (OutlineNode node in nodes.Where(n => n.ParentId is not null && n.Bounds is not null))
        {
            Rect b = node.Bounds!;
            if (b.Width <= 0 || b.Height <= 0)
            {
                problems.Add(Lint("warning", "zero-size", $"{Label(node)} is {b.Width} x {b.Height}: it cannot be seen.", node));
                continue;
            }

            if (byId.TryGetValue(node.ParentId!, out OutlineNode? parent) && parent.Bounds is { Width: > 0, Height: > 0 } pb)
            {
                bool inside = b.X >= pb.X - 0.5 && b.Y >= pb.Y - 0.5 && b.X + b.Width <= pb.X + pb.Width + 0.5 && b.Y + b.Height <= pb.Y + pb.Height + 0.5;
                bool touches = b.X < pb.X + pb.Width && b.X + b.Width > pb.X && b.Y < pb.Y + pb.Height && b.Y + b.Height > pb.Y;
                if (!touches)
                {
                    problems.Add(Lint("warning", "outside-parent", $"{Label(node)} lies outside its parent {Label(parent)}: it cannot be seen.", node));
                }
                else if (!inside)
                {
                    problems.Add(Lint("warning", "clipped-by-parent", $"{Label(node)} runs past its parent {Label(parent)} and may be cut off.", node));
                }
            }
        }

        // Siblings drawn over each other: a Canvas's or a Grid cell's children placed on top of one another.
        foreach (IGrouping<string?, OutlineNode> siblings in nodes.Where(n => n.ParentId is not null && n.Bounds is { Width: > 0, Height: > 0 }).GroupBy(n => n.ParentId))
        {
            if (byId.TryGetValue(siblings.Key!, out OutlineNode? parent) && parent.TypeName is "StackPanel" or "WrapPanel" or "DockPanel" or "VerticalStackLayout" or "HorizontalStackLayout" or "FlexLayout")
            {
                continue;
            }

            OutlineNode[] list = [.. siblings];
            for (int i = 0; i < list.Length; i++)
            {
                for (int j = i + 1; j < list.Length; j++)
                {
                    Rect a = list[i].Bounds!, b = list[j].Bounds!;
                    double w = Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X);
                    double h = Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y);
                    if (w > 1 && h > 1)
                    {
                        problems.Add(Lint("warning", "overlap", $"{Label(list[i])} and {Label(list[j])} overlap by {Math.Round(w)} x {Math.Round(h)}.", list[i]));
                    }
                }
            }
        }

        foreach (IGrouping<(string?, int?), OutlineNode> same in nodes.Where(n => n.IsTabStop && n.TabIndex is not null).GroupBy(n => (n.ParentId, n.TabIndex)).Where(g => g.Count() > 1))
        {
            problems.Add(Lint("info", "tab-index-duplicate", $"{string.Join(", ", same.Select(Label))} share TabIndex {same.Key.Item2}.", same.First()));
        }

        return problems;

        static JsonObject Lint(string severity, string code, string message, OutlineNode node) =>
            new() { ["severity"] = severity, ["code"] = code, ["message"] = message, ["element"] = node.Name ?? node.ComponentId };
    }
}
