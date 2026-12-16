// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace WpfNT.Designer.Server.Editing;

/// <summary>
/// What Choose Items changed in the toolbox (Phase 16o), per project: the items added (controls of WPF NT that the
/// toolbox does not list by itself) and the items it lists by itself (WPF NT's and the references') removed. Kept
/// in the designer's settings folder (<c>--settings-dir</c>; by default the user's local application data), in
/// <c>toolbox.json</c>, so the choice survives a restart of the server and is shared by every IDE on the machine.
/// </summary>
internal sealed class ToolboxSettings(string directory, ILogger? logger = null)
{
    /// <summary>The key of documents opened without a project.</summary>
    public const string NoProject = "";

    // How long a change waits for another writer (another server on the same folder) before it gives up.
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(10);

    private readonly Lock gate = new();
    private readonly ILogger log = logger ?? NullLogger.Instance;

    /// <summary>Gets the settings folder.</summary>
    public string Directory { get; } = directory;

    private string FilePath => Path.Combine(Directory, "toolbox.json");

    private string LockPath => Path.Combine(Directory, "toolbox.lock");

    /// <summary>
    /// The default settings folder: <c>WpfNT.Designer</c> in the user's local application data. It is always an
    /// absolute path (see <see cref="DefaultDirectory(string?, string?, string?, string)"/>).
    /// </summary>
    public static string DefaultDirectory() => DefaultDirectory(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        Environment.GetEnvironmentVariable("XDG_DATA_HOME"),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify),
        Path.GetTempPath());

    /// <summary>
    /// The default settings folder from the local application data, else <c>$XDG_DATA_HOME</c>, else
    /// <c>~/.local/share</c>, else the temporary folder: the first of them that is an absolute path. A relative
    /// folder would depend on the server's working directory.
    /// </summary>
    public static string DefaultDirectory(string? localApplicationData, string? xdgDataHome, string? home, string temp)
    {
        string? root = new[] { localApplicationData, xdgDataHome, string.IsNullOrEmpty(home) ? null : Path.Combine(home, ".local", "share") }
            .FirstOrDefault(d => !string.IsNullOrEmpty(d) && Path.IsPathFullyQualified(d));
        return Path.Combine(root ?? Path.GetFullPath(temp), "WpfNT.Designer");
    }

    /// <summary>
    /// The choice of a project (its full path, or <see cref="NoProject"/>). A file that cannot be read (damaged,
    /// locked, not allowed) gives no choice, so the toolbox still lists its built-in items.
    /// </summary>
    // Not behind the lock: the file is only ever replaced whole (a move), so a read sees the old file or the new one,
    // and the toolbox never waits for a writer.
    public ToolboxSelection For(string project)
    {
        ToolboxFile file;
        try
        {
            file = ReadWithRetry();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.LogWarning("The toolbox settings in {Directory} could not be read ({Error}); the toolbox shows no Choose Items changes.", Directory, e.GetType().Name);
            file = new ToolboxFile();
        }

        return file.Projects.GetValueOrDefault(Key(project)) ?? new ToolboxSelection();
    }

    /// <summary>
    /// Adds and removes items of a project's toolbox and saves the result. Writers on the same folder (other
    /// servers) take turns through a lock file, so concurrent changes are all kept. Throws
    /// <see cref="ToolboxSettingsException"/> when the settings cannot be read or written; the file is then unchanged.
    /// </summary>
    public ToolboxSelection Change(string project, IEnumerable<string> add, IEnumerable<string> remove, Func<string, bool> isBuiltIn)
    {
        lock (gate)
        {
            try
            {
                System.IO.Directory.CreateDirectory(Directory);
                using FileStream held = AcquireLock();

                // A file that cannot be read is not overwritten: that would lose the other projects' choices.
                ToolboxFile file = ReadWithRetry();
                ToolboxSelection changed = Apply(file.Projects.GetValueOrDefault(Key(project)) ?? new ToolboxSelection(), add, remove, isBuiltIn);
                if (changed.Added.Length == 0 && changed.Removed.Length == 0)
                {
                    file.Projects.Remove(Key(project));
                }
                else
                {
                    file.Projects[Key(project)] = changed;
                }

                Write(file);
                return changed;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log.LogWarning("The toolbox settings in {Directory} could not be saved ({Error}).", Directory, e.GetType().Name);
                throw new ToolboxSettingsException($"The toolbox settings in '{Directory}' could not be saved ({e.GetType().Name}). The toolbox is unchanged.", e);
            }
        }
    }

    private static ToolboxSelection Apply(ToolboxSelection current, IEnumerable<string> add, IEnumerable<string> remove, Func<string, bool> isBuiltIn)
    {
        var added = new List<string>(current.Added);
        var removed = new List<string>(current.Removed);
        foreach (string id in add)
        {
            removed.Remove(id);
            if (!isBuiltIn(id) && !added.Contains(id))
            {
                added.Add(id);
            }
        }

        foreach (string id in remove)
        {
            added.Remove(id);
            if (isBuiltIn(id) && !removed.Contains(id))
            {
                removed.Add(id);
            }
        }

        return new ToolboxSelection { Added = [.. added], Removed = [.. removed] };
    }

    // Project paths compare as the file system does (case-insensitively on Windows).
    private static string Key(string project) =>
        project.Length == 0 ? NoProject : WpfNT.Designer.Serialization.Xaml.PathRules.Key(project);

    // The lock file, opened without sharing: another server (or another instance on the same folder) waits for it.
    private FileStream AcquireLock()
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (waited.Elapsed < LockTimeout)
            {
                Thread.Sleep(Random.Shared.Next(5, 25));
            }
            catch (UnauthorizedAccessException) when (waited.Elapsed < LockTimeout && OperatingSystem.IsWindows())
            {
                Thread.Sleep(Random.Shared.Next(5, 25)); // a lock file being deleted or replaced
            }
        }
    }

    // A file being replaced can be briefly unreadable on Windows; a damaged file starts over (the next change rewrites it).
    private ToolboxFile ReadWithRetry()
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return File.Exists(FilePath)
                    ? JsonSerializer.Deserialize(File.ReadAllText(FilePath), ToolboxSettingsJson.Default.ToolboxFile) ?? new ToolboxFile()
                    : new ToolboxFile();
            }
            catch (JsonException)
            {
                log.LogWarning("The toolbox settings in {Directory} are damaged; they start over.", Directory);
                return new ToolboxFile();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 3)
            {
                Thread.Sleep(20);
            }
        }
    }

    // Written to a temporary file of its own first (never shared with another writer), then moved over the file, so a
    // crash never leaves half a file and a reader sees the old file or the new one.
    private void Write(ToolboxFile file)
    {
        string temporary = Path.Combine(Directory, $"toolbox.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(file, ToolboxSettingsJson.Default.ToolboxFile));
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    File.Move(temporary, FilePath, overwrite: true);
                    return;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 5)
                {
                    Thread.Sleep(20); // a reader holding the file open (Windows)
                }
            }
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}

/// <summary>The toolbox settings could not be read or saved (the folder or file is not usable).</summary>
internal sealed class ToolboxSettingsException(string message, Exception inner) : Exception(message, inner);

/// <summary>A project's changes to the toolbox.</summary>
internal sealed record ToolboxSelection
{
    /// <summary>Gets the ids of the items added.</summary>
    public string[] Added { get; init; } = [];

    /// <summary>Gets the ids of the built-in items removed.</summary>
    public string[] Removed { get; init; } = [];
}

/// <summary>The settings file: the choices by project.</summary>
internal sealed record ToolboxFile
{
    /// <summary>Gets the choices by project key.</summary>
    public Dictionary<string, ToolboxSelection> Projects { get; init; } = [];
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ToolboxFile))]
internal sealed partial class ToolboxSettingsJson : JsonSerializerContext;
