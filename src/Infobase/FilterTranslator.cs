using System.Collections;
using System.Linq.Expressions;
using Infobase.Catalogs;
using Infobase.Documents;
using Infobase.Registers;

namespace Infobase;

/// <summary>
/// Translates a condition over the fields of a record, of an element or of a document into SQL:
/// comparisons, AND, OR, NOT, arithmetic, comparisons with null, <c>Contains</c> of a list or an
/// array, <c>Contains</c>, <c>StartsWith</c> and <c>EndsWith</c> of a string and <c>Equals</c>.
/// Values become parameters. A condition over the columns a statement answers is translated the
/// same way, a grouping of a virtual table becomes the dimensions it names, and a key of an
/// order over a catalog or a document kind the column it names.
/// </summary>
internal static class FilterTranslator
{
    private const string RecordExample = "x => x.Warehouse == id";

    private const string ElementExample = "x => x.Description == name";

    private const string DocumentExample = "x => x.Number == number";

    // A key of an order names one field alone, which the example of a condition does not.
    private const string ElementOrderExample = "x => x.Code";

    private const string DocumentOrderExample = "x => x.Number";

    /// <summary>Appends the condition over the fields of a record to the SQL, in parentheses.</summary>
    public static void Append(SqlText sql, RegisterDefinition register, LambdaExpression filter) =>
        Append(sql, propertyName => Naming.Quote(StoredColumn(register, propertyName)), "a register", "record", RecordExample, filter);

    /// <summary>Appends the condition over the fields of an element to the SQL, in parentheses.</summary>
    internal static void Append(SqlText sql, CatalogDefinition catalog, LambdaExpression filter) =>
        Append(sql, propertyName => Naming.Quote(StoredColumn(catalog, propertyName)), "a catalog", "element", ElementExample, filter);

    /// <summary>Appends the condition over the fields of a document to the SQL, in parentheses.</summary>
    internal static void Append(SqlText sql, DocumentDefinition kind, LambdaExpression filter) =>
        Append(sql, propertyName => Naming.Quote(StoredColumn(kind, propertyName)), "a document kind", "document", DocumentExample, filter);

    /// <summary>Appends the condition over the fields of an element or of a document to the SQL, in parentheses.</summary>
    internal static void Append(SqlText sql, IObjectType type, LambdaExpression filter)
    {
        switch (type)
        {
            case CatalogDefinition catalog:
                Append(sql, catalog, filter);
                break;
            case DocumentDefinition kind:
                Append(sql, kind, filter);
                break;
            default:
                throw new NotSupportedException($"A condition cannot be translated for '{type.ClrType.FullName}'.");
        }
    }

    private static void Append(
        SqlText sql,
        Func<string, string> column,
        string of,
        string noun,
        string example,
        LambdaExpression filter) =>
        new Visitor(sql, filter.Parameters[0], column, of, noun, example).Visit(filter.Body);

    /// <summary>
    /// Appends a condition over the columns a statement answers, in parentheses. A property of a
    /// record class is the column of its field, as a reader fills it; a property of any other
    /// class is the column of the snake_case form of its name. A property without a column among
    /// those of the statement is rejected.
    /// </summary>
    /// <param name="sql">The SQL of the statement; its parameters come first.</param>
    /// <param name="register">The register whose records the statement reads.</param>
    /// <param name="row">The register of the class of the rows, when it is a record class; null for a row class.</param>
    /// <param name="columns">The columns of the statement, each with the expression its last SELECT calculates it by.</param>
    /// <param name="of">What the statement answers, for its message: "balance".</param>
    /// <param name="condition">The condition over the columns.</param>
    internal static void AppendOverColumns(
        SqlText sql,
        RegisterDefinition register,
        RegisterDefinition? row,
        IReadOnlyList<(string Column, string Expression)> columns,
        string of,
        LambdaExpression condition) =>
        new Visitor(sql, condition.Parameters[0], propertyName => OutputColumn(register, row, columns, of, propertyName),
            "a register", "record", RecordExample).Visit(condition.Body);

