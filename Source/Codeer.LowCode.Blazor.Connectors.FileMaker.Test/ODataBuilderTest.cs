using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.Repository.Match;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>
    /// 本体が渡す問い合わせの部品 (ConnectorSelectQuery / ConnectorAggregateQuery・条件は ConnectorCondition の木) → OData の要求の計画。
    /// 部品は本体が組む形を手で書いたもの (本体を通す確かめは FileMakerConnectorTest とモック相手のテスト)。
    /// 本体は否定を葉まで押し下げ、定数を畳み、値の null を葉で決めてから渡すので、not・定数 (根の「合う行なし」を除く)・null の値は来ない。
    /// </summary>
    public class ODataBuilderTest
    {
        //URL の値の符号化 (カンマは生のまま。OData.ToQueryString と同じ)
        static string Escape(string value) => OData.EscapeQueryValue(value);

        static readonly List<FileMakerTableDefinition> _tables = FileMakerTableDefinition.ParseEdmx(TestMetadata.Edmx);

        static Task<FileMakerTableDefinition> GetDefinition(string name)
            => Task.FromResult(_tables.FirstOrDefault(e => e.Name == name) ?? throw new FileMakerException($"no table {name}", FileMakerErrorKind.NotFound));

        // ---------------------------------------------------------------- 部品を書く道具

        static ConnectorColumnRef C(string name, int? join = null) => new() { Name = name, JoinId = join };

        static ConnectorSelectQuery Query(string table, ConnectorCondition? where, params string[] columns)
            => new() { Source = new ConnectorRowSource { TableName = table, Where = where }, Columns = columns.Select(e => C(e)).ToList() };

        static ConnectorColumnOrder Order(string name, bool descending = false, int? join = null) => new() { Column = C(name, join), IsDescending = descending };

        static ConnectorJoin Join(int id, string table, ConnectorColumnRef from, string to, bool asText = false)
            => new() { JoinId = id, TableName = table, FromColumn = from, ToColumnName = to, CompareAsText = asText };

        static ConnectorCompareCondition Cmp(string column, ConnectorComparison comparison, object value, int? join = null)
            => new() { Column = C(column, join), Comparison = comparison, Value = value };
        static ConnectorCompareCondition Eq(string column, object value, int? join = null) => Cmp(column, ConnectorComparison.Equal, value, join);
        static ConnectorCompareCondition Ne(string column, object value, int? join = null) => Cmp(column, ConnectorComparison.NotEqual, value, join);
        static ConnectorAndCondition And(params ConnectorCondition[] conditions) => new() { Conditions = conditions.ToList() };
        static ConnectorOrCondition Or(params ConnectorCondition[] conditions) => new() { Conditions = conditions.ToList() };
        static ConnectorIsNullCondition IsNull(string column, bool isNot = false, int? join = null) => new() { Column = C(column, join), IsNot = isNot };
        static ConnectorInCondition In(string column, bool isNot, params object[] values) => new() { Column = C(column), IsNot = isNot, Values = values.ToList() };
        static ConnectorContainsCondition Contains(string column, string text, bool isNot = false, int? join = null) => new() { Column = C(column, join), Text = text, IsNot = isNot };
        static ConnectorOuterColumnCondition Outer(string column, string outerColumn, ConnectorComparison comparison = ConnectorComparison.Equal)
            => new() { Column = C(column), Comparison = comparison, OuterColumn = C(outerColumn) };
        static ConnectorExistsCondition Exists(string table, ConnectorCondition? where, bool isNot = false, params ConnectorJoin[] joins)
            => new() { Source = new ConnectorRowSource { TableName = table, Where = where, Joins = joins.ToList() }, IsNot = isNot };

        static Task<ODataRead> Build(ConnectorSelectQuery query) => ODataBuilder.SelectAsync(query, GetDefinition);

        static Task<ODataRead> BuildWhere(ConnectorCondition where) => Build(Query("Customer", where, "Name"));

        static async Task<string?> Filter(ConnectorCondition where) => (await BuildWhere(where)).Filter;

        // ---------------------------------------------------------------- 読み出し

        [Test]
        public async Task 結果の列はselectになり順を保つ()
        {
            var read = await Build(Query("Customer", null, "CustomerID", "顧客 名"));
            Assert.That(read.Table, Is.EqualTo("Customer"));
            Assert.That(read.Columns.Select(e => (e.Alias, e.Column)), Is.EqualTo(new[] { ("", "CustomerID"), ("", "顧客 名") }));
            Assert.That(read.ToQuery(), Is.EqualTo("?$select=" + Escape("\"CustomerID\",\"顧客 名\"")));
            Assert.That(read.Limit, Is.Null);
            Assert.That(read.Filter, Is.Null);
        }

        [Test]
        public async Task 条件と並びとページング()
        {
            var query = Query("Customer", And(Cmp("CreditLimit", ConnectorComparison.GreaterThanOrEqual, 10m), Eq("Name", "O'Neil")), "Name");
            query.OrderBy = new() { Order("Name", true), Order("StartDate") };
            query.Limit = 20;
            query.Offset = 40;
            var read = await Build(query);
            Assert.That(read.Filter, Is.EqualTo("(\"CreditLimit\" ge 10) and (\"Name\" eq 'O''Neil')"));
            //ページングつきは並びの最後にキーを足す
            Assert.That(read.OrderBy, Is.EqualTo(new[] { "\"Name\" desc", "\"StartDate\"", "\"CustomerID\"" }));
            Assert.That(read.Limit, Is.EqualTo(20));
            Assert.That(read.Offset, Is.EqualTo(40));
            Assert.That(read.ToQuery(), Is.EqualTo("?$select=" + Escape("\"Name\"") + "&$filter=" + Escape("(\"CreditLimit\" ge 10) and (\"Name\" eq 'O''Neil')") +
                "&$orderby=" + Escape("\"Name\" desc,\"StartDate\",\"CustomerID\"") + "&$top=20&$skip=40"));
        }

        [Test]
        public async Task キーで並べていればキーを足さない()
        {
            var query = Query("Customer", null, "Name");
            query.OrderBy = new() { Order("CustomerID", true) };
            query.Limit = 10;
            var read = await Build(query);
            Assert.That(read.OrderBy, Is.EqualTo(new[] { "\"CustomerID\" desc" }));
            Assert.That(read.ToQuery(), Does.Not.Contain("$skip"));
        }

        [Test]
        public async Task ページングなしはキーを足さない()
        {
            var query = Query("Customer", null, "Name");
            query.OrderBy = new() { Order("Name") };
            var read = await Build(query);
            Assert.That(read.OrderBy, Is.EqualTo(new[] { "\"Name\"" }));
        }

        [Test]
        public async Task キーでの1件読みは列のselectとキーのfilter()
        {
            var read = await Build(Query("Region", Eq("RegionCode", "R-1"), "RegionCode", "RegionName", "CountryID"));
            Assert.That(read.Columns.Select(e => e.Column), Is.EqualTo(new[] { "RegionCode", "RegionName", "CountryID" }));
            Assert.That(read.ToQuery(), Is.EqualTo("?$select=" + Escape("\"RegionCode\",\"RegionName\",\"CountryID\"") + "&$filter=" + Escape("\"RegionCode\" eq 'R-1'")));
        }

        [Test]
        public async Task ROWIDの列はselectに書いて読む()
        {
            //ROWID / ROWMODID は既定の応答に入らない ($select に書いたときだけ返る)
            var log = await Build(Query("Log", Eq("ROWID", 5m), "ROWID", "Message"));
            Assert.That(log.ToQuery(), Is.EqualTo("?$select=" + Escape("\"ROWID\",\"Message\"") + "&$filter=" + Escape("\"ROWID\" eq 5")));
            var customer = await Build(Query("Customer", Eq("CustomerID", "C-1"), "CustomerID", "ROWID", "ROWMODID", "顧客 名"));
            Assert.That(customer.SelectColumns, Does.Contain("ROWID").And.Contain("ROWMODID").And.Contain("顧客 名"));
        }

        [Test]
        public async Task オブジェクトフィールドは結果の列に置けるがselectには書かない()
        {
            var read = await Build(Query("Customer", null, "CustomerID", "Photo"));
            Assert.That(read.Columns.Select(e => e.Column), Is.EqualTo(new[] { "CustomerID", "Photo" }));
            Assert.That(read.SelectColumns, Is.EqualTo(new[] { "CustomerID" }));
        }

        [Test]
        public async Task 件数はcountのパスとfilterだけ()
        {
            var query = Query("Customer", Eq("Name", "A"), "Name");
            query.IncludeTotalCount = true;
            var read = await Build(query);
            Assert.That(read.IncludeTotalCount, Is.True);
            Assert.That(read.ToCountQuery(), Is.EqualTo("/$count?$filter=" + Escape("\"Name\" eq 'A'")));
            var all = await Build(Query("Customer", null, "Name"));
            Assert.That(all.IncludeTotalCount, Is.False);
            Assert.That(all.ToCountQuery(), Is.EqualTo("/$count"));
        }

        static ConnectorJoin RegionJoin => Join(0, "Region", C("RegionCode"), "RegionCode");
        //文字の列 (Region.CountryID) から数字のキー (Country.CountryID) への結合 (本体は CompareAsText を付ける)
        static ConnectorJoin CountryJoin => Join(1, "Country", C("CountryID", 0), "CountryID", true);

        static ConnectorSelectQuery JoinQuery(ConnectorCondition? where, bool withCountry = false)
        {
            var query = Query("Customer", where, "Name");
            query.Columns.Add(C("RegionName", 0));
            query.Source.Joins.Add(RegionJoin);
            if (withCountry) query.Source.Joins.Add(CountryJoin);
            return query;
        }

        [Test]
        public async Task 結合はOData側では結合せず結合の計画にする()
        {
            var query = JoinQuery(null, true);
            query.Columns.Add(C("CountryName", 1));
            var read = await Build(query);
            //主表は結合の元の列も読む
            Assert.That(read.SelectColumns, Is.EqualTo(new[] { "Name", "RegionCode" }));
            Assert.That(read.Columns.Select(e => (e.Alias, e.Column)), Is.EqualTo(new[] { ("", "Name"), ("j0", "RegionName"), ("j1", "CountryName") }));
            Assert.That(read.Joins.Select(e => (e.Table, e.Alias, e.SourceAlias, e.SourceColumn, e.DestinationColumn)), Is.EqualTo(new[]
            {
                ("Region", "j0", "", "RegionCode", "RegionCode"),
                ("Country", "j1", "j0", "CountryID", "CountryID"),
            }));
            Assert.That(read.Joins[0].SelectColumns, Is.EqualTo(new[] { "RegionCode", "RegionName", "CountryID" }));
            Assert.That(read.Joins[1].SelectColumns, Is.EqualTo(new[] { "CountryID", "CountryName" }));
        }

        [Test]
        public void 結合先の値のfilter()
        {
            Assert.That(OData.JoinFilter("RegionCode", new[] { "'A'", "'B'" }), Is.EqualTo("(\"RegionCode\" eq 'A') or (\"RegionCode\" eq 'B')"));
            Assert.That(OData.JoinFilter("CountryID", new[] { "1" }), Is.EqualTo("\"CountryID\" eq 1"));
            //文字の値を数字の列に当てる (数と文字の結合)
            Assert.That(OData.LiteralFor(FileMakerColumnKind.Number, "12"), Is.EqualTo("12"));
            Assert.That(OData.LiteralFor(FileMakerColumnKind.Number, "x"), Is.Null);
            Assert.That(OData.LiteralFor(FileMakerColumnKind.String, 12.0m), Is.EqualTo("'12'"));
        }

        // ---------------------------------------------------------------- 条件

        //等しくないは、列が空の行に合わない (本体の約束)。空でないことを明示して書く
        [TestCase(ConnectorComparison.Equal, "\"CreditLimit\" eq 1.5")]
        [TestCase(ConnectorComparison.NotEqual, "(\"CreditLimit\" ne null) and (\"CreditLimit\" ne 1.5)")]
        [TestCase(ConnectorComparison.LessThan, "\"CreditLimit\" lt 1.5")]
        [TestCase(ConnectorComparison.LessThanOrEqual, "\"CreditLimit\" le 1.5")]
        [TestCase(ConnectorComparison.GreaterThan, "\"CreditLimit\" gt 1.5")]
        [TestCase(ConnectorComparison.GreaterThanOrEqual, "\"CreditLimit\" ge 1.5")]
        public async Task 比較(ConnectorComparison comparison, string expected)
        {
            Assert.That(await Filter(Cmp("CreditLimit", comparison, 1.5m)), Is.EqualTo(expected));
        }

        [Test]
        public async Task 空の判定()
        {
            Assert.That(await Filter(IsNull("Name")), Is.EqualTo("\"Name\" eq null"));
            Assert.That(await Filter(IsNull("Name", true)), Is.EqualTo("\"Name\" ne null"));
        }

        [Test]
        public async Task 部分一致は文字をそのままリテラルにしてcontainsにする()
        {
            var escape = (char)1;
            //実物の contains は % _ をワイルドカード、\ をエスケープとして読むので、前に \ を付けて文字にする
            Assert.That(await Filter(Contains("Name", $"a%b_c{escape}'d\\e")), Is.EqualTo($"contains(\"Name\",'a\\%b\\_c{escape}''d\\\\e')"));
        }

        [Test]
        public async Task 部分一致の否定は空でない行に限る()
        {
            Assert.That(await Filter(Contains("Name", "abc", true)), Is.EqualTo("(\"Name\" ne null) and (not (contains(\"Name\",'abc')))"));
        }

        [Test]
        public async Task InとNotIn()
        {
            Assert.That(await Filter(In("RegionCode", false, "A", "B")), Is.EqualTo("(\"RegionCode\" eq 'A') or (\"RegionCode\" eq 'B')"));
            //否定は列が空の行に合わない
            Assert.That(await Filter(In("RegionCode", true, "A", "B")), Is.EqualTo("(\"RegionCode\" ne null) and ((\"RegionCode\" eq null) or not ((\"RegionCode\" eq 'A') or (\"RegionCode\" eq 'B')))"));
            Assert.That(await Filter(In("RegionCode", false, "A")), Is.EqualTo("\"RegionCode\" eq 'A'"));
            Assert.That(await Filter(In("RegionCode", true, "A")), Is.EqualTo("(\"RegionCode\" ne null) and ((\"RegionCode\" eq null) or not (\"RegionCode\" eq 'A'))"));
        }

        //長さ 0 の文字は空の値として書く ('' は実物の $filter に書けない = -1002。FileMaker は長さ 0 の文字と空を区別しない)。空はどの文字よりも小さい
        [TestCase(ConnectorComparison.Equal, "\"Name\" eq null")]
        [TestCase(ConnectorComparison.NotEqual, "\"Name\" ne null")]
        [TestCase(ConnectorComparison.GreaterThan, "\"Name\" ne null")]
        [TestCase(ConnectorComparison.LessThanOrEqual, "\"Name\" eq null")]
        [TestCase(ConnectorComparison.GreaterThanOrEqual, null)]
        [TestCase(ConnectorComparison.LessThan, "")]
        public async Task 長さ0の文字との比較は空の値として書く(ConnectorComparison comparison, string? expected)
        {
            var read = await BuildWhere(Cmp("Name", comparison, string.Empty));

            //null = 条件なし (全部の行)・"" = 合う行なし (要求を送らない)
            Assert.That(read.IsEmpty, Is.EqualTo(expected == string.Empty));
            if (expected != string.Empty) Assert.That(read.Filter, Is.EqualTo(expected));
            Assert.That(read.ToQuery(), Does.Not.Contain("%27%27"));
        }

        [Test]
        public async Task 長さ0の文字を含むInとNotIn()
        {
            Assert.That(await Filter(In("Name", false, "", "A", "A")), Is.EqualTo("(\"Name\" eq 'A') or (\"Name\" eq null)"));
            Assert.That(await Filter(In("Name", false, "")), Is.EqualTo("\"Name\" eq null"));
            //否定は空でない行だけ (空の値との不一致はその中に含まれる)
            Assert.That(await Filter(In("Name", true, "", "A")), Is.EqualTo("(\"Name\" ne null) and ((\"Name\" eq null) or not (\"Name\" eq 'A'))"));
            Assert.That(await Filter(In("Name", true, "")), Is.EqualTo("\"Name\" ne null"));
        }

        [Test]
        public void 値の量はURLにしたときのバイト数()
        {
            //集めた値 1 つは "(列 eq 値) or " を URL にした長さ
            Assert.That(OData.ValueCost("Name", OData.Literal("A")), Is.EqualTo(Escape("(\"Name\" eq 'A') or ").Length));
            var longText = OData.Literal(new string('x', 3000));
            Assert.That(OData.ValueCost("Name", longText), Is.EqualTo(Escape($"(\"Name\" eq {longText}) or ").Length));
            //日本語は URL で 1 文字 9 バイト。列名も符号化した長さ
            Assert.That(OData.ValueCost("Name", OData.Literal(new string('あ', 1000))), Is.GreaterThan(9000));
            Assert.That(OData.ValueCost("顧客 名", "'x'"), Is.EqualTo(Escape("(\"顧客 名\" eq 'x') or ").Length));
            //比較 1 つは "(比較) and " の長さ以上
            Assert.That(OData.TermCost("\"Name\" eq 'A'"), Is.GreaterThanOrEqualTo(Escape("(\"Name\" eq 'A') and ").Length));
            Assert.That(OData.TermCost("\"顧客 名\" ne null"), Is.GreaterThanOrEqualTo(Escape("(\"顧客 名\" ne null) and ").Length));
        }

        [Test]
        public void selectの長さは問い合わせにしたときの長さ()
        {
            Assert.That(OData.SelectLength(Array.Empty<string>()), Is.EqualTo(0));
            //"&$select=..." の長さ (重なる列は 1 つ)
            Assert.That(OData.SelectLength(new[] { "CustomerID", "顧客 名", "CustomerID" }),
                Is.EqualTo(OData.ToQueryString(new() { ("$select", "\"CustomerID\",\"顧客 名\"") }).Length));
            var japanese = Enumerable.Range(0, 30).Select(i => "とても長い日本語の項目名その" + i).ToList();
            Assert.That(OData.SelectLength(japanese), Is.EqualTo(OData.ToQueryString(new() { ("$select", string.Join(",", japanese.Select(OData.Name))) }).Length));
        }

        [Test]
        public void filterに使える量は上限から表のURLとほかの問い合わせを引いた残りで最低MinFilterRoom()
        {
            var tableUrl = "https://fms.example.com/fmi/odata/v4/Sales/Customer";
            Assert.That(OData.FilterRoom(tableUrl, 0), Is.EqualTo(OData.MaxUrlBytes - tableUrl.Length - 10));
            Assert.That(OData.FilterRoom(tableUrl, 500), Is.EqualTo(OData.MaxUrlBytes - tableUrl.Length - 510));
            //ほかの問い合わせだけで上限に近くても、条件を 1 つずつは送れるだけ残す
            Assert.That(OData.FilterRoom(tableUrl, OData.MaxUrlBytes), Is.EqualTo(OData.MinFilterRoom));

            //room ちょうどの $filter を足した URL 全体が上限以内 (?$select=...&$filter=...)
            var select = OData.ToQueryString(new() { ("$select", "CustomerID,\"顧客 名\"") });
            var room = OData.FilterRoom(tableUrl, select.Length);
            var url = tableUrl + OData.ToQueryString(new() { ("$select", "CustomerID,\"顧客 名\""), ("$filter", new string('x', room)) });
            Assert.That(url.Length, Is.LessThanOrEqualTo(OData.MaxUrlBytes));
        }

        //条件の量 (ODataExecutor が要求に書けるかを決める見積もり)。Fits は量が room 以下なら真なので、真になる一番小さい room
        static int Cost(FilterNode filter)
        {
            int low = 0, high = 1_000_000;
            while (low < high)
            {
                var middle = (low + high) / 2;
                if (ODataExecutor.Fits(filter, middle)) high = middle;
                else low = middle + 1;
            }
            return low;
        }

        static IEnumerable<object> Values(string head, int count) => Enumerable.Range(0, count).Select(i => (object)(head + i));

        static IEnumerable<TestCaseData> EstimateCases()
        {
            yield return new TestCaseData(In("Name", false, "A")).SetArgDisplayNames("In 1 つ");
            yield return new TestCaseData(In("Name", false, Values("V", 200).ToArray())).SetArgDisplayNames("In 200 個");
            yield return new TestCaseData(In("Name", true, Values("V", 200).ToArray())).SetArgDisplayNames("NotIn 200 個");
            yield return new TestCaseData(In("Name", true, "A")).SetArgDisplayNames("NotIn 1 つ");
            yield return new TestCaseData(In("Name", false, "", "A", "B")).SetArgDisplayNames("In 空の値つき");
            yield return new TestCaseData(In("顧客 名", false, Values("日本語の値 ", 50).ToArray())).SetArgDisplayNames("日本語の列名の In");
            yield return new TestCaseData(In("顧客 名", true, Values("日本語の値 ", 50).ToArray())).SetArgDisplayNames("日本語の列名の NotIn");
            yield return new TestCaseData(In("Name", false, new string('x', 3000), "O'Neil", "記号 &=?#%+")).SetArgDisplayNames("長い値と記号の In");
            yield return new TestCaseData(And(In("顧客 名", true, Values("値", 30).ToArray()), Contains("Name", "a%_", true), Eq("StartDate", new DateOnly(2026, 1, 2))))
                .SetArgDisplayNames("NotIn と部分一致の否定と日付の比較の and");
            yield return new TestCaseData(Or(In("Name", false, Values("V", 40).ToArray()), Eq("顧客 名", "x"), IsNull("CreditLimit")))
                .SetArgDisplayNames("In と比較の or");
        }

        //見積もり (量) が、実際に $filter にして URL に符号化した長さ以上 (= 上界) であること
        [TestCaseSource(nameof(EstimateCases))]
        public async Task 条件の量は実際のfilterの長さ以上(ConnectorCondition condition)
        {
            var where = (await BuildWhere(condition)).Where!;
            Assert.That(OData.HasValues(where), Is.True);
            var rendered = Escape(OData.Render(where, true)).Length;
            Assert.That(Cost(where), Is.GreaterThanOrEqualTo(rendered));
        }

        [Test]
        public void 集めた値のnotに足す量は列が空の行を明示する部分の長さ以上()
        {
            foreach (var column in new[] { "Name", "顧客 名", "とても長い日本語の項目名" })
            {
                var values = new ValuesNode(column, new List<KeyLiteral> { new("a", "'a'"), new("b", "'b'") });
                var not = Escape(OData.Render(new NotNode(values), true)).Length;
                var plain = Escape(OData.Render(values, true)).Length;
                Assert.That(OData.NotValuesCost(column), Is.GreaterThanOrEqualTo(not - plain), column);
            }
        }

        [Test]
        public void 値は量の合計が上限までの組に分け上限を超える値はそれだけの組()
        {
            var costs = new[] { 1, 1, 30, 25, 60, 1, 49 };
            var batches = OData.Batches(Enumerable.Range(0, costs.Length), i => costs[i], 50);

            Assert.That(batches, Is.EqualTo(new[] { new[] { 0, 1, 2 }, new[] { 3 }, new[] { 4 }, new[] { 5, 6 } }));
            Assert.That(OData.Batches(Enumerable.Range(0, 300), _ => 1, 50).Select(e => e.Count), Is.EqualTo(Enumerable.Repeat(50, 6)));
            Assert.That(OData.Batches(Enumerable.Empty<int>(), _ => 1, 50), Is.Empty);
        }

        [Test]
        public async Task 量が上限を超える条件は1回の要求に書けない()
        {
            var room = OData.FilterRoom("https://fms.example.com/fmi/odata/v4/Sales/Customer", 0);
            //短い値は 100 個を超えても 1 回に書ける (数でなく URL の長さで決める)
            var shortValues = In("Name", false, Enumerable.Range(0, 150).Select(i => (object)("V" + i.ToString("00000"))).ToArray());
            var manyValues = In("Name", false, Enumerable.Range(0, 300).Select(i => (object)("V" + i.ToString("00000"))).ToArray());
            var longValues = In("Name", false, new string('x', 3000), new string('y', 3000), new string('z', 3000));

            Assert.That(ODataExecutor.Fits((await BuildWhere(shortValues)).Where, room), Is.True);
            Assert.That(ODataExecutor.Fits((await BuildWhere(manyValues)).Where, room), Is.False);
            //値 3 つでも、URL にして長ければ分ける
            Assert.That(ODataExecutor.Fits((await BuildWhere(longValues)).Where, room), Is.False);
            //集めた値の無い条件は分けられないので、長くてもそのまま書く
            Assert.That(ODataExecutor.Fits((await BuildWhere(Eq("Name", new string('x', 9000)))).Where, room), Is.True);
        }

        [Test]
        public async Task andとorの入れ子()
        {
            Assert.That(await Filter(And(Eq("Name", "A"), Or(Eq("CreditLimit", 1m), Eq("CreditLimit", 2m)))),
                Is.EqualTo("(\"Name\" eq 'A') and ((\"CreditLimit\" eq 1) or (\"CreditLimit\" eq 2))"));
            //本体が否定を押し下げた形 (not (a or b) = (a でない) and (b でない))
            Assert.That(await Filter(And(Eq("Name", "A"), And(Ne("CreditLimit", 1m), Ne("CreditLimit", 2m)))),
                Is.EqualTo("(\"Name\" eq 'A') and (((\"CreditLimit\" ne null) and (\"CreditLimit\" ne 1)) and ((\"CreditLimit\" ne null) and (\"CreditLimit\" ne 2)))"));
        }

        [Test]
        public async Task 条件なしと合う行なし()
        {
            var all = await Build(Query("Customer", null, "Name"));
            Assert.That((all.Filter, all.Where, all.IsEmpty), Is.EqualTo(((string?)null, (FilterNode?)null, false)));

            //合う行なし (本体が根に渡す定数): 要求を送らない
            var empty = await BuildWhere(new ConnectorNoRowsCondition());
            Assert.That(empty.IsEmpty, Is.True);
        }

        [Test]
        public async Task 値のリテラル()
        {
            Assert.That(await Filter(Eq("IsActive", true)), Is.EqualTo("\"IsActive\" eq 1"));
            Assert.That(await Filter(Eq("StartDate", new DateOnly(2026, 1, 2))), Is.EqualTo("\"StartDate\" eq 2026-01-02"));
            Assert.That(await Filter(Eq("OpenTime", new TimeOnly(9, 5, 7))), Is.EqualTo("\"OpenTime\" eq 09:05:07"));
            //タイムスタンプは壁時計の値に Z を付ける (UTC に変換しない)
            Assert.That(await Filter(Eq("LastModified", new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Local))), Is.EqualTo("\"LastModified\" eq 2026-03-04T05:06:07Z"));
            Assert.That(await Filter(Eq("顧客 名", "x")), Is.EqualTo("\"顧客 名\" eq 'x'"));
        }

        //日付の列に日時の値が来たら、日付を 0:00 の日時として比べる
        [TestCase(ConnectorComparison.Equal, 0, "\"StartDate\" eq 2026-01-02")]
        [TestCase(ConnectorComparison.GreaterThan, 0, "\"StartDate\" gt 2026-01-02")]
        [TestCase(ConnectorComparison.GreaterThan, 9, "\"StartDate\" gt 2026-01-02")]
        [TestCase(ConnectorComparison.GreaterThanOrEqual, 9, "\"StartDate\" gt 2026-01-02")]
        [TestCase(ConnectorComparison.LessThan, 9, "\"StartDate\" le 2026-01-02")]
        [TestCase(ConnectorComparison.LessThanOrEqual, 9, "\"StartDate\" le 2026-01-02")]
        [TestCase(ConnectorComparison.LessThan, 0, "\"StartDate\" lt 2026-01-02")]
        public async Task 日付の列と日時の値は日付を0時の日時として比べる(ConnectorComparison comparison, int hour, string expected)
        {
            Assert.That(await Filter(Cmp("StartDate", comparison, new DateTime(2026, 1, 2, hour, 0, 0))), Is.EqualTo(expected));
        }

        //日付の列と時刻のある日時: 空でない行は「等しい」が偽。等しくない・否定つきの In は日付が空でない行だけ
        [TestCase("ne", "\"StartDate\" ne null")]
        [TestCase("notin", "\"StartDate\" ne null")]
        [TestCase("eq", null)]
        [TestCase("in", null)]
        public async Task 日付の列と時刻のある日時の比較は日付が空の行を返さない(string kind, string? expected)
        {
            var value = new DateTime(2026, 1, 2, 9, 0, 0);
            ConnectorCondition where = kind switch
            {
                "ne" => Ne("StartDate", value),
                "notin" => In("StartDate", true, value),
                "eq" => Eq("StartDate", value),
                _ => In("StartDate", false, value),
            };

            var read = await BuildWhere(where);

            //null = 0 行 (要求を送らない)
            Assert.That(read.IsEmpty, Is.EqualTo(expected == null));
            if (expected != null) Assert.That(read.Filter, Is.EqualTo(expected));
        }

        [Test]
        public async Task 日付の列と時刻のある日時の比較をorとInとほかの条件と組み合わせる()
        {
            var timed = new DateTime(2026, 1, 2, 9, 0, 0);
            var date = new DateTime(2026, 1, 3);

            Assert.That(await Filter(And(Ne("StartDate", timed), Eq("Name", "x"))), Is.EqualTo("(\"StartDate\" ne null) and (\"Name\" eq 'x')"));
            //or の中: 等しいは偽なので消える
            Assert.That(await Filter(Or(Eq("StartDate", timed), Eq("Name", "x"))), Is.EqualTo("\"Name\" eq 'x'"));
            //and の中: 等しいが偽なので全体が偽
            Assert.That((await BuildWhere(And(Eq("StartDate", timed), Eq("Name", "x")))).IsEmpty, Is.True);
            //In の一部だけが時刻入り
            Assert.That(await Filter(In("StartDate", false, timed, date)), Is.EqualTo("\"StartDate\" eq 2026-01-03"));
            Assert.That(await Filter(In("StartDate", true, timed, date)), Is.EqualTo("(\"StartDate\" ne null) and ((\"StartDate\" eq null) or not (\"StartDate\" eq 2026-01-03))"));
        }

        [TestCase("ne", true)]
        [TestCase("notin", true)]
        [TestCase("eq", false)]
        public async Task 結合先の日付の列と時刻のある日時の比較も結合先の日付が空の行を返さない(string kind, bool matchesNotNull)
        {
            var value = new DateTime(2026, 1, 2, 9, 0, 0);
            ConnectorCondition where = kind switch
            {
                "ne" => Ne("StartDate", value, 0),
                "notin" => new ConnectorInCondition { Column = C("StartDate", 0), IsNot = true, Values = new() { value } },
                _ => Eq("StartDate", value, 0),
            };
            var query = Query("Region", where, "RegionName");
            query.Source.Joins.Add(Join(0, "Customer", C("RegionCode"), "RegionCode"));

            var read = await Build(query);

            //結合先を読む条件: 日付が空でない行 (= 結合先が無い・日付が空の行は返らない) か、何も読まない
            var inSet = (InSetNode)read.Where!;
            Assert.That((inSet.Column, inSet.Source.Table, inSet.Source.Column), Is.EqualTo(("RegionCode", "Customer", "RegionCode")));
            var filter = OData.Fold(inSet.Source.Filter);
            if (matchesNotNull) Assert.That(OData.Render(filter, true), Is.EqualTo("\"StartDate\" ne null"));
            else Assert.That(filter, Is.EqualTo(new ConstNode(false)));
        }

        [Test]
        public async Task 日時の列と日付の値は0時の日時として比べる()
        {
            Assert.That(await Filter(Cmp("LastModified", ConnectorComparison.GreaterThanOrEqual, new DateOnly(2026, 1, 2))), Is.EqualTo("\"LastModified\" ge 2026-01-02T00:00:00Z"));
        }

        [Test]
        public void 突き合わせの値は列の種類に寄せる()
        {
            Assert.That(OData.LiteralFor(FileMakerColumnKind.Date, new DateTime(2026, 1, 2)), Is.EqualTo("2026-01-02"));
            Assert.That(OData.LiteralFor(FileMakerColumnKind.Date, new DateTime(2026, 1, 2, 9, 0, 0)), Is.Null);
            Assert.That(OData.LiteralFor(FileMakerColumnKind.DateTime, new DateOnly(2026, 1, 2)), Is.EqualTo("2026-01-02T00:00:00Z"));
            //読んだ行の値 (日付の列は DateOnly) と同じ突き合わせの文字になる
            Assert.That(OData.KeyText(OData.NormalizeFor(FileMakerColumnKind.Date, new DateTime(2026, 1, 2))!), Is.EqualTo(OData.KeyText(new DateOnly(2026, 1, 2))));
        }

        [Test]
        public async Task 小数秒はあるときだけリテラルに出す()
        {
            Assert.That(await Filter(Eq("LastModified", new DateTime(2026, 3, 4, 5, 6, 7, 250))), Is.EqualTo("\"LastModified\" eq 2026-03-04T05:06:07.25Z"));
            Assert.That(await Filter(Eq("LastModified", new DateTime(2026, 3, 4, 5, 6, 7).AddTicks(1))), Is.EqualTo("\"LastModified\" eq 2026-03-04T05:06:07.0000001Z"));
            Assert.That(await Filter(Cmp("OpenTime", ConnectorComparison.GreaterThanOrEqual, new TimeOnly(9, 5, 7, 500))), Is.EqualTo("\"OpenTime\" ge 09:05:07.5"));
            //キー・結合の値も同じ書式
            Assert.That(OData.KeyText(new DateTime(2026, 3, 4, 5, 6, 7, 1)), Is.EqualTo("2026-03-04T05:06:07.001Z"));
            Assert.That(OData.LiteralFor(FileMakerColumnKind.Time, new TimeOnly(1, 2, 3, 40)), Is.EqualTo("01:02:03.04"));
        }

        [Test]
        public void decimalに入らない数値はFileMakerException()
        {
            Assert.That(() => OData.Literal(1e300), Throws.InstanceOf<FileMakerException>().With.Message.Contains("out of the range"));
            Assert.That(() => OData.Literal(double.NaN), Throws.InstanceOf<FileMakerException>());
            Assert.That(() => OData.KeyText(double.PositiveInfinity), Throws.InstanceOf<FileMakerException>());
            Assert.That(OData.KeyText(decimal.MaxValue), Is.EqualTo("79228162514264337593543950335"));
            Assert.That(async () => await Filter(Cmp("CreditLimit", ConnectorComparison.GreaterThan, 1e300)), Throws.InstanceOf<FileMakerException>());
        }

        [Test]
        public async Task 値はクエリ文字列としてURLエンコードする()
        {
            var read = await BuildWhere(Eq("Name", "a&b=c #日本"));
            Assert.That(read.ToQuery(), Is.EqualTo("?$select=%22Name%22&$filter=%22Name%22%20eq%20%27a%26b%3Dc%20%23%E6%97%A5%E6%9C%AC%27"));
        }

        // ---------------------------------------------------------------- 結合先の列の条件と並び

        static string Render(FilterNode node) => OData.Render(OData.Fold(node), true);

        [Test]
        public async Task 結合先の列の条件は結合先を読んで集めた値との一致になる()
        {
            var read = await Build(JoinQuery(Eq("RegionName", "x", 0)));

            //$filter は実行時に値を集めてから作る
            Assert.That(read.Filter, Is.Null);
            var inSet = (InSetNode)read.Where!;
            Assert.That(inSet.Column, Is.EqualTo("RegionCode"));
            Assert.That((inSet.Source.Table, inSet.Source.Column), Is.EqualTo(("Region", "RegionCode")));
            Assert.That(Render(inSet.Source.Filter), Is.EqualTo("\"RegionName\" eq 'x'"));
        }

        [Test]
        public async Task 結合先の列の否定は値が空でない結合先を集める()
        {
            var read = await Build(JoinQuery(Contains("RegionName", "x", true, 0)));

            //結合先の行が無い行・値が空の行は返さない (集めた値との一致なので、結合先が無い行は合わない)
            var inSet = (InSetNode)read.Where!;
            Assert.That(Render(inSet.Source.Filter), Is.EqualTo("(\"RegionName\" ne null) and (not (contains(\"RegionName\",'x')))"));
        }

        [Test]
        public async Task 結合先の列のneは空でない値に限る()
        {
            var read = await Build(JoinQuery(Ne("RegionName", "x", 0)));

            Assert.That(Render(((InSetNode)read.Where!).Source.Filter), Is.EqualTo("(\"RegionName\" ne null) and (\"RegionName\" ne 'x')"));
        }

        [Test]
        public async Task 結合先の列の空の判定は結合先が無い行も含む()
        {
            var isNull = await Build(JoinQuery(IsNull("RegionName", false, 0)));
            var isNotNull = await Build(JoinQuery(IsNull("RegionName", true, 0)));

            //空 = 「値のある結合先」に一致しない (結合元が空・相手が無い行も入る)
            var not = (NotNode)isNull.Where!;
            Assert.That(Render(((InSetNode)not.Child).Source.Filter), Is.EqualTo("\"RegionName\" ne null"));
            Assert.That(Render(((InSetNode)isNotNull.Where!).Source.Filter), Is.EqualTo("\"RegionName\" ne null"));
        }

        [Test]
        public async Task 二段の結合先の列は結合ごとに値を集める()
        {
            var read = await Build(JoinQuery(Contains("CountryName", "日本", false, 1), true));

            var region = (InSetNode)read.Where!;
            Assert.That((region.Column, region.Source.Table, region.Source.Column), Is.EqualTo(("RegionCode", "Region", "RegionCode")));
            var country = (InSetNode)OData.Fold(region.Source.Filter);
            Assert.That((country.Column, country.Source.Table, country.Source.Column), Is.EqualTo(("CountryID", "Country", "CountryID")));
            Assert.That(Render(country.Source.Filter), Is.EqualTo("contains(\"CountryName\",'日本')"));
        }

        [Test]
        public async Task 結合先の列と主表の列の条件の組み合わせ()
        {
            var read = await Build(JoinQuery(Or(Eq("Name", "a"), Eq("RegionName", "x", 0))));

            var or = (OrNode)read.Where!;
            Assert.That(or.Children[0], Is.EqualTo(new TermNode("\"Name\" eq 'a'")));
            Assert.That(or.Children[1], Is.InstanceOf<InSetNode>());
        }

        [Test]
        public async Task 結合先の列の並びはメモリで並べる計画にする()
        {
            var query = JoinQuery(null);
            query.OrderBy = new() { Order("RegionName", true, 0), Order("Name") };
            query.Limit = 10;
            query.Offset = 20;
            var read = await Build(query);

            Assert.That(read.HasJoinedOrder, Is.True);
            Assert.That(read.Order, Is.EqualTo(new[] { new ODataOrder("j0", "RegionName", true), new ODataOrder("", "Name", false) }));
            //$orderby は主表の列だけ (メモリで並べるときは使わない)
            Assert.That(read.OrderBy, Is.EqualTo(new[] { "\"Name\"", "\"CustomerID\"" }));
            Assert.That(read.Joins[0].SelectColumns, Does.Contain("RegionName"));
        }

        // ---------------------------------------------------------------- 一覧をまたぐ条件 (exists)

        [Test]
        public async Task existsは子の表を読んで集めた値との一致になる()
        {
            var read = await BuildWhere(Exists("Region", And(Outer("RegionCode", "RegionCode"), Eq("RegionName", "x"))));

            var inSet = (InSetNode)read.Where!;
            Assert.That((inSet.Column, inSet.Source.Table, inSet.Source.Column), Is.EqualTo(("RegionCode", "Region", "RegionCode")));
            Assert.That(Render(inSet.Source.Filter), Is.EqualTo("\"RegionName\" eq 'x'"));
        }

        [Test]
        public async Task existsの否定は集めた値に一致しない()
        {
            var read = await BuildWhere(Exists("Region", And(Outer("RegionCode", "RegionCode"), Eq("RegionName", "x")), true));

            Assert.That(((NotNode)read.Where!).Child, Is.InstanceOf<InSetNode>());
        }

        [Test]
        public async Task 結び付きだけのexists()
        {
            var read = await BuildWhere(Exists("Region", Outer("RegionCode", "RegionCode")));

            var inSet = (InSetNode)read.Where!;
            Assert.That(OData.Fold(inSet.Source.Filter), Is.EqualTo(new ConstNode(true)));
        }

        [Test]
        public async Task 入れ子のexistsと子の結合先の列()
        {
            var read = await BuildWhere(Exists("Region", And(Outer("RegionCode", "RegionCode"), Eq("CountryName", "日本", 0)), false,
                Join(0, "Country", C("CountryID"), "CountryID", true)));

            var region = (InSetNode)read.Where!;
            var country = (InSetNode)OData.Fold(region.Source.Filter);
            Assert.That((country.Column, country.Source.Table), Is.EqualTo(("CountryID", "Country")));

            //exists の中の exists (子の子)
            var nested = await BuildWhere(Exists("Region", And(Outer("RegionCode", "RegionCode"), Exists("Country", Outer("CountryID", "CountryID")))));
            var outer = (InSetNode)nested.Where!;
            var inner = (InSetNode)OData.Fold(outer.Source.Filter);
            Assert.That((inner.Column, inner.Source.Table, inner.Source.Column), Is.EqualTo(("CountryID", "Country", "CountryID")));
        }

        static IEnumerable<TestCaseData> UnsupportedExists()
        {
            yield return new TestCaseData(Exists("Region", Eq("RegionName", "x")), "without a link").SetArgDisplayNames("結び付きなし");
            yield return new TestCaseData(Exists("Region", null), "without a link").SetArgDisplayNames("条件なし");
            yield return new TestCaseData(Exists("Region", Or(Outer("RegionCode", "RegionCode"), Eq("RegionName", "x"))), "inside or").SetArgDisplayNames("結び付きがorの中");
            yield return new TestCaseData(Exists("Region", Outer("RegionCode", "RegionCode", ConnectorComparison.NotEqual)), "child column = parent column").SetArgDisplayNames("等しい以外の結び付き");
            yield return new TestCaseData(Exists("Region", And(Outer("RegionCode", "RegionCode"), Outer("CountryID", "Name"))), "more than one link").SetArgDisplayNames("結び付きが2つ");
        }

        [TestCaseSource(nameof(UnsupportedExists))]
        public void 表せない形のexistsは拒否(ConnectorExistsCondition exists, string message)
        {
            Assert.That(async () => await BuildWhere(exists), Throws.InstanceOf<FileMakerException>().With.Message.Contains(message));
        }

        [Test]
        public void 結合先を経由した結び付きは拒否()
        {
            //親の結合先の列との結び付き
            var parentJoined = JoinQuery(Exists("Country", new ConnectorOuterColumnCondition { Column = C("CountryID"), Comparison = ConnectorComparison.Equal, OuterColumn = C("CountryID", 0) }));
            Assert.That(async () => await Build(parentJoined), Throws.InstanceOf<FileMakerException>().With.Message.Contains("joined table"));

            //子の結合先の列との結び付き
            var childJoined = Exists("Region", new ConnectorOuterColumnCondition { Column = C("CountryName", 0), Comparison = ConnectorComparison.Equal, OuterColumn = C("Name") }, false,
                Join(0, "Country", C("CountryID"), "CountryID", true));
            Assert.That(async () => await BuildWhere(childJoined), Throws.InstanceOf<FileMakerException>().With.Message.Contains("joined table"));
        }

        [Test]
        public void existsの外の外側の列との比較は拒否()
        {
            Assert.That(async () => await Filter(Outer("Name", "RegionCode")),
                Throws.InstanceOf<FileMakerException>().With.Message.Contains("outside a condition across a list"));
        }

        // ---------------------------------------------------------------- 集計

        static Task<ODataAggregate> Aggregate(ConnectorAggregateQuery query) => ODataBuilder.AggregateAsync(query, GetDefinition);

        static ConnectorAggregateMeasure Measure(AggregateFunction function, string? column = null, int? join = null)
            => new() { Function = function, Column = column == null ? null : C(column, join) };

        static ConnectorAggregateQuery AggregateQuery()
        {
            var query = new ConnectorAggregateQuery
            {
                Source = new ConnectorRowSource { TableName = "Customer", Where = Cmp("CreditLimit", ConnectorComparison.GreaterThan, 5m) },
                Limit = 3,
            };
            query.Source.Joins.Add(RegionJoin);
            query.Groups.Add(new ConnectorAggregateGroup { Column = C("RegionCode"), DisplayColumn = C("RegionName", 0) });
            query.Measures.Add(Measure(AggregateFunction.Count));
            query.Measures.Add(Measure(AggregateFunction.Sum, "CreditLimit"));
            query.Measures.Add(Measure(AggregateFunction.CountDistinct, "Name"));
            query.Having.Add(new ConnectorAggregateHaving { MeasureIndex = 1, Comparison = ConnectorComparison.GreaterThan, Value = 100m });
            query.Having.Add(new ConnectorAggregateHaving { MeasureIndex = 0, Comparison = ConnectorComparison.GreaterThanOrEqual, Value = -2m });
            query.OrderBy.Add(new ConnectorMeasureOrder { MeasureIndex = 1, IsDescending = true });
            query.OrderBy.Add(new ConnectorGroupEmptyLastOrder { GroupIndex = 0 });
            query.OrderBy.Add(new ConnectorGroupDisplayOrder { GroupIndex = 0 });
            query.OrderBy.Add(new ConnectorGroupValueOrder { GroupIndex = 0 });
            return query;
        }

        [Test]
        public async Task 集計の部品を集計の計画にする()
        {
            var plan = await Aggregate(AggregateQuery());

            Assert.That(plan.Groups, Is.EqualTo(new[] { new AggregateColumn("", "RegionCode") }));
            //軸の表示名は結合先の列 (グループの中の最小で読む)
            Assert.That(plan.Displays, Is.EqualTo(new[] { new AggregateColumn("j0", "RegionName") }));
            Assert.That(plan.Measures, Is.EqualTo(new[]
            {
                new AggregateValue(AggregateFunction.Count, null),
                new AggregateValue(AggregateFunction.Sum, new AggregateColumn("", "CreditLimit")),
                new AggregateValue(AggregateFunction.CountDistinct, new AggregateColumn("", "Name")),
            }));
            Assert.That(plan.Having.Select(e => (e.MeasureIndex, e.Comparison, e.Value)), Is.EqualTo(new[]
            {
                (1, ConnectorComparison.GreaterThan, 100m), (0, ConnectorComparison.GreaterThanOrEqual, -2m),
            }));
            Assert.That(plan.OrderBy.Select(e => e.GetType()), Is.EqualTo(new[]
            {
                typeof(ConnectorMeasureOrder), typeof(ConnectorGroupEmptyLastOrder), typeof(ConnectorGroupDisplayOrder), typeof(ConnectorGroupValueOrder),
            }));
            Assert.That(plan.Limit, Is.EqualTo(3));
            Assert.That(Render(plan.Where!), Is.EqualTo("\"CreditLimit\" gt 5"));
            Assert.That(plan.Joins[0].SelectColumns, Is.EqualTo(new[] { "RegionCode", "RegionName" }));
        }

        [Test]
        public async Task 集計の要求のapply()
        {
            var plan = await Aggregate(AggregateQuery());
            var measures = plan.Measures.Where(e => e.Column?.Alias == ODataBuilder.MainAlias).ToList();

            var apply = ODataExecutor.ApplyText(plan, new List<string> { "RegionCode" }, measures);

            //件数はキーの列の countdistinct (キーは重ならず空でない)
            Assert.That(apply, Is.EqualTo("groupby((\"RegionCode\"),aggregate(\"CustomerID\" with countdistinct as clb_n,\"CreditLimit\" with sum as clb_m0,\"Name\" with countdistinct as clb_m1))"));
            //条件は $filter に書く (実物は $apply の filter(...) を断る)
            Assert.That(ODataExecutor.ApplyQuery(plan, OData.Fold(plan.Where!), new List<string> { "RegionCode" }, measures),
                Is.EqualTo("?$filter=" + Escape("\"CreditLimit\" gt 5") + "&$apply=" + Escape(apply)));
            var noGroup = ODataExecutor.ApplyText(plan, new List<string>(), new List<AggregateValue> { new(AggregateFunction.Avg, new AggregateColumn("", "顧客 名")) });
            Assert.That(noGroup, Is.EqualTo("aggregate(\"CustomerID\" with countdistinct as clb_n,\"顧客 名\" with average as clb_m0)"));
        }

        [Test]
        public async Task 条件の無い集計の要求はapplyだけでfilterの変換を書かない()
        {
            var plan = await Aggregate(AggregateQuery());
            var measures = plan.Measures.Where(e => e.Column?.Alias == ODataBuilder.MainAlias).ToList();

            var query = ODataExecutor.ApplyQuery(plan, null, new List<string> { "RegionCode", "Name" }, measures);

            Assert.That(query, Is.EqualTo("?$apply=" + Escape("groupby((\"RegionCode\",\"Name\"),aggregate(\"CustomerID\" with countdistinct as clb_n,\"CreditLimit\" with sum as clb_m0,\"Name\" with countdistinct as clb_m1))")));
            Assert.That(query, Does.Contain("$apply=groupby").And.Contain("%22RegionCode%22,%22Name%22").And.Not.Contain("filter").And.Not.Contain("%2C"));
        }

        [Test]
        public void 問い合わせのカンマとコロンは符号化しない()
        {
            var query = OData.ToQueryString(new()
            {
                ("$select", "CustomerID,Name"),
                ("$filter", "contains(Name,'a,b:c') and (LastModified ge 2026-12-02T00:00:00Z)"),
                ("$orderby", "Name desc,CustomerID"),
            });

            //実物は区切りのカンマ・日時のコロンの %2C / %3A を断る。文字の値の中は生でも同じ
            Assert.That(query, Does.StartWith("?$select=CustomerID,Name&$filter=contains"));
            Assert.That(query, Does.Contain("Name,%27a,b:c%27").And.Contain("%20ge%202026-12-02T00:00:00Z").And.EndWith("&$orderby=Name%20desc,CustomerID"));
            Assert.That(query, Does.Not.Contain("%2C").And.Not.Contain("%3A"));
            //ほかの記号は符号化する (戻すと元の文字)
            Assert.That(query, Does.Not.Contain(" ").And.Not.Contain("'"));
            Assert.That(Uri.UnescapeDataString(query), Is.EqualTo("?$select=CustomerID,Name&$filter=contains(Name,'a,b:c') and (LastModified ge 2026-12-02T00:00:00Z)&$orderby=Name desc,CustomerID"));
        }

        [Test]
        public async Task 件数だけと候補の順()
        {
            var count = await Aggregate(new ConnectorAggregateQuery
            {
                Source = new ConnectorRowSource { TableName = "Customer" },
                Measures = new() { Measure(AggregateFunction.Count) },
            });
            Assert.That(count.Groups, Is.Empty);
            Assert.That(count.Measures, Is.EqualTo(new[] { new AggregateValue(AggregateFunction.Count, null) }));
            Assert.That(count.Where, Is.Null);

            //候補の順 (本体が値を軸の列の型に直して渡す) はそのまま計画に載り、実行のときにメモリで並べる
            var rank = await Aggregate(new ConnectorAggregateQuery
            {
                Source = new ConnectorRowSource { TableName = "Customer" },
                Groups = new() { new ConnectorAggregateGroup { Column = C("RegionCode") } },
                Measures = new() { Measure(AggregateFunction.Count) },
                OrderBy = new() { new ConnectorGroupListOrder { GroupIndex = 0, Values = new() { "B", "A" } }, new ConnectorGroupValueOrder { GroupIndex = 0 } },
            });
            var list = (ConnectorGroupListOrder)rank.OrderBy[0];
            Assert.That(list.Values, Is.EqualTo(new object[] { "B", "A" }));
        }

        [Test]
        public async Task 合う行なしの集計は要求を送らない計画()
        {
            var plan = await Aggregate(new ConnectorAggregateQuery
            {
                Source = new ConnectorRowSource { TableName = "Customer", Where = new ConnectorNoRowsCondition() },
                Measures = new() { Measure(AggregateFunction.Count) },
            });
            Assert.That(plan.IsEmpty, Is.True);
        }

        //本体の日付の軸 (区切り・年度の開始月・時差) → 丸める前に足す分と、年度の開始月までのずれ (年と四半期だけ)
        [TestCase("StartDate", DateBucket.Month, 1, 0, 0, 0)]
        [TestCase("LastModified", DateBucket.Hour, 1, 0, 0, 0)]
        [TestCase("LastModified", DateBucket.Week, 1, 540, 540, 0)]
        [TestCase("LastModified", DateBucket.Day, 1, -300, -300, 0)]
        [TestCase("StartDate", DateBucket.Quarter, 1, 0, 0, 0)]
        [TestCase("StartDate", DateBucket.Year, 4, 0, 0, 3)]
        [TestCase("LastModified", DateBucket.Quarter, 2, 540, 540, 1)]
        //年度の開始月は年と四半期にだけ効く
        [TestCase("StartDate", DateBucket.Month, 4, 0, 0, 0)]
        public async Task 日付を期間に丸める軸を読む(string column, DateBucket bucket, int fiscalStart, int offset, int shift, int fiscal)
        {
            var plan = await Aggregate(new ConnectorAggregateQuery
            {
                Source = new ConnectorRowSource { TableName = "Customer" },
                Groups = new() { new ConnectorAggregateGroup { Column = C(column), Bucket = bucket, FiscalYearStartMonth = fiscalStart, UtcOffsetMinutes = offset } },
                Measures = new() { Measure(AggregateFunction.Count) },
                OrderBy = new() { new ConnectorGroupEmptyLastOrder { GroupIndex = 0 }, new ConnectorGroupValueOrder { GroupIndex = 0 } },
            });

            Assert.That(plan.Groups, Is.EqualTo(new[] { new AggregateColumn("", column, new DateBucketSpec(bucket, shift, fiscal)) }));
        }

        //期間の開始の値 (SQL の date_trunc と interval の足し引きで計算した値と同じ)。fiscal = 年度の開始月 - 1
        [TestCase("2026-03-31", DateBucket.Year, 0, 3, "2025-04-01")]
        [TestCase("2026-04-01", DateBucket.Year, 0, 3, "2026-04-01")]
        [TestCase("2026-03-31", DateBucket.Quarter, 0, 3, "2026-01-01")]
        [TestCase("2026-03-29", DateBucket.Week, 0, 0, "2026-03-23")]
        [TestCase("2026-03-30", DateBucket.Week, 0, 0, "2026-03-30")]
        [TestCase("2026-01-04T23:00:00", DateBucket.Week, 540, 0, "2026-01-05")]
        [TestCase("2026-01-01T03:00:00", DateBucket.Day, -300, 0, "2025-12-31")]
        [TestCase("2026-01-01T03:00:00", DateBucket.Month, -300, 0, "2025-12-01")]
        [TestCase("2026-01-01T03:00:00", DateBucket.Year, -300, 0, "2025-01-01")]
        [TestCase("2026-04-01T02:00:00", DateBucket.Year, -300, 3, "2025-04-01")]
        [TestCase("2026-12-31T20:00:00", DateBucket.Month, 540, 0, "2027-01-01")]
        [TestCase("2026-03-04T05:59:59.9", DateBucket.Hour, 0, 0, "2026-03-04T05:00:00")]
        [TestCase("2026-01-31", DateBucket.Month, 0, 0, "2026-01-01")]
        //月末の日: 月を引いて日が無ければその月の末日 (2026-05-31 - 1 か月 = 2026-04-30)
        [TestCase("2026-05-31", DateBucket.Quarter, 0, 1, "2026-05-01")]
        [TestCase("2026-03-31", DateBucket.Quarter, 0, 1, "2026-02-01")]
        [TestCase("2026-05-31", DateBucket.Year, 0, 3, "2026-04-01")]
        public void 日付の期間の丸めはdate_truncと同じ値(string value, DateBucket unit, int shift, int fiscal, string expected)
        {
            object input = value.Contains('T') ? DateTime.Parse(value, System.Globalization.CultureInfo.InvariantCulture) : DateOnly.Parse(value, System.Globalization.CultureInfo.InvariantCulture);

            var actual = ODataExecutor.Truncate(input, new DateBucketSpec(unit, shift, fiscal));

            Assert.That(actual, Is.EqualTo(DateTime.Parse(expected, System.Globalization.CultureInfo.InvariantCulture)));
        }

        [Test]
        public void 空の日付は丸めても空()
            => Assert.That(ODataExecutor.Truncate(null, new DateBucketSpec(DateBucket.Year, 0, 3)), Is.Null);

        [TestCase(0)]
        [TestCase(13)]
        public void 年度の開始月が1から12でなければ拒否(int month)
        {
            var query = new ConnectorAggregateQuery
            {
                Source = new ConnectorRowSource { TableName = "Customer" },
                Groups = new() { new ConnectorAggregateGroup { Column = C("StartDate"), Bucket = DateBucket.Year, FiscalYearStartMonth = month } },
                Measures = new() { Measure(AggregateFunction.Count) },
            };

            Assert.That(async () => await Aggregate(query), Throws.InstanceOf<FileMakerException>().With.Message.Contains("fiscal year"));
        }

        [Test]
        public void 日付でない列は期間に丸められない()
        {
            var query = new ConnectorAggregateQuery
            {
                Source = new ConnectorRowSource { TableName = "Customer" },
                Groups = new() { new ConnectorAggregateGroup { Column = C("Name"), Bucket = DateBucket.Month } },
                Measures = new() { Measure(AggregateFunction.Count) },
            };

            Assert.That(async () => await Aggregate(query), Throws.InstanceOf<FileMakerException>().With.Message.Contains("date or timestamp"));
        }

        static ConnectorAggregateQuery MonthQuery(string table = "Customer", string column = "StartDate") => new()
        {
            Source = new ConnectorRowSource { TableName = table },
            Groups = new() { new ConnectorAggregateGroup { Column = C(column), Bucket = table == "Customer" ? DateBucket.Month : null } },
            Measures = new() { Measure(AggregateFunction.Count) },
        };

        [Test]
        public async Task 行を選ぶ集計の軸もこの集計の行の上で同じ丸めで読む()
        {
            var inner = MonthQuery();
            inner.OrderBy.Add(new ConnectorMeasureOrder { MeasureIndex = 0, IsDescending = true });
            inner.Limit = 2;
            var query = MonthQuery();
            query.WithinGroupsOf = inner;

            var plan = await Aggregate(query);

            var expected = new AggregateColumn("", "StartDate", new DateBucketSpec(DateBucket.Month, 0, 0));
            Assert.That(plan.WithinColumns, Is.EqualTo(new[] { expected }));
            Assert.That(plan.Within!.Groups, Is.EqualTo(new[] { expected }));
            Assert.That(plan.Within.Limit, Is.EqualTo(2));
        }

        static IEnumerable<TestCaseData> UnsupportedAggregates()
        {
            var anotherTable = MonthQuery();
            anotherTable.WithinGroupsOf = MonthQuery("Region", "RegionCode");
            yield return new TestCaseData(anotherTable, "another table").SetArgDisplayNames("別の表の行を選ぶ集計");

            var nested = MonthQuery();
            nested.WithinGroupsOf = MonthQuery();
            nested.WithinGroupsOf.WithinGroupsOf = MonthQuery();
            yield return new TestCaseData(nested, "Nested aggregation").SetArgDisplayNames("行を選ぶ集計の入れ子");

            var having = MonthQuery();
            having.Having.Add(new ConnectorAggregateHaving { MeasureIndex = 1, Comparison = ConnectorComparison.GreaterThan, Value = 1m });
            yield return new TestCaseData(having, "having").SetArgDisplayNames("無い値での絞り込み");

            var order = MonthQuery();
            order.OrderBy.Add(new ConnectorGroupValueOrder { GroupIndex = 1 });
            yield return new TestCaseData(order, "sort").SetArgDisplayNames("無い軸での並び");

            var measureOrder = MonthQuery();
            measureOrder.OrderBy.Add(new ConnectorMeasureOrder { MeasureIndex = 3 });
            yield return new TestCaseData(measureOrder, "sort").SetArgDisplayNames("無い値での並び");

            var noColumn = MonthQuery();
            noColumn.Measures.Add(Measure(AggregateFunction.Sum));
            yield return new TestCaseData(noColumn, "without a column").SetArgDisplayNames("列の無い合計");

            var container = MonthQuery();
            container.Measures.Add(Measure(AggregateFunction.Max, "Photo"));
            yield return new TestCaseData(container, "container field").SetArgDisplayNames("オブジェクトフィールドの集計");
        }

        [TestCaseSource(nameof(UnsupportedAggregates))]
        public void 表せない形の集計は拒否(ConnectorAggregateQuery query, string message)
        {
            Assert.That(async () => await Aggregate(query), Throws.InstanceOf<FileMakerException>().With.Message.Contains(message));
        }

        // ---------------------------------------------------------------- 拒否

        [Test]
        public void 定義に無い列は例外()
        {
            Assert.That(async () => await Build(Query("Customer", null, "Nothing")), Throws.InstanceOf<FileMakerException>().With.Message.Contains("has no field 'Nothing'"));
            Assert.That(async () => await Filter(Eq("Nothing", "x")), Throws.InstanceOf<FileMakerException>().With.Message.Contains("has no field 'Nothing'"));
            var order = Query("Customer", null, "Name");
            order.OrderBy.Add(Order("Nothing"));
            Assert.That(async () => await Build(order), Throws.InstanceOf<FileMakerException>().With.Message.Contains("has no field 'Nothing'"));
        }

        [Test]
        public void 定義に無い表は例外()
        {
            Assert.That(async () => await Build(Query("Nothing", null, "Name")), Throws.InstanceOf<FileMakerException>());
            var join = Query("Customer", null, "Name");
            join.Source.Joins.Add(Join(0, "Nothing", C("RegionCode"), "RegionCode"));
            Assert.That(async () => await Build(join), Throws.InstanceOf<FileMakerException>());
        }

        [Test]
        public void 結合に無い番号の列と重なった番号の結合は例外()
        {
            Assert.That(async () => await Filter(Eq("RegionName", "x", 0)), Throws.InstanceOf<FileMakerException>().With.Message.Contains("not in its joins"));

            var twice = JoinQuery(null);
            twice.Source.Joins.Add(RegionJoin);
            Assert.That(async () => await Build(twice), Throws.InstanceOf<FileMakerException>().With.Message.Contains("same number"));

            //結合の元は主表か、先に並んだ結合
            var forward = Query("Customer", null, "Name");
            forward.Source.Joins.Add(CountryJoin);
            forward.Source.Joins.Add(RegionJoin);
            Assert.That(async () => await Build(forward), Throws.InstanceOf<FileMakerException>().With.Message.Contains("not in its joins"));
        }

        [Test]
        public void オブジェクトフィールドは条件と並びと結合に使えない()
        {
            Assert.That(async () => await Filter(IsNull("Photo")), Throws.InstanceOf<FileMakerException>().With.Message.Contains("container field"));
            Assert.That(async () => await Filter(Contains("Photo", "x")), Throws.InstanceOf<FileMakerException>().With.Message.Contains("container field"));

            var order = Query("Customer", null, "Name");
            order.OrderBy.Add(Order("Photo"));
            Assert.That(async () => await Build(order), Throws.InstanceOf<FileMakerException>().With.Message.Contains("container field"));

            var join = Query("Customer", null, "Name");
            join.Source.Joins.Add(Join(0, "Region", C("Photo"), "RegionCode"));
            Assert.That(async () => await Build(join), Throws.InstanceOf<FileMakerException>().With.Message.Contains("container field"));
        }
    }
}
