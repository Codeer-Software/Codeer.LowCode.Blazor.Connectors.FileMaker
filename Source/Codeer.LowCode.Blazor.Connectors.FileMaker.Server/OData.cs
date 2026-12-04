using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.Repository.Match;
using System.Globalization;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Server
{
    /// <summary>読み出しの結果の 1 列。</summary>
    class ODataResultColumn
    {
        /// <summary>表の別名 (主表か結合)。</summary>
        public string Alias { get; init; } = string.Empty;
        public string Column { get; init; } = string.Empty;
    }

    /// <summary>結合 1 つ (本体の ConnectorJoin)。OData では結合せず、主表を読んだあと値を集めて読み、メモリで突き合わせる。</summary>
    class ODataJoin
    {
        public string Table { get; init; } = string.Empty;
        public string Alias { get; init; } = string.Empty;
        public string SourceAlias { get; init; } = string.Empty;
        public string SourceColumn { get; init; } = string.Empty;
        public string DestinationColumn { get; init; } = string.Empty;
        public FileMakerTableDefinition Definition { get; init; } = new();
        /// <summary>読む列 (結合先の列・結果の列・並びの列・この結合を元にする結合の元の列)。</summary>
        public List<string> SelectColumns { get; } = new();

        internal void AddSelectColumn(string column)
        {
            if (!SelectColumns.Contains(column)) SelectColumns.Add(column);
        }
    }

    /// <summary>並びの 1 項目。</summary>
    record ODataOrder(string Alias, string Column, bool Descending);

    /// <summary>読み出しの計画。</summary>
    class ODataRead
    {
        public string Table { get; init; } = string.Empty;
        public string MainAlias { get; init; } = string.Empty;
        public FileMakerTableDefinition Definition { get; init; } = new();
        public List<ODataResultColumn> Columns { get; } = new();
        public List<ODataJoin> Joins { get; } = new();
        /// <summary>主表の $select (結果の列と結合の元にする列。オブジェクトフィールドは書かない)。</summary>
        public List<string> SelectColumns { get; } = new();
        /// <summary>
        /// 条件 (畳んだ構文木)。条件なしは null。結合先の列・一覧をまたぐ条件は、別の表を読んで集めた値との一致 (<see cref="InSetNode"/>) になっている。
        /// </summary>
        public FilterNode? Where { get; set; }
        /// <summary>$filter。条件なし・別の表を読んで値を集める条件があるとき (<see cref="Where"/> を実行時に読み替える) は null。</summary>
        public string? Filter { get; set; }
        /// <summary>条件が必ず偽。要求を送らずに 0 行を返す。</summary>
        public bool IsEmpty { get; set; }
        /// <summary>$orderby の項目 (列名 [desc])。主表の列だけ。ページングつきなら最後にキーの列。</summary>
        public List<string> OrderBy { get; } = new();
        /// <summary>並び (結合先の列を含む。メモリで並べるときに使う)。</summary>
        public List<ODataOrder> Order { get; } = new();
        /// <summary>結合先の列で並べる (主表の行を全部読んで結合してからメモリで並べる)。</summary>
        public bool HasJoinedOrder => Order.Any(e => e.Alias != MainAlias);
        /// <summary>読む行数 (本体がページングを付けたとき)。null なら全部。</summary>
        public int? Limit { get; set; }
        public int Offset { get; set; }
        /// <summary>条件に合う行の数も返す。</summary>
        public bool IncludeTotalCount { get; set; }

        /// <summary>一覧の要求のクエリ (? から)。</summary>
        public string ToQuery()
        {
            var query = new List<(string, string)>();
            if (SelectColumns.Count != 0) query.Add(("$select", string.Join(",", SelectColumns.Select(OData.Name))));
            if (Filter != null) query.Add(("$filter", Filter));
            if (OrderBy.Count != 0) query.Add(("$orderby", string.Join(",", OrderBy)));
            if (Limit != null) query.Add(("$top", Limit.Value.ToString(CultureInfo.InvariantCulture)));
            if (Offset != 0) query.Add(("$skip", Offset.ToString(CultureInfo.InvariantCulture)));
            return OData.ToQueryString(query);
        }

        /// <summary>件数の要求の表の URL からあと (/$count?$filter=...)。応答は text/plain の数字。</summary>
        public string ToCountQuery()
        {
            var query = new List<(string, string)>();
            if (Filter != null) query.Add(("$filter", Filter));
            return "/$count" + OData.ToQueryString(query);
        }
    }

    // ---------------------------------------------------------------- 条件の構文木

    /// <summary>
    /// 条件の構文木 ($filter にする前)。本体が否定を葉まで押し下げて渡すので、not が付くのは 1 つの比較 (<see cref="TermNode"/>) と、
    /// 集めた値との一致 (<see cref="InSetNode"/> / <see cref="ValuesNode"/>) だけ。
    /// </summary>
    abstract record FilterNode;
    record ConstNode(bool Value) : FilterNode;
    record AndNode(List<FilterNode> Children) : FilterNode;
    record OrNode(List<FilterNode> Children) : FilterNode;
    record NotNode(FilterNode Child) : FilterNode;
    /// <summary>そのまま $filter に書く 1 つの比較。</summary>
    record TermNode(string Text) : FilterNode;
    /// <summary>
    /// 列の値が、別の表を読んで集める値 (<see cref="KeySource"/>) のどれかに一致する。真か偽: 列が空の行は偽、
    /// その not は列が空の行も真 (結合先・子の行が無い行を拾うのに使う)。
    /// </summary>
    record InSetNode(string Column, KeySource Source) : FilterNode;
    /// <summary>列の値が Values のどれかに一致する (<see cref="InSetNode"/> の値を集めたあと)。列が空の行は偽、not は列が空の行も真。</summary>
    sealed record ValuesNode(string Column, List<KeyLiteral> Values) : FilterNode
    {
        readonly HashSet<string> _keys = Values.Select(e => e.Key).ToHashSet(StringComparer.Ordinal);

        /// <summary>行の値が一致するか (値の文字 = <see cref="OData.KeyText"/> で比べる)。</summary>
        public bool Contains(object? value) => value != null && _keys.Contains(OData.KeyText(value));
    }
    /// <summary>一覧をまたぐ条件の結び付き (子の列 = 親の列)。exists の中でだけ現れ、読み替えで取り除く。</summary>
    record CorrelationNode(string InnerColumn, string OuterColumn) : FilterNode;

    /// <summary>集めた値 1 つ (突き合わせの文字と、$filter のリテラル)。</summary>
    record KeyLiteral(string Key, string Literal);

    /// <summary>別の表を条件で読んで、1 つの列の値を集める (結合先の列の条件・一覧をまたぐ条件)。</summary>
    sealed class KeySource
    {
        public string Table { get; init; } = string.Empty;
        public FileMakerTableDefinition Definition { get; init; } = new();
        /// <summary>その表の条件 (畳む前)。</summary>
        public FilterNode Filter { get; init; } = new ConstNode(true);
        /// <summary>集める列。</summary>
        public string Column { get; init; } = string.Empty;
    }

    // ---------------------------------------------------------------- 集計

    /// <summary>集計に使う列。Bucket があれば日付を期間に丸めた軸。</summary>
    record AggregateColumn(string Alias, string Column, DateBucketSpec? Bucket = null);

    /// <summary>
    /// 日付を期間に丸める軸。ShiftMinutes は丸める前に足す分 (UTC 保存の日時の時差)、FiscalMonths は年度の開始月までのずれ (年と四半期。暦年は 0)。
    /// </summary>
    record DateBucketSpec(DateBucket Unit, int ShiftMinutes, int FiscalMonths);

    /// <summary>集計する値。Column が null なら行の数。</summary>
    record AggregateValue(AggregateFunction Function, AggregateColumn? Column);

    /// <summary>集計の計画 (本体の ConnectorAggregateQuery)。</summary>
    class ODataAggregate
    {
        public string Table { get; init; } = string.Empty;
        public string MainAlias { get; init; } = string.Empty;
        public FileMakerTableDefinition Definition { get; init; } = new();
        public List<ODataJoin> Joins { get; } = new();
        /// <summary>条件 (畳んだもの)。条件なしは null。</summary>
        public FilterNode? Where { get; set; }
        /// <summary>条件が必ず偽。要求を送らない。</summary>
        public bool IsEmpty { get; set; }
        /// <summary>軸。</summary>
        public List<AggregateColumn> Groups { get; } = new();
        /// <summary>軸の表示名の列 (Groups と同じ数。無い軸は null)。軸の値が同じ行では同じ値なので、グループの中の最小で読む。</summary>
        public List<AggregateColumn?> Displays { get; } = new();
        /// <summary>集計する値 (本体が渡した順。同じものが重なることがある)。</summary>
        public List<AggregateValue> Measures { get; } = new();
        public List<ConnectorAggregateHaving> Having { get; } = new();
        public List<ConnectorAggregateOrder> OrderBy { get; } = new();
        public int? Limit { get; set; }
        /// <summary>行を選ぶ集計 (WithinGroupsOf)。無ければ null。</summary>
        public ODataAggregate? Within { get; set; }
        /// <summary>行を選ぶ集計の軸を、この集計の行の上で読む列 (Within.Groups と同じ数・同じ順)。</summary>
        public List<AggregateColumn> WithinColumns { get; } = new();
    }

    /// <summary>
    /// OData の書き方 (名前・値のリテラル・$filter) と、条件の構文木の畳み方。
    /// </summary>
    static class OData
    {
        static bool IsSimpleName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            if (!(char.IsAsciiLetter(name[0]) || name[0] == '_')) return false;
            return name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
        }

        /// <summary>$select / $filter / $orderby に書く列名。ASCII の英数字と _ だけでなければ "..." で囲む。</summary>
        internal static string Name(string name) => IsSimpleName(name) ? name : "\"" + name + "\"";

        /// <summary>
        /// 問い合わせのオプションを URL にする。カンマとコロンは符号化しない (実物 26.0.3 は $select / $orderby の区切り・関数の引数の %2C を区切りと読まず
        /// 8309 / -1002 で断り、日時の値 (2026-12-03T00:00:00Z) の %3A も -1002 で断る。文字の値の中のカンマ・コロンは生でも符号化しても同じに読む)。
        /// </summary>
        internal static string ToQueryString(List<(string Key, string Value)> query)
            => query.Count == 0 ? string.Empty : "?" + string.Join("&", query.Select(e => e.Key + "=" + EscapeQueryValue(e.Value)));

        /// <summary>問い合わせのオプションの値の符号化 (<see cref="ToQueryString"/> と同じ)。</summary>
        internal static string EscapeQueryValue(string value) => Uri.EscapeDataString(value).Replace("%2C", ",").Replace("%3A", ":");

        /// <summary>
        /// 1 回の要求の URL の長さ (バイト) の上限。実物 26.0.3 (Linux・nginx・HTTP/1.1) は URL のパスと問い合わせが 8,176 バイトを超えると 414 を返す。
        /// </summary>
        internal const int MaxUrlBytes = 8000;

        /// <summary>
        /// $filter に使える量 (バイト): 上限から、その要求の $filter 以外の部分 (表の URL・$select・$orderby・$apply など) を引いた残り。
        /// $filter 以外だけで上限に近い要求 (列の多い $select) でも、条件を 1 つずつは送れるだけ残す (そのときは 414 になりうる)。
        /// </summary>
        internal static int FilterRoom(string tableUrl, int otherQueryLength) => Math.Max(MinFilterRoom, MaxUrlBytes - tableUrl.Length - otherQueryLength - 10);

        internal const int MinFilterRoom = 1000;

        /// <summary>$select の URL での長さ (列が無ければ 0)。</summary>
        internal static int SelectLength(IEnumerable<string> columns)
        {
            var names = columns.Distinct().Select(Name).ToList();
            return names.Count == 0 ? 0 : EscapeQueryValue(string.Join(",", names)).Length + 9;
        }

        /// <summary>集めた値 1 つの量 ("(列 eq 値) or " の URL での長さ)。</summary>
        internal static int ValueCost(string column, string literal) => EscapeQueryValue(Name(column)).Length + EscapeQueryValue(literal).Length + 22;

        /// <summary>比較 1 つの量 ("(比較) and " の URL での長さ)。</summary>
        internal static int TermCost(string text) => EscapeQueryValue(text).Length + 16;

        /// <summary>集めた値の not に足す量 ("(列 ne null) and ((列 eq null) or not (...))" の値以外の長さ)。</summary>
        internal static int NotValuesCost(string column) => 2 * EscapeQueryValue(Name(column)).Length + 70;

        /// <summary>値を、量の合計が room 以下の組に分ける (1 つで room を超える値はそれだけの組)。</summary>
        internal static List<List<T>> Batches<T>(IEnumerable<T> items, Func<T, int> cost, int room)
        {
            var batches = new List<List<T>>();
            var batch = new List<T>();
            var used = 0;
            foreach (var item in items)
            {
                var c = cost(item);
                if (batch.Count != 0 && room < used + c)
                {
                    batches.Add(batch);
                    batch = new List<T>();
                    used = 0;
                }
                batch.Add(item);
                used += c;
            }
            if (batch.Count != 0) batches.Add(batch);
            return batches;
        }

        //値の書式 (条件・キー・書き込みの全部でこの関数を使う)。小数秒はあるときだけ出る
        const string DateFormat = "yyyy-MM-dd";
        const string TimeFormat = "HH:mm:ss.FFFFFFF";
        const string DateTimeFormat = "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'";

        internal static string FormatDate(DateOnly date) => date.ToString(DateFormat, CultureInfo.InvariantCulture);
        internal static string FormatTime(TimeOnly time) => time.ToString(TimeFormat, CultureInfo.InvariantCulture);
        /// <summary>FileMaker のタイムスタンプは時差を持たないので、壁時計の値に Z を付ける (UTC に変換しない。値の Kind を見ない)。</summary>
        internal static string FormatDateTime(DateTime dateTime) => dateTime.ToString(DateTimeFormat, CultureInfo.InvariantCulture);

        /// <summary>数値を decimal にする。decimal に入らない値 (桁あふれ・NaN・無限大) は FileMakerException。</summary>
        internal static decimal ToDecimal(object value)
        {
            try
            {
                return Convert.ToDecimal(value, CultureInfo.InvariantCulture);
            }
            catch (OverflowException e)
            {
                throw new FileMakerException($"The number '{Convert.ToString(value, CultureInfo.InvariantCulture)}' is out of the range of a FileMaker number.", FileMakerErrorKind.InvalidRequest, e);
            }
        }

        /// <summary>値の OData のリテラル。</summary>
        internal static string Literal(object? value)
        {
            switch (value)
            {
                case null:
                case DBNull:
                    return "null";
                case bool b:
                    return b ? "1" : "0";
                case sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal:
                    return ToDecimal(value).ToString(CultureInfo.InvariantCulture);
                case DateOnly date:
                    return FormatDate(date);
                case TimeOnly time:
                    return FormatTime(time);
                case DateTime dateTime:
                    return FormatDateTime(dateTime);
                case DateTimeOffset offset:
                    return FormatDateTime(offset.DateTime);
                default:
                    return StringLiteral(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);
            }
        }

        internal static string StringLiteral(string text) => "'" + text.Replace("'", "''") + "'";

        /// <summary>
        /// contains の探す文字のリテラル。実物 26.0.3 の contains は % (任意の文字の並び) と _ (任意の 1 文字) をワイルドカード、\ をエスケープとして読む
        /// (eq は文字どおり)。文字として探すよう \ を前に付ける。
        /// </summary>
        internal static string ContainsLiteral(string text) => StringLiteral(text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_"));

        /// <summary>
        /// 列の種類に合わせた値のリテラル (結合の突き合わせ・行のキー)。数字の列に数字でない文字を当てるなど、合う行が無いと決まる値は null。
        /// </summary>
        internal static string? LiteralFor(FileMakerColumnKind kind, object value)
        {
            var normalized = NormalizeFor(kind, value);
            if (normalized == null) return null;
            value = normalized;
            switch (kind)
            {
                case FileMakerColumnKind.Number:
                    if (value is string text)
                        return decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? Literal(number) : null;
                    return Literal(value);
                case FileMakerColumnKind.String:
                    return StringLiteral(KeyText(value));
                default:
                    return Literal(value);
            }
        }

        /// <summary>
        /// 列の種類に合わせた値。日付の列には日時の値を日付にし、時刻のある日時は null (どの日付とも等しくない)。
        /// 日時の列には日付の値を 0:00 の日時にする。ほかはそのまま。
        /// </summary>
        internal static object? NormalizeFor(FileMakerColumnKind? kind, object value)
        {
            if (kind == FileMakerColumnKind.Date && value is DateTime or DateTimeOffset)
            {
                var dateTime = value is DateTimeOffset offset ? offset.DateTime : (DateTime)value;
                return dateTime.TimeOfDay == TimeSpan.Zero ? DateOnly.FromDateTime(dateTime) : null;
            }
            if (kind == FileMakerColumnKind.DateTime && value is DateOnly date) return date.ToDateTime(TimeOnly.MinValue);
            return value;
        }

        /// <summary>突き合わせに使う値の文字 (数値は末尾の 0 を落とす: 1.0 と 1 を同じにする)。</summary>
        internal static string KeyText(object value)
        {
            switch (value)
            {
                case decimal d:
                    return (d / 1.000000000000000000000000000000000m).ToString(CultureInfo.InvariantCulture);
                case sbyte or byte or short or ushort or int or uint or long or ulong or float or double:
                    return KeyText(ToDecimal(value));
                case DateOnly or TimeOnly or DateTime or DateTimeOffset:
                    return Literal(value);
                default:
                    return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
            }
        }

        internal static void CheckColumn(FileMakerTableDefinition definition, string column, bool allowContainer = false)
        {
            var found = definition.FindColumn(column) ?? throw new FileMakerException($"Table '{definition.Name}' has no field '{column}' (or it is not published through OData).");
            if (found.Kind == FileMakerColumnKind.Container && !allowContainer)
                throw new FileMakerException($"The container field '{column}' of FileMaker table '{definition.Name}' can only be read and written. It cannot be used in conditions, sorting, joins or aggregation.");
        }

        // ---------------------------------------------------------------- 条件の構文木

        /// <summary>定数を畳む (and / or / not の中の真・偽を消す)。</summary>
        internal static FilterNode Fold(FilterNode node)
        {
            switch (node)
            {
                case NotNode not:
                    {
                        var child = Fold(not.Child);
                        return child is ConstNode c ? new ConstNode(!c.Value) : new NotNode(child);
                    }
                case AndNode and:
                    return FoldAnd(and.Children.Select(Fold));
                case OrNode or:
                    return FoldOr(or.Children.Select(Fold));
                default:
                    return node;
            }
        }

        /// <summary>別の表を読んで値を集める条件を含むか。</summary>
        internal static bool HasInSet(FilterNode node) => node switch
        {
            InSetNode => true,
            NotNode not => HasInSet(not.Child),
            AndNode and => and.Children.Any(HasInSet),
            OrNode or => or.Children.Any(HasInSet),
            _ => false,
        };

        static FilterNode FoldAnd(IEnumerable<FilterNode> folded)
        {
            var children = new List<FilterNode>();
            foreach (var child in folded)
            {
                if (child is ConstNode c)
                {
                    if (!c.Value) return new ConstNode(false);
                    continue;
                }
                children.Add(child);
            }
            return children.Count == 0 ? new ConstNode(true) : children.Count == 1 ? children[0] : new AndNode(children);
        }

        static FilterNode FoldOr(IEnumerable<FilterNode> folded)
        {
            var children = new List<FilterNode>();
            foreach (var child in folded)
            {
                if (child is ConstNode c)
                {
                    if (c.Value) return new ConstNode(true);
                    continue;
                }
                children.Add(child);
            }
            return children.Count == 0 ? new ConstNode(false) : children.Count == 1 ? children[0] : new OrNode(children);
        }

        /// <summary>集めた値との一致 (<see cref="ValuesNode"/>) を含むか。</summary>
        internal static bool HasValues(FilterNode node) => node switch
        {
            ValuesNode => true,
            NotNode not => HasValues(not.Child),
            AndNode and => and.Children.Any(HasValues),
            OrNode or => or.Children.Any(HasValues),
            _ => false,
        };

        /// <summary>
        /// 集めた値との一致を含む部分の not を、集めた値との一致の直前まで押し下げる (ド・モルガン)。
        /// 集めた値を含まない部分 (主表の比較) はそのまま。
        /// 結果の not は「not (集めた値との一致)」か、集めた値を含まない部分の外側だけ。
        /// </summary>
        internal static FilterNode PushNotToValues(FilterNode node, bool negate = false)
        {
            if (!HasValues(node)) return negate ? new NotNode(node) : node;
            switch (node)
            {
                case ValuesNode:
                    return negate ? new NotNode(node) : node;
                case NotNode not:
                    return PushNotToValues(not.Child, !negate);
                case AndNode and:
                    {
                        var children = and.Children.Select(e => PushNotToValues(e, negate)).ToList();
                        return negate ? new OrNode(children) : new AndNode(children);
                    }
                case OrNode or:
                    {
                        var children = or.Children.Select(e => PushNotToValues(e, negate)).ToList();
                        return negate ? new AndNode(children) : new OrNode(children);
                    }
                default:
                    throw new InvalidOperationException();
            }
        }

        /// <summary>
        /// 畳んだ条件 → $filter。値を集める前の条件 (InSetNode) は書けない。
        /// 集めた値との一致 (<see cref="ValuesNode"/>) は真か偽 (列が空なら偽 = 一致しない) で、その not は列が空の行も真にする。
        /// FileMaker の not が空の行をどう扱うかに頼らないよう、not は「(列 eq null) or not (列 eq a or ...)」と空の行を明示して書く。
        /// </summary>
        internal static string Render(FilterNode node, bool isRoot)
        {
            switch (node)
            {
                case NotNode { Child: ValuesNode values }:
                    {
                        var text = $"({Name(values.Column)} eq null) or not ({JoinFilter(values.Column, values.Values.Select(e => e.Literal))})";
                        return isRoot ? text : "(" + text + ")";
                    }
                case NotNode not when HasValues(not.Child):
                    return Render(PushNotToValues(not), isRoot);
                case AndNode and:
                    {
                        var text = string.Join(" and ", and.Children.Select(e => "(" + Render(e, true) + ")"));
                        return isRoot ? text : "(" + text + ")";
                    }
                case OrNode or:
                    {
                        var text = string.Join(" or ", or.Children.Select(e => "(" + Render(e, true) + ")"));
                        return isRoot ? text : "(" + text + ")";
                    }
                case NotNode not:
                    return "not (" + Render(not.Child, true) + ")";
                case TermNode term:
                    return term.Text;
                case ValuesNode values:
                    {
                        var text = JoinFilter(values.Column, values.Values.Select(e => e.Literal));
                        return isRoot || values.Values.Count == 1 ? text : "(" + text + ")";
                    }
                default:
                    throw new InvalidOperationException();
            }
        }

        /// <summary>結合先を読む $filter ((列 eq a) or (列 eq b) ...)。</summary>
        internal static string JoinFilter(string column, IEnumerable<string> literals)
        {
            var terms = literals.Select(e => $"{Name(column)} eq {e}").ToList();
            return terms.Count == 1 ? terms[0] : string.Join(" or ", terms.Select(e => "(" + e + ")"));
        }
    }
}
