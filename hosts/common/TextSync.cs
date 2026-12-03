// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System;
using System.Collections.Generic;

namespace WpfNT.Designer.Hosts;

/// <summary>One offset edit of <c>document/sourceChanged</c>.</summary>
public readonly record struct TextChange(int Start, int Length, string NewText);

/// <summary>What a host does with a rebased <c>document/update</c> answer (Phase 16h).</summary>
public enum RebasedAction
{
    /// <summary>The buffer already is the rebased text: agree on it.</summary>
    Agree,

    /// <summary>The buffer still is the text sent: apply the difference to the rebased text as a designer edit.</summary>
    Apply,

    /// <summary>The buffer moved on again: send it against the text sent (never against the rebased text it lacks).</summary>
    Send,
}

/// <summary>
/// The text operations of the IDE buffer sync, shared by the .NET hosts (Visual Studio; Rider's frontend has the
/// same in Kotlin). No IDE types, so they are tested alone.
/// </summary>
public static class TextSync
{
    /// <summary>
    /// Whether a <c>document/sourceChanged</c> path names the buffer's file (no path: the document's own). Edits of
    /// another file (the code-behind of a new event handler, App.xaml of a new resource) are on disk already and never
    /// belong in this buffer.
    /// </summary>
    public static bool IsSameFile(string? path, string file) =>
        string.IsNullOrEmpty(path) || string.Equals(Normalize(path!), Normalize(file), StringComparison.OrdinalIgnoreCase);

    /// <summary>The SHA-256 of a text's UTF-8 bytes, lower-case hex: <c>host/editFile</c>'s base hash (Phase 16g).</summary>
    public static string Hash(string text)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        byte[] hash = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(text));
        var hex = new System.Text.StringBuilder(hash.Length * 2);
        foreach (byte b in hash)
        {
            hex.Append(b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
        }

        return hex.ToString();
    }

    /// <summary>
    /// What to do with a rebased <c>document/update</c> answer (Phase 16h): the server re-applied designer edits
    /// the buffer lacked on the text sent (<paramref name="sent"/>) and now has <paramref name="rebased"/>.
    /// </summary>
    public static RebasedAction RebasedActionFor(string buffer, string sent, string rebased) =>
        buffer == rebased ? RebasedAction.Agree : buffer == sent ? RebasedAction.Apply : RebasedAction.Send;

    private static string Normalize(string path) => path.Replace('\\', '/').TrimEnd('/');

    /// <summary>Applies offset edits in order, each on the result of the previous one.</summary>
    public static string Apply(string text, IEnumerable<TextChange> edits)
    {
        foreach (TextChange e in edits)
        {
            text = text.Substring(0, e.Start) + e.NewText + text.Substring(e.Start + e.Length);
        }

        return text;
    }

    /// <summary>The smallest single replacement that turns <paramref name="before"/> into <paramref name="after"/>.</summary>
    public static TextChange Diff(string before, string after)
    {
        int max = before.Length < after.Length ? before.Length : after.Length;
        int start = 0;
        while (start < max && before[start] == after[start])
        {
            start++;
        }

        int end = 0;
        while (end < max - start && before[before.Length - 1 - end] == after[after.Length - 1 - end])
        {
            end++;
        }

        return new TextChange(start, before.Length - start - end, after.Substring(start, after.Length - end - start));
    }
}
