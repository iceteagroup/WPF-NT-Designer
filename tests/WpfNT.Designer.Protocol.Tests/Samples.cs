// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace WpfNT.Designer.Protocol.Tests;

/// <summary>
/// Builds deterministic sample instances of protocol types: <c>full</c> sets every member, <c>minimal</c> only the
/// required ones. Values differ per member so that a swapped or renamed member shows up in the golden files.
/// </summary>
internal sealed class Samples(bool full)
{
    private int counter;

    public static IEnumerable<Type> RecordTypes() =>
        typeof(ProtocolInfo).Assembly.GetTypes()
            .Where(t => t.IsPublic && t.IsClass && t.Namespace == typeof(Messages.Rect).Namespace)
            .OrderBy(t => t.Name, StringComparer.Ordinal);

    public object Create(Type type)
    {
        object instance = Activator.CreateInstance(type)!;
        foreach (PropertyInfo p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                     .Where(p => p.CanWrite && p.Name != "EqualityContract")
                     .OrderBy(p => p.MetadataToken))
        {
            bool required = p.GetCustomAttribute<RequiredMemberAttribute>() is not null;
            if (required || full)
            {
                p.SetValue(instance, Value(Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType, p.Name));
            }
        }

        return instance;
    }

    private object Value(Type type, string name)
    {
        int n = ++counter;
        if (type == typeof(string))
        {
            return $"{char.ToLowerInvariant(name[0])}{name[1..]}-{n}";
        }

        if (type == typeof(int))
        {
            return n;
        }

        if (type == typeof(long))
        {
            return 1000L + n;
        }

        if (type == typeof(double))
        {
            return n + 0.5;
        }

        if (type == typeof(bool))
        {
            return n % 2 == 1;
        }

        if (type == typeof(JsonElement))
        {
            return JsonDocument.Parse($"{{\"sample\":[{n},\"text\",true,null]}}").RootElement.Clone();
        }

        if (type.IsEnum)
        {
            Array values = Enum.GetValues(type);
            return values.GetValue(n % values.Length)!;
        }

        if (type.IsArray)
        {
            Type element = type.GetElementType()!;
            Array array = Array.CreateInstance(element, 1);
            array.SetValue(Value(element, name), 0);
            return array;
        }

        if (type.IsClass)
        {
            return Create(type);
        }

        throw new InvalidOperationException($"No sample for {type}.");
    }
}
