using System.Reflection;
using Infobase.Documents;

namespace Infobase;

public sealed partial class InfobaseStoreOptions
{
    /// <summary>Adds the document kind of a document class marked with its document attribute.</summary>
    public InfobaseStoreOptions Document<T>()
        where T : Document
    {
        _model.Document<T>();
        return this;
    }

    /// <summary>Adds the document kind of a document class marked with <see cref="DocumentAttribute"/>.</summary>
    public InfobaseStoreOptions Document(Type documentType)
    {
        _model.Document(documentType);
        return this;
    }

    /// <summary>Adds every marked document class of an assembly.</summary>
    public InfobaseStoreOptions DocumentFrom(Assembly assembly)
    {
        _model.DocumentFrom(assembly);
        return this;
    }
}
