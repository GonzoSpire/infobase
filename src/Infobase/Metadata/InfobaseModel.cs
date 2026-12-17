using Infobase.Catalogs;
using Infobase.Documents;
using Infobase.Registers;

namespace Infobase.Metadata;

/// <summary>The registers, the catalogs and the document kinds of a store: their classes, tables and fields.</summary>
public sealed class InfobaseModel
{
    private readonly Dictionary<Type, RegisterDefinition> _byRecordType;
    private readonly Dictionary<Type, CatalogDefinition> _byElementType;
    private readonly Dictionary<Type, DocumentDefinition> _byDocumentType;

    internal InfobaseModel(
        IReadOnlyCollection<RegisterDefinition> definitions,
        IReadOnlyCollection<CatalogDefinition> catalogs,
        IReadOnlyCollection<DocumentDefinition> documents,
        InfobaseTenancy? tenancy)
    {
        var repeatedType = definitions.GroupBy(definition => definition.RecordType).FirstOrDefault(group => group.Count() > 1)?.Key;
        if (repeatedType is not null)
        {
            throw new InvalidOperationException($"'{repeatedType.FullName}' is registered more than once.");
        }

        var repeatedName = definitions.GroupBy(definition => definition.Name).FirstOrDefault(group => group.Count() > 1)?.Key;
        if (repeatedName is not null)
        {
            throw new InvalidOperationException($"The register name '{repeatedName}' is used by more than one record class.");
        }

        // The totals table of a register is named after it, which another register may be named after too.
        foreach (var definition in definitions.Where(definition => definition.HasTotals))
        {
            var table = definition.Name + "_totals";
            var other = definitions.FirstOrDefault(candidate => candidate.Name == table);
            if (other is not null)
            {
                throw new InvalidOperationException(
                    $"The totals table of '{definition.Name}' is named '{table}', "
                    + $"which is the name of the register '{other.RecordType.FullName}'.");
            }
        }

        // A catalog, a register and a document kind may share a name: they live in three schemas. Two catalogs may not, and two document kinds may not.
        var repeatedElement = catalogs.GroupBy(catalog => catalog.ElementType).FirstOrDefault(group => group.Count() > 1)?.Key;
        if (repeatedElement is not null)
        {
            throw new InvalidOperationException($"'{repeatedElement.FullName}' is registered more than once.");
        }

        var repeatedCatalog = catalogs.GroupBy(catalog => catalog.Name).FirstOrDefault(group => group.Count() > 1)?.Key;
        if (repeatedCatalog is not null)
        {
            throw new InvalidOperationException($"The catalog name '{repeatedCatalog}' is used by more than one element class.");
        }

        var repeatedDocument = documents.GroupBy(kind => kind.DocumentType).FirstOrDefault(group => group.Count() > 1)?.Key;
        if (repeatedDocument is not null)
        {
            throw new InvalidOperationException($"'{repeatedDocument.FullName}' is registered more than once.");
        }

        var repeatedKind = documents.GroupBy(kind => kind.Name).FirstOrDefault(group => group.Count() > 1)?.Key;
        if (repeatedKind is not null)
        {
            throw new InvalidOperationException($"The document kind name '{repeatedKind}' is used by more than one document class.");
        }

        _byRecordType = definitions.ToDictionary(definition => definition.RecordType);
        _byElementType = catalogs.ToDictionary(catalog => catalog.ElementType);
        _byDocumentType = documents.ToDictionary(kind => kind.DocumentType);
        Registers = [.. definitions];
        Catalogs = [.. catalogs];
        Documents = [.. documents];

        // The owner is a catalog of the model, which is known only here.
        foreach (var catalog in catalogs)
        {
            if (catalog.OwnerType is not { } ownerType)
            {
                continue;
            }

            if (!_byElementType.TryGetValue(ownerType, out var owner))
            {
                throw new InvalidOperationException(
                    $"The owner '{ownerType.FullName}' of the catalog '{catalog.Name}' is not a catalog of this store. "
                    + "Add it with Catalog<T>() or CatalogFrom().");
            }

            catalog.Owner = owner;

            // An owner given by a name is a predefined element of the owner of the catalog: its declarations are known only here.
            foreach (var declared in catalog.Predefined.Where(declared => declared.Owner is { }))
            {
                if (owner.Predefined.All(other => other.Name != declared.Owner))
                {
                    throw new InvalidOperationException(
                        $"The predefined element '{declared.Name}' of the catalog '{catalog.Name}' has the owner '{declared.Owner}', "
                        + $"which is not a predefined element of the catalog '{owner.Name}'.");
                }
            }
        }

        foreach (var catalog in catalogs.Where(catalog => catalog.Owner is not null))
        {
            var owners = new HashSet<Type> { catalog.ElementType };
            for (var above = catalog.Owner!; ; above = above.Owner!)
            {
                if (!owners.Add(above.ElementType))
                {
                    throw new InvalidOperationException(
                        $"The catalog '{catalog.Name}' is owned by '{catalog.Owner!.Name}' in a circle: "
                        + "a catalog is not owned by the catalog it owns.");
                }

                if (above.Owner is null)
                {
                    break;
                }
            }
        }

        // A reference names a catalog or a document kind of the model, which is known only here, as the owner does.
        foreach (var register in definitions)
        {
            foreach (var field in register.Fields.Where(field => field.Reference is not null))
            {
                RequireReferenceTarget(
                    field.Reference!, $"the {field.Kind.ToString().ToLowerInvariant()} '{field.PropertyName}' of the register '{register.Name}'");
            }
        }

        foreach (var catalog in catalogs)
        {
            foreach (var field in catalog.Requisites.Where(field => field.Reference is not null))
            {
                RequireReferenceTarget(field.Reference!, $"the requisite '{field.PropertyName}' of the catalog '{catalog.Name}'");
            }
        }

        foreach (var kind in documents)
        {
            foreach (var field in kind.Requisites.Where(field => field.Reference is not null))
            {
                RequireReferenceTarget(field.Reference!, $"the requisite '{field.PropertyName}' of the document kind '{kind.Name}'");
            }
        }

        // A recorder of a register is a document kind of the model, which is known only here; the kinds learn their registers from the registers.
        foreach (var register in definitions)
        {
            if (register.RecorderTypes.Count == 0)
            {
                continue;
            }

            var kinds = new List<DocumentDefinition>(register.RecorderTypes.Count);
            foreach (var recorder in register.RecorderTypes)
            {
                if (!_byDocumentType.TryGetValue(recorder, out var kind))
                {
                    throw new InvalidOperationException(
                        $"The recorder '{recorder.FullName}' of the register '{register.Name}' is not a document kind of this store. "
                        + "Add it with Document<T>() or DocumentFrom().");
                }

                kinds.Add(kind);
            }

            register.Recorders = kinds;
        }

        foreach (var kind in documents)
        {
            kind.Registers = [.. definitions.Where(register => register.Recorders.Contains(kind))];
        }

        Tenancy = tenancy;
        if (tenancy is not null)
        {
            KeepTenants(definitions, catalogs, documents, tenancy);
        }
    }

