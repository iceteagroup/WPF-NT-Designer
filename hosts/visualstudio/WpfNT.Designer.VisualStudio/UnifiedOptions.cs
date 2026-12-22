// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.Settings;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Settings;
using Microsoft.VisualStudio.Utilities.UnifiedSettings;
using ISettingsManager = Microsoft.VisualStudio.Utilities.UnifiedSettings.ISettingsManager;

namespace WpfNT.Designer.VisualStudio;

/// <summary>The setting of an option in Visual Studio's Options page (Unified Settings): its moniker in registration.json.</summary>
[AttributeUsage(AttributeTargets.Property)]
internal sealed class SettingAttribute : Attribute
{
    public SettingAttribute(string moniker) => Moniker = moniker;

    public string Moniker { get; }
}

/// <summary>
/// Keeps the options (a <see cref="DialogPage"/>, the page of Visual Studio's older Options dialog) equal to the settings
/// Visual Studio 2026's Options page shows (registration.json). The extension reads the options as before; they are filled
/// from the settings here. Where Visual Studio has no such page, or shows the older dialog, <see cref="Start"/> is
/// not called and the options stay the dialog's.
/// </summary>
internal sealed class UnifiedOptions : IDisposable
{
    /// <summary>Visual Studio's service for the settings; its own type is in an assembly that is not part of the SDK.</summary>
    [Guid("e3684f31-344e-42ea-9047-b620fdc7ac25")]
    private interface SVsUnifiedSettingsManager
    {
    }

    private const string Imported = "OptionsImported";

    private readonly AsyncPackage package;
    private readonly DialogPage options;
    private readonly Action changed;
    private readonly Action<string> log;
    private readonly Guid source = Guid.NewGuid();
    private readonly List<KeyValuePair<string, PropertyInfo>> settings;
    private ISettingsManager? manager;
    private IDisposable? subscription;

    private UnifiedOptions(AsyncPackage package, DialogPage options, Action changed, Action<string> log)
    {
        this.package = package;
        this.options = options;
        this.changed = changed;
        this.log = log;
        settings = options.GetType().GetProperties()
            .Where(p => p.GetCustomAttribute<SettingAttribute>() != null)
            .Select(p => new KeyValuePair<string, PropertyInfo>(p.GetCustomAttribute<SettingAttribute>()!.Moniker, p))
            .ToList();
    }

