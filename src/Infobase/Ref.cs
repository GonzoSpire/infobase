namespace Infobase;

/// <summary>
/// What a reference can name: an element of a catalog or a document of a document kind, by its
/// id. The base class of an element class and the base class of a document class implement it,
/// so that <see cref="Ref{TElement}"/> takes either.
/// </summary>
public interface IReferenceTarget
{
    /// <summary>The id of the element or of the document, which is all a reference stores.</summary>
    Guid Id { get; }
}

/// <summary>
/// A reference to an element of a catalog or to a document of a document kind: the <c>Id</c> of
/// an element of the element class or of a document of the document class
/// <typeparamref name="TElement"/>, as a reference of 1C:Enterprise is. A dimension of a
/// register, a requisite of an element and a requisite of a document can be of this type, and
/// the type names the catalog or the document kind, so the store knows what the field holds: a
/// write in a store that checks references refuses a value that names no stored element or
/// document, and <c>UsedByAsync</c> answers where one is referred to.
/// </summary>
/// <typeparam name="TElement">The element class of the catalog or the document class of the document kind the reference names.</typeparam>
public readonly record struct Ref<TElement>(Guid Id) : IReference
    where TElement : class, IReferenceTarget
{
    /// <summary>
    /// The empty reference, which names no element and no document: the default of the type. It
    /// is written as it is, and nothing is looked for behind it.
    /// </summary>
    public static readonly Ref<TElement> Empty = new(Guid.Empty);

    /// <summary>A reference to the element or to the document with the id.</summary>
    /// <param name="id">The id of the element or of the document.</param>
    public static implicit operator Ref<TElement>(Guid id) => new(id);

    /// <summary>A reference to an element or to a document that was read or written; the empty reference for null.</summary>
    /// <param name="element">The element or the document the reference names, or null.</param>
    public static implicit operator Ref<TElement>(TElement? element) => element is null ? Empty : new(element.Id);

    /// <summary>The id of the element or of the document, as a reference prints in a message.</summary>
    public override string ToString() => Id.ToString();
}

/// <summary>What every reference holds, whatever the catalog or the document kind it names: the id, which is all a column stores.</summary>
internal interface IReference
{
    /// <summary>The id of the element or of the document the reference names.</summary>
    Guid Id { get; }
}

/// <summary>
/// Reads the type of a field and the value of a parameter where a reference is one: what the
/// mapping of a column and the inspectors ask of it.
/// </summary>
internal static class ReferenceType
{
    /// <summary>
    /// The element class or the document class a type of a field refers to, or null when the
    /// type is no reference: <see cref="Ref{TElement}"/> or its nullable form alone.
    /// </summary>
    /// <param name="type">The type of the property of a record, of an element or of a document.</param>
    public static Type? ElementOf(Type type)
    {
        var declared = Nullable.GetUnderlyingType(type) ?? type;
        return declared.IsGenericType && declared.GetGenericTypeDefinition() == typeof(Ref<>) ? declared.GetGenericArguments()[0] : null;
    }

    /// <summary>The id a value holds when it is a reference, or null when it is none or is null.</summary>
    /// <param name="value">The value of a field of a record, of an element or of a document.</param>
    public static Guid? IdOf(object? value) => value is IReference reference ? reference.Id : null;
}