    /// <summary>Every register of the model.</summary>
    public IReadOnlyCollection<RegisterDefinition> Registers { get; }

    /// <summary>Every catalog of the model.</summary>
    public IReadOnlyCollection<CatalogDefinition> Catalogs { get; }

    /// <summary>Every document kind of the model.</summary>
    public IReadOnlyCollection<DocumentDefinition> Documents { get; }

    /// <summary>
    /// A reference of a field names a catalog or a document kind of the model, and nowhere else
    /// can the store check it or read what refers to an element or to a document: a class which
    /// is in neither is refused.
    /// </summary>
    /// <exception cref="InvalidOperationException">The class the reference names is neither a catalog nor a document kind of the store.</exception>
    private void RequireReferenceTarget(Type type, string of)
    {
        // A document class which is not a document kind of the store has a sentence of its own; any other class is no catalog.
        if (typeof(Document).IsAssignableFrom(type))
        {
            if (!_byDocumentType.ContainsKey(type))
            {
                throw new InvalidOperationException(
                    $"The reference of {of} is to '{type.FullName}', which is not a document kind of this store. "
                    + "Add it with Document<T>() or DocumentFrom().");
            }

            return;
        }

        if (!_byElementType.ContainsKey(type))
        {
            throw new InvalidOperationException(
                $"The reference of {of} is to '{type.FullName}', which is not a catalog of this store. "
                + "Add it with Catalog<T>() or CatalogFrom().");
        }
    }

    /// <summary>The tenancy of the store, or null when it keeps no tenants.</summary>
    public InfobaseTenancy? Tenancy { get; }

    /// <summary>
    /// The tenant is a standard column of every table: every key starts with it, and no field of
    /// a class of the model is stored in it.
    /// </summary>
    private static void KeepTenants(
        IReadOnlyCollection<RegisterDefinition> definitions,
        IReadOnlyCollection<CatalogDefinition> catalogs,
        IReadOnlyCollection<DocumentDefinition> documents,
        InfobaseTenancy tenancy)
    {
        foreach (var register in definitions)
        {
            register.TenantColumn = tenancy.ColumnName;
            var field = register.Fields.FirstOrDefault(candidate => candidate.ColumnName == tenancy.ColumnName);
            if (field is not null)
            {
                throw Taken(register.RecordType, field.PropertyName, tenancy);
            }
        }

        foreach (var catalog in catalogs)
        {
            var field = catalog.Requisites.FirstOrDefault(candidate => candidate.ColumnName == tenancy.ColumnName);
            if (field is not null)
            {
                throw Taken(catalog.ElementType, field.PropertyName, tenancy);
            }
        }

        foreach (var kind in documents)
        {
            var field = kind.Requisites.FirstOrDefault(candidate => candidate.ColumnName == tenancy.ColumnName);
            if (field is not null)
            {
                throw Taken(kind.DocumentType, field.PropertyName, tenancy);
            }
        }

        static InvalidOperationException Taken(Type type, string property, InfobaseTenancy tenancy) => new(
            $"The field '{property}' of '{type.FullName}' maps to the column '{tenancy.ColumnName}', which is the tenant of the store: "
            + "every key starts with it, and no field is stored in it.");
    }

