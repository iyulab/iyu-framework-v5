using System.Linq.Expressions;
using System.Reflection;

namespace Iyu.ML.EntityFrameworkCore;

/// <summary>
/// Turns a column's expression into the stored values it reads and a function that computes the column from them. The database
/// selects the stored values alone; the calculation always runs here, so a row read for training and a row made for a
/// prediction pass through the same code on every database engine.
/// </summary>
/// <remarks>
/// <para>
/// The rules differ from C# in three places, all towards "no value" instead of a wrong one or a failed export. An operation on a
/// missing value gives a missing value, so <c>o.Machine.Age + 1</c> of an order without a machine is empty rather than an error;
/// only <c>??</c>, a comparison with <c>null</c> and <c>HasValue</c> look at whether a value is there. A division by zero, and a result that is
/// not a finite number, are missing. Integer arithmetic that does not fit its type fails instead of wrapping around.
/// </para>
/// <para>
/// A part C# would not evaluate is not evaluated here: the branch not taken, and the right side of <c>&amp;&amp;</c> and <c>||</c>
/// when the left one decides, cannot make the result missing.
/// </para>
/// </remarks>
internal sealed class ColumnCalculation
{
    private static readonly HashSet<string> DateParts =
    [
        "Year", "Month", "Day", "Hour", "Minute", "Second", "DayOfWeek", "DayOfYear", "Date", "TimeOfDay", "DayNumber",
        "Days", "Hours", "Minutes", "Seconds", "TotalDays", "TotalHours", "TotalMinutes", "TotalSeconds", "TotalMilliseconds",
    ];

    private static readonly HashSet<Type> DateTypes =
        [typeof(DateTime), typeof(DateTimeOffset), typeof(DateOnly), typeof(TimeOnly), typeof(TimeSpan)];

    private static readonly HashSet<Type> Numbers =
    [
        typeof(sbyte), typeof(byte), typeof(short), typeof(ushort), typeof(int), typeof(uint), typeof(long), typeof(ulong),
        typeof(float), typeof(double), typeof(decimal),
    ];

    private readonly ParameterExpression _root;
    private readonly ParameterExpression _values = Expression.Parameter(typeof(object?[]), "values");
    private readonly List<EFPropertyPath> _reads = [];

    private ColumnCalculation(ParameterExpression root) => _root = root;

    /// <summary>The stored values the column reads, in the order <see cref="Compute"/> takes them.</summary>
    public IReadOnlyList<EFPropertyPath> Reads => _reads;

    /// <summary>The column's value from the stored ones.</summary>
    public Func<object?[], object?> Compute { get; private set; } = null!;

    /// <summary>Whether the column is one stored value, unchanged.</summary>
    public bool IsStoredValue { get; private set; }

    /// <summary>Whether a type, or its nullable form, is one of the numbers a calculation adds and multiplies.</summary>
    public static bool IsArithmetic(Type type) => Numbers.Contains(Plain(type));

    /// <exception cref="ArgumentException">The expression reads or computes in a way that is not allowed in a column.</exception>
    public static ColumnCalculation Of(LambdaExpression column)
    {
        var calculation = new ColumnCalculation(column.Parameters[0]);
        var body = WithoutBoxing(column.Body);
        if (EFPropertyPath.Of(body, calculation._root) is { } path && path.Expression == body)
        {
            calculation._reads.Add(path);
            calculation.IsStoredValue = true;
            calculation.Compute = values => values[0];
            return calculation;
        }

        var result = calculation.Lower(body);
        if (calculation._reads.Count == 0)
            throw new ArgumentException("A column reads at least one property of the entity.");
        var compute = Expression.Lambda<Func<object?[], object?>>(Expression.Convert(Finite(result), typeof(object)), calculation._values).Compile();
        calculation.Compute = compute;
        return calculation;
    }

    // The conversions that change no value: to object, and from a type to its nullable form.
    private static Expression WithoutBoxing(Expression node)
    {
        while (node is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert
               && (convert.Type == typeof(object) || Nullable.GetUnderlyingType(convert.Type) == convert.Operand.Type))
            node = convert.Operand;
        return node;
    }

    // Every lowered expression has a type that can hold null, and null means "no value".
    private Expression Lower(Expression node)
    {
        if (!Mentions(node))
            return Expression.Constant(ConstantValue(node), Lifted(node.Type));

        if (node is MemberExpression access && EFPropertyPath.Of(access, _root) is { } path && path.Expression == access)
            return Stored(path);

        return node switch
        {
            MemberExpression member => Part(member),
            UnaryExpression unary => LowerUnary(unary),
            BinaryExpression binary => LowerBinary(binary),
            ConditionalExpression choice => LowerChoice(choice),
            _ => throw NotAllowed(node),
        };
    }

