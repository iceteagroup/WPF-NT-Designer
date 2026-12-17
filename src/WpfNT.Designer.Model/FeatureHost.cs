// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Reflection;
using WpfNT.Designer.Extensibility.Interaction;
using WpfNT.Designer.Extensibility.Metadata;

namespace WpfNT.Designer.Model;

/// <summary>A failure in extension code: which provider, what it said and where.</summary>
/// <param name="Provider">The provider (or metadata) type.</param>
/// <param name="Message">The exception message.</param>
/// <param name="StackTrace">The exception's stack trace.</param>
/// <param name="Disabled">Whether the provider is now disabled for the session.</param>
/// <param name="Exception">The exception with its frames, which the designer shows as a call stack, or null.</param>
public sealed record FeatureFailure(string Provider, string Message, string StackTrace, bool Disabled, WpfNT.Designer.Serialization.Xaml.LoadException? Exception = null);

/// <summary>
/// Finds the feature providers attached to a type (from attribute tables and from attributes on the type itself) and
/// calls them in isolation: an exception reverts what the provider changed, is reported as a <see cref="FeatureFailure"/>,
/// and the next less specific provider (finally the base behaviour) is used. A provider that fails
/// <see cref="FailureLimit"/> times is disabled for the session.
/// </summary>
public sealed class FeatureHost
{
    /// <summary>How many failures disable a provider.</summary>
    public const int FailureLimit = 3;

    private readonly List<AttributeTable> tables = [];
    private readonly Dictionary<Type, FeatureProvider> instances = [];
    private readonly Dictionary<Type, int> failures = [];
    private readonly HashSet<Type> disabled = [];
    private readonly List<FeatureFailure> reported = [];

    /// <summary>Gets the failures reported so far.</summary>
    public IReadOnlyList<FeatureFailure> Failures => reported;

    /// <summary>Raised for every failure.</summary>
    public event Action<FeatureFailure>? Failed;

    /// <summary>Adds the metadata of a design assembly (its <see cref="ProvideMetadataAttribute"/> types).</summary>
    /// <param name="designAssembly">The assembly.</param>
    public void AddAssembly(Assembly designAssembly)
    {
        ArgumentNullException.ThrowIfNull(designAssembly);
        foreach (ProvideMetadataAttribute provide in designAssembly.GetCustomAttributes<ProvideMetadataAttribute>())
        {
            try
            {
                var provider = (IProvideAttributeTable)Activator.CreateInstance(provide.MetadataProviderType)!;
                tables.Add(provider.AttributeTable);
            }
            catch (Exception e)
            {
                Report(provide.MetadataProviderType, e is TargetInvocationException { InnerException: { } inner } ? inner : e);
            }
        }
    }

    /// <summary>Adds an attribute table.</summary>
    /// <param name="table">The table.</param>
    public void AddTable(AttributeTable table) => tables.Add(table ?? throw new ArgumentNullException(nameof(table)));

    /// <summary>
    /// Gets the providers of a feature for a type, most specific first: the providers registered for the type itself,
    /// then those of its base types. Later tables (added later) come first at the same type.
    /// </summary>
    /// <typeparam name="TFeature">The feature type.</typeparam>
    /// <param name="type">The control type.</param>
    /// <returns>The providers.</returns>
    public IReadOnlyList<TFeature> Get<TFeature>(Type type)
        where TFeature : FeatureProvider => Get<TFeature>(type, null);

