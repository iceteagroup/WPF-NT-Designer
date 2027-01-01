// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Globalization;

namespace WpfNT.Designer.Serialization.Xaml;

/// <summary>
/// The snap lines the user places from the rulers: <c>d:SnapLines="V120;H48"</c> on the root (V: a vertical line, H: a
/// horizontal one; design units). Only the designer reads the attribute; the <c>d</c> prefix is ignorable, so the
/// built application does not see it.
/// </summary>
public static class DocumentSnapLines
{
    /// <summary>The attribute's local name.</summary>
    public const string AttributeName = "SnapLines";

    /// <summary>Reads the lines; parts that are not lines are skipped.</summary>
    /// <param name="document">The document source.</param>
    /// <returns>The lines, vertical first, each orientation by position, without duplicates.</returns>
    public static IReadOnlyList<(bool Vertical, double Position)> Get(XamlDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var lines = new List<(bool, double)>();
        foreach (string part in (XamlLoader.DesignFlagAttribute(document.Root, AttributeName)?.Value ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part[0] is 'V' or 'H' && double.TryParse(part.AsSpan(1), NumberStyles.Float, CultureInfo.InvariantCulture, out double position) && double.IsFinite(position))
            {
                lines.Add((part[0] == 'V', position));
            }
        }

        return Ordered(lines);
    }

    /// <summary>The attribute's text for lines, or null for none.</summary>
    /// <param name="lines">The lines; positions are rounded to whole units.</param>
    /// <returns>The text.</returns>
    public static string? Format(IEnumerable<(bool Vertical, double Position)> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);

        // + 0d: -0 is written 0
        string text = string.Join(';', Ordered(lines.Select(l => (l.Vertical, Math.Round(l.Position) + 0d)))
            .Select(l => (l.Vertical ? "V" : "H") + l.Position.ToString("0", CultureInfo.InvariantCulture)));
        return text.Length == 0 ? null : text;
    }

    private static IReadOnlyList<(bool Vertical, double Position)> Ordered(IEnumerable<(bool Vertical, double Position)> lines) =>
        [.. lines.Distinct().OrderByDescending(l => l.Vertical).ThenBy(l => l.Position)];
}
