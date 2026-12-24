// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Windows;
using WpfNT.Designer.Core.Hosting;
using WpfNT.Designer.Serialization.Xaml;

namespace WpfNT.Designer.Server.SurfaceHost;

/// <summary>
/// Editing a document whose root inherits elements from the XAML of its base class (visual inheritance). The host works on
/// the document extended with an element for each inherited one that it does not mention
/// (<see cref="InheritedElements.Extend"/>); the text it returns has only those that an edit changed.
/// </summary>
internal sealed partial class HostDesign
{
    private Dictionary<object, int>? liveIndexes;

    /// <summary>The inherited elements for the server, or null for none.</summary>
    public static HostInheritedElement[]? ToHost(IReadOnlyList<InheritedElement>? inherited) => inherited is not { Count: > 0 } ? null :
        [.. inherited.Select(e => new HostInheritedElement(e.Name, e.TypeName, e.NamespaceUri, e.IsReadOnly, e.DeclaringClass, e.Declaration))];

    /// <summary>The text to save after an edit, or null when nothing changed, and the selection in it.</summary>
    /// <param name="edited">The text of the model after the edit, or null when the edit changed nothing.</param>
    /// <param name="selection">The elements selected, by their index in the edited text.</param>
    public (string? Text, int[] Selection) Saved(string? edited, int[] selection)
    {
        if (edited is null || saved.Inherited.Count == 0)
        {
            return (edited, selection);
        }

        (XamlDocument result, int[] indexes) = InheritedElements.Reduce(saved, edited);
        return (result.Text == saved.Text ? null : result.Text, [.. selection.Select(i => i >= 0 && i < indexes.Length ? indexes[i] : i)]);
    }

    private int InheritedParent(int index)
    {
        if (liveIndexes is null)
        {
            liveIndexes = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
            foreach ((object instance, XamlElement element) in load.Nodes)
            {
                liveIndexes[instance] = element.Index;
            }
        }

        return live.TryGetValue(index, out FrameworkElement? fe) ? LayoutCapture.LiveParent(fe, liveIndexes) ?? 0 : -1;
    }

    // Why an edit cannot be made because of an inherited element, or null.
    private string? InheritedRefusal(HostEdit edit)
    {
        if (document.Inherited.Count == 0)
        {
            return null;
        }

        bool changesTarget = edit.Kind is HostEditKind.Invoke or HostEditKind.SetEvent or HostEditKind.Pin or HostEditKind.GridTrack or HostEditKind.SetDataContext
            or HostEditKind.Resource or HostEditKind.ApplyResource or HostEditKind.Add or HostEditKind.AddBound or HostEditKind.Paste or HostEditKind.CopyTo
            or HostEditKind.Move or HostEditKind.Reparent;
        IEnumerable<int> changed = edit.Kind is HostEditKind.Add or HostEditKind.AddBound ? [] : edit.Indexes.Concat(edit.Items.Select(i => i.Index));
        foreach (int index in changesTarget && edit.Target is int target ? changed.Append(target) : changed)
        {
            if (index < 0 || index >= Model.Document.Elements.Count || Model.Document.InheritedBy(Model.Document.Elements[index]) is not { } element)
            {
                continue;
            }

            if (element.IsReadOnly)
            {
                return $"'{element.Name}' is private in {element.DeclaringClass} and cannot be changed here.";
            }

            if (index != edit.Target && edit.Kind == HostEditKind.CopyTo)
            {
                return $"The inherited element '{element.Name}' cannot be copied.";
            }

            if (edit.Kind == HostEditKind.Pin
                || (edit.Kind == HostEditKind.Arrange && (edit.Name is { } command && (command.StartsWith("order", StringComparison.Ordinal) || command is "group" or "ungroup"))))
            {
                return $"This command cannot be used on the inherited element '{element.Name}'.";
            }

            if (edit.Kind == HostEditKind.GridTrack)
            {
                return $"The rows and columns of the inherited Grid '{element.Name}' can only be changed in {element.DeclaringClass}.";
            }
        }

        return null;
    }
}
