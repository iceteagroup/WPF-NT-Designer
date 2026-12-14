// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using WpfNT.Designer.Protocol;
using WpfNT.Designer.Protocol.Messages;

namespace WpfNT.Designer.Server.Mcp;

/// <summary>
/// Bindings and resources (the plan's phase 4): what the designer alone knows — the design-time data context's type
/// and its members, the resources in scope — so the agent writes a binding whose path exists and uses a resource that is
/// there. The writes are apply operations (set_binding, set_data_context, create_resource, apply_resource); the reads
/// are tools (get_data_context, list_resources).
/// </summary>
internal sealed partial class DesignerBridge
{
    private static readonly string[] BindingModes = ["OneWay", "TwoWay", "OneTime", "OneWayToSource", "Default"];

    private static readonly string[] UpdateTriggers = ["PropertyChanged", "LostFocus", "Explicit", "Default"];

    /// <summary>The design-time data context an element sees and the members at a path of it.</summary>
    public async Task<string> GetDataContextAsync(int document, string? element, string? path, CancellationToken cancellationToken)
    {
        LoopbackClient c = await AttachAsync(document, cancellationToken);
        string? id = element is null ? null : await ResolveAsync(document, element, cancellationToken);
        BindingMembersResult result = await MembersAsync(c, document, id, path, null, cancellationToken);
        return At(new JsonObject
        {
            ["element"] = id ?? "e0",
            ["contextType"] = result.ContextTypeName,
            ["contextSource"] = result.ContextSource,
            ["declaredOn"] = result.DeclaredOnId,
            ["path"] = string.IsNullOrEmpty(path) ? null : path,
            ["pathType"] = result.PathTypeName,
            ["members"] = Members(result),
            ["hint"] = result.ContextTypeName is null ? "No design-time data context: set one with the apply operation set_data_context {element, type} (wpf_get_data_context with types=true lists the project's types), so binding paths can be checked." : null,
        }, document);
    }

