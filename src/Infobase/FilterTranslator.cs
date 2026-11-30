using System.Collections;
using System.Linq.Expressions;
using Infobase.Registers;

namespace Infobase;

/// <summary>
/// Translates a condition over the fields of a record into SQL: comparisons, AND, OR, NOT,
/// arithmetic, comparisons with null, <c>Contains</c> of a list or an array, <c>Contains</c>,
/// <c>StartsWith</c> and <c>EndsWith</c> of a string and <c>Equals</c>. Values become parameters.
/// </summary>
internal static class FilterTranslator
{
    /// <summary>Appends the condition in parentheses to the SQL.</summary>
    public static void Append(SqlText sql, RegisterDefinition register, LambdaExpression filter) =>
        new Visitor(sql, register, filter.Parameters[0]).Visit(filter.Body);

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

    private sealed class Visitor(SqlText sql, RegisterDefinition register, ParameterExpression parameter) : ExpressionVisitor
    {
        private SqlText Sql { get; } = sql;

        private RegisterDefinition Register { get; } = register;

        private ParameterExpression Parameter { get; } = parameter;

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
                    throw new NotSupportedException($"The operator {node.NodeType} is not supported in a condition of a register: {node}.");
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
                    throw new NotSupportedException($"The operator {node.NodeType} is not supported in a condition of a register: {node}.");
            }
        }

        protected override Expression VisitMember(MemberExpression node)
        {
            if (node.Expression == Parameter)
            {
                AppendColumn(node.Member.Name);
            }
            else if (ReferencesParameter(node))
            {
                throw new NotSupportedException($"Only the fields of the record itself can be used in a condition of a register: {node}.");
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
                    throw new NotSupportedException($"Contains needs a field of the record as its item: {node}.");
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

            throw new NotSupportedException($"The method '{node.Method.Name}' is not supported in a condition of a register: {node}.");
        }

        protected override Expression VisitParameter(ParameterExpression node) =>
            throw new NotSupportedException($"The record itself is not a condition: compare its fields, like x => x.Warehouse == id.");

        protected override Expression VisitConditional(ConditionalExpression node) =>
            throw new NotSupportedException($"A conditional operator is not supported in a condition of a register: {node}.");

        protected override Expression VisitNew(NewExpression node) =>
            throw new NotSupportedException($"An object constructor is not supported in a condition of a register: {node}.");

        protected override Expression VisitNewArray(NewArrayExpression node) =>
            throw new NotSupportedException($"An array constructor is not supported in a condition of a register: {node}.");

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

        private void AppendColumn(string propertyName)
        {
            var column = propertyName switch
            {
                nameof(InformationRecord.Period) when Register.IsPeriodic => "period",
                nameof(InformationRecord.Recorder) when Register.HasRecorder => "recorder",
                nameof(InformationRecord.LineNumber) when Register.HasRecorder => "line_number",
                nameof(AccumulationRecord.Movement) when Register.HasMovement => "movement",
                _ => Register.Fields.FirstOrDefault(field => field.PropertyName == propertyName)?.ColumnName
                    ?? throw new NotSupportedException(
                        $"'{propertyName}' is not a stored field of the register '{Register.Name}' and cannot be used in its condition."),
            };
            Sql.Append(Naming.Quote(column));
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
