// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Reflection;
using System.Text.Json.Serialization.Metadata;

namespace WpfNT.Designer.Protocol;

/// <summary>One protocol method, read from its <see cref="RpcMethodAttribute"/>.</summary>
/// <param name="Name">The method name.</param>
/// <param name="Kind">The message kind.</param>
/// <param name="ParamsType">The parameters type.</param>
/// <param name="ResultType">The result type, for requests.</param>
public sealed record RpcMethodInfo(string Name, RpcMessageKind Kind, Type ParamsType, Type? ResultType)
{
    /// <summary>Gets the JSON metadata of <see cref="ParamsType"/>.</summary>
    public JsonTypeInfo ParamsTypeInfo => ProtocolJsonContext.Default.GetTypeInfo(ParamsType)
        ?? throw new InvalidOperationException($"{ParamsType.Name} is missing from ProtocolJsonContext.");
}

/// <summary>All protocol methods, sorted by name.</summary>
public static class ProtocolCatalog
{
    private static readonly Lazy<IReadOnlyList<RpcMethodInfo>> All = new(Load);

    /// <summary>Gets every method of the protocol.</summary>
    public static IReadOnlyList<RpcMethodInfo> Methods => All.Value;

    /// <summary>Finds a method by name.</summary>
    /// <param name="name">The method name.</param>
    /// <returns>The method, or null.</returns>
    public static RpcMethodInfo? Find(string name) => Methods.FirstOrDefault(m => m.Name == name);

    private static IReadOnlyList<RpcMethodInfo> Load()
    {
        var methods = new List<RpcMethodInfo>();
        foreach (Type type in typeof(ProtocolCatalog).Assembly.GetTypes())
        {
            if (type.GetCustomAttribute<RpcMethodAttribute>() is { } attribute)
            {
                if (attribute.Kind is RpcMessageKind.Request or RpcMessageKind.ServerRequest && attribute.Result is null)
                {
                    throw new InvalidOperationException($"Request {attribute.Name} ({type.Name}) has no result type.");
                }

                methods.Add(new RpcMethodInfo(attribute.Name, attribute.Kind, type, attribute.Result));
            }
        }

        methods.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return methods;
    }
}