    /// <summary>
    /// Whether a condition speaks of the dimensions of the record alone. Such a condition selects
    /// whole combinations of dimensions, so the totals of a register answer it as well as its records.
    /// </summary>
    internal static bool IsOverDimensions(RegisterDefinition register, LambdaExpression filter)
    {
        var detector = new DimensionDetector(register, filter.Parameters[0]);
        detector.Visit(filter.Body);
        return detector.OnlyDimensions;
    }

    /// <summary>
    /// The dimensions a grouping names, in their order: a dimension of the record,
    /// <c>x => x.Warehouse</c>, or an object of dimensions, <c>x => new { x.Warehouse, x.Kind }</c>.
    /// An object without a member names none: the rows are the totals of the whole register.
    /// </summary>
    /// <exception cref="NotSupportedException">
    /// The grouping is anything else, names a property that is not a dimension, or names a dimension twice.
    /// </exception>
    internal static List<RegisterField> Dimensions(RegisterDefinition register, LambdaExpression grouping)
    {
        const string only = "Only a dimension of the record, or an object of dimensions, can group the rows of a virtual table";
        IEnumerable<Expression> members = WithoutConversion(grouping.Body) switch
        {
            MemberExpression member => [member],
            NewExpression construction => construction.Arguments,
            var other => throw new NotSupportedException($"{only}: {other}."),
        };

        var dimensions = new List<RegisterField>();
        foreach (var member in members)
        {
            if (WithoutConversion(member) is not MemberExpression { Expression: var owner } property || owner != grouping.Parameters[0])
            {
                throw new NotSupportedException($"{only}: {member}.");
            }

            var name = property.Member.Name;
            var dimension = register.Dimensions.FirstOrDefault(field => field.PropertyName == name)
                ?? throw new NotSupportedException(
                    $"'{name}' is not a dimension of the register '{register.Name}': a virtual table is grouped by dimensions alone.");
            if (dimensions.Contains(dimension))
            {
                throw new NotSupportedException($"The dimension '{name}' of the register '{register.Name}' is named twice in its grouping.");
            }

            dimensions.Add(dimension);
        }

        return dimensions;
    }

    /// <summary>The column that stores a property of a record: a standard one, or a field.</summary>
    private static string StoredColumn(RegisterDefinition register, string propertyName) =>
        propertyName switch
        {
            nameof(InformationRecord.Period) when register.IsPeriodic => "period",
            nameof(InformationRecord.Recorder) when register.HasRecorder => "recorder",
            nameof(InformationRecord.LineNumber) when register.HasRecorder => "line_number",
            nameof(AccumulationRecord.Movement) when register.HasMovement => "movement",
            _ => register.Fields.FirstOrDefault(field => field.PropertyName == propertyName)?.ColumnName
                ?? throw new NotSupportedException(
                    $"'{propertyName}' is not a stored field of the register '{register.Name}' and cannot be used in its condition."),
        };

    /// <summary>The column that stores a property of an element: a standard one, or a requisite.</summary>
    private static string StoredColumn(CatalogDefinition catalog, string propertyName, string usedIn = "condition") =>
        propertyName switch
        {
            nameof(CatalogElement.Id) => "id",
            nameof(CatalogElement.Code) when catalog.HasCode => "code",
            nameof(CatalogElement.Description) when catalog.HasDescription => "description",
            nameof(CatalogElement.Parent) when catalog.IsHierarchical => "parent",
            nameof(CatalogElement.IsGroup) when catalog.HasGroups => "is_group",
            nameof(CatalogElement.Owner) when catalog.IsOwned => "owner",
            nameof(CatalogElement.DeletionMark) => "deletion_mark",
            nameof(CatalogElement.Predefined) when catalog.HasPredefined => "predefined",
            _ => catalog.Requisites.FirstOrDefault(field => field.PropertyName == propertyName)?.ColumnName
                ?? throw new NotSupportedException(
                    $"'{propertyName}' is not a stored field of the catalog '{catalog.Name}' and cannot be used in its {usedIn}."),
        };

    /// <summary>The column that stores a property of a document: a standard one, or a requisite.</summary>
    private static string StoredColumn(DocumentDefinition kind, string propertyName, string usedIn = "condition") =>
        propertyName switch
        {
            nameof(Document.Id) => "id",
            nameof(Document.Number) when kind.HasNumbers => "number",
            nameof(Document.Date) => "date",
            nameof(Document.Posted) => "posted",
            nameof(Document.DeletionMark) => "deletion_mark",
            _ => kind.Requisites.FirstOrDefault(field => field.PropertyName == propertyName)?.ColumnName
                ?? throw new NotSupportedException(
                    $"'{propertyName}' is not a stored field of the document kind '{kind.Name}' and cannot be used in its {usedIn}."),
        };

