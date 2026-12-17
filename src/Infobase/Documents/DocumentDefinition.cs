using System.Reflection;
using Infobase.Registers;

namespace Infobase.Documents;

/// <summary>
/// One document kind of a model: its document class, its table, its requisites and the rules of
/// its documents: the numbers and their periods, and the registers its documents write.
/// </summary>
public sealed class DocumentDefinition : IObjectType
{
    private IReadOnlyList<(string PropertyName, string ColumnName, PropertyInfo Property)>? _mappedProperties;

    internal DocumentDefinition(
        Type documentType,
        string name,
        int numberLength,
        NumberPeriodicity numberPeriodicity,
        IReadOnlyList<DocumentField> requisites)
    {
        DocumentType = documentType;
        Name = name;
        NumberLength = numberLength;
        NumberPeriodicity = numberPeriodicity;
        Requisites = requisites;

        var columns = new List<string> { "id" };
        if (HasNumbers)
        {
            columns.Add("number");
        }

        // The start of the period of the number, which the numbers are unique by: it stands on the tables of the kinds with periodic numbers alone.
        if (HasPeriodicNumbers)
        {
            columns.Add("number_period");
        }

        columns.Add("date");
        columns.Add("posted");
        columns.Add("deletion_mark");
        Columns = [.. columns, .. requisites.Select(field => field.ColumnName)];
    }

    /// <summary>Class of the documents of the document kind.</summary>
    public Type DocumentType { get; }

    /// <summary>Name of the document kind, which is also the name of its table in the schema <c>doc</c>.</summary>
    public string Name { get; }

    /// <summary>Maximum length of the number of a document. Zero: the document kind has no numbers.</summary>
    public int NumberLength { get; }

    /// <summary>The period within which the numbers of the documents are unique and numbered.</summary>
    public NumberPeriodicity NumberPeriodicity { get; }

    /// <summary>Whether the document kind has numbers.</summary>
    public bool HasNumbers => NumberLength > 0;

    /// <summary>Whether the numbers of the document kind are unique and numbered within a period of the date, and not across the whole kind.</summary>
    public bool HasPeriodicNumbers => HasNumbers && NumberPeriodicity != NumberPeriodicity.NonPeriodic;

    /// <summary>Requisites: the data of a document beyond its standard attributes.</summary>
    public IReadOnlyList<DocumentField> Requisites { get; }

    /// <summary>
    /// The registers which declare the document kind among their recorders: those a posting
    /// writes, and those an unposting, a delete and a deletion mark take the movements of the
    /// document from. The model sets it when the store is built.
    /// </summary>
    public IReadOnlyList<RegisterDefinition> Registers { get; internal set; } = [];

    /// <summary>
    /// The columns every statement selects or inserts: the standard ones the document kind
    /// stores, then the requisites.
    /// </summary>
    public IReadOnlyList<string> Columns { get; }

    /// <summary>The table quoted for SQL, for example <c>"doc"."sales"</c>.</summary>
    public string QuotedTableName => $"{Naming.Quote("doc")}.{Naming.Quote(Name)}";

    string IObjectType.TypeName => "document kind";

    string IObjectType.Noun => "document";

    // Documents stand on the axis of time: the date orders them, and the id ends a tie, so that no tie repeats or loses a row between two pages.
    string IObjectType.Order => "\"date\", \"id\"";

    Type IMappedType.ClrType => DocumentType;

    // The version is no column of the table: the readers answer the version of the row under the name "version".
    private static readonly PropertyInfo VersionProperty = typeof(Document).GetProperty(nameof(Document.Version))!;

    IReadOnlyList<(string PropertyName, string ColumnName, PropertyInfo Property)> IMappedType.MappedProperties =>
        _mappedProperties ??=
        [
            (nameof(Document.Version), "version", VersionProperty),
            .. Requisites.Select(stored => (stored.PropertyName, stored.ColumnName, stored.Property)),
        ];
}
