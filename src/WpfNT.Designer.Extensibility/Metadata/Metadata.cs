// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

namespace WpfNT.Designer.Extensibility.Metadata;

/// <summary>Attaches a feature provider (adapter, initializer, adorner or action provider) to a control type.</summary>
/// <param name="featureProviderType">A type derived from <see cref="Interaction.FeatureProvider"/> with a public parameterless constructor.</param>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = true)]
public sealed class FeatureAttribute(Type featureProviderType) : Attribute
{
    /// <summary>Gets the feature provider type.</summary>
    public Type FeatureProviderType { get; } = featureProviderType ?? throw new ArgumentNullException(nameof(featureProviderType));
}

/// <summary>Attaches a property value editor to a type (all properties of that type) or to one property.</summary>
/// <param name="editorType">A type derived from <see cref="PropertyEditing.PropertyValueEditor"/>.</param>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class PropertyValueEditorAttribute(Type editorType) : Attribute
{
    /// <summary>Gets the editor type.</summary>
    public Type EditorType { get; } = editorType ?? throw new ArgumentNullException(nameof(editorType));
}

/// <summary>Attaches a category editor to a control type.</summary>
/// <param name="editorType">A type derived from <see cref="PropertyEditing.CategoryEditor"/>.</param>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = true)]
public sealed class CategoryEditorAttribute(Type editorType) : Attribute
{
    /// <summary>Gets the editor type.</summary>
    public Type EditorType { get; } = editorType ?? throw new ArgumentNullException(nameof(editorType));
}

/// <summary>
/// Designer metadata for types and their members, built with <see cref="AttributeTableBuilder"/>. Design assemblies
/// attach designers this way, so the runtime control assembly carries no designer code.
/// </summary>
public sealed class AttributeTable
{
    private readonly Dictionary<(Type Type, string? Member), List<Attribute>> attributes;

    internal AttributeTable(Dictionary<(Type Type, string? Member), List<Attribute>> attributes) => this.attributes = attributes;

    /// <summary>Gets the types the table has attributes for.</summary>
    public IEnumerable<Type> AttributedTypes => attributes.Keys.Select(k => k.Type).Distinct();

    /// <summary>Gets the attributes of a type.</summary>
    /// <param name="type">The type.</param>
    /// <returns>The attributes.</returns>
    public IEnumerable<Attribute> GetCustomAttributes(Type type) => GetCustomAttributes(type, null);

    /// <summary>Gets the attributes of a member of a type (a property name, or an attached property as <c>Owner.Name</c>).</summary>
    /// <param name="type">The type.</param>
    /// <param name="memberName">The member name, or null for the type itself.</param>
    /// <returns>The attributes.</returns>
    public IEnumerable<Attribute> GetCustomAttributes(Type type, string? memberName) =>
        attributes.TryGetValue((type, memberName), out List<Attribute>? list) ? list : [];
}

/// <summary>Builds an <see cref="AttributeTable"/>.</summary>
public sealed class AttributeTableBuilder
{
    private readonly Dictionary<(Type Type, string? Member), List<Attribute>> attributes = [];

    /// <summary>Adds attributes to a type.</summary>
    /// <param name="type">The type.</param>
    /// <param name="attributes">The attributes.</param>
    public void AddCustomAttributes(Type type, params Attribute[] attributes) => Add(type, null, attributes);

    /// <summary>Adds attributes to a member of a type.</summary>
    /// <param name="type">The type.</param>
    /// <param name="memberName">The member name.</param>
    /// <param name="attributes">The attributes.</param>
    public void AddCustomAttributes(Type type, string memberName, params Attribute[] attributes)
    {
        ArgumentException.ThrowIfNullOrEmpty(memberName);
        Add(type, memberName, attributes);
    }

    /// <summary>Adds every entry of another table.</summary>
    /// <param name="table">The table.</param>
    public void AddTable(AttributeTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        foreach (Type type in table.AttributedTypes)
        {
            Add(type, null, [.. table.GetCustomAttributes(type)]);
        }
    }

    /// <summary>Creates the table.</summary>
    /// <returns>The table.</returns>
    public AttributeTable CreateTable() => new(attributes.ToDictionary(e => e.Key, e => e.Value.ToList()));

    private void Add(Type type, string? member, Attribute[] list)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(list);
        if (!attributes.TryGetValue((type, member), out List<Attribute>? existing))
        {
            attributes[(type, member)] = existing = [];
        }

        existing.AddRange(list);
    }
}

/// <summary>Supplies a design assembly's metadata.</summary>
public interface IProvideAttributeTable
{
    /// <summary>Gets the table.</summary>
    AttributeTable AttributeTable { get; }
}

/// <summary>Names the <see cref="IProvideAttributeTable"/> types of a design assembly.</summary>
/// <param name="metadataProviderType">A type implementing <see cref="IProvideAttributeTable"/> with a public parameterless constructor.</param>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class ProvideMetadataAttribute(Type metadataProviderType) : Attribute
{
    /// <summary>Gets the metadata provider type.</summary>
    public Type MetadataProviderType { get; } = metadataProviderType ?? throw new ArgumentNullException(nameof(metadataProviderType));
}