    /// <summary>Gets the providers of a feature for a type and those of the base types that <paramref name="include"/> takes, most specific first.</summary>
    /// <typeparam name="TFeature">The feature type.</typeparam>
    /// <param name="type">The control type.</param>
    /// <param name="include">Whether the providers registered at a type (the type itself or a base type) count, or null for all.</param>
    /// <returns>The providers.</returns>
    public IReadOnlyList<TFeature> Get<TFeature>(Type type, Func<Type, bool>? include)
        where TFeature : FeatureProvider
    {
        ArgumentNullException.ThrowIfNull(type);
        var result = new List<TFeature>();
        for (Type? t = type; t is not null; t = t.BaseType)
        {
            if (include is not null && !include(t))
            {
                continue;
            }

            IEnumerable<FeatureAttribute> attributes = Enumerable.Reverse(tables).SelectMany(table => table.GetCustomAttributes(t).OfType<FeatureAttribute>())
                .Concat(t.GetCustomAttributes<FeatureAttribute>(inherit: false));
            foreach (FeatureAttribute a in attributes)
            {
                if (typeof(TFeature).IsAssignableFrom(a.FeatureProviderType) && !disabled.Contains(a.FeatureProviderType) && Instance(a.FeatureProviderType) is TFeature f && !result.Contains(f))
                {
                    result.Add(f);
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Gets attributes of a type or of one of its members from the attribute tables and from the type itself, most
    /// specific first (the type, then its base types).
    /// </summary>
    /// <typeparam name="TAttribute">The attribute type.</typeparam>
    /// <param name="type">The type.</param>
    /// <param name="member">The member name, or null for the type.</param>
    /// <returns>The attributes.</returns>
    public IReadOnlyList<TAttribute> GetAttributes<TAttribute>(Type type, string? member)
        where TAttribute : Attribute
    {
        ArgumentNullException.ThrowIfNull(type);
        var result = new List<TAttribute>();
        for (Type? t = type; t is not null; t = t.BaseType)
        {
            result.AddRange(Enumerable.Reverse(tables).SelectMany(table => table.GetCustomAttributes(t, member).OfType<TAttribute>()));
            if (member is null)
            {
                result.AddRange(t.GetCustomAttributes<TAttribute>(inherit: false));
            }
            else if (t.GetProperty(member, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly) is { } property)
            {
                result.AddRange(property.GetCustomAttributes<TAttribute>(inherit: false));
            }
        }

        return result;
    }

    /// <summary>Reports a failure of extension code called outside <see cref="Call{TFeature, TResult}"/>.</summary>
    /// <param name="provider">The provider type.</param>
    /// <param name="e">The exception.</param>
    public void ReportFailure(Type provider, Exception e) => Report(provider ?? throw new ArgumentNullException(nameof(provider)), e ?? throw new ArgumentNullException(nameof(e)));

    /// <summary>
    /// Calls the providers of a feature, most specific first, until one succeeds; a failing call is reverted through
    /// <paramref name="isolate"/> and reported. Returns the first result, or the fallback when every provider failed.
    /// </summary>
    /// <typeparam name="TFeature">The feature type.</typeparam>
    /// <typeparam name="TResult">The result type.</typeparam>
    /// <param name="type">The control type.</param>
    /// <param name="call">The call.</param>
    /// <param name="fallback">The base behaviour.</param>
    /// <param name="isolate">Runs a call so that its changes are reverted when it throws (an editing scope), or null.</param>
    /// <returns>The result.</returns>
    public TResult Call<TFeature, TResult>(Type type, Func<TFeature, TResult> call, Func<TResult> fallback, Func<Func<TResult>, TResult>? isolate = null)
        where TFeature : FeatureProvider
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(fallback);
        foreach (TFeature provider in Get<TFeature>(type))
        {
            try
            {
                return isolate is null ? call(provider) : isolate(() => call(provider));
            }
            catch (Exception e)
            {
                Report(provider.GetType(), e);
            }
        }

        return fallback();
    }

    /// <summary>Calls every provider of a feature (for example all default initializers); failures are reported and skipped.</summary>
    /// <typeparam name="TFeature">The feature type.</typeparam>
    /// <param name="type">The control type.</param>
    /// <param name="call">The call.</param>
    /// <param name="isolate">Runs a call so that its changes are reverted when it throws, or null.</param>
    public void CallAll<TFeature>(Type type, Action<TFeature> call, Func<Func<bool>, bool>? isolate = null)
        where TFeature : FeatureProvider => CallAll(type, call, isolate, null);

    /// <summary>Calls every provider of a feature registered at the types that <paramref name="include"/> takes; failures are reported and skipped.</summary>
    /// <typeparam name="TFeature">The feature type.</typeparam>
    /// <param name="type">The control type.</param>
    /// <param name="call">The call.</param>
    /// <param name="isolate">Runs a call so that its changes are reverted when it throws, or null.</param>
    /// <param name="include">Whether the providers registered at a type (the type itself or a base type) count, or null for all.</param>
    public void CallAll<TFeature>(Type type, Action<TFeature> call, Func<Func<bool>, bool>? isolate, Func<Type, bool>? include)
        where TFeature : FeatureProvider
    {
        ArgumentNullException.ThrowIfNull(call);
        foreach (TFeature provider in Get<TFeature>(type, include).Reverse())
        {
            try
            {
                if (isolate is null)
                {
                    call(provider);
                }
                else
                {
                    isolate(() =>
                    {
                        call(provider);
                        return true;
                    });
                }
            }
            catch (Exception e)
            {
                Report(provider.GetType(), e);
            }
        }
    }

    private FeatureProvider? Instance(Type type)
    {
        if (instances.TryGetValue(type, out FeatureProvider? existing))
        {
            return existing;
        }

        try
        {
            var instance = (FeatureProvider)Activator.CreateInstance(type)!;
            instances[type] = instance;
            return instance;
        }
        catch (Exception e)
        {
            Report(type, e is TargetInvocationException { InnerException: { } inner } ? inner : e, disable: true);
            return null;
        }
    }

    /// <summary>The most failures <see cref="Failures"/> keeps (the oldest go first).</summary>
    public const int MaxReported = 100;

    /// <summary>Gets a value indicating whether a provider (or a subscriber's type) is disabled for the session.</summary>
    /// <param name="provider">The type.</param>
    /// <returns>True after it failed <see cref="FailureLimit"/> times, or could not be created.</returns>
    public bool IsDisabled(Type provider) => disabled.Contains(provider);

    private void Report(Type provider, Exception e, bool disable = false)
    {
        if (disabled.Contains(provider))
        {
            return; // reported once when it was disabled; whatever still calls it is not reported again
        }

        int count = failures[provider] = failures.GetValueOrDefault(provider) + 1;
        bool off = disable || count >= FailureLimit;
        if (off)
        {
            disabled.Add(provider);
        }

        var failure = new FeatureFailure(provider.FullName ?? provider.Name, e.Message, e.ToString(), off, WpfNT.Designer.Serialization.Xaml.LoadException.From(e));
        reported.Add(failure);
        if (reported.Count > MaxReported)
        {
            reported.RemoveAt(0);
        }

        Failed?.Invoke(failure);
    }
}
