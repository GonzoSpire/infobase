using Infobase.Catalogs;

namespace Infobase;

/// <summary>
/// A reference to an element of a catalog: the <c>Id</c> of an element of the element class
/// <typeparamref name="TElement"/>, as a reference of 1C:Enterprise is. A dimension of a register
/// and a requisite of an element can be of this type, and the type names the catalog, so the store
/// knows what the field holds: a write in a store that checks references refuses a value that names
/// no stored element, and <c>UsedByAsync</c> answers where an element is referred to.
/// </summary>
/// <typeparam name="TElement">The element class of the catalog the reference names.</typeparam>
public readonly record struct Ref<TElement>(Guid Id) : IReference
    where TElement : CatalogElement
{
    /// <summary>
    /// The empty reference, which names no element: the default of the type. It is written as it
    /// is, and nothing is looked for behind it.
    /// </summary>
    public static readonly Ref<TElement> Empty = new(Guid.Empty);

    /// <summary>A reference to the element with the id.</summary>
    /// <param name="id">The id of the element.</param>
    public static implicit operator Ref<TElement>(Guid id) => new(id);

    /// <summary>A reference to an element that was read or written; the empty reference for null.</summary>
    /// <param name="element">The element the reference names, or null.</param>
    public static implicit operator Ref<TElement>(TElement? element) => element is null ? Empty : new(element.Id);

    /// <summary>The id of the element, as a reference prints in a message.</summary>
    public override string ToString() => Id.ToString();
}

/// <summary>What every reference holds, whatever the catalog it names: the id, which is all a column stores.</summary>
internal interface IReference
{
    /// <summary>The id of the element the reference names.</summary>
    Guid Id { get; }
}

/// <summary>
/// Reads the type of a field and the value of a parameter where a reference is one: what the
/// mapping of a column and the inspectors ask of it.
/// </summary>
internal static class ReferenceType
{
    /// <summary>
    /// The element class a type of a field refers to, or null when the type is no reference:
    /// <see cref="Ref{TElement}"/> or its nullable form alone.
    /// </summary>
    /// <param name="type">The type of the property of a record or of an element.</param>
    public static Type? ElementOf(Type type)
    {
        var declared = Nullable.GetUnderlyingType(type) ?? type;
        return declared.IsGenericType && declared.GetGenericTypeDefinition() == typeof(Ref<>) ? declared.GetGenericArguments()[0] : null;
    }

    /// <summary>The id a value holds when it is a reference, or null when it is none or is null.</summary>
    /// <param name="value">The value of a field of a record or of an element.</param>
    public static Guid? IdOf(object? value) => value is IReference reference ? reference.Id : null;
}