    /// <summary>The project's types that can be a design-time data context.</summary>
    public async Task<string> ListDataTypesAsync(int document, string? filter, CancellationToken cancellationToken)
    {
        LoopbackClient c = await AttachAsync(document, cancellationToken);
        BindingTypesResult types = await c.RequestAsync("binding/types", new BindingTypesParams { DocumentId = document }, ProtocolJsonContext.Default.BindingTypesParams, ProtocolJsonContext.Default.BindingTypesResult, cancellationToken);
        var list = new JsonArray();
        foreach (DataTypeInfo t in types.Types.Where(t => string.IsNullOrWhiteSpace(filter) || t.FullName.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            list.Add(new JsonObject { ["type"] = t.FullName, ["assembly"] = t.AssemblyName, ["description"] = t.Description });
        }

        return At(new JsonObject { ["types"] = list }, document);
    }

    /// <summary>The keyed resources an element (the root when none) can use, nearest first; with a property, those that fit it.</summary>
    public async Task<string> ListResourcesAsync(int document, string? element, string? property, bool includeSystem, CancellationToken cancellationToken)
    {
        LoopbackClient c = await AttachAsync(document, cancellationToken);
        string? id = element is null ? null : await ResolveAsync(document, element, cancellationToken);
        BindingResourcesResult result = await c.RequestAsync(
            "binding/resources",
            new BindingResourcesParams { DocumentId = document, ComponentId = id, PropertyName = string.IsNullOrWhiteSpace(property) ? null : property, IncludeSystem = includeSystem ? true : null },
            ProtocolJsonContext.Default.BindingResourcesParams,
            ProtocolJsonContext.Default.BindingResourcesResult,
            cancellationToken);
        var list = new JsonArray();
        foreach (ResourceInfo r in result.Resources)
        {
            list.Add(new JsonObject
            {
                ["key"] = r.Key,
                ["type"] = r.TypeName,
                ["converter"] = r.IsConverter ? true : null,
                ["source"] = r.Source,
                ["system"] = r.IsSystem == true ? true : null,
            });
        }

        return At(new JsonObject { ["element"] = id ?? "e0", ["property"] = property, ["resources"] = list }, document);
    }

    // ------------------------------------------------------------ apply operations

    /// <summary>
    /// set_binding: a property bound with {Binding}, its path checked against the data context's type (or, with
    /// elementName, the named element's type) when the designer knows it. Returns the markup written and a warning when
    /// the path could not be checked.
    /// </summary>
    internal async Task<JsonNode> SetBindingAsync(int document, string element, JsonElement op, Func<string, string> resolve, CancellationToken cancellationToken)
    {
        string? Str(string name) => op.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        string property = Str("property") ?? throw new McpException("\"property\" is missing: the property to bind, for example Text.");
        string path = Str("path") ?? "";
        string? elementName = Str("elementName") is { } en ? resolve(en) : null;
        string? mode = Str("mode");
        string? trigger = Str("updateSourceTrigger");
        string? converter = Str("converter");
        string? format = Str("stringFormat");
        string? fallback = Str("fallbackValue");

        if (mode is not null && !BindingModes.Contains(mode, StringComparer.Ordinal))
        {
            throw new McpException($"'{mode}' is not a binding mode: {string.Join(", ", BindingModes)}.");
        }

        if (trigger is not null && !UpdateTriggers.Contains(trigger, StringComparer.Ordinal))
        {
            throw new McpException($"'{trigger}' is not an UpdateSourceTrigger: {string.Join(", ", UpdateTriggers)}.");
        }

        LoopbackClient c = await AttachAsync(document, cancellationToken);
        string id = await ResolveAsync(document, element, cancellationToken);
        string? warning = null;
        string? sourceId = elementName is null ? null : await ResolveAsync(document, elementName, cancellationToken);

        // The converter must be a resource the element can see.
        if (converter is not null)
        {
            BindingResourcesResult resources = await c.RequestAsync("binding/resources", new BindingResourcesParams { DocumentId = document, ComponentId = id }, ProtocolJsonContext.Default.BindingResourcesParams, ProtocolJsonContext.Default.BindingResourcesResult, cancellationToken);
            if (!resources.Resources.Any(r => r.Key == converter))
            {
                string[] converters = [.. resources.Resources.Where(r => r.IsConverter).Select(r => r.Key)];
                throw new McpException($"No resource '{converter}' is in scope of {element}." + (converters.Length > 0 ? $" Converters in scope: {string.Join(", ", converters)}." : " Add the converter to the resources first (write_source)."));
            }
        }

        // Each step of the path is a member of the type before it.
        if (path.Length > 0)
        {
            string[] steps = path.Split('.');
            string walked = "";
            foreach (string step in steps)
            {
                string name = step.Split('[')[0].Trim();
                BindingMembersResult at = await MembersAsync(c, document, id, walked, sourceId, cancellationToken);
                if (walked.Length == 0 && at.ContextTypeName is null && sourceId is null)
                {
                    warning = "The element has no design-time data context, so the path was not checked; set one with set_data_context.";
                    break;
                }

                if (at.Members.Length == 0 && at.PathTypeName is null)
                {
                    warning = $"The type at '{walked}' is not known, so the rest of the path was not checked.";
                    break;
                }

                if (name.Length > 0 && !at.Members.Any(m => m.Name == name))
                {
                    string type = walked.Length == 0 ? (at.ContextTypeName ?? at.PathTypeName ?? "the source") : at.PathTypeName ?? walked;
                    string[] near = [.. at.Members.Select(m => m.Name).OrderBy(m => Distance(m, name)).Take(8)];
                    throw new McpException($"'{name}' is not a member of {type}. Its members: {string.Join(", ", near)}{(at.Members.Length > near.Length ? ", ..." : "")}.");
                }

                walked = walked.Length == 0 ? step : walked + "." + step;
            }
        }

        var markup = new StringBuilder("{Binding");
        var parts = new List<string>();
        if (path.Length > 0)
        {
            parts.Add(path);
        }

        if (elementName is not null)
        {
            parts.Add($"ElementName={elementName}");
        }

        if (mode is not null)
        {
            parts.Add($"Mode={mode}");
        }

        if (trigger is not null)
        {
            parts.Add($"UpdateSourceTrigger={trigger}");
        }

        if (converter is not null)
        {
            parts.Add($"Converter={{StaticResource {converter}}}");
        }

        if (format is not null)
        {
            parts.Add($"StringFormat='{(format.StartsWith('{') ? "{}" : "")}{format.Replace("'", "\\'", StringComparison.Ordinal)}'");
        }

        if (fallback is not null)
        {
            parts.Add($"FallbackValue='{fallback.Replace("'", "\\'", StringComparison.Ordinal)}'");
        }

        if (parts.Count > 0)
        {
            markup.Append(' ').Append(string.Join(", ", parts));
        }

        markup.Append('}');
        await SetAsync(document, id, [new PropertyValue { Name = property, Text = markup.ToString() }], "wpf_apply", cancellationToken);
        return new JsonObject { ["op"] = "set_binding", ["element"] = id, ["property"] = property, ["binding"] = markup.ToString(), ["warning"] = warning };
    }

    /// <summary>set_data_context: the element's (the root's when none) design-time data context, a type of the project.</summary>
    internal async Task<JsonNode> SetDataContextAsync(int document, string? element, string type, CancellationToken cancellationToken)
    {
        LoopbackClient c = await AttachAsync(document, cancellationToken);
        string? id = element is null ? null : await ResolveAsync(document, element, cancellationToken);
        BindingTypesResult types = await c.RequestAsync("binding/types", new BindingTypesParams { DocumentId = document }, ProtocolJsonContext.Default.BindingTypesParams, ProtocolJsonContext.Default.BindingTypesResult, cancellationToken);
        DataTypeInfo[] matches = [.. types.Types.Where(t => t.FullName == type || t.Id == type)];
        if (matches.Length == 0)
        {
            matches = [.. types.Types.Where(t => t.Name == type)];
        }

        if (matches.Length != 1)
        {
            string[] near = [.. types.Types.Select(t => t.FullName).OrderBy(n => Distance(n.Split('.')[^1], type.Split('.')[^1])).Take(8)];
            throw new McpException(matches.Length > 1
                ? $"Several types are named {type}: {string.Join(", ", matches.Select(m => m.FullName))}; give the full name."
                : $"No type {type} in the project (it must be built). " + (near.Length > 0 ? $"Types: {string.Join(", ", near)}." : "The project has no types to choose from."));
        }

        await c.RequestAsync("binding/setContext", new BindingSetContextParams { DocumentId = document, ComponentId = id, TypeId = matches[0].Id }, ProtocolJsonContext.Default.BindingSetContextParams, cancellationToken);
        LogWrite(logger, "wpf_apply", document);
        return new JsonObject { ["op"] = "set_data_context", ["element"] = id ?? "e0", ["type"] = matches[0].FullName };
    }

    /// <summary>
    /// create_resource: a style or template for an element (a copy of its current one, or empty) or a property's value
    /// moved into a resource, defined in the document's root resources (or App.xaml / a dictionary) and used by the element.
    /// </summary>
    internal async Task<JsonNode> CreateResourceAsync(int document, string element, JsonElement op, CancellationToken cancellationToken)
    {
        string? Str(string name) => op.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        string kindText = Str("kind") ?? throw new McpException("\"kind\" is missing: styleCopy, styleEmpty, templateCopy, templateEmpty or convert.");
        ResourceCreateKind kind = kindText switch
        {
            "styleCopy" => ResourceCreateKind.StyleCopy,
            "styleEmpty" => ResourceCreateKind.StyleEmpty,
            "templateCopy" => ResourceCreateKind.TemplateCopy,
            "templateEmpty" => ResourceCreateKind.TemplateEmpty,
            "convert" => ResourceCreateKind.Convert,
            _ => throw new McpException($"'{kindText}' is not a kind: styleCopy, styleEmpty, templateCopy, templateEmpty or convert (a property's value into a resource)."),
        };
        bool all = op.TryGetProperty("applyToAll", out JsonElement a) && a.ValueKind == JsonValueKind.True;
        string? property = Str("property");
        if (kind == ResourceCreateKind.Convert && property is null)
        {
            throw new McpException("convert needs \"property\": the property whose value becomes the resource.");
        }

        LoopbackClient c = await AttachAsync(document, cancellationToken);
        string id = await ResolveAsync(document, element, cancellationToken);
        JsonElement result = await c.RequestAsync(
            "resource/create",
            new ResourceCreateParams { DocumentId = document, ComponentId = id, Kind = kind, Key = Str("key"), ApplyToAll = all ? true : null, PropertyName = property, TargetPath = Str("file"), TemplateProperty = Str("templateProperty") },
            ProtocolJsonContext.Default.ResourceCreateParams,
            cancellationToken);
        LogWrite(logger, "wpf_apply", document);
        string? key = result.ValueKind == JsonValueKind.Object ? result.Deserialize(ProtocolJsonContext.Default.ResourceCreateResult)?.Key : null;
        return new JsonObject { ["op"] = "create_resource", ["element"] = id, ["kind"] = kindText, ["key"] = key, ["implicit"] = key is null ? true : null };
    }

    /// <summary>apply_resource: a keyed resource in scope set on the element's property that fits its type.</summary>
    internal async Task<JsonNode> ApplyResourceAsync(int document, string element, string key, CancellationToken cancellationToken)
    {
        LoopbackClient c = await AttachAsync(document, cancellationToken);
        string id = await ResolveAsync(document, element, cancellationToken);
        JsonElement result = await c.RequestAsync("resource/apply", new ResourceApplyParams { DocumentId = document, ComponentId = id, Key = key }, ProtocolJsonContext.Default.ResourceApplyParams, cancellationToken);
        LogWrite(logger, "wpf_apply", document);
        return new JsonObject { ["op"] = "apply_resource", ["element"] = id, ["key"] = key, ["property"] = result.Deserialize(ProtocolJsonContext.Default.ResourceApplyResult)?.PropertyName };
    }

    private static async Task<BindingMembersResult> MembersAsync(LoopbackClient c, int document, string? id, string? path, string? sourceId, CancellationToken cancellationToken) =>
        await c.RequestAsync(
            "binding/members",
            new BindingMembersParams { DocumentId = document, ComponentId = id, Path = string.IsNullOrEmpty(path) ? null : path, SourceComponentId = sourceId },
            ProtocolJsonContext.Default.BindingMembersParams,
            ProtocolJsonContext.Default.BindingMembersResult,
            cancellationToken);

    private static JsonArray Members(BindingMembersResult result)
    {
        var list = new JsonArray();
        foreach (BindingMember m in result.Members)
        {
            list.Add(new JsonObject
            {
                ["name"] = m.Name,
                ["type"] = m.TypeName,
                ["kind"] = JsonSerializer.SerializeToNode(m.Kind, ProtocolJsonContext.Default.BindingMemberKind),
                ["itemType"] = m.ItemTypeName,
                ["readOnly"] = m.IsReadOnly ? true : null,
            });
        }

        return list;
    }

    // Edit distance, to suggest the members nearest a misspelt one first.
    private static int Distance(string a, string b)
    {
        a = a.ToLowerInvariant();
        b = b.ToLowerInvariant();
        int[] row = [.. Enumerable.Range(0, b.Length + 1)];
        for (int i = 1; i <= a.Length; i++)
        {
            int previous = row[0];
            row[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int current = row[j];
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), previous + (a[i - 1] == b[j - 1] ? 0 : 1));
                previous = current;
            }
        }

        return row[b.Length];
    }
}
