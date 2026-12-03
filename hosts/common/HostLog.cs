// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System;

namespace WpfNT.Designer.Hosts;

/// <summary>
/// The server's log in an IDE's output window (Phase 16r): a host's own connection sends <c>log/subscribe</c> and writes
/// each <c>log/entry</c> as one line. Entries carry names, paths, positions and codes, never file contents.
/// </summary>
public static class HostLog
{
    /// <summary>The <c>log/subscribe</c> notification's method.</summary>
    public const string SubscribeMethod = "log/subscribe";

    /// <summary>The <c>log/entry</c> notification's method.</summary>
    public const string EntryMethod = "log/entry";

    /// <summary>The line an entry is written as: <c>[warning] Category: message</c>.</summary>
    /// <param name="level">The entry's level.</param>
    /// <param name="category">The entry's category.</param>
    /// <param name="message">The entry's message.</param>
    /// <returns>The line.</returns>
    public static string Line(string? level, string? category, string? message) =>
        $"[{(string.IsNullOrEmpty(level) ? "information" : level)}] {category}: {(message ?? string.Empty).Replace("\r", " ").Replace("\n", " ")}";

    /// <summary>The level to subscribe at for a log level setting (Information, Warning, ...); warning when unknown.</summary>
    /// <param name="setting">The setting, or null.</param>
    /// <returns>trace, debug, information, warning, error or critical.</returns>
    public static string SubscribeLevel(string? setting)
    {
        string level = (setting ?? string.Empty).Trim().ToLowerInvariant();
        return level is "trace" or "debug" or "information" or "warning" or "error" or "critical" ? level : level == "info" ? "information" : "warning";
    }

    /// <summary>Whether an entry is an error (shown as one by hosts that have levels, such as Rider's log).</summary>
    /// <param name="level">The entry's level.</param>
    /// <returns>True for error and critical.</returns>
    public static bool IsError(string? level) => string.Equals(level, "error", StringComparison.Ordinal) || string.Equals(level, "critical", StringComparison.Ordinal);
}