    /// <summary>The register of a record class.</summary>
    /// <exception cref="InvalidOperationException">The class is not a register of the model.</exception>
    public RegisterDefinition Get(Type recordType) =>
        Find(recordType) ?? throw new InvalidOperationException(
            $"'{recordType.FullName}' is not a register of this store. Add it with Register<T>() or RegisterFrom().");

    /// <inheritdoc cref="Get(Type)" />
    public RegisterDefinition Get<T>()
        where T : InformationRecord => Get(typeof(T));

    /// <summary>The catalog of an element class.</summary>
    /// <exception cref="InvalidOperationException">The class is not a catalog of the model.</exception>
    public CatalogDefinition GetCatalog(Type elementType) =>
        FindCatalog(elementType) ?? throw new InvalidOperationException(
            $"'{elementType.FullName}' is not a catalog of this store. Add it with Catalog<T>() or CatalogFrom().");

    /// <inheritdoc cref="GetCatalog(Type)" />
    public CatalogDefinition GetCatalog<T>()
        where T : CatalogElement => GetCatalog(typeof(T));

    /// <summary>The document kind of a document class.</summary>
    /// <exception cref="InvalidOperationException">The class is not a document kind of the model.</exception>
    public DocumentDefinition GetDocument(Type documentType) =>
        FindDocument(documentType) ?? throw new InvalidOperationException(
            $"'{documentType.FullName}' is not a document kind of this store. Add it with Document<T>() or DocumentFrom().");

    /// <inheritdoc cref="GetDocument(Type)" />
    public DocumentDefinition GetDocument<T>()
        where T : Document => GetDocument(typeof(T));

    /// <summary>The register of a record class, or null when the class is not a register of the model.</summary>
    internal RegisterDefinition? Find(Type recordType) =>
        _byRecordType.TryGetValue(recordType, out var definition) ? definition : null;

    /// <summary>The catalog of an element class, or null when the class is not a catalog of the model.</summary>
    internal CatalogDefinition? FindCatalog(Type elementType) =>
        _byElementType.TryGetValue(elementType, out var definition) ? definition : null;

    /// <summary>The document kind of a document class, or null when the class is not a document kind of the model.</summary>
    internal DocumentDefinition? FindDocument(Type documentType) =>
        _byDocumentType.TryGetValue(documentType, out var definition) ? definition : null;

    /// <summary>
    /// The class of the model behind a type of rows: its register when it is a record class, its
    /// catalog when it is an element class, its document kind when it is a document class, or
    /// null for a class of the application.
    /// </summary>
    internal IMappedType? Mapped(Type type) => Find(type) ?? (IMappedType?)FindCatalog(type) ?? FindDocument(type);

    /// <summary>The catalog or the document kind of a class of the model, which one row of it needs, or null for any other class.</summary>
    internal IObjectType? FindObject(Type type) => FindCatalog(type) ?? (IObjectType?)FindDocument(type);

    /// <summary>
    /// The catalog or the document kind of a class of the model, which a reader, a query or a
    /// write of one row of it needs.
    /// </summary>
    /// <exception cref="InvalidOperationException">The class is neither an element class of a catalog nor a document class of a document kind of the model.</exception>
    internal IObjectType ObjectType(Type type) => FindObject(type) ?? throw NotAnObject(type);

    /// <summary>
    /// The refusal of a class which is neither an element class of a catalog nor a document class
    /// of a document kind of the model, which a reader, a query or a write of one row needs.
    /// </summary>
    internal static InvalidOperationException NotAnObject(Type type) => new(
        $"'{type.FullName}' is not a catalog of this store, nor a document kind. Add it with Catalog<T>() or Document<T>().");

    /// <summary>
    /// The catalog or the document kind a reference names: the table whose rows tell whether
    /// what it names is stored, and which holds what refers to it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The class is neither an element class of a catalog nor a document class of a document kind of the model.</exception>
    internal IObjectType ReferenceTarget(Type type) =>
        FindObject(type) ?? throw new InvalidOperationException(
            $"The reference is to '{type.FullName}', which is not a catalog of this store, nor a document kind. "
            + "Add it with Catalog<T>() or Document<T>().");

    /// <summary>The register of a record class, checked to be of the given kind.</summary>
    internal RegisterDefinition Get(Type recordType, RegisterKind kind)
    {
        var definition = Get(recordType);
        if (definition.Kind != kind)
        {
            throw new InvalidOperationException(
                $"'{recordType.FullName}' is a register of kind {definition.Kind}; the operation needs kind {kind}.");
        }

        return definition;
    }
}
