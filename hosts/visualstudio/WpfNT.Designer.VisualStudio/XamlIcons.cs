// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System;
using System.Collections.Concurrent;
using System.ComponentModel.Composition;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.ProjectSystem;

namespace WpfNT.Designer.VisualStudio;

/// <summary>
/// The images of WPF NT views in Solution Explorer: a project-tree properties provider of the project system (a MEF
/// part) gives a view's .xaml (a Window, Page or UserControl root) Visual Studio's own image of its kind with the WPF NT
/// diamond, and its .xaml.cs the C# file image with the diamond (a .xaml.vb the VB file image). It applies to C#
/// and Visual Basic projects that are not stock WPF
/// projects (no WPF capability, which UseWPF adds) and use WPF NT (<see cref="XamlFiles.IsWpfNTProject"/>), so a
/// stock WPF project keeps Visual Studio's images.
/// </summary>
[Export(typeof(IProjectTreePropertiesProvider))]
[AppliesTo("(CSharp | VB) & !WPF")]
[Order(10000)]
internal sealed class XamlIcons : IProjectTreePropertiesProvider
{
    private readonly UnconfiguredProject project;

    [ImportingConstructor]
    public XamlIcons(UnconfiguredProject project) => this.project = project;

    public void CalculatePropertyValues(IProjectTreeCustomizablePropertyContext propertyContext, IProjectTreeCustomizablePropertyValues propertyValues)
    {
        try
        {
            string? name = propertyContext.ItemName;
            if (propertyContext.IsFolder || name == null || Path.GetDirectoryName(project.FullPath) is not string folder || !XamlFiles.IsWpfNTProject(project.FullPath))
            {
                return;
            }

            string path = propertyContext.Metadata != null && propertyContext.Metadata.TryGetValue("FullPath", out string? full) && !string.IsNullOrEmpty(full)
                ? full
                : Path.GetFullPath(Path.Combine(folder, name));
            if (XamlFiles.Kind(path) is XamlKind kind)
            {
                var image = WpfNTImages.File(kind).ToProjectSystemType();
                propertyValues.Icon = image;
                propertyValues.ExpandedIcon = image;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // An item whose path cannot be read keeps its image.
        }
    }
}

/// <summary>Which XAML files are WPF NT views, read from the files (testable without Visual Studio).</summary>
internal static class XamlFiles
{
    private static readonly ConcurrentDictionary<string, (DateTime Stamp, bool Result)> Projects = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Regex Root = new(@"<(?![?!])([\w.:-]+)", RegexOptions.CultureInvariant);

    private static readonly Regex Comments = new("<!--.*?-->", RegexOptions.Singleline | RegexOptions.CultureInvariant);
    private static readonly Regex RootTag = new(@"<(?![?!])([\w.:-]+)((?:[^>""']|""[^""]*""|'[^']*')*)>?", RegexOptions.CultureInvariant);
    private static readonly Regex Xmlns = new(@"xmlns(?::([\w.-]+))?\s*=\s*(?:""([^""]*)""|'([^']*)')", RegexOptions.CultureInvariant);

    /// <summary>
    /// Whether "Open in WPF NT Designer" is offered for a selection: with no hierarchy selection (the Command
    /// Window) always; in Solution Explorer only when exactly one item is selected and it is a .xaml file that is not
    /// MAUI XAML (<see cref="IsDesignable"/>), the selection the command opens.
    /// </summary>
    public static bool OffersOpenIn(System.Collections.Generic.IEnumerable<string>? selected) => OffersOpenIn(selected, IsDesignable);

    /// <summary><see cref="OffersOpenIn(System.Collections.Generic.IEnumerable{string}?)"/> with the test of a .xaml file.</summary>
    public static bool OffersOpenIn(System.Collections.Generic.IEnumerable<string>? selected, Func<string, bool> designable)
    {
        if (selected is null)
        {
            return true;
        }

        string? only = null;
        foreach (string path in selected)
        {
            if (only is not null)
            {
                return false;
            }

            only = path;
        }

        return only is not null && only.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) && designable(only);
    }

    /// <summary>
    /// Whether the designer is offered on a .xaml file: any but MAUI XAML (<see cref="IsMauiXaml"/>), which is the MAUI NT
    /// Designer's, so the two designers never both offer themselves on one file. A file that cannot be read keeps it.
    /// </summary>
    public static bool IsDesignable(string path)
    {
        try
        {
            char[] buffer = new char[8192];
            int read;
            using (var reader = new StreamReader(path))
            {
                read = reader.ReadBlock(buffer, 0, buffer.Length);
            }

            return !IsMauiXaml(new string(buffer, 0, read));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return true;
        }
    }

