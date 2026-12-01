using System.Reflection;
using Infobase.Metadata;
using Infobase.Registers;

namespace Infobase;

public sealed partial class InfobaseStoreOptions
{
    /// <summary>Adds the register of a record class marked with its register attribute.</summary>
    public InfobaseStoreOptions Register<T>()
        where T : InformationRecord
    {
        _model.Register<T>();
        return this;
    }

    /// <summary>Adds the register of a record class marked with its register attribute.</summary>
    public InfobaseStoreOptions Register(Type recordType)
    {
        _model.Register(recordType);
        return this;
    }

    /// <summary>Adds every marked record class of an assembly.</summary>
    public InfobaseStoreOptions RegisterFrom(Assembly assembly)
    {
        _model.RegisterFrom(assembly);
        return this;
    }
}