    /// <summary>
    /// The quoted column that stores the field an order of the elements of a catalog names,
    /// <c>x => x.Code</c>.
    /// </summary>
    /// <exception cref="NotSupportedException">The key is anything else, or names a property that is not a stored field.</exception>
    internal static string OrderColumn(CatalogDefinition catalog, LambdaExpression key) =>
        OrderColumn(propertyName => StoredColumn(catalog, propertyName, "order"), "element", "catalog", ElementOrderExample, key);

    /// <summary>
    /// The quoted column that stores the field an order of the documents of a document kind
    /// names, <c>x => x.Number</c>.
    /// </summary>
    /// <exception cref="NotSupportedException">The key is anything else, or names a property that is not a stored field.</exception>
    internal static string OrderColumn(DocumentDefinition kind, LambdaExpression key) =>
        OrderColumn(propertyName => StoredColumn(kind, propertyName, "order"), "document", "document kind", DocumentOrderExample, key);

    /// <summary>The quoted column that stores the field an order names, over a catalog or over a document kind.</summary>
    /// <exception cref="NotSupportedException">The key is anything else, or names a property that is not a stored field.</exception>
    internal static string OrderColumn(IObjectType type, LambdaExpression key) => type switch
    {
        CatalogDefinition catalog => OrderColumn(catalog, key),
        DocumentDefinition kind => OrderColumn(kind, key),
        _ => throw new NotSupportedException($"An order cannot be translated for '{type.ClrType.FullName}'."),
    };

    private static string OrderColumn(Func<string, string> column, string noun, string typeName, string example, LambdaExpression key)
    {
        var body = WithoutConversion(key.Body);
        if (body is not MemberExpression { Expression: var owner } member || owner != key.Parameters[0])
        {
            throw new NotSupportedException(
                $"Only a stored field of the {noun} itself can order the {noun}s of a {typeName}, like {example}: {body}.");
        }

        return Naming.Quote(column(member.Member.Name));
    }

    /// <summary>
    /// The expression of a column of a statement as a property names it. A record class speaks of
    /// the columns of its register, whatever its properties are called; a row class, of the column
    /// of its name: as a reader fills the one and the other. A column calculated by an expression
    /// is parenthesized, as a comparison needs it whole.
    /// </summary>
    private static string OutputColumn(
        RegisterDefinition register,
        RegisterDefinition? row,
        IReadOnlyList<(string Column, string Expression)> columns,
        string of,
        string propertyName)
    {
        var column = row is null ? Naming.SnakeCase(propertyName) : StoredColumn(row, propertyName);
        foreach (var candidate in columns)
        {
            if (candidate.Column == column)
            {
                return candidate.Expression.Contains(' ') ? $"({candidate.Expression})" : candidate.Expression;
            }
        }

        var names = string.Join(", ", columns.Select(candidate => $"'{candidate.Column}'"));
        throw new NotSupportedException(
            $"'{propertyName}' is not a column of the {of} of the register '{register.Name}': its columns are {names}.");
    }