    /// <summary>
    /// Whether a XAML text is MAUI XAML: its root element is in MAUI's namespace or MAUI's global one (the default
    /// namespace, or the prefix the root element uses), or it has no prefix and no default namespace (MAUI's implicit
    /// xmlns). The MAUI NT Designer's own rule (its hosts/common/MauiNtProjects.IsMauiXaml); WPF XAML is not.
    /// </summary>
    public static bool IsMauiXaml(string text)
    {
        Match root = RootTag.Match(Comments.Replace(text, string.Empty));
        if (!root.Success)
        {
            return false;
        }

        string name = root.Groups[1].Value;
        int colon = name.IndexOf(':');
        string prefix = colon < 0 ? string.Empty : name.Substring(0, colon);
        foreach (Match xmlns in Xmlns.Matches(root.Groups[2].Value))
        {
            string declared = xmlns.Groups[1].Success ? xmlns.Groups[1].Value : string.Empty;
            string uri = xmlns.Groups[2].Success ? xmlns.Groups[2].Value : xmlns.Groups[3].Value;
            if (declared == prefix)
            {
                return uri is "http://schemas.microsoft.com/dotnet/2021/maui" or "http://schemas.microsoft.com/dotnet/maui/global";
            }
        }

        // No declaration of the root's namespace: MAUI's implicit xmlns (the global namespace) for an unprefixed root.
        return prefix.Length == 0;
    }

    /// <summary>A view's .xaml (by its root element) or its .xaml.cs or .xaml.vb (beside a view); null for any other file.</summary>
    public static XamlKind? Kind(string path)
    {
        bool visualBasic = path.EndsWith(".xaml.vb", StringComparison.OrdinalIgnoreCase);
        if (visualBasic || path.EndsWith(".xaml.cs", StringComparison.OrdinalIgnoreCase))
        {
            string xaml = path.Substring(0, path.Length - 3);
            return File.Exists(xaml) && ViewKind(xaml) != null ? visualBasic ? XamlKind.VisualBasicCodeBehind : XamlKind.CodeBehind : null;
        }

        return path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) && File.Exists(path) ? ViewKind(path) : null;
    }

    /// <summary>The kind of a view's root element (Window, Page, UserControl); null for an Application, a ResourceDictionary, ...</summary>
    public static XamlKind? RootKind(string text)
    {
        Match match = Root.Match(Regex.Replace(text, "<!--.*?-->", string.Empty, RegexOptions.Singleline));
        if (!match.Success)
        {
            return null;
        }

        string root = match.Groups[1].Value;
        return root.Substring(root.LastIndexOf(':') + 1) switch
        {
            "Window" => XamlKind.Window,
            "Page" => XamlKind.Page,
            "UserControl" => XamlKind.UserControl,
            _ => null,
        };
    }

    private static XamlKind? ViewKind(string path)
    {
        // The root element is in the first lines; a large file is not read whole.
        char[] buffer = new char[4096];
        using var reader = new StreamReader(path);
        int read = reader.ReadBlock(buffer, 0, buffer.Length);
        return RootKind(new string(buffer, 0, read));
    }

    /// <summary>
    /// Whether a project uses WPF NT: it does not set UseWPF, and its project file or its restore names WPF NT (the
    /// WpfNt packages, or WPF NT assemblies by path), or it is built on, or restores, the WPF-NT package: its id is
    /// IceTeaGroup.WPF-NT, and WPF-NT, the id before it, is still accepted for projects made with it. The answer is kept
    /// until the project or its restore changes.
    /// </summary>
    public static bool IsWpfNTProject(string project)
    {
        string assets = Path.Combine(Path.GetDirectoryName(project)!, "obj", "project.assets.json");
        DateTime stamp = File.Exists(project) ? File.GetLastWriteTimeUtc(project) : DateTime.MinValue;
        if (File.Exists(assets) && File.GetLastWriteTimeUtc(assets) > stamp)
        {
            stamp = File.GetLastWriteTimeUtc(assets);
        }

        if (Projects.TryGetValue(project, out var cached) && cached.Stamp == stamp)
        {
            return cached.Result;
        }

        bool result = IsWpfNTProjectText(File.ReadAllText(project), File.Exists(assets) ? File.ReadAllText(assets) : null);
        Projects[project] = (stamp, result);
        return result;
    }

    public static bool IsWpfNTProjectText(string project, string? assets) =>
        !Regex.IsMatch(project, @"<UseWPF>\s*true\s*</UseWPF>", RegexOptions.IgnoreCase)
        && (Regex.IsMatch(project, @"WpfNt|Sdk=""(IceTeaGroup\.)?WPF-NT[/""]", RegexOptions.IgnoreCase)
            || (assets != null && Regex.IsMatch(assets, @"""(WpfNt|(IceTeaGroup\.)?WPF-NT/)", RegexOptions.IgnoreCase)));
}
