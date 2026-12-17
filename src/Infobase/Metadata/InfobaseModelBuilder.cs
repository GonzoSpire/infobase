using System.Reflection;
using Infobase.Catalogs;
using Infobase.Documents;
using Infobase.Registers;

namespace Infobase.Metadata;

/// <summary>Collects the registers, the catalogs and the document kinds of a store.</summary>
public sealed class InfobaseModelBuilder
{
    private readonly List<RegisterDefinition> _registers = [];
    private readonly List<CatalogDefinition> _catalogs = [];
    private readonly List<DocumentDefinition> _documents = [];

    /// <summary>Adds the register of a record class marked with its register attribute.</summary>
    public InfobaseModelBuilder Register<T>()
        where T : InformationRecord => Register(typeof(T));

    /// <summary>Adds the register of a record class marked with
    /// <see cref="InformationRegisterAttribute"/> or <see cref="AccumulationRegisterAttribute"/>.
    /// </summary>
    public InfobaseModelBuilder Register(Type recordType)
    {
        _registers.Add(RegisterTypeInspector.Inspect(recordType));
        return this;
    }

    /// <summary>Adds every marked record class of an assembly.</summary>
    public InfobaseModelBuilder RegisterFrom(Assembly assembly)
    {
        foreach (var type in assembly.GetTypes().Where(IsRegister).OrderBy(type => type.FullName ?? string.Empty, StringComparer.Ordinal))
        {
            Register(type);
        }

        return this;
    }

    /// <summary>Adds the catalog of an element class marked with its catalog attribute.</summary>
    public InfobaseModelBuilder Catalog<T>()
        where T : CatalogElement => Catalog(typeof(T));

    /// <summary>Adds the catalog of an element class marked with <see cref="CatalogAttribute"/>.</summary>
    public InfobaseModelBuilder Catalog(Type elementType)
    {
        _catalogs.Add(CatalogTypeInspector.Inspect(elementType));
        return this;
    }

    /// <summary>Adds every marked element class of an assembly.</summary>
    public InfobaseModelBuilder CatalogFrom(Assembly assembly)
    {
        foreach (var type in assembly.GetTypes().Where(IsCatalog).OrderBy(type => type.FullName ?? string.Empty, StringComparer.Ordinal))
        {
            Catalog(type);
        }

        return this;
    }

    /// <summary>Adds the document kind of a document class marked with its document attribute.</summary>
    public InfobaseModelBuilder Document<T>()
        where T : Document => Document(typeof(T));

    /// <summary>Adds the document kind of a document class marked with <see cref="DocumentAttribute"/>.</summary>
    public InfobaseModelBuilder Document(Type documentType)
    {
        _documents.Add(DocumentTypeInspector.Inspect(documentType));
        return this;
    }

    /// <summary>Adds every marked document class of an assembly.</summary>
    public InfobaseModelBuilder DocumentFrom(Assembly assembly)
    {
        foreach (var type in assembly.GetTypes().Where(IsDocument).OrderBy(type => type.FullName ?? string.Empty, StringComparer.Ordinal))
        {
            Document(type);
        }

        return this;
    }

    internal InfobaseModel Build(InfobaseTenancy? tenancy) => new(_registers, _catalogs, _documents, tenancy);

    private static bool IsRegister(Type type) =>
        type.IsClass && !type.IsAbstract
            && (type.IsDefined(typeof(InformationRegisterAttribute), inherit: false)
                || type.IsDefined(typeof(AccumulationRegisterAttribute), inherit: false));

    private static bool IsCatalog(Type type) =>
        type.IsClass && !type.IsAbstract && type.IsDefined(typeof(CatalogAttribute), inherit: false);

    private static bool IsDocument(Type type) =>
        type.IsClass && !type.IsAbstract && type.IsDefined(typeof(DocumentAttribute), inherit: false);
}