    // A value typed as an object carries a conversion to it: the expression under the conversion is what was written.
    private static Expression WithoutConversion(Expression expression) =>
        expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } conversion
            ? conversion.Operand
            : expression;

    // What a condition speaks of stands in its messages: a record of a register, or an element of a catalog.
    private sealed class Visitor(
        SqlText sql,
        ParameterExpression parameter,
        Func<string, string> column,
        string of,
        string noun,
        string example) : ExpressionVisitor
    {
        private SqlText Sql { get; } = sql;

        private ParameterExpression Parameter { get; } = parameter;

        private Func<string, string> Column { get; } = column;

        private string Of { get; } = of;

        private string Noun { get; } = noun;

        private string Example { get; } = example;

        protected override Expression VisitBinary(BinaryExpression node)
        {
            switch (node.NodeType)
            {
                case ExpressionType.AndAlso:
                    return Write(node, node.Left, " AND ", node.Right);
                case ExpressionType.OrElse:
                    return Write(node, node.Left, " OR ", node.Right);
                case ExpressionType.Equal:
                    return Compare(node, node.Left, " = ", node.Right);
                case ExpressionType.NotEqual:
                    return Compare(node, node.Left, " <> ", node.Right);
                case ExpressionType.LessThan:
                    return Write(node, node.Left, " < ", node.Right);
                case ExpressionType.LessThanOrEqual:
                    return Write(node, node.Left, " <= ", node.Right);
                case ExpressionType.GreaterThan:
                    return Write(node, node.Left, " > ", node.Right);
                case ExpressionType.GreaterThanOrEqual:
                    return Write(node, node.Left, " >= ", node.Right);
                case ExpressionType.Add:
                    return Write(node, node.Left, " + ", node.Right);
                case ExpressionType.Subtract:
                    return Write(node, node.Left, " - ", node.Right);
                case ExpressionType.Multiply:
                    return Write(node, node.Left, " * ", node.Right);
                case ExpressionType.Divide:
                    return Write(node, node.Left, " / ", node.Right);
                default:
                    throw new NotSupportedException($"The operator {node.NodeType} is not supported in a condition of {Of}: {node}.");
            }
        }

        protected override Expression VisitUnary(UnaryExpression node)
        {
            switch (node.NodeType)
            {
                case ExpressionType.Not:
                    Sql.Append("NOT (");
                    Visit(node.Operand);
                    Sql.Append(')');
                    return node;
                case ExpressionType.Negate or ExpressionType.NegateChecked:
                    Sql.Append("-(");
                    Visit(node.Operand);
                    Sql.Append(')');
                    return node;
                case ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs:
                    // A converted value goes to SQL as one value; a converted column is the column.
                    if (!ReferencesParameter(node))
                    {
                        Sql.Append(Sql.Param(Evaluate(node)));
                        return node;
                    }

                    return base.VisitUnary(node);
                default:
                    throw new NotSupportedException($"The operator {node.NodeType} is not supported in a condition of {Of}: {node}.");
            }
        }

        protected override Expression VisitMember(MemberExpression node)
        {
            if (node.Expression == Parameter)
            {
                Sql.Append(Column(node.Member.Name));
            }
            else if (ReferencesParameter(node))
            {
                throw new NotSupportedException($"Only the fields of the {Noun} itself can be used in a condition of {Of}: {node}.");
            }
            else
            {
                // A variable or a member of the closure: its value is a parameter.
                Sql.Append(Sql.Param(Evaluate(node)));
            }

            return node;
        }

        protected override Expression VisitConstant(ConstantExpression node)
        {
            Sql.Append(Sql.Param(node.Value));
            return node;
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            var source = ContainsSource(node);
            if (source is not null)
            {
                var item = node.Object is null ? node.Arguments[1] : node.Arguments[0];
                if (!ReferencesParameter(item))
                {
                    throw new NotSupportedException($"Contains needs a field of the {Noun} as its item: {node}.");
                }

                // An empty list matches nothing, as NULL in IN never does.
                var values = ((IEnumerable)Evaluate(source)!).Cast<object?>().Select(Sql.Param).ToList();
                Sql.Append('(');
                Visit(item);
                Sql.Append(" IN (").Append(string.Join(", ", values.Count > 0 ? values : [Sql.Param(null)])).Append("))");
                return node;
            }

            var pattern = StringPattern(node);
            if (pattern is not null)
            {
                Sql.Append('(');
                Visit(node.Object!);
                Sql.Append(" LIKE ").Append(Sql.Param(pattern)).Append(" ESCAPE '\\')");
                return node;
            }

            if (node.Method.Name == "Equals" && node.Arguments.Count == (node.Object is null ? 2 : 1))
            {
                var left = node.Object ?? node.Arguments[0];
                var right = node.Object is null ? node.Arguments[1] : node.Arguments[0];
                return Compare(node, left, " = ", right);
            }

            throw new NotSupportedException($"The method '{node.Method.Name}' is not supported in a condition of {Of}: {node}.");
        }

        protected override Expression VisitParameter(ParameterExpression node) =>
            throw new NotSupportedException($"The {Noun} itself is not a condition: compare its fields, like {Example}.");

        protected override Expression VisitConditional(ConditionalExpression node) =>
            throw new NotSupportedException($"A conditional operator is not supported in a condition of {Of}: {node}.");

        protected override Expression VisitNew(NewExpression node) =>
            throw new NotSupportedException($"An object constructor is not supported in a condition of {Of}: {node}.");

        protected override Expression VisitNewArray(NewArrayExpression node) =>
            throw new NotSupportedException($"An array constructor is not supported in a condition of {Of}: {node}.");

        private Expression Write(Expression node, Expression left, string op, Expression right)
        {
            Sql.Append('(');
            Visit(left);
            Sql.Append(op);
            Visit(right);
            Sql.Append(')');
            return node;
        }

        private Expression Compare(Expression node, Expression left, string op, Expression right)
        {
            var leftIsColumn = ReferencesParameter(left);
            var rightIsColumn = ReferencesParameter(right);
            if (leftIsColumn == rightIsColumn)
            {
                return Write(node, left, op, right);
            }

            var column = leftIsColumn ? left : right;
            var value = Evaluate(leftIsColumn ? right : left);
            Sql.Append('(');
            Visit(column);
            // NULL in SQL never equals anything: a comparison with null is a test for null.
            Sql.Append(value is null ? (op == " = " ? " IS NULL" : " IS NOT NULL") : op + Sql.Param(value));
            Sql.Append(')');
            return node;
        }

        private static Expression? ContainsSource(MethodCallExpression node)
        {
            // Either the Contains of the collection itself, or a static one with the collection first:
            // Enumerable.Contains, or MemoryExtensions.Contains over a span of the collection.
            var source = node.Method.Name != "Contains" ? null
                : node.Object is not null && node.Arguments.Count == 1 ? node.Object
                : node.Arguments.Count == 2 ? node.Arguments[0]
                : null;
            // The compiler may wrap the collection in a span, by a conversion or an op_Implicit call:
            // the collection under it is what gets evaluated.
            while (true)
            {
                if (source is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } conversion)
                {
                    source = conversion.Operand;
                }
                else if (source is MethodCallExpression { Method.Name: "op_Implicit" } widening)
                {
                    source = widening.Object ?? widening.Arguments[0];
                }
                else
                {
                    break;
                }
            }

            return source is not null && IsCollection(source.Type) ? source : null;
        }

        private string? StringPattern(MethodCallExpression node)
        {
            if (node.Object is null
                || node.Object.Type != typeof(string)
                || !ReferencesParameter(node.Object)
                || node.Arguments.Count != 1
                || node.Method.DeclaringType != typeof(string)
                || ReferencesParameter(node.Arguments[0])
                || Evaluate(node.Arguments[0]) is not string value)
            {
                return null;
            }

            var escaped = value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
            return node.Method.Name switch
            {
                "Contains" => $"%{escaped}%",
                "StartsWith" => $"{escaped}%",
                "EndsWith" => $"%{escaped}",
                _ => null,
            };
        }

        private bool ReferencesParameter(Expression expression)
        {
            var detector = new ParameterDetector(Parameter);
            detector.Visit(expression);
            return detector.Found;
        }

        private static bool IsCollection(Type type) => type != typeof(string) && typeof(IEnumerable).IsAssignableFrom(type);

        private static object? Evaluate(Expression expression) =>
            expression is ConstantExpression constant ? constant.Value : Expression.Lambda(expression).Compile().DynamicInvoke();
    }

    private sealed class DimensionDetector(RegisterDefinition register, ParameterExpression parameter) : ExpressionVisitor
    {
        public bool OnlyDimensions { get; private set; } = true;

        protected override Expression VisitMember(MemberExpression node)
        {
            // A member of the record that is not a dimension: a resource, a requisite or a standard column.
            if (node.Expression == parameter && !register.Dimensions.Any(field => field.PropertyName == node.Member.Name))
            {
                OnlyDimensions = false;
            }

            return base.VisitMember(node);
        }
    }

    private sealed class ParameterDetector(ParameterExpression parameter) : ExpressionVisitor
    {
        public bool Found { get; private set; }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            if (node == parameter)
            {
                Found = true;
            }

            return node;
        }
    }
}