    private Expression Stored(EFPropertyPath path)
    {
        var index = _reads.FindIndex(r => r.Key == path.Key);
        if (index < 0)
        {
            index = _reads.Count;
            _reads.Add(path);
        }
        return Expression.Convert(Expression.ArrayIndex(_values, Expression.Constant(index)), Lifted(path.Property.PropertyType));
    }

    private Expression Part(MemberExpression member)
    {
        if (member.Expression is not { } owner || member.Member is not PropertyInfo property) throw NotAllowed(member);
        if (Nullable.GetUnderlyingType(owner.Type) is not null)
            return property.Name switch
            {
                "Value" => Lower(owner),
                "HasValue" => AsNullable(Expression.NotEqual(Lower(owner), Null(owner.Type))),
                _ => throw NotAllowed(member),
            };
        if (!DateTypes.Contains(owner.Type) || !DateParts.Contains(property.Name)) throw NotAllowed(member);
        return WhenPresent(Lower(owner), Lifted(member.Type), value => Expression.Property(value, property));
    }

    private Expression LowerUnary(UnaryExpression node)
    {
        switch (node.NodeType)
        {
            case ExpressionType.Convert or ExpressionType.ConvertChecked:
                var from = Plain(node.Operand.Type);
                var to = Plain(node.Type);
                if (from == to) return Lower(node.Operand);
                if (!IsNumber(from) || !IsNumber(to)) throw NotAllowed(node);
                return Expression.ConvertChecked(Lower(node.Operand), Lifted(node.Type));
            case ExpressionType.Not when Plain(node.Type) == typeof(bool):
                return Expression.Not(Lower(node.Operand));
            case ExpressionType.Negate or ExpressionType.NegateChecked:
                return Expression.NegateChecked(Lower(node.Operand));
            default:
                throw NotAllowed(node);
        }
    }

    private Expression LowerBinary(BinaryExpression node)
    {
        switch (node.NodeType)
        {
            case ExpressionType.Add or ExpressionType.AddChecked:
                return Expression.AddChecked(Quantity(node.Left), Quantity(node.Right));
            case ExpressionType.Subtract or ExpressionType.SubtractChecked:
                return Expression.SubtractChecked(Quantity(node.Left), Quantity(node.Right));
            case ExpressionType.Multiply or ExpressionType.MultiplyChecked:
                return Expression.MultiplyChecked(Quantity(node.Left), Quantity(node.Right));
            case ExpressionType.Divide or ExpressionType.Modulo:
                return Division(node);
            case ExpressionType.Equal or ExpressionType.NotEqual or ExpressionType.LessThan or ExpressionType.LessThanOrEqual
                or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual:
                return Comparison(node);
            case ExpressionType.AndAlso:
                return Logical(node, decides: false);
            case ExpressionType.OrElse:
                return Logical(node, decides: true);
            case ExpressionType.Coalesce when node.Conversion is null:
                var left = Lower(node.Left);
                return Expression.Coalesce(left.Type == Lifted(node.Type) ? left : Expression.ConvertChecked(left, Lifted(node.Type)), Lower(node.Right));
            default:
                throw NotAllowed(node);
        }
    }

    // Arithmetic is on numbers, times and durations. Joining texts is not: a missing part would silently read as an empty one.
    private Expression Quantity(Expression node) =>
        Numbers.Contains(Plain(node.Type)) || DateTypes.Contains(Plain(node.Type)) ? Lower(node) : throw NotAllowed(node);

    private Expression Division(BinaryExpression node)
    {
        var left = Quantity(node.Left);
        var right = Quantity(node.Right);
        var divisor = Expression.Variable(right.Type, "divisor");
        var divided = Expression.MakeBinary(node.NodeType, left, divisor);
        return Expression.Block(divided.Type, [divisor],
            Expression.Assign(divisor, right),
            Expression.Condition(
                Expression.Equal(divisor, Expression.Constant(Activator.CreateInstance(Plain(right.Type)), right.Type)),
                Null(divided.Type),
                divided));
    }

    private Expression Comparison(BinaryExpression node)
    {
        var equality = node.NodeType is ExpressionType.Equal or ExpressionType.NotEqual;
        if (IsNull(node.Left) || IsNull(node.Right))
        {
            if (!equality) return Null(typeof(bool?));
            var tested = Lower(IsNull(node.Left) ? node.Right : node.Left);
            return AsNullable(Expression.MakeBinary(node.NodeType, tested, Null(tested.Type)));
        }

        if (!node.Left.Type.IsValueType && node.Left.Type != typeof(string)) throw NotAllowed(node);
        var left = Expression.Variable(Lifted(node.Left.Type), "left");
        var right = Expression.Variable(Lifted(node.Right.Type), "right");
        return Expression.Block(typeof(bool?), [left, right],
            Expression.Assign(left, Lower(node.Left)),
            Expression.Assign(right, Lower(node.Right)),
            Expression.Condition(
                Expression.OrElse(Expression.Equal(left, Null(left.Type)), Expression.Equal(right, Null(right.Type))),
                Null(typeof(bool?)),
                AsNullable(Expression.MakeBinary(node.NodeType, Present(left), Present(right)))));
    }

