using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.Repository.Match;
using System.Globalization;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Server
{
    /// <summary>
    /// 読み出しの計画 (<see cref="ODataRead"/> / <see cref="ODataAggregate"/>) を OData の要求で実行する。
    /// 別の表を読んで値を集める条件 (結合先の列の条件・一覧をまたぐ条件) は、値を集めてから主表の条件 (列 eq a or 列 eq b ...) に読み替える。
    /// 条件が 1 回の要求の URL に収まらない (<see cref="Fits"/>) ときは要求を分けて全部読み、メモリで重ね・並べ・ページを切る。
    /// どの読み方でも MaxRows を超えたらエラーにする (黙って切り捨てない)。
    /// </summary>
    static class ODataExecutor
    {
        // ---------------------------------------------------------------- 一覧・件数

        internal static async Task<ConnectorSelectResult> ReadAsync(FileMakerConnection connection, ODataRead read)
        {
            var result = new ConnectorSelectResult();
            var maxRows = connection.Settings.MaxRows;
            var joins = NeededJoins(read.Joins, read.MainAlias, read.Columns.Select(e => e.Alias).Concat(read.Order.Select(e => e.Alias)));
            var filter = read.IsEmpty ? new ConstNode(false) : read.Where == null ? null : await ResolveAsync(connection, read.Where, read.Definition);
            if (filter is ConstNode constant)
            {
                if (!constant.Value)
                {
                    if (read.IncludeTotalCount) result.TotalCount = 0;
                    return result;
                }
                filter = null;
            }
            //$filter に使える量は、この要求の $filter 以外の部分 ($select・$orderby・ページ) を引いた残り
            read.Filter = null;
            var fits = Fits(filter, OData.FilterRoom(connection.TableUrl(read.Table), read.ToQuery().Length));
            read.Filter = filter == null || !fits ? null : OData.Render(filter, true);
            //条件に合う行を全部読む読み方か (要求を分ける・結合先の列で並べる)。そのときは件数も読んだ行を数える
            var readsAll = !fits || read.HasJoinedOrder;

            if (read.IncludeTotalCount && (!readsAll || read.Limit == 0))
            {
                //件数は GET {表}/$count?$filter=... (一覧の件数の注釈の名前に頼らない)。要求を分けたときは分けて読んだ行を数える
                result.TotalCount = fits
                    ? ToCount(await connection.ReadCountAsync(connection.TableUrl(read.Table) + read.ToCountQuery()))
                    : (await ReadFilteredAsync(connection, read.Table, read.Definition, filter!, read.Definition.KeyColumns, maxRows)).Count;
            }
            if (read.Limit == 0) return result;

            List<Dictionary<string, object?>> mainRows;
            Dictionary<string, List<Dictionary<string, object?>?>> rowsByAlias;
            if (!readsAll)
            {
                //そのまま 1 回の要求 (並び・ページングも FileMaker)
                mainRows = (await FileMakerConnector.ReadRowsAsync(connection, connection.TableUrl(read.Table) + read.ToQuery(), read.Limit, read.Limit == null ? maxRows : null))
                    .Select(e => FileMakerConnector.ToValues(read.Definition, e)).ToList();
                rowsByAlias = await JoinAsync(connection, read.MainAlias, joins, mainRows);
            }
            else
            {
                //条件に合う行を全部読み (MaxRows まで)、メモリで並べてページを切る
                var columns = read.SelectColumns.Count == 0 ? new List<string>()
                    : read.SelectColumns.Concat(read.Definition.KeyColumns).Concat(read.Order.Where(e => e.Alias == read.MainAlias).Select(e => e.Column)).Distinct().ToList();
                mainRows = filter == null
                    ? await ReadAllAsync(connection, read.Table, read.Definition, columns, maxRows)
                    : await ReadFilteredAsync(connection, read.Table, read.Definition, filter, columns, maxRows);
                if (read.IncludeTotalCount) result.TotalCount = mainRows.Count;
                if (read.HasJoinedOrder)
                {
                    rowsByAlias = await JoinAsync(connection, read.MainAlias, joins, mainRows);
                    var order = SortOrder(read, rowsByAlias, mainRows.Count);
                    order = Page(order, read.Offset, read.Limit);
                    mainRows = order.Select(i => mainRows[i]).ToList();
                    rowsByAlias = rowsByAlias.ToDictionary(e => e.Key, e => order.Select(i => e.Value[i]).ToList());
                }
                else
                {
                    var single = new Dictionary<string, List<Dictionary<string, object?>?>> { [read.MainAlias] = mainRows.Cast<Dictionary<string, object?>?>().ToList() };
                    var order = Page(SortOrder(read, single, mainRows.Count), read.Offset, read.Limit);
                    mainRows = order.Select(i => mainRows[i]).ToList();
                    rowsByAlias = await JoinAsync(connection, read.MainAlias, joins, mainRows);
                }
            }

            for (var i = 0; i < mainRows.Count; i++)
            {
                var row = new object?[read.Columns.Count];
                for (var c = 0; c < row.Length; c++)
                {
                    object? value = null;
                    rowsByAlias[read.Columns[c].Alias][i]?.TryGetValue(read.Columns[c].Column, out value);
                    row[c] = value;
                }
                result.Rows.Add(row);
            }
            return result;
        }

        /// <summary>条件に合う行の数 (書き込みの前の確かめ)。条件は主表の比較だけ (1 回の要求に書ける)。</summary>
        internal static async Task<int> CountAsync(FileMakerConnection connection, string table, FilterNode filter)
        {
            filter = OData.Fold(filter);
            if (filter is ConstNode constant && !constant.Value) return 0;
            var query = new List<(string, string)>();
            if (filter is not ConstNode) query.Add(("$filter", OData.Render(filter, true)));
            return ToCount(await connection.ReadCountAsync(connection.TableUrl(table) + "/$count" + OData.ToQueryString(query)));
        }

        static int ToCount(long count) => checked((int)count);

        //主表の行に結合先の行を付ける (別名 → 行ごとの値。結合先が無い行は null)
        static async Task<Dictionary<string, List<Dictionary<string, object?>?>>> JoinAsync(FileMakerConnection connection, string mainAlias, List<ODataJoin> joins, List<Dictionary<string, object?>> mainRows)
        {
            var rowsByAlias = new Dictionary<string, List<Dictionary<string, object?>?>> { [mainAlias] = mainRows.Cast<Dictionary<string, object?>?>().ToList() };
            foreach (var join in joins) rowsByAlias[join.Alias] = await FileMakerConnector.ReadJoinAsync(connection, join, rowsByAlias[join.SourceAlias]);
            return rowsByAlias;
        }

        //使う別名とその結合元をたどった結合だけ (from の順のまま)。条件だけに使う結合は読まない (条件は値を集めて読み替え済み)
        static List<ODataJoin> NeededJoins(List<ODataJoin> joins, string mainAlias, IEnumerable<string> aliases)
        {
            var needed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var alias in aliases)
            {
                for (var a = alias; a != mainAlias && needed.Add(a);) a = joins.First(e => e.Alias == a).SourceAlias;
            }
            return joins.Where(e => needed.Contains(e.Alias)).ToList();
        }

        static List<int> Page(List<int> order, int offset, int? limit)
            => order.Skip(offset).Take(limit ?? int.MaxValue).ToList();

        //メモリでの並び。並びの項目のあとにキーの列 (順序を決めるため)。空の値は昇順で先・降順で後 (OData の $orderby で FileMaker が並べる向きと揃える想定。実物は未確認)
        static List<int> SortOrder(ODataRead read, Dictionary<string, List<Dictionary<string, object?>?>> rowsByAlias, int count)
        {
            var keys = read.Order.Select(e => (e.Alias, e.Column, e.Descending)).ToList();
            foreach (var key in read.Definition.KeyColumns)
            {
                if (!keys.Any(e => e.Alias == read.MainAlias && e.Column == key)) keys.Add((read.MainAlias, key, false));
            }
            object? Value(int row, string alias, string column)
            {
                object? value = null;
                rowsByAlias[alias][row]?.TryGetValue(column, out value);
                return value;
            }
            var order = Enumerable.Range(0, count).ToList();
            order.Sort((a, b) =>
            {
                foreach (var (alias, column, descending) in keys)
                {
                    var compare = CompareNullsFirst(Value(a, alias, column), Value(b, alias, column));
                    if (compare != 0) return descending ? -compare : compare;
                }
                return a.CompareTo(b);
            });
            return order;
        }

        static int CompareNullsFirst(object? a, object? b)
        {
            if (a == null) return b == null ? 0 : -1;
            if (b == null) return 1;
            return CompareValues(a, b);
        }

        /// <summary>値どうしの比較 (数値は数値・日付と時刻はその型・文字は序数)。型が違えば文字にして比べる。</summary>
        internal static int CompareValues(object a, object b)
        {
            if (a is decimal da && b is decimal db) return da.CompareTo(db);
            if (a is string sa && b is string sb) return string.CompareOrdinal(sa, sb);
            if (a.GetType() == b.GetType() && a is IComparable comparable) return comparable.CompareTo(b);
            return string.CompareOrdinal(OData.KeyText(a), OData.KeyText(b));
        }

        // ---------------------------------------------------------------- 条件の読み替え

        /// <summary>
        /// 条件の中の「別の表を読んで集める値との一致」(<see cref="InSetNode"/>) を、値を集めて <see cref="ValuesNode"/> にし、畳み直す。
        /// 集めた値が無ければ偽。table はこの条件で絞る表 (値の書き方を列の種類に合わせる)。
        /// 結果の not は集めた値との一致の直前まで押し下げてある (<see cref="OData.PushNotToValues"/>)。
        /// </summary>
        internal static async Task<FilterNode> ResolveAsync(FileMakerConnection connection, FilterNode node, FileMakerTableDefinition table)
        {
            var cache = new Dictionary<KeySource, List<object>>(ReferenceEqualityComparer.Instance);
            return OData.PushNotToValues(OData.Fold(await ResolveCoreAsync(connection, OData.Fold(node), table, cache)));
        }

        static async Task<FilterNode> ResolveCoreAsync(FileMakerConnection connection, FilterNode node, FileMakerTableDefinition table, Dictionary<KeySource, List<object>> cache)
        {
            switch (node)
            {
                case InSetNode inSet:
                    {
                        if (!cache.TryGetValue(inSet.Source, out var values))
                        {
                            values = await ReadKeysAsync(connection, inSet.Source);
                            cache[inSet.Source] = values;
                        }
                        var kind = table.FindColumn(inSet.Column)!.Kind;
                        var literals = new List<KeyLiteral>();
                        foreach (var value in values)
                        {
                            //列の種類で書けない値 (数字の列に文字・日付の列に時刻のある日時など) はその列のどの行とも一致しない。
                            //突き合わせの文字も列の種類に寄せた値で作る (読んだ行の値と同じ型にする)
                            var normalized = OData.NormalizeFor(kind, value);
                            var literal = normalized == null ? null : OData.LiteralFor(kind, normalized);
                            if (literal != null) literals.Add(new KeyLiteral(OData.KeyText(normalized!), literal));
                        }
                        return literals.Count == 0 ? new ConstNode(false) : new ValuesNode(inSet.Column, literals);
                    }
                case NotNode not:
                    return new NotNode(await ResolveCoreAsync(connection, not.Child, table, cache));
                case AndNode and:
                    {
                        var children = new List<FilterNode>();
                        foreach (var child in and.Children) children.Add(await ResolveCoreAsync(connection, child, table, cache));
                        return new AndNode(children);
                    }
                case OrNode or:
                    {
                        var children = new List<FilterNode>();
                        foreach (var child in or.Children) children.Add(await ResolveCoreAsync(connection, child, table, cache));
                        return new OrNode(children);
                    }
                default:
                    return node;
            }
        }

        //別の表を条件で読んで、1 つの列の値を集める (重ならない・null は除く)。読む行は MaxRows まで
        static async Task<List<object>> ReadKeysAsync(FileMakerConnection connection, KeySource source)
        {
            var filter = await ResolveAsync(connection, source.Filter, source.Definition);
            if (filter is ConstNode { Value: false }) return new();
            var columns = new List<string> { source.Column };
            var rows = filter is ConstNode
                ? await ReadAllAsync(connection, source.Table, source.Definition, columns, connection.Settings.MaxRows)
                : await ReadFilteredAsync(connection, source.Table, source.Definition, filter, columns, connection.Settings.MaxRows);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var values = new List<object>();
            foreach (var row in rows)
            {
                if (!row.TryGetValue(source.Column, out var value) || value == null) continue;
                if (seen.Add(OData.KeyText(value))) values.Add(value);
            }
            return values;
        }

        /// <summary>条件を 1 回の要求に書けるか (集めた値と比較の量が room (<see cref="OData.FilterRoom"/>) 以下。集めた値が無い条件は分けられないのでそのまま書く)。</summary>
        internal static bool Fits(FilterNode? filter, int room) => filter == null || !HasValues(filter) || Atoms(filter) <= room;

        static bool HasValues(FilterNode node) => OData.HasValues(node);

        //条件の量 (URL にしたときの $filter のバイト数の上界 = OData.ValueCost / TermCost。集めた値の not は列が空の行を明示する比較も数える)
        static int Atoms(FilterNode node) => node switch
        {
            ValuesNode values => values.Values.Sum(e => OData.ValueCost(values.Column, e.Literal)) + NestCost,
            NotNode { Child: ValuesNode values } => values.Values.Sum(e => OData.ValueCost(values.Column, e.Literal)) + OData.NotValuesCost(values.Column),
            TermNode term => OData.TermCost(term.Text),
            NotNode not => Atoms(not.Child),
            AndNode and => and.Children.Sum(Atoms) + and.Children.Count * NestCost,
            OrNode or => or.Children.Sum(Atoms) + or.Children.Count * NestCost,
            _ => 0,
        };

        //and / or の子 1 つごとの括弧と区切り ("(...) and " の URL での長さ)
        const int NestCost = 12;

        //条件なしで全部読む (MaxRows まで)
        static async Task<List<Dictionary<string, object?>>> ReadAllAsync(FileMakerConnection connection, string table, FileMakerTableDefinition definition, List<string> columns, int maxRows)
        {
            var query = new List<(string, string)>();
            if (columns.Count != 0) query.Add(("$select", string.Join(",", columns.Distinct().Select(OData.Name))));
            return (await FileMakerConnector.ReadRowsAsync(connection, connection.TableUrl(table) + OData.ToQueryString(query), null, maxRows))
                .Select(e => FileMakerConnector.ToValues(definition, e)).ToList();
        }

        /// <summary>
        /// 条件に合う行を全部読む (順不同・MaxRows まで)。columns が空なら $select を付けない (全部の列)。
        /// 1 回の要求に書けない条件 (集めた値と比較の量が URL に収まらない = <see cref="Fits"/>) は、and でつながる条件ごとに分けて:
        /// <list type="bullet">
        /// <item>集めた値を含まない条件 (主表の比較) と、集めた値を含む条件のうち収まるもの (値の少ない順) は要求に書く</item>
        /// <item>残りの条件は読んだ行をメモリで評価する。要求には、その条件の集めた値との一致を「真」に緩めた条件 (主表の比較だけ) を書いて読む行を絞る。
        ///   条件の中の主表の比較の真偽は、その比較を足した要求でキーを読んで知る (比較ごとに 1 回。FileMaker の比較の意味のまま)</item>
        /// <item>要求に書いた条件に読む行を絞る一致が無ければ、メモリで評価する条件のうち「集めた値との一致の or」を 1 つ選び、値を組に分けて要求に書く (組ごとに 1 回)</item>
        /// </list>
        /// 要求の数は (組の数) × (1 + メモリで評価する条件の中の主表の比較の数) まで (条件の大きさに比例する)。分けた結果はキーで重ねを除き、合わせて MaxRows を超えたらエラー。
        /// </summary>
        internal static async Task<List<Dictionary<string, object?>>> ReadFilteredAsync(
            FileMakerConnection connection, string table, FileMakerTableDefinition definition, FilterNode filter, IEnumerable<string> columns, int maxRows)
        {
            var select = columns.ToList();
            filter = OData.PushNotToValues(filter);
            if (filter is ConstNode constant) return constant.Value ? await ReadAllAsync(connection, table, definition, select, maxRows) : new();
            //$filter に使える量。$select は、メモリで評価する条件の列を足した一番長い形で見積もる
            var budget = OData.FilterRoom(connection.TableUrl(table),
                select.Count == 0 ? 0 : OData.SelectLength(select.Concat(definition.KeyColumns).Concat(ValueColumns(filter))));
            if (Fits(filter, budget)) return await ReadOnceAsync(connection, table, definition, filter, select, maxRows);

            //and でつながる条件ごとに、要求に書くか (inRequest) メモリで評価するかを決める
            var conjuncts = filter is AndNode top ? top.Children : new List<FilterNode> { filter };
            var relaxed = conjuncts.Select(Relax).ToList();
            var inRequest = conjuncts.Select(e => !HasValues(e)).ToArray();
            var indices = Enumerable.Range(0, conjuncts.Count).ToList();
            //主表の比較の真偽を知る要求 (比較 and 要求の条件) も 1 回に収まるよう、その比較の分を空けておく
            var allTerms = new Dictionary<string, FilterNode>(StringComparer.Ordinal);
            foreach (var i in indices.Where(i => !inRequest[i])) CollectTerms(conjuncts[i], allTerms);
            var termRoom = allTerms.Values.Select(Atoms).DefaultIfEmpty(0).Max();
            var used = indices.Sum(i => inRequest[i] ? Atoms(conjuncts[i]) : Atoms(relaxed[i]));
            foreach (var i in indices.Where(i => !inRequest[i]).OrderBy(i => Atoms(conjuncts[i])).ToList())
            {
                var extra = Atoms(conjuncts[i]) - Atoms(relaxed[i]);
                if (budget - termRoom < used + extra) continue;
                inRequest[i] = true;
                used += extra;
            }
            var memory = indices.Where(i => !inRequest[i]).ToList();

            //要求に書いた条件に読む行を絞る一致が無ければ、メモリで評価する条件のうち値の少ない「一致の or」を、値を組に分けて要求に書く
            int? driver = null;
            if (!indices.Any(i => inRequest[i] && IsDrivable(conjuncts[i])))
                driver = memory.Where(i => IsDrivable(conjuncts[i])).OrderBy(i => Atoms(conjuncts[i])).Select(i => (int?)i).FirstOrDefault();
            var baseFilter = OData.Fold(new AndNode(indices.Select(i => inRequest[i] ? conjuncts[i] : relaxed[i]).ToList()));

            //メモリで評価する条件の中の主表の比較 (集めた値を含まない一番外側の部分)。真偽は要求でキーを読んで知る
            var terms = new Dictionary<string, FilterNode>(StringComparer.Ordinal);
            foreach (var i in memory.Where(i => i != driver)) CollectTerms(conjuncts[i], terms);

            var pieces = new List<FilterNode?> { null };
            if (driver != null)
            {
                var room = budget - Atoms(baseFilter) - termRoom;
                if (MinPieceRoom <= room)
                {
                    pieces = DriverPieces(conjuncts[driver.Value], room);
                }
                else
                {
                    //組に分けても 1 回に書けないときは、その条件もメモリで評価する
                    CollectTerms(conjuncts[driver.Value], terms);
                    driver = null;
                }
            }
            var evaluate = memory.Where(i => i != driver).Select(i => conjuncts[i]).ToList();

            var readColumns = select;
            if (select.Count != 0)
                readColumns = select.Concat(definition.KeyColumns).Concat(evaluate.SelectMany(ValueColumns)).Distinct().ToList();

            var result = new List<Dictionary<string, object?>>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var piece in pieces)
            {
                var unit = piece == null ? baseFilter : OData.Fold(new AndNode(new List<FilterNode> { piece, baseFilter }));
                if (unit is ConstNode { Value: false }) continue;
                var rows = unit is ConstNode
                    ? await ReadAllAsync(connection, table, definition, readColumns, maxRows)
                    : await ReadOnceAsync(connection, table, definition, unit, readColumns, maxRows);

                //主表の比較ごとに、この要求の中でその比較が真の行のキー
                var termKeys = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
                if (rows.Count != 0)
                {
                    foreach (var (text, term) in terms)
                    {
                        var termFilter = OData.Fold(new AndNode(new List<FilterNode> { term, unit }));
                        var termRows = termFilter is ConstNode c
                            ? (c.Value ? await ReadAllAsync(connection, table, definition, definition.KeyColumns.ToList(), maxRows) : new())
                            : await ReadOnceAsync(connection, table, definition, termFilter, definition.KeyColumns.ToList(), maxRows);
                        termKeys[text] = termRows.Select(e => RowKey(definition, e)).ToHashSet(StringComparer.Ordinal);
                    }
                }

                foreach (var row in rows)
                {
                    var key = RowKey(definition, row);
                    if (seen.Contains(key)) continue;
                    if (!evaluate.All(e => Evaluate(e, row, term => termKeys[OData.Render(term, true)].Contains(key)))) continue;
                    seen.Add(key);
                    result.Add(row);
                }
                if (maxRows < result.Count) throw TooManyRows(maxRows);
            }
            return result;
        }

        //値を組に分けて要求に書くのに要る空き (これより狭いと組が細かくなりすぎるので、その条件もメモリで評価する)
        const int MinPieceRoom = 500;

        //1 回の要求で読む (MaxRows まで)
        static async Task<List<Dictionary<string, object?>>> ReadOnceAsync(
            FileMakerConnection connection, string table, FileMakerTableDefinition definition, FilterNode filter, List<string> select, int maxRows)
        {
            var query = new List<(string, string)>();
            if (select.Count != 0) query.Add(("$select", string.Join(",", select.Distinct().Select(OData.Name))));
            query.Add(("$filter", OData.Render(filter, true)));
            return (await FileMakerConnector.ReadRowsAsync(connection, connection.TableUrl(table) + OData.ToQueryString(query), null, maxRows))
                .Select(e => FileMakerConnector.ToValues(definition, e)).ToList();
        }

        //集めた値との一致 (とその not) を「真」に緩めた条件 (主表の比較だけが残る。元の条件に合う行はこの条件にも合う)
        static FilterNode Relax(FilterNode node) => OData.Fold(RelaxCore(node));

        static FilterNode RelaxCore(FilterNode node) => node switch
        {
            ValuesNode or NotNode { Child: ValuesNode } => new ConstNode(true),
            AndNode and => new AndNode(and.Children.Select(RelaxCore).ToList()),
            OrNode or => new OrNode(or.Children.Select(RelaxCore).ToList()),
            _ => node,
        };

        //値を組に分けて要求に書ける条件: 集めた値との一致か、一致と主表の比較の or (一致を 1 つ以上含む)
        static bool IsDrivable(FilterNode node) => node switch
        {
            ValuesNode => true,
            OrNode or => or.Children.Any(e => e is ValuesNode) && or.Children.All(e => e is ValuesNode || !HasValues(e)),
            _ => false,
        };

        //値を組に分けた要求の条件: 一致は値を量 room ずつ、主表の比較はまとめて 1 つ。どれかに合う行がその条件に合う行
        static List<FilterNode?> DriverPieces(FilterNode driver, int room)
        {
            var children = driver is OrNode or ? or.Children : new List<FilterNode> { driver };
            var pieces = new List<FilterNode?>();
            foreach (var values in children.OfType<ValuesNode>())
            {
                foreach (var batch in OData.Batches(values.Values, e => OData.ValueCost(values.Column, e.Literal), room))
                    pieces.Add(new ValuesNode(values.Column, batch));
            }
            var others = children.Where(e => e is not ValuesNode).ToList();
            if (others.Count != 0) pieces.Add(others.Count == 1 ? others[0] : new OrNode(others));
            return pieces;
        }

        //集めた値を含まない一番外側の部分 (主表の比較) を集める。キーは $filter の文字
        static void CollectTerms(FilterNode node, Dictionary<string, FilterNode> terms)
        {
            switch (node)
            {
                case ConstNode:
                case ValuesNode:
                case NotNode { Child: ValuesNode }:
                    return;
                case AndNode all when HasValues(all):
                    foreach (var child in all.Children) CollectTerms(child, terms);
                    return;
                case OrNode any when HasValues(any):
                    foreach (var child in any.Children) CollectTerms(child, terms);
                    return;
                default:
                    terms.TryAdd(OData.Render(node, true), node);
                    return;
            }
        }

        static IEnumerable<string> ValueColumns(FilterNode node) => node switch
        {
            ValuesNode values => new[] { values.Column },
            NotNode not => ValueColumns(not.Child),
            AndNode and => and.Children.SelectMany(ValueColumns),
            OrNode or => or.Children.SelectMany(ValueColumns),
            _ => Array.Empty<string>(),
        };

        //メモリでの評価。集めた値との一致は真か偽 (列が空なら一致しない = 偽、その not は真)。主表の比較の真偽は term で知る
        static bool Evaluate(FilterNode node, Dictionary<string, object?> row, Func<FilterNode, bool> term)
        {
            if (!HasValues(node)) return node is ConstNode c ? c.Value : term(node);
            return node switch
            {
                ValuesNode values => values.Contains(row.GetValueOrDefault(values.Column)),
                NotNode { Child: ValuesNode values } => !values.Contains(row.GetValueOrDefault(values.Column)),
                AndNode and => and.Children.All(e => Evaluate(e, row, term)),
                OrNode or => or.Children.Any(e => Evaluate(e, row, term)),
                _ => throw new InvalidOperationException(),
            };
        }

        static FileMakerException TooManyRows(int maxRows)
            => new($"The query returned more than {maxRows} rows (MaxRows of the FileMaker data source). Narrow the condition or use paging.", FileMakerErrorKind.InvalidRequest);

        static string RowKey(FileMakerTableDefinition definition, Dictionary<string, object?> row)
            => string.Join("\u0001", definition.KeyColumns.Select(e => row.GetValueOrDefault(e) is { } value ? OData.KeyText(value) : "\u0000"));

        // ---------------------------------------------------------------- 集計

        //集計の 1 単位。$apply で読んだときは細かいグループ 1 つ (Count = 行数・Measures = その中の集計値)、メモリで集計するときは 1 行 (Count = 1)
        sealed class Member
        {
            public Dictionary<string, Dictionary<string, object?>?> Rows { get; } = new(StringComparer.Ordinal);
            public Dictionary<AggregateValue, object?>? Measures { get; set; }
            public long Count { get; set; } = 1;
        }

        /// <summary>
        /// 集計を実行する。条件・軸・集計値を $apply (filter / groupby / aggregate) にして FileMaker で集計し、
        /// 結合先の列 (軸・軸の表示名・最小・最大) は主表の結合元の列で細かく集計してから結合先を読み、メモリでまとめ直す。
        /// $apply で書けない集計 (細かく集計した値からまとめ直せない平均・重複なしの件数、結合先の列の合計・平均・重複なしの件数、複合キーの表、1 回の要求に書けない条件) は、行を読んでメモリで集計する (MaxRows まで)。
        /// 行数は countdistinct(キーの列) で数える (公式の集計関数。キーは重ならず空でない)。
        /// </summary>
        internal static async Task<ConnectorAggregateResult> AggregateAsync(FileMakerConnection connection, ODataAggregate plan)
        {
            var maxRows = connection.Settings.MaxRows;
            var filter = plan.IsEmpty ? new ConstNode(false) : plan.Where == null ? null : await ResolveAsync(connection, plan.Where, plan.Definition);
            var isEmpty = filter is ConstNode { Value: false };
            if (filter is ConstNode) filter = null;

            //行を選ぶ集計 (WithinGroupsOf): 先にその集計を実行して、選ばれた軸の値の組を集める。1 行も無ければどの行も選ばれない
            HashSet<string>? withinKeys = null;
            var withinColumns = plan.WithinColumns;
            if (plan.Within != null && !isEmpty)
            {
                var selected = await AggregateAsync(connection, plan.Within);
                if (selected.Rows.Count == 0) isEmpty = true;
                withinKeys = selected.Rows.Select(row => TupleKey(row.GroupValues)).ToHashSet(StringComparer.Ordinal);
            }

            //集計する値: 本体が渡した値と、軸の表示名 (軸の値が同じ行では同じ値なので、グループの中の最小で読む)。同じものは 1 回だけ計算する
            var displays = plan.Displays.Select(e => e == null ? null : new AggregateValue(AggregateFunction.Min, e)).ToList();
            var measures = plan.Measures.Concat(displays.OfType<AggregateValue>()).Distinct().ToList();

            //細かく集計する列 (主表): 主表の軸と、行を選ぶ集計の軸のうち主表の列と、結合先の列の元になる主表の列
            var mainGroups = plan.Groups.Where(e => e.Alias == plan.MainAlias).Select(e => e.Column).ToList();
            var joinedColumns = plan.Groups.Concat(measures.Where(e => e.Column != null).Select(e => e.Column!)).Concat(withinColumns)
                .Where(e => e.Alias != plan.MainAlias).ToList();
            var fineColumns = mainGroups.Concat(withinColumns.Where(e => e.Alias == plan.MainAlias).Select(e => e.Column))
                .Concat(joinedColumns.Select(e => RootSourceColumn(plan, e.Alias))).Distinct().ToList();
            //日付を期間に丸める軸は、丸める前の値で細かく分けてからメモリで丸めてまとめ直す (FileMaker の OData の集計に日付の関数が無い)
            var needMerge = joinedColumns.Any(e => plan.Groups.Contains(e)) || fineColumns.Any(e => !mainGroups.Contains(e)) ||
                            plan.Groups.Concat(withinColumns).Any(e => e.Bucket != null);
            var mainMeasures = measures.Where(e => e.Column != null && e.Column.Alias == plan.MainAlias).ToList();
            //結合先の列の合計・平均・重複なしの件数は行ごとに数える (細かく集計した値からは出せない) のでメモリで集計する
            var joinedRowMeasures = measures.Any(e => e.Column != null && e.Column.Alias != plan.MainAlias && e.Function is not (AggregateFunction.Min or AggregateFunction.Max));
            var useApply = plan.Definition.KeyColumns.Count == 1 && !joinedRowMeasures &&
                           Fits(filter, OData.FilterRoom(connection.TableUrl(plan.Table), ApplyQuery(plan, null, fineColumns, mainMeasures).Length + ApplyPaging(fineColumns, int.MaxValue).Length)) &&
                           !(needMerge && mainMeasures.Any(e => e.Function is AggregateFunction.Avg or AggregateFunction.CountDistinct));

            var members = new List<Member>();
            if (!isEmpty)
            {
                if (useApply)
                {
                    members = await ReadApplyAsync(connection, plan, filter, fineColumns, mainMeasures, maxRows);
                }
                else
                {
                    var columns = fineColumns.Concat(mainMeasures.Select(e => e.Column!.Column)).Concat(plan.Definition.KeyColumns).Distinct().ToList();
                    var rows = filter == null
                        ? await ReadAllAsync(connection, plan.Table, plan.Definition, columns, maxRows)
                        : await ReadFilteredAsync(connection, plan.Table, plan.Definition, filter, columns, maxRows);
                    foreach (var row in rows)
                    {
                        var member = new Member();
                        member.Rows[plan.MainAlias] = row;
                        members.Add(member);
                    }
                }
                //結合先 (結合元の値で読み、突き合わせる)
                foreach (var join in NeededJoins(plan.Joins, plan.MainAlias, joinedColumns.Select(e => e.Alias)))
                {
                    var joined = await FileMakerConnector.ReadJoinAsync(connection, join, members.Select(e => e.Rows.GetValueOrDefault(join.SourceAlias)).ToList());
                    for (var i = 0; i < members.Count; i++) members[i].Rows[join.Alias] = joined[i];
                }
                //行を選ぶ集計に合う行 (細かいグループ) だけ残す。細かいグループは突き合わせる列でも分けてあるので、グループの中で値の組は同じ
                if (withinKeys != null && withinColumns.Count != 0)
                    members = members.Where(e => withinKeys.Contains(TupleKey(withinColumns.Select(c => ValueOf(e, c))))).ToList();
            }

            //軸でまとめる (軸なしは 1 グループ。行が無くても 1 行返す)
            var groups = new List<List<Member>>();
            if (plan.Groups.Count == 0)
            {
                groups.Add(members);
            }
            else
            {
                var index = new Dictionary<string, List<Member>>(StringComparer.Ordinal);
                foreach (var member in members)
                {
                    var key = TupleKey(plan.Groups.Select(e => ValueOf(member, e)));
                    if (!index.TryGetValue(key, out var list))
                    {
                        list = new();
                        index[key] = list;
                        groups.Add(list);
                    }
                    list.Add(member);
                }
            }

            var rowsOut = new List<ConnectorAggregateRow>();
            foreach (var group in groups)
            {
                var values = measures.ToDictionary(e => e, e => Compute(e, group, plan.MainAlias, useApply));
                if (!plan.Having.All(e => IsMatch(values[plan.Measures[e.MeasureIndex]], e.Comparison, e.Value))) continue;
                var first = group.FirstOrDefault();
                rowsOut.Add(new ConnectorAggregateRow
                {
                    GroupValues = plan.Groups.Select(e => first == null ? null : ValueOf(first, e)).ToArray(),
                    GroupDisplayValues = displays.Select(e => e == null ? null : values[e]).ToArray(),
                    MeasureValues = plan.Measures.Select(e => values[e]).ToArray(),
                });
            }

            //並び (本体が渡した段を順に当てる。空の値は昇順で後・降順で先)。同じ順位は元の順のまま
            var ordered = rowsOut.Select((row, i) => (row, i)).ToList();
            ordered.Sort((a, b) =>
            {
                foreach (var order in plan.OrderBy)
                {
                    var compare = CompareBy(order, a.row, b.row);
                    if (compare != 0) return compare;
                }
                return a.i.CompareTo(b.i);
            });
            return new ConnectorAggregateResult
            {
                Rows = ordered.Take(plan.Limit ?? int.MaxValue).Select(e => e.row).ToList(),
                TotalCount = checked((int)members.Sum(e => e.Count)),
                GroupCount = rowsOut.Count,
            };
        }

        //並びの 1 段での比較
        static int CompareBy(ConnectorAggregateOrder order, ConnectorAggregateRow a, ConnectorAggregateRow b)
        {
            switch (order)
            {
                case ConnectorMeasureOrder e:
                    return CompareNullsLast(a.MeasureValues[e.MeasureIndex], b.MeasureValues[e.MeasureIndex], e.IsDescending);
                case ConnectorGroupValueOrder e:
                    return CompareNullsLast(a.GroupValues[e.GroupIndex], b.GroupValues[e.GroupIndex], e.IsDescending);
                case ConnectorGroupDisplayOrder e:
                    return CompareNullsLast(a.GroupDisplayValues[e.GroupIndex], b.GroupDisplayValues[e.GroupIndex], e.IsDescending);
                case ConnectorGroupEmptyLastOrder e:
                    return (a.GroupValues[e.GroupIndex] == null).CompareTo(b.GroupValues[e.GroupIndex] == null);
                case ConnectorGroupListOrder e:
                    {
                        var compare = Rank(e, a.GroupValues[e.GroupIndex]).CompareTo(Rank(e, b.GroupValues[e.GroupIndex]));
                        return e.IsDescending ? -compare : compare;
                    }
                default:
                    throw new InvalidOperationException();
            }
        }

        static int CompareNullsLast(object? x, object? y, bool descending)
        {
            var compare = x == null ? (y == null ? 0 : 1) : y == null ? -1 : CompareValues(x, y);
            return descending ? -compare : compare;
        }

        //候補の順 (候補に無い値・空の値は候補の数)
        static int Rank(ConnectorGroupListOrder order, object? value)
        {
            if (value == null) return order.Values.Count;
            var text = OData.KeyText(value);
            for (var i = 0; i < order.Values.Count; i++)
            {
                if (OData.KeyText(order.Values[i]) == text) return i;
            }
            return order.Values.Count;
        }

        static string RootSourceColumn(ODataAggregate plan, string alias)
        {
            var join = plan.Joins.First(e => e.Alias == alias);
            while (join.SourceAlias != plan.MainAlias) join = plan.Joins.First(e => e.Alias == join.SourceAlias);
            return join.SourceColumn;
        }

        //軸の値の組の突き合わせの文字 (空の値は空の値と一致する。値は KeyText で比べる = 軸でまとめるときと同じ)
        static string TupleKey(IEnumerable<object?> values)
            => string.Join("\u0001", values.Select(e => e is { } value ? "v" + OData.KeyText(value) : "\u0000"));

        static object? ValueOf(Member member, AggregateColumn column)
        {
            object? value = null;
            member.Rows.GetValueOrDefault(column.Alias)?.TryGetValue(column.Column, out value);
            return column.Bucket == null ? value : Truncate(value, column.Bucket);
        }

        /// <summary>
        /// 日付を期間に丸める (結果は期間の開始の日時。日付の列は 0:00 の日時として丸める)。週は月曜始まり。
        /// 時差は丸める前に足し、足した後の時刻のまま返す。年度の月のずれは、引いてから丸めて足し戻す (月の加減で日が無ければその月の末日)。
        /// </summary>
        internal static DateTime? Truncate(object? value, DateBucketSpec bucket)
        {
            DateTime c;
            switch (value)
            {
                case null: return null;
                case DateTime dateTime: c = dateTime; break;
                case DateOnly date: c = date.ToDateTime(TimeOnly.MinValue); break;
                default: throw new FileMakerException($"A value of '{value.GetType().Name}' cannot be grouped by a period of a date.");
            }
            c = c.AddMinutes(bucket.ShiftMinutes);
            switch (bucket.Unit)
            {
                case DateBucket.Hour: return new DateTime(c.Year, c.Month, c.Day, c.Hour, 0, 0);
                case DateBucket.Day: return c.Date;
                case DateBucket.Week: return c.Date.AddDays(-(((int)c.DayOfWeek + 6) % 7));
                case DateBucket.Month: return new DateTime(c.Year, c.Month, 1);
            }
            var s = c.AddMonths(-bucket.FiscalMonths);
            var start = bucket.Unit == DateBucket.Quarter ? new DateTime(s.Year, (s.Month - 1) / 3 * 3 + 1, 1) : new DateTime(s.Year, 1, 1);
            return start.AddMonths(bucket.FiscalMonths);
        }

        //件数は行数、それ以外は空の値を除いて集計し、値が 1 つも無ければ null
        static object? Compute(AggregateValue call, List<Member> members, string mainAlias, bool fromApply)
        {
            if (call.Column == null) return members.Sum(e => e.Count);
            var direct = fromApply && call.Column.Alias == mainAlias;
            if (direct && call.Function is AggregateFunction.Avg or AggregateFunction.CountDistinct)
            {
                //細かいグループと軸のグループが同じときだけ (まとめ直しが要るときはメモリで集計している)
                if (members.Count == 0) return call.Function == AggregateFunction.CountDistinct ? 0L : null;
                if (members.Count != 1) throw new InvalidOperationException();
                return members[0].Measures![call];
            }
            var values = members.Select(e => direct ? e.Measures![call] : ValueOf(e, call.Column)).Where(e => e != null).Select(e => e!).ToList();
            switch (call.Function)
            {
                case AggregateFunction.CountDistinct:
                    return (long)values.Select(OData.KeyText).Distinct(StringComparer.Ordinal).Count();
                case AggregateFunction.Sum:
                    return values.Count == 0 ? null : values.Sum(OData.ToDecimal);
                case AggregateFunction.Avg:
                    return values.Count == 0 ? null : values.Sum(OData.ToDecimal) / values.Count;
                case AggregateFunction.Min:
                    return values.Count == 0 ? null : values.Aggregate((a, b) => CompareValues(a, b) <= 0 ? a : b);
                case AggregateFunction.Max:
                    return values.Count == 0 ? null : values.Aggregate((a, b) => CompareValues(a, b) >= 0 ? a : b);
                default:
                    throw new InvalidOperationException();
            }
        }

        static bool IsMatch(object? value, ConnectorComparison comparison, decimal right)
        {
            if (value == null) return false;
            var left = OData.ToDecimal(value);
            return comparison switch
            {
                ConnectorComparison.Equal => left == right,
                ConnectorComparison.NotEqual => left != right,
                ConnectorComparison.LessThan => left < right,
                ConnectorComparison.LessThanOrEqual => left <= right,
                ConnectorComparison.GreaterThan => left > right,
                ConnectorComparison.GreaterThanOrEqual => left >= right,
                _ => throw new InvalidOperationException(),
            };
        }

        const string CountAlias = "clb_n";
        static string MeasureAlias(int index) => "clb_m" + index.ToString(CultureInfo.InvariantCulture);

        static string ApplyFunction(AggregateFunction function) => function switch
        {
            AggregateFunction.Sum => "sum",
            AggregateFunction.Avg => "average",
            AggregateFunction.Min => "min",
            AggregateFunction.Max => "max",
            AggregateFunction.CountDistinct => "countdistinct",
            _ => throw new InvalidOperationException(),
        };

        /// <summary>
        /// $apply の文: groupby((列,...),aggregate(キー with countdistinct as clb_n, 列 with sum as clb_m0, ...)) か、軸が無ければ aggregate(...)。
        /// 条件は $apply の filter(...) でなく $filter に書く (<see cref="ApplyQuery"/>。実物 26.0.3 は filter(...) の変換を -1002 で断り、$filter を集計の前に当てる)。
        /// </summary>
        internal static string ApplyText(ODataAggregate plan, List<string> fineColumns, List<AggregateValue> mainMeasures)
        {
            var items = new List<string> { $"{OData.Name(plan.Definition.KeyColumns[0])} with countdistinct as {CountAlias}" };
            for (var i = 0; i < mainMeasures.Count; i++)
            {
                items.Add($"{OData.Name(mainMeasures[i].Column!.Column)} with {ApplyFunction(mainMeasures[i].Function)} as {MeasureAlias(i)}");
            }
            var aggregate = "aggregate(" + string.Join(",", items) + ")";
            return fineColumns.Count == 0 ? aggregate : "groupby((" + string.Join(",", fineColumns.Select(OData.Name)) + ")," + aggregate + ")";
        }

        /// <summary>集計の要求の問い合わせ: [$filter=条件&amp;]$apply=...。</summary>
        internal static string ApplyQuery(ODataAggregate plan, FilterNode? filter, List<string> fineColumns, List<AggregateValue> mainMeasures)
        {
            var query = new List<(string, string)>();
            if (filter != null) query.Add(("$filter", OData.Render(filter, true)));
            query.Add(("$apply", ApplyText(plan, fineColumns, mainMeasures)));
            return OData.ToQueryString(query);
        }

        /// <summary>$apply の結果の 1 回の応答の行数の上限 (実物 26.0.3 は groupby の組が 10,000 を超えても 10,000 組だけ返し、続きのリンクを付けない)。</summary>
        internal const int ApplyPageSize = 10000;

        //$apply の結果を全部読む。軸のある集計は、軸で並べて $top / $skip でページに分けて読む (黙って 10,000 組で切れないように)。MaxRows を超えたらエラー
        static async Task<List<JsonElement>> ReadApplyRowsAsync(FileMakerConnection connection, ODataAggregate plan, FilterNode? filter, List<string> fineColumns,
            List<AggregateValue> mainMeasures, int maxRows)
        {
            var url = connection.TableUrl(plan.Table) + ApplyQuery(plan, filter, fineColumns, mainMeasures);
            if (fineColumns.Count == 0) return await FileMakerConnector.ReadRowsAsync(connection, url, null, maxRows);
            var rows = new List<JsonElement>();
            while (true)
            {
                var page = await FileMakerConnector.ReadRowsAsync(connection, url + ApplyPaging(fineColumns, rows.Count), null, ApplyPageSize);
                rows.AddRange(page);
                if (maxRows < rows.Count) throw TooManyRows(maxRows);
                if (page.Count < ApplyPageSize) return rows;
            }
        }

        //軸のある集計のページの指定 ($apply の後ろに足す。軸が無ければ空)。URL の長さの見積もりにも使う
        static string ApplyPaging(List<string> fineColumns, int skip)
            => fineColumns.Count == 0 ? string.Empty
                : "&" + OData.ToQueryString(new() { ("$orderby", string.Join(",", fineColumns.Select(OData.Name))) })[1..]
                  + "&$top=" + ApplyPageSize.ToString(CultureInfo.InvariantCulture) + "&$skip=" + skip.ToString(CultureInfo.InvariantCulture);

        static async Task<List<Member>> ReadApplyAsync(FileMakerConnection connection, ODataAggregate plan, FilterNode? filter, List<string> fineColumns,
            List<AggregateValue> mainMeasures, int maxRows)
        {
            var members = new List<Member>();
            foreach (var element in await ReadApplyRowsAsync(connection, plan, filter, fineColumns, mainMeasures, maxRows))
            {
                var member = new Member { Measures = new() };
                var row = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var name in fineColumns)
                {
                    var column = plan.Definition.FindColumn(name)!;
                    row[name] = element.TryGetProperty(name, out var value) ? FileMakerConnector.ConvertResult(plan.Table, column, value) : null;
                }
                member.Rows[plan.MainAlias] = row;
                member.Count = (long)(ReadNumber(element, CountAlias) ?? 0m);
                for (var i = 0; i < mainMeasures.Count; i++)
                {
                    var measure = mainMeasures[i];
                    if (!element.TryGetProperty(MeasureAlias(i), out var value) || value.ValueKind == JsonValueKind.Null)
                    {
                        member.Measures[measure] = null;
                        continue;
                    }
                    //最小・最大は列の種類の値 (日付・文字など)、それ以外は数値
                    member.Measures[measure] = measure.Function is AggregateFunction.Min or AggregateFunction.Max
                        ? FileMakerConnector.ConvertResult(plan.Table, plan.Definition.FindColumn(measure.Column!.Column)!, value)
                        : ReadNumber(element, MeasureAlias(i));
                    if (measure.Function == AggregateFunction.CountDistinct && member.Measures[measure] is decimal d) member.Measures[measure] = (long)d;
                }
                //軸なしの集計で行が 0 件のとき、件数 0 の 1 行が返るかもしれない (グループとしては数えない)
                if (fineColumns.Count == 0 && member.Count == 0) continue;
                members.Add(member);
            }
            return members;
        }

        //集計値の数値 (JSON の数値か、数値の文字)。$apply の応答の形は実物で未確認なので両方読む
        static decimal? ReadNumber(JsonElement element, string name)
        {
            if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null) return null;
            if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var d)) return d;
            if (value.ValueKind == JsonValueKind.String && decimal.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)) return parsed;
            throw new FileMakerException($"FileMaker returned an aggregate value that cannot be read as a number ('{name}'): '{value.GetRawText()}'.", FileMakerErrorKind.Unknown);
        }
    }
}
