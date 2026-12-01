using System.Reflection;
using Infobase.Catalogs;

namespace Infobase;

public sealed partial class InfobaseStoreOptions
{
    /// <summary>Adds the catalog of an element class marked with its catalog attribute.</summary>
    public InfobaseStoreOptions Catalog<T>()
        where T : CatalogElement
    {
        _model.Catalog<T>();
        return this;
    }

    /// <summary>Adds the catalog of an element class marked with <see cref="CatalogAttribute"/>.</summary>
    public InfobaseStoreOptions Catalog(Type elementType)
    {
        _model.Catalog(elementType);
        return this;
    }

    /// <summary>Adds every marked element class of an assembly.</summary>
    public InfobaseStoreOptions CatalogFrom(Assembly assembly)
    {
        _model.CatalogFrom(assembly);
        return this;
    }
}
