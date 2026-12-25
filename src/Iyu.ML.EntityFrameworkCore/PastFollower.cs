namespace Iyu.ML.EntityFrameworkCore;

/// <summary>A past record: when it became known, whose it is, and one value for each statistic.</summary>
internal sealed record PastRecord(object Known, object?[] Key, object?[] Values);

/// <summary>
/// Walks past records forward in time and says, at any moment, what was known by then. A row read for training and a row made for
/// a prediction both ask this, so the same records give the same numbers: records known at the same moment are taken in the order
/// of their values, which makes even the rounding of a mean independent of the order the database returned them in.
/// </summary>
internal sealed class PastFollower
{
    private readonly List<PastRecord> _records;
    private readonly IReadOnlyList<PastStatistic> _statistics;
    private readonly Dictionary<object?[], Tally> _tallies = new(KeyComparer.Instance);
    private object? _reached;
    private int _next;

    public PastFollower(List<PastRecord> records, IReadOnlyList<PastStatistic> statistics)
    {
        _statistics = statistics;
        _records = records;
        _records.Sort(Order);
    }

    /// <summary>The count and the statistics of the records with <paramref name="key"/> known before <paramref name="moment"/>. Moments are asked in order.</summary>
    public object?[] Before(object moment, object?[] key)
    {
        if (_reached is not null && Compare(moment, _reached) < 0)
            throw new InvalidOperationException("The rows did not arrive in the order of their time, so what was known at each cannot be told.");
        _reached = moment;

        for (; _next < _records.Count && Compare(_records[_next].Known, moment) < 0; _next++)
        {
            var record = _records[_next];
            if (!_tallies.TryGetValue(record.Key, out var tally)) _tallies.Add(record.Key, tally = new Tally(_statistics));
            tally.Add(record.Values);
        }
        return !key.Contains(null) && _tallies.TryGetValue(key, out var known) ? known.Read() : Nothing();
    }

    /// <summary>What a row without a time of its own knows: not even that there was nothing.</summary>
    public object?[] Unknown() => new object?[_statistics.Count + 1];

    private object?[] Nothing()
    {
        var values = Unknown();
        values[0] = 0;
        return values;
    }

    private static int Order(PastRecord a, PastRecord b)
    {
        var order = Compare(a.Known, b.Known);
        for (var i = 0; order == 0 && i < a.Values.Length; i++) order = Compare(a.Values[i], b.Values[i]);
        return order;
    }

    private static int Compare(object? a, object? b) => (a, b) switch
    {
        (null, null) => 0,
        (null, _) => -1,
        (_, null) => 1,
        (string x, string y) => string.CompareOrdinal(x, y),
        // Their ticks cannot be compared, and a comparison that did would be hours off without a word.
        (DateTime { Kind: DateTimeKind.Local }, DateTime { Kind: DateTimeKind.Utc }) or (DateTime { Kind: DateTimeKind.Utc }, DateTime { Kind: DateTimeKind.Local }) =>
            throw new InvalidOperationException("One time is local and another is UTC; give the row's time in the kind the past records have."),
        (IComparable x, _) => x.CompareTo(b),
        _ => 0,
    };

    private sealed class Tally(IReadOnlyList<PastStatistic> statistics)
    {
        private readonly Running[] _running = statistics.Select(Running.Of).ToArray();
        private int _count;

        public void Add(object?[] values)
        {
            _count++;
            for (var i = 0; i < _running.Length; i++)
                if (values[i] is { } value)
                    _running[i].Add(value);
        }

        public object?[] Read() => [_count, .. _running.Select(r => r.Value)];
    }

    private abstract class Running
    {
        public abstract object? Value { get; }

        public abstract void Add(object value);

        public static Running Of(PastStatistic statistic) => statistic switch
        {
            PastStatistic.Mean => new Mean(),
            PastStatistic.Median => new Median(),
            PastStatistic.Min => new Kept((kept, value) => (double)value < (double)kept),
            PastStatistic.Max => new Kept((kept, value) => (double)value > (double)kept),
            _ => new Kept((_, _) => true),
        };
    }

    private sealed class Mean : Running
    {
        private double _mean;
        private long _count;

        public override object? Value => _count == 0 ? null : _mean;

        public override void Add(object value) => _mean += ((double)value - _mean) / ++_count;
    }

    private sealed class Kept(Func<object, object, bool> replaces) : Running
    {
        private object? _kept;

        public override object? Value => _kept;

        public override void Add(object value)
        {
            if (_kept is null || replaces(_kept, value)) _kept = value;
        }
    }

    // The lower half with its largest on top and the upper half with its smallest: the middle is always at hand.
    private sealed class Median : Running
    {
        private readonly PriorityQueue<double, double> _lower = new(Comparer<double>.Create((a, b) => b.CompareTo(a)));
        private readonly PriorityQueue<double, double> _upper = new();

        public override object? Value =>
            _lower.Count == 0 ? null
            : _lower.Count > _upper.Count ? _lower.Peek()
            : _lower.Peek() / 2 + _upper.Peek() / 2;

        public override void Add(object value)
        {
            var number = (double)value;
            var up = _lower.EnqueueDequeue(number, number);
            _upper.Enqueue(up, up);
            if (_upper.Count <= _lower.Count) return;
            var down = _upper.Dequeue();
            _lower.Enqueue(down, down);
        }
    }

    private sealed class KeyComparer : IEqualityComparer<object?[]>
    {
        public static readonly KeyComparer Instance = new();

        public bool Equals(object?[]? x, object?[]? y) => x!.AsSpan().SequenceEqual(y);

        public int GetHashCode(object?[] key)
        {
            var hash = new HashCode();
            foreach (var part in key) hash.Add(part);
            return hash.ToHashCode();
        }
    }
}
