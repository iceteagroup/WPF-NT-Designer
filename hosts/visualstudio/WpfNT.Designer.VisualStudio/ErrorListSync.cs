// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.Shell;
using Newtonsoft.Json.Linq;

namespace WpfNT.Designer.VisualStudio;

/// <summary>
/// The designer's problems in Visual Studio's Error List: a document's <c>diagnostics/update</c> replaces
/// its entries (XAML that does not parse, elements that cannot be shown, a project that does not load, failing
/// extension code); closing the designer removes them. Double-clicking an entry opens the file at its line, as the
/// page's problems strip does.
/// </summary>
internal sealed class ErrorListSync : IDisposable
{
    private readonly ErrorListProvider provider;
    private readonly Dictionary<string, List<ErrorTask>> entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Action<string, int?, int?> navigate;

    public ErrorListSync(IServiceProvider services, Action<string, int?, int?> navigate)
    {
        provider = new ErrorListProvider(services)
        {
            ProviderName = "WPF NT Designer",
            ProviderGuid = new Guid("7C7E2B5A-6F2C-4F7B-9E51-2D7C8A3E4B11"),
        };
        this.navigate = navigate;
    }

    /// <summary>Replaces the entries of one designer document with its current diagnostics.</summary>
    /// <param name="document">The designer's file (entries without a path of their own point there).</param>
    /// <param name="diagnostics">The <c>diagnostics</c> array of <c>diagnostics/update</c>.</param>
    public void Update(string document, JArray? diagnostics)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        provider.SuspendRefresh();
        try
        {
            Remove(document);
            var added = new List<ErrorTask>();
            foreach (JObject d in diagnostics?.OfType<JObject>() ?? [])
            {
                string? severity = d["severity"]?.Value<string>();
                if (severity is not ("error" or "warning" or "info"))
                {
                    continue;
                }

                string file = d["path"]?.Value<string>() is { Length: > 0 } p ? p : document;
                int? line = DesignerPane.Positive(d["line"]);
                int? column = DesignerPane.Positive(d["column"]);
                var task = new ErrorTask
                {
                    Text = d["message"]?.Value<string>() ?? string.Empty,
                    Document = file,
                    Line = (line ?? 1) - 1,
                    Column = (column ?? 1) - 1,
                    ErrorCategory = severity switch { "error" => TaskErrorCategory.Error, "warning" => TaskErrorCategory.Warning, _ => TaskErrorCategory.Message },
                    Category = TaskCategory.BuildCompile,
                    HelpKeyword = d["code"]?.Value<string>() ?? string.Empty,
                };
                task.Navigate += (_, _) => navigate(file, line, column);
                provider.Tasks.Add(task);
                added.Add(task);
            }

            if (added.Count > 0)
            {
                entries[document] = added;
            }
        }
        finally
        {
            provider.ResumeRefresh();
        }
    }

    /// <summary>Removes a document's entries (its designer closed).</summary>
    /// <param name="document">The designer's file.</param>
    public void Remove(string document)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!entries.TryGetValue(document, out List<ErrorTask>? stale))
        {
            return;
        }

        entries.Remove(document);
        foreach (ErrorTask t in stale)
        {
            provider.Tasks.Remove(t);
        }
    }

    public void Dispose() => provider.Dispose();
}
