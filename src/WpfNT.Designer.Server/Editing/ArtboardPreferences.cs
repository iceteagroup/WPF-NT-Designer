// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace WpfNT.Designer.Server.Editing;

/// <summary>
/// The artboard menu's preferences (Phase 16p), in the designer's settings folder (<c>--settings-dir</c>, the
/// folder of <see cref="ToolboxSettings"/>), in <c>designer.json</c>: the artboard background and effects rendering,
/// kept per user (every project and IDE on the machine), and "Disable project code", kept per project.
/// <list type="bullet">
/// <item>A file that cannot be read gives the defaults for reading, and is never overwritten: a change then fails.</item>
/// <item>Writers (other servers on the same folder) take turns through a lock file, so concurrent changes are all kept.</item>
/// <item>The file is replaced whole (a move from a temporary file of the writer's own), so a reader sees the old file or the new one.</item>
/// </list>
/// </summary>
internal sealed class ArtboardPreferences(string directory, ILogger? logger = null)
{
    /// <summary>The theme's plain artboard background (the default).</summary>
    public const string Plain = "plain";

    /// <summary>The checkerboard artboard background, which shows transparency.</summary>
    public const string Checkerboard = "checkerboard";

    // How long a change waits for another writer before it gives up.
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(10);

    private readonly Lock gate = new();
    private readonly ILogger log = logger ?? NullLogger.Instance;

    /// <summary>Raised after this server changed the preferences.</summary>
    public event Action? Changed;

    /// <summary>Gets the settings folder.</summary>
    public string Directory { get; } = directory;

    private string FilePath => Path.Combine(Directory, "designer.json");

    private string LockPath => Path.Combine(Directory, "designer.lock");

    /// <summary>Gets the artboard background: <see cref="Plain"/> or <see cref="Checkerboard"/>.</summary>
    public string ArtboardBackground => ReadOrDefault().ArtboardBackground == Checkerboard ? Checkerboard : Plain;

    /// <summary>Gets a value indicating whether effects are drawn on the surface (the default).</summary>
    public bool EffectsEnabled => !ReadOrDefault().EffectsDisabled;

    /// <summary>Whether the project's code is disabled for a project (its full path).</summary>
    /// <param name="project">The project file's path.</param>
    /// <returns>True when disabled.</returns>
    public bool ProjectCodeDisabled(string project) => ReadOrDefault().ProjectCodeDisabled.Contains(Key(project), StringComparer.Ordinal);

    /// <summary>Sets the artboard background and saves it. Throws <see cref="ArtboardPreferencesException"/> when it cannot be saved.</summary>
    /// <param name="background"><see cref="Plain"/> or <see cref="Checkerboard"/>.</param>
    public void SetArtboardBackground(string background)
    {
        if (background is not (Plain or Checkerboard))
        {
            throw new ArgumentException($"'{background}' is not an artboard background ({Plain} or {Checkerboard}).", nameof(background));
        }

        Change(file => file with { ArtboardBackground = background });
    }

    /// <summary>Turns effects rendering on or off and saves it. Throws <see cref="ArtboardPreferencesException"/> when it cannot be saved.</summary>
    /// <param name="enabled">True to draw effects.</param>
    public void SetEffectsEnabled(bool enabled) => Change(file => file with { EffectsDisabled = !enabled });

    /// <summary>Disables or enables a project's code and saves it. Throws <see cref="ArtboardPreferencesException"/> when it cannot be saved.</summary>
    /// <param name="project">The project file's path.</param>
    /// <param name="disabled">True to disable the project's code.</param>
    public void SetProjectCodeDisabled(string project, bool disabled)
    {
        string key = Key(project);
        Change(file => file with
        {
            ProjectCodeDisabled = disabled
                ? [.. file.ProjectCodeDisabled.Where(p => p != key), key]
                : [.. file.ProjectCodeDisabled.Where(p => p != key)],
        });
    }

    private void Change(Func<ArtboardPreferencesFile, ArtboardPreferencesFile> change)
    {
        lock (gate)
        {
            try
            {
                System.IO.Directory.CreateDirectory(Directory);
                using FileStream held = AcquireLock();

                // A file that cannot be read is not overwritten: that would lose the other projects' choices.
                Write(change(ReadWithRetry()));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log.LogWarning("The designer preferences in {Directory} could not be saved ({Error}).", Directory, e.GetType().Name);
                throw new ArtboardPreferencesException($"The designer preferences in '{Directory}' could not be saved ({e.GetType().Name}). They are unchanged.", e);
            }
        }

        Changed?.Invoke();
    }

    private ArtboardPreferencesFile ReadOrDefault()
    {
        try
        {
            return ReadWithRetry();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.LogWarning("The designer preferences in {Directory} could not be read ({Error}); the defaults apply.", Directory, e.GetType().Name);
            return new ArtboardPreferencesFile();
        }
    }

    // A file being replaced can be briefly unreadable on Windows; a damaged file starts over (the next change rewrites it).
    private ArtboardPreferencesFile ReadWithRetry()
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return File.Exists(FilePath)
                    ? JsonSerializer.Deserialize(File.ReadAllText(FilePath), ArtboardPreferencesJson.Default.ArtboardPreferencesFile) ?? new ArtboardPreferencesFile()
                    : new ArtboardPreferencesFile();
            }
            catch (JsonException)
            {
                log.LogWarning("The designer preferences in {Directory} are damaged; they start over.", Directory);
                return new ArtboardPreferencesFile();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 3)
            {
                Thread.Sleep(20);
            }
        }
    }

    // The lock file, opened without sharing: another server waits for it.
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
                Thread.Sleep(Random.Shared.Next(5, 25));
            }
        }
    }

    // Written to a temporary file of its own first, then moved over the file.
    private void Write(ArtboardPreferencesFile file)
    {
        string temporary = Path.Combine(Directory, $"designer.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(file, ArtboardPreferencesJson.Default.ArtboardPreferencesFile));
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

    // Project paths compare as the file system does (case-insensitively on Windows).
    private static string Key(string project) =>
        WpfNT.Designer.Serialization.Xaml.PathRules.Key(project);
}

/// <summary>The artboard preferences could not be saved (the folder or file is not usable).</summary>
internal sealed class ArtboardPreferencesException(string message, Exception inner) : Exception(message, inner);

/// <summary>The preferences file.</summary>
internal sealed record ArtboardPreferencesFile
{
    /// <summary>Gets the artboard background.</summary>
    public string ArtboardBackground { get; init; } = ArtboardPreferences.Plain;

    /// <summary>Gets a value indicating whether effects are not drawn on the surface.</summary>
    public bool EffectsDisabled { get; init; }

    /// <summary>Gets the projects whose code is disabled (their keys).</summary>
    public string[] ProjectCodeDisabled { get; init; } = [];
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ArtboardPreferencesFile))]
internal sealed partial class ArtboardPreferencesJson : JsonSerializerContext;