    /// <summary>
    /// Follows the settings as soon as Visual Studio uses them: at once when it does already, so the options are the
    /// settings' when this returns. <paramref name="changed"/> runs on the UI thread after the options took other values.
    /// A Visual Studio without these settings throws (their types are missing): the caller keeps the options as they are.
    /// </summary>
    public static UnifiedOptions Attach(AsyncPackage package, DialogPage options, Action changed, Action<string> log)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var unified = new UnifiedOptions(package, options, changed, log);
        KnownUIContexts.UnifiedSettingsActiveContext.WhenActivated(() => unified.OnUIThread(unified.Start));
        return unified;
    }

    /// <summary>Saves the options where Visual Studio keeps them: in the settings, else as the older dialog does.</summary>
    public void Save()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (manager == null || !Write(settings))
        {
            options.SaveSettingsToStorage();
        }
    }

    public void Dispose()
    {
        subscription?.Dispose();
        subscription = null;
    }

    private void Start()
    {
        if (manager != null || Package.GetGlobalService(typeof(SVsUnifiedSettingsManager)) is not ISettingsManager found)
        {
            return;
        }

        // Without the registration (or with the older dialog on) the options stay the dialog's.
        if (settings.Count == 0 || Read(found.GetReader(), settings[0].Value, settings[0].Key, out _) is SettingRetrievalOutcome.NotSupportedInClassicMode or SettingRetrievalOutcome.NotRegistered)
        {
            log("Visual Studio does not have the designer's settings in its Options page: the older Options dialog's values are used.");
            return;
        }

        manager = found;
        Import();
        subscription = found.GetReader().SubscribeToChanges(
            update =>
            {
                if (update.EventSource != source)
                {
                    OnUIThread(Load);
                }
            },
            settings.Select(s => s.Key).ToArray());
        Load();
    }

    /// <summary>
    /// Once: the values the older dialog saved (the options have them now) become the settings', where the
    /// setting still has its default. A failure is tried again by the next start.
    /// </summary>
    private void Import()
    {
        WritableSettingsStore store = new ShellSettingsManager(package).GetWritableSettingsStore(SettingsScope.UserSettings);
        string collection = package.GetType().FullName!;
        if (store.CollectionExists(collection) && store.PropertyExists(collection, Imported))
        {
            return;
        }

        ISettingsReader reader = manager!.GetReader();
        var saved = settings.Where(s =>
            !Equals(s.Value.GetValue(options), DefaultOf(s.Value))
            && Read(reader, s.Value, s.Key, out object? value) == SettingRetrievalOutcome.Success
            && Equals(value, DefaultOf(s.Value))).ToList();
        if (saved.Count > 0)
        {
            if (!Write(saved))
            {
                return;
            }

            log($"The options saved by the older Options dialog were copied to Visual Studio's settings: {string.Join(", ", saved.Select(s => s.Value.Name))}.");
        }

        store.CreateCollection(collection);
        store.SetBoolean(collection, Imported, true);
    }

    /// <summary>The options take the settings' values.</summary>
    private void Load()
    {
        ISettingsReader reader = manager!.GetReader();
        bool any = false;
        foreach (KeyValuePair<string, PropertyInfo> setting in settings)
        {
            SettingRetrievalOutcome outcome = Read(reader, setting.Value, setting.Key, out object? value);
            if (outcome != SettingRetrievalOutcome.Success || value == null)
            {
                // Such as a value written into settings.json by hand that is out of range.
                log($"The setting {setting.Key} could not be read ({outcome}): its default is used.");
                value = DefaultOf(setting.Value);
            }

            if (!Equals(setting.Value.GetValue(options), value))
            {
                setting.Value.SetValue(options, value);
                any = true;
            }
        }

        if (any)
        {
            changed();
        }
    }

    /// <summary>Writes the options' values to their settings; those that are equal already are left alone.</summary>
    private bool Write(IEnumerable<KeyValuePair<string, PropertyInfo>> values)
    {
        ISettingsWriter writer = manager!.GetWriter("WPF NT Designer", source);
        bool any = false;
        foreach (KeyValuePair<string, PropertyInfo> setting in values)
        {
            object value = setting.Value.GetValue(options);
            if (Read(writer, setting.Value, setting.Key, out object? now) == SettingRetrievalOutcome.Success && Equals(now, value))
            {
                continue;
            }

            SettingChangeResult change = value switch
            {
                bool b => writer.EnqueueChange(setting.Key, b),
                int i => writer.EnqueueChange(setting.Key, i),
                double d => writer.EnqueueChange(setting.Key, d),
                _ => writer.EnqueueChange(setting.Key, value.ToString()),
            };
            if (change.Outcome is not (SettingChangeOutcome.PendingCommit or SettingChangeOutcome.PendingCommitWithoutValidation))
            {
                log($"The setting {setting.Key} could not be saved ({change.Outcome}): {change.Message}");
                continue;
            }

            any = true;
        }

        if (!any)
        {
            return true;
        }

        SettingCommitResult commit = writer.RequestCommit("WPF NT Designer options");
        if (commit.Outcome is SettingCommitOutcome.Success or SettingCommitOutcome.PendingApproval or SettingCommitOutcome.NoChangesQueued)
        {
            return true;
        }

        log($"The designer's settings could not be saved ({commit.Outcome}): {commit.Message}");
        return false;
    }

    private static SettingRetrievalOutcome Read(ISettingsReader reader, PropertyInfo option, string moniker, out object? value)
    {
        Type type = option.PropertyType;
        if (type.IsEnum)
        {
            // An enum's setting is the name of its value.
            SettingRetrievalOutcome outcome = Read<string>(reader, moniker, out object? name);
            value = name is string text && Enum.IsDefined(type, text) ? Enum.Parse(type, text) : null;
            return outcome;
        }

        return type == typeof(bool) ? Read<bool>(reader, moniker, out value)
            : type == typeof(int) ? Read<int>(reader, moniker, out value)
            : type == typeof(double) ? Read<double>(reader, moniker, out value)
            : Read<string>(reader, moniker, out value);
    }

    private static SettingRetrievalOutcome Read<T>(ISettingsReader reader, string moniker, out object? value)
        where T : notnull
    {
        SettingRetrieval<T> read = reader.GetValue<T>(moniker, SettingReadOptions.RequireValidation);
        value = read.Outcome == SettingRetrievalOutcome.Success ? read.Value : null;
        return read.Outcome;
    }

    private static object? DefaultOf(PropertyInfo option) => option.GetCustomAttribute<DefaultValueAttribute>()?.Value;

    private void OnUIThread(Action action)
    {
        void Run()
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                log($"The designer's settings could not be read or saved: {e}");
            }
        }

        if (ThreadHelper.CheckAccess())
        {
            Run();
            return;
        }

        package.JoinableTaskFactory.RunAsync(async () =>
        {
            await package.JoinableTaskFactory.SwitchToMainThreadAsync(package.DisposalToken);
            Run();
        }).FileAndForget("WpfNT.Designer/Settings");
    }
}