    private Expression Logical(BinaryExpression node, bool decides)
    {
        var left = Expression.Variable(typeof(bool?), "left");
        return Expression.Block(typeof(bool?), [left],
            Expression.Assign(left, Lower(node.Left)),
            Expression.Condition(
                Expression.OrElse(Expression.Equal(left, Null(typeof(bool?))), Expression.Equal(left, Expression.Constant(decides, typeof(bool?)))),
                left,
                Lower(node.Right)));
    }

    private Expression LowerChoice(ConditionalExpression node)
    {
        var whenTrue = Lower(node.IfTrue);
        return WhenPresent(Lower(node.Test), whenTrue.Type, test => Expression.Condition(test, whenTrue, Lower(node.IfFalse)));
    }

    private static Expression WhenPresent(Expression value, Type result, Func<Expression, Expression> then)
    {
        var held = Expression.Variable(value.Type, "value");
        var computed = then(Present(held));
        return Expression.Block(result, [held],
            Expression.Assign(held, value),
            Expression.Condition(Expression.Equal(held, Null(held.Type)), Null(result),
                computed.Type == result ? computed : Expression.Convert(computed, result)));
    }

    private static Expression Finite(Expression result)
    {
        var type = Plain(result.Type);
        if (type != typeof(double) && type != typeof(float)) return result;
        return WhenPresent(result, result.Type, value => Expression.Condition(
            Expression.Call(type, nameof(double.IsFinite), null, value), Expression.Convert(value, result.Type), Null(result.Type)));
    }

    // ---- values that do not depend on the row ----------------------------------------------------------------

    private bool Mentions(Expression node)
    {
        var search = new Search(_root);
        search.Visit(node);
        return search.Found;
    }

    private bool IsNull(Expression node) => !Mentions(node) && ConstantValue(node) is null;

    // Read once, when the dataset is declared. A static property is refused because the usual one is a clock, whose value at the
    // host's start would be written into every row.
    private static object? ConstantValue(Expression node)
    {
        switch (node)
        {
            case ConstantExpression constant:
                return constant.Value;
            case DefaultExpression:
            case NewExpression made when DateTypes.Contains(made.Type) || made.Type == typeof(decimal) || made.Type == typeof(Guid):
            case UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.Negate or ExpressionType.NegateChecked }:
                foreach (var part in node switch { NewExpression n => n.Arguments, UnaryExpression u => [u.Operand], _ => Enumerable.Empty<Expression>() })
                    ConstantValue(part);
                return Expression.Lambda(node).Compile().DynamicInvoke();
            case MemberExpression { Expression: null, Member: FieldInfo { IsInitOnly: true } or FieldInfo { IsLiteral: true } } fixedField:
                return ((FieldInfo)fixedField.Member).GetValue(null);
            case MemberExpression { Expression: { } owner } member when ConstantValue(owner) is { } captured:
                return member.Member switch
                {
                    FieldInfo field => field.GetValue(captured),
                    PropertyInfo property => property.GetValue(captured),
                    _ => throw NotAllowed(node),
                };
            default:
                throw NotAllowed(node);
        }
    }

    // ---- types -----------------------------------------------------------------------------------------------

    private static bool IsNumber(Type type) => Numbers.Contains(type) || type.IsEnum;

    private static Type Plain(Type type) => Nullable.GetUnderlyingType(type) ?? type;

    private static Type Lifted(Type type) =>
        type.IsValueType && Nullable.GetUnderlyingType(type) is null ? typeof(Nullable<>).MakeGenericType(type) : type;

    private static Expression Present(Expression value) => value.Type.IsValueType ? Expression.Property(value, "Value") : value;

    private static Expression AsNullable(Expression value) => Expression.Convert(value, Lifted(value.Type));

    private static ConstantExpression Null(Type type) => Expression.Constant(null, Lifted(type));

    private static ArgumentException NotAllowed(Expression node) => new(
        $"'{node}' cannot be part of a column. A column is a property of the entity or of an entity it refers to, or a calculation of such properties with arithmetic, comparisons, ?:, ??, fixed values, and the parts of a date or a duration. A method, a collection, a cast of an entity and the current time are not: what they read could not be named to the read guard, or would differ between training and prediction.");

    private sealed class Search(ParameterExpression root) : ExpressionVisitor
    {
        public bool Found { get; private set; }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            Found |= node == root;
            return node;
        }
    }
}
