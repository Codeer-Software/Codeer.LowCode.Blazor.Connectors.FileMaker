using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.Repository.Match;
using System.Globalization;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Server
{
    /// <summary>
    /// 本体が渡す問い合わせ (ConnectorSelectQuery / ConnectorAggregateQuery・条件は ConnectorCondition の木) を、FileMaker の OData API で実行する計画
    /// (<see cref="ODataRead"/> / <see cref="ODataAggregate"/>) にする。
    /// 結合先の列の条件と一覧をまたぐ条件 (exists) は、別の表を読んで集めた値との一致 (<see cref="InSetNode"/>) に置き換える。
    /// 表せない形は <see cref="FileMakerException"/> で断る (条件を落として続けない)。
    /// </summary>
    static class ODataBuilder
    {
        /// <summary>主表の別名。</summary>
        internal const string MainAlias = "";

        /// <summary>表の別名 (主表か、番号の結合)。</summary>
        internal static string Alias(int? joinId) => joinId == null ? MainAlias : "j" + joinId.Value.ToString(CultureInfo.InvariantCulture);

        /// <summary>主表と結合 (本体の ConnectorRowSource の表の部分)。</summary>
        internal sealed class Scope
        {
            public string Table = string.Empty;
            public FileMakerTableDefinition Definition = new();
            public Dictionary<string, FileMakerTableDefinition> Aliases = new(StringComparer.Ordinal);
            public List<ODataJoin> Joins = new();

            public ODataJoin Join(string alias) => Joins.First(e => e.Alias == alias);

            /// <summary>列の参照を確かめて (別名, 列名) にする。オブジェクトフィールドは allowContainer (読み出しの結果の列) のときだけ。</summary>
            public (string Alias, string Column) Resolve(ConnectorColumnRef column, bool allowContainer = false)
            {
                var alias = Alias(column.JoinId);
                if (!Aliases.TryGetValue(alias, out var definition))
                    throw new FileMakerException($"The query refers to a join ({column.JoinId}) that is not in its joins (table '{Table}').");
                OData.CheckColumn(definition, column.Name, allowContainer);
                return (alias, column.Name);
            }

            public FileMakerColumnKind Kind(string alias, string column) => Aliases[alias].FindColumn(column)!.Kind;
        }

        static FileMakerException NotSupported(string what)
            => new($"{what} is not supported for a FileMaker data source.");

        internal static async Task<Scope> ScopeAsync(ConnectorRowSource source, Func<string, Task<FileMakerTableDefinition>> getDefinition)
        {
            var scope = new Scope { Table = source.TableName, Definition = await getDefinition(source.TableName) };
            scope.Aliases[MainAlias] = scope.Definition;
            foreach (var join in source.Joins)
            {
                var alias = Alias(join.JoinId);
                if (scope.Aliases.ContainsKey(alias)) throw new FileMakerException($"The query has two joins with the same number ({join.JoinId}).");
                //結合の元は主表か、先に並んだ結合
                var from = scope.Resolve(join.FromColumn);
                var definition = await getDefinition(join.TableName);
                OData.CheckColumn(definition, join.ToColumnName);
                scope.Aliases[alias] = definition;
                //数と文字の結合 (CompareAsText) は、突き合わせを値の文字で行うので同じ扱いになる (数の 1 と文字の "01" は結ばない)
                scope.Joins.Add(new ODataJoin
                {
                    Table = join.TableName,
                    Alias = alias,
                    SourceAlias = from.Alias,
                    SourceColumn = from.Column,
                    DestinationColumn = join.ToColumnName,
                    Definition = definition,
                });
            }
            return scope;
        }

        // ---------------------------------------------------------------- 読み出し

        /// <summary>
        /// 読み出しの計画。条件には結合先の列の比較と exists (一覧をまたぐ条件) を含められる。並びには結合先の列を含められる (メモリで並べる)。
        /// </summary>
        internal static async Task<ODataRead> SelectAsync(ConnectorSelectQuery query, Func<string, Task<FileMakerTableDefinition>> getDefinition)
        {
            var scope = await ScopeAsync(query.Source, getDefinition);
            var definition = scope.Definition;
            var read = new ODataRead
            {
                Table = scope.Table,
                MainAlias = MainAlias,
                Definition = definition,
                Limit = query.Limit,
                Offset = query.Offset,
                IncludeTotalCount = query.IncludeTotalCount,
            };
            read.Joins.AddRange(scope.Joins);

            //結果の列にはオブジェクトフィールドを置ける (中身は読まない。値は FileMakerContainers.UnknownValue)
            foreach (var column in query.Columns)
            {
                var (alias, name) = scope.Resolve(column, allowContainer: true);
                read.Columns.Add(new ODataResultColumn { Alias = alias, Column = name });
            }
            //主表の $select: 結果の列と、結合の元にする列。オブジェクトフィールドは書かない (一覧・詳細で中身を読まない。既定の応答にも入らない)
            foreach (var name in read.Columns.Where(e => e.Alias == MainAlias && !IsContainer(definition, e.Column)).Select(e => e.Column)
                .Concat(scope.Joins.Where(e => e.SourceAlias == MainAlias).Select(e => e.SourceColumn)))
            {
                if (!read.SelectColumns.Contains(name)) read.SelectColumns.Add(name);
            }
            foreach (var join in scope.Joins)
            {
                foreach (var name in new[] { join.DestinationColumn }.Concat(read.Columns.Where(e => e.Alias == join.Alias && !IsContainer(join.Definition, e.Column)).Select(e => e.Column))
                    .Concat(scope.Joins.Where(e => e.SourceAlias == join.Alias).Select(e => e.SourceColumn)))
                {
                    join.AddSelectColumn(name);
                }
            }

            //条件
            var where = await WhereAsync(query.Source.Where, scope, getDefinition);
            if (where is ConstNode constant)
            {
                if (!constant.Value) read.IsEmpty = true;
            }
            else
            {
                read.Where = where;
                if (!OData.HasInSet(where)) read.Filter = OData.Render(where, true);
            }

            //並び
            foreach (var order in query.OrderBy)
            {
                var (alias, name) = scope.Resolve(order.Column);
                read.Order.Add(new ODataOrder(alias, name, order.IsDescending));
                if (alias == MainAlias)
                {
                    read.OrderBy.Add(OData.Name(name) + (order.IsDescending ? " desc" : string.Empty));
                }
                else
                {
                    //結合先の列の並び ($expand 先の並びは使わない)。主表を読んで結合してからメモリで並べるので、その列も読む
                    scope.Join(alias).AddSelectColumn(name);
                }
            }
            //ページングつきは順序が決まるよう、並びの最後にキーの列を足す
            if (query.Limit != null)
            {
                foreach (var key in definition.KeyColumns)
                {
                    var name = OData.Name(key);
                    if (!read.OrderBy.Any(e => e == name || e == name + " desc")) read.OrderBy.Add(name);
                }
            }
            return read;
        }

        static bool IsContainer(FileMakerTableDefinition definition, string column) => definition.FindColumn(column)?.Kind == FileMakerColumnKind.Container;

        // ---------------------------------------------------------------- 条件

        /// <summary>条件を畳んだ構文木にする。条件なしは真の定数。</summary>
        internal static async Task<FilterNode> WhereAsync(ConnectorCondition? condition, Scope scope, Func<string, Task<FileMakerTableDefinition>> getDefinition)
            => condition == null ? new ConstNode(true) : OData.Fold(await ConditionAsync(condition, scope, null, getDefinition));

        //outer: exists の中なら 1 つ外側 (結び付きの列を確かめる)
        static async Task<FilterNode> ConditionAsync(ConnectorCondition condition, Scope scope, Scope? outer, Func<string, Task<FileMakerTableDefinition>> getDefinition)
        {
            switch (condition)
            {
                case ConnectorNoRowsCondition:
                    return new ConstNode(false);
                case ConnectorAndCondition and:
                    {
                        var children = new List<FilterNode>();
                        foreach (var child in and.Conditions) children.Add(await ConditionAsync(child, scope, outer, getDefinition));
                        return new AndNode(children);
                    }
                case ConnectorOrCondition or:
                    {
                        var children = new List<FilterNode>();
                        foreach (var child in or.Conditions) children.Add(await ConditionAsync(child, scope, outer, getDefinition));
                        return new OrNode(children);
                    }
                case ConnectorCompareCondition compare:
                    {
                        var (alias, column) = scope.Resolve(compare.Column);
                        return Lift(scope, alias, Compare(column, scope.Kind(alias, column), compare.Comparison, compare.Value));
                    }
                case ConnectorIsNullCondition isNull:
                    {
                        var (alias, column) = scope.Resolve(isNull.Column);
                        var name = OData.Name(column);
                        if (alias == MainAlias) return new TermNode(isNull.IsNot ? $"{name} ne null" : $"{name} eq null");
                        //結合先の行が無ければ結合先の列は空: 「空でない結合先がある」の否定が「空」(結合の元が空の行・相手が無い行も空)
                        var hasValue = Lift(scope, alias, new TermNode($"{name} ne null"));
                        return isNull.IsNot ? hasValue : new NotNode(hasValue);
                    }
                case ConnectorInCondition @in:
                    {
                        var (alias, column) = scope.Resolve(@in.Column);
                        var kind = scope.Kind(alias, column);
                        var name = OData.Name(column);
                        //列の種類で書けない値 (日付の列に時刻のある日時) はどの行とも等しくない。
                        //値の並びは「集めた値との一致」と同じ形にする (値が多い・長いときに要求を分けられる)
                        var literals = new List<KeyLiteral>();
                        var seen = new HashSet<string>(StringComparer.Ordinal);
                        var hasEmpty = false;
                        foreach (var value in @in.Values)
                        {
                            var normalized = OData.NormalizeFor(kind, value);
                            if (normalized == null) continue;
                            //長さ 0 の文字は空の値 (FileMaker は区別しない。'' は $filter に書けない)
                            if (normalized is string { Length: 0 })
                            {
                                hasEmpty = true;
                                continue;
                            }
                            var key = OData.KeyText(normalized);
                            if (seen.Add(key)) literals.Add(new KeyLiteral(key, OData.Literal(normalized)));
                        }
                        if (@in.IsNot)
                        {
                            //空の行は合わない (本体の約束)。空の値との不一致はその中に含まれる
                            FilterNode notEmpty = new TermNode($"{name} ne null");
                            return Lift(scope, alias, literals.Count == 0 ? notEmpty : new AndNode(new List<FilterNode> { notEmpty, new NotNode(new ValuesNode(column, literals)) }));
                        }
                        var any = new List<FilterNode>();
                        if (literals.Count != 0) any.Add(new ValuesNode(column, literals));
                        if (hasEmpty) any.Add(new TermNode($"{name} eq null"));
                        return Lift(scope, alias, any.Count == 0 ? new ConstNode(false) : any.Count == 1 ? any[0] : new OrNode(any));
                    }
                case ConnectorContainsCondition contains:
                    {
                        var (alias, column) = scope.Resolve(contains.Column);
                        var name = OData.Name(column);
                        var term = new TermNode($"contains({name},{OData.ContainsLiteral(contains.Text)})");
                        return Lift(scope, alias, contains.IsNot ? NotEmptyAnd(name, new NotNode(term)) : term);
                    }
                case ConnectorExistsCondition exists:
                    return await ExistsAsync(exists, scope, getDefinition);
                case ConnectorOuterColumnCondition link:
                    {
                        //子の主表の列 = 1 つ外側の主表の列 だけを結び付きとして受け付ける
                        if (outer == null) throw NotSupported("A comparison with a column of the outer query outside a condition across a list");
                        if (link.Comparison != ConnectorComparison.Equal) throw NotSupported("A condition across a list other than 'child column = parent column'");
                        if (link.Column.JoinId != null || link.OuterColumn.JoinId != null) throw NotSupported("A condition across a list that is linked through a joined table");
                        return new CorrelationNode(scope.Resolve(link.Column).Column, outer.Resolve(link.OuterColumn).Column);
                    }
                default:
                    throw NotSupported($"The condition '{condition.GetType().Name}'");
            }
        }

        //否定の付いた葉・等しくないは、列の値が空の行に合わない (本体の約束)。FileMaker の ne / not が空の行を返すかに頼らないよう、空でないことを明示して書く
        static FilterNode NotEmptyAnd(string name, FilterNode node)
            => new AndNode(new List<FilterNode> { new TermNode($"{name} ne null"), node });

        //列と値の比較。値は列の型で来る (本体の約束)。日付の列に日時の値が来たときは、日付を 0:00 の日時として比べる
        //(時刻のある値とは等しくならない・より大きいは翌日から・より小さいはその日まで)。日時の列と日付の値は値を 0:00 の日時にする
        static FilterNode Compare(string column, FileMakerColumnKind kind, ConnectorComparison comparison, object value)
        {
            var name = OData.Name(column);
            var normalized = OData.NormalizeFor(kind, value);
            if (normalized == null)
            {
                var date = OData.FormatDate(DateOnly.FromDateTime(value is DateTimeOffset offset ? offset.DateTime : (DateTime)value));
                return comparison switch
                {
                    ConnectorComparison.Equal => new ConstNode(false),
                    ConnectorComparison.NotEqual => new TermNode($"{name} ne null"),
                    ConnectorComparison.GreaterThan or ConnectorComparison.GreaterThanOrEqual => new TermNode($"{name} gt {date}"),
                    _ => new TermNode($"{name} le {date}"),
                };
            }
            //長さ 0 の文字は空の値 (FileMaker は長さ 0 の文字と空を区別せず、'' は $filter に書けない = 実物は -1002)。空はどの文字よりも小さい
            if (normalized is string { Length: 0 })
            {
                return comparison switch
                {
                    ConnectorComparison.Equal or ConnectorComparison.LessThanOrEqual => new TermNode($"{name} eq null"),
                    ConnectorComparison.NotEqual or ConnectorComparison.GreaterThan => new TermNode($"{name} ne null"),
                    ConnectorComparison.GreaterThanOrEqual => new ConstNode(true),
                    ConnectorComparison.LessThan => new ConstNode(false),
                    _ => throw NotSupported($"The comparison '{comparison}'"),
                };
            }
            var term = new TermNode($"{name} {Operator(comparison)} {OData.Literal(normalized)}");
            return comparison == ConnectorComparison.NotEqual ? NotEmptyAnd(name, term) : term;
        }

        static string Operator(ConnectorComparison comparison) => comparison switch
        {
            ConnectorComparison.Equal => "eq",
            ConnectorComparison.NotEqual => "ne",
            ConnectorComparison.LessThan => "lt",
            ConnectorComparison.LessThanOrEqual => "le",
            ConnectorComparison.GreaterThan => "gt",
            ConnectorComparison.GreaterThanOrEqual => "ge",
            _ => throw NotSupported($"The comparison '{comparison}'"),
        };

        /// <summary>
        /// 結合先の表の条件 (その表の行が合う条件) を、主表の条件に持ち上げる。
        /// 結合ごとに「結合先の表を条件で読んで結合先の列の値を集め、結合元の列がそのどれかに一致」に置き換える (多段は主表までくり返す)。
        /// 結合先の行が無い行 (結合元が空・相手が無い) は合わない。
        /// </summary>
        static FilterNode Lift(Scope scope, string alias, FilterNode filter)
        {
            while (alias != MainAlias)
            {
                var join = scope.Join(alias);
                filter = new InSetNode(join.SourceColumn, new KeySource { Table = join.Table, Definition = join.Definition, Filter = filter, Column = join.DestinationColumn });
                alias = join.SourceAlias;
            }
            return filter;
        }

        //exists (子の表 where 子.列 = 親.列 and ...) → 子の表を残りの条件で読んで子の列の値を集め、親の列がそのどれかに一致。
        //親の列が空なら合わない (not exists は合う。InSetNode の not)
        static async Task<FilterNode> ExistsAsync(ConnectorExistsCondition exists, Scope scope, Func<string, Task<FileMakerTableDefinition>> getDefinition)
        {
            var child = await ScopeAsync(exists.Source, getDefinition);
            if (exists.Source.Where == null) throw NotSupported("A condition across a list without a link to the parent");
            var tree = await ConditionAsync(exists.Source.Where, child, scope, getDefinition);
            CorrelationNode? correlation = null;
            tree = ExtractCorrelation(tree, ref correlation);
            if (correlation == null) throw NotSupported("A condition across a list without a link to the parent");

            var keys = new InSetNode(correlation.OuterColumn, new KeySource { Table = child.Table, Definition = child.Definition, Filter = tree, Column = correlation.InnerColumn });
            return exists.IsNot ? new NotNode(keys) : keys;
        }

        //結び付きは and でつながる位置に 1 つだけ (or の中は断る)。取り除いて「真」にする
        static FilterNode ExtractCorrelation(FilterNode node, ref CorrelationNode? found)
        {
            switch (node)
            {
                case CorrelationNode correlation:
                    if (found != null) throw NotSupported("A condition across a list with more than one link column");
                    found = correlation;
                    return new ConstNode(true);
                case AndNode and:
                    {
                        var children = new List<FilterNode>();
                        foreach (var child in and.Children) children.Add(ExtractCorrelation(child, ref found));
                        return new AndNode(children);
                    }
                default:
                    if (HasCorrelation(node)) throw NotSupported("A condition across a list whose link is inside or");
                    return node;
            }
        }

        static bool HasCorrelation(FilterNode node) => node switch
        {
            CorrelationNode => true,
            NotNode not => HasCorrelation(not.Child),
            AndNode and => and.Children.Any(HasCorrelation),
            OrNode or => or.Children.Any(HasCorrelation),
            //結合先の列・入れ子の exists の中 (集める表の条件) は別の階層
            _ => false,
        };

        // ---------------------------------------------------------------- 集計

        /// <summary>
        /// 集計の計画。軸は列か、日付を期間に丸めた列 (丸めはメモリで計算する。丸める列は日付か日時の列だけ)。
        /// 行を選ぶ集計 (WithinGroupsOf) は同じ表の集計だけで、入れ子は断る。
        /// </summary>
        internal static Task<ODataAggregate> AggregateAsync(ConnectorAggregateQuery query, Func<string, Task<FileMakerTableDefinition>> getDefinition)
            => AggregateAsync(query, getDefinition, true);

        static async Task<ODataAggregate> AggregateAsync(ConnectorAggregateQuery query, Func<string, Task<FileMakerTableDefinition>> getDefinition, bool allowWithin)
        {
            var scope = await ScopeAsync(query.Source, getDefinition);
            var plan = new ODataAggregate
            {
                Table = scope.Table,
                MainAlias = MainAlias,
                Definition = scope.Definition,
                Limit = query.Limit,
            };
            plan.Joins.AddRange(scope.Joins);

            foreach (var group in query.Groups)
            {
                plan.Groups.Add(GroupColumn(scope, group));
                if (group.DisplayColumn == null)
                {
                    plan.Displays.Add(null);
                }
                else
                {
                    var (alias, name) = scope.Resolve(group.DisplayColumn);
                    plan.Displays.Add(new AggregateColumn(alias, name));
                }
            }
            foreach (var measure in query.Measures)
            {
                if (measure.Function == AggregateFunction.Count || measure.Column == null)
                {
                    if (measure.Function != AggregateFunction.Count) throw NotSupported($"The aggregate function '{measure.Function}' without a column");
                    plan.Measures.Add(new AggregateValue(AggregateFunction.Count, null));
                    continue;
                }
                var (alias, name) = scope.Resolve(measure.Column);
                plan.Measures.Add(new AggregateValue(measure.Function, new AggregateColumn(alias, name)));
            }
            foreach (var having in query.Having)
            {
                if (having.MeasureIndex < 0 || plan.Measures.Count <= having.MeasureIndex) throw new FileMakerException("The aggregation refers to a value that is not in its values (having).");
                plan.Having.Add(having);
            }
            foreach (var order in query.OrderBy)
            {
                var (index, count) = order switch
                {
                    ConnectorMeasureOrder e => (e.MeasureIndex, plan.Measures.Count),
                    ConnectorGroupValueOrder e => (e.GroupIndex, plan.Groups.Count),
                    ConnectorGroupDisplayOrder e => (e.GroupIndex, plan.Groups.Count),
                    ConnectorGroupEmptyLastOrder e => (e.GroupIndex, plan.Groups.Count),
                    ConnectorGroupListOrder e => (e.GroupIndex, plan.Groups.Count),
                    _ => throw NotSupported($"The sort '{order.GetType().Name}'"),
                };
                if (index < 0 || count <= index) throw new FileMakerException("The aggregation refers to a group or a value that is not in it (sort).");
                plan.OrderBy.Add(order);
            }

            //行を選ぶ集計: 選ぶ側の軸を、この集計の行の上でも同じ列で読む (結合の番号はこの集計の結合と同じ)
            if (query.WithinGroupsOf != null)
            {
                if (!allowWithin || query.WithinGroupsOf.WithinGroupsOf != null) throw NotSupported("Nested aggregation within the groups of another aggregation");
                if (query.WithinGroupsOf.Source.TableName != query.Source.TableName) throw NotSupported("Aggregation within the groups of another table");
                plan.Within = await AggregateAsync(query.WithinGroupsOf, getDefinition, false);
                foreach (var group in query.WithinGroupsOf.Groups) plan.WithinColumns.Add(GroupColumn(scope, group));
            }

            //結合で読む列: 結合先の列・この結合の列を使う項目・この結合を元にする結合の元の列
            var columns = plan.Groups.Concat(plan.Displays.OfType<AggregateColumn>()).Concat(plan.Measures.Where(e => e.Column != null).Select(e => e.Column!))
                .Concat(plan.WithinColumns).ToList();
            foreach (var join in plan.Joins)
            {
                join.AddSelectColumn(join.DestinationColumn);
                foreach (var column in columns.Where(e => e.Alias == join.Alias)) join.AddSelectColumn(column.Column);
                foreach (var child in plan.Joins.Where(e => e.SourceAlias == join.Alias)) join.AddSelectColumn(child.SourceColumn);
            }

            var where = await WhereAsync(query.Source.Where, scope, getDefinition);
            if (where is ConstNode constant)
            {
                if (!constant.Value) plan.IsEmpty = true;
            }
            else
            {
                plan.Where = where;
            }
            return plan;
        }

        //軸の列。日付の区切りは丸める前に足す時差と、年度の開始月までのずれ (年と四半期だけ) にする
        static AggregateColumn GroupColumn(Scope scope, ConnectorAggregateGroup group)
        {
            var (alias, name) = scope.Resolve(group.Column);
            if (group.Bucket == null) return new AggregateColumn(alias, name);
            if (scope.Kind(alias, name) is not (FileMakerColumnKind.Date or FileMakerColumnKind.DateTime))
                throw new FileMakerException($"Only a date or timestamp field can be grouped by a period of a date (field '{name}').");
            var fiscal = 0;
            if (group.Bucket is DateBucket.Year or DateBucket.Quarter)
            {
                if (group.FiscalYearStartMonth is < 1 or > 12) throw new FileMakerException($"The first month of the fiscal year must be 1 to 12 ({group.FiscalYearStartMonth}).");
                fiscal = group.FiscalYearStartMonth - 1;
            }
            return new AggregateColumn(alias, name, new DateBucketSpec(group.Bucket.Value, group.UtcOffsetMinutes, fiscal));
        }
    }
}
