using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using static Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness.MockTestUtil;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>
    /// 日付の列と日時の値 (とその逆) の比較・突き合わせを、モック + 本物のコネクターで実行して、返る行が SQL のデータソースと同じになるかを確かめる。
    /// 問い合わせの部品は本体が組む形を手で書いてコネクターに直接渡す (本体は条件の値を列の型に直してから渡すので、日付の列に日時の値が来るのは本体以外が呼ぶとき)。
    /// 否定は本体が葉まで押し下げた形で書く (not (a = b) は a &lt;&gt; b・not (a or b) は (a でない) and (b でない))。
    /// 商品 (Products) の発売日は 1 件 (P-310) が空。期待値はモックの中身から、日付は 0:00 の日時・空の値の行は比較にも否定にも合わない、で計算する。
    /// </summary>
    public class MockDateComparisonTest
    {
        MockHarness _h = null!;

        [SetUp]
        public async Task SetUp() => _h = await MockHarness.StartAsync();

        [TearDown]
        public async Task TearDown() => await _h.DisposeAsync();

        static readonly DateTime WithTime = new(2021, 7, 15, 9, 0, 0);

        static ConnectorColumnRef C(string name, int? join = null) => new() { Name = name, JoinId = join };
        static ConnectorCompareCondition Cmp(string column, ConnectorComparison comparison, object value, int? join = null)
            => new() { Column = C(column, join), Comparison = comparison, Value = value };
        static ConnectorCompareCondition Eq(string column, object value, int? join = null) => Cmp(column, ConnectorComparison.Equal, value, join);
        static ConnectorCompareCondition Ne(string column, object value, int? join = null) => Cmp(column, ConnectorComparison.NotEqual, value, join);
        static ConnectorInCondition In(string column, bool isNot, int? join, params object[] values) => new() { Column = C(column, join), IsNot = isNot, Values = values.ToList() };
        static ConnectorAndCondition And(params ConnectorCondition[] conditions) => new() { Conditions = conditions.ToList() };
        static ConnectorOrCondition Or(params ConnectorCondition[] conditions) => new() { Conditions = conditions.ToList() };

        //1 列目の値の一覧
        async Task<List<object?[]>> SelectAsync(string table, ConnectorCondition? where, ConnectorJoin? join, params ConnectorColumnRef[] columns)
        {
            var query = new ConnectorSelectQuery { Source = new ConnectorRowSource { TableName = table, Where = where }, Columns = columns.ToList() };
            if (join != null) query.Source.Joins.Add(join);
            return (await _h.Connector.SelectAsync(query)).Rows;
        }

        async Task<List<string>> ProductCodesAsync(ConnectorCondition where)
            => (await SelectAsync("Products", where, null, C("ProductCode"))).Select(e => (string)e[0]!).OrderBy(e => e, StringComparer.Ordinal).ToList();

        List<string> ProductCodes(Func<IReadOnlyDictionary<string, object?>, bool> predicate)
            => _h.Rows("Products").Where(predicate).Select(e => e.Text("ProductCode")!).OrderBy(e => e, StringComparer.Ordinal).ToList();

        static DateOnly? ReleaseDate(IReadOnlyDictionary<string, object?> product) => (DateOnly?)product.Value("発売日");

        static ConnectorCondition DateCondition(string kind, int? join) => kind switch
        {
            "ne" => Ne("発売日", WithTime, join),
            "notin" => In("発売日", true, join, WithTime),
            "eq" => Eq("発売日", WithTime, join),
            _ => In("発売日", false, join, WithTime),
        };

        // ---------------------------------------------------------------- 日付の列 × 時刻のある日時

        [TestCase("ne", true)]
        [TestCase("notin", true)]
        [TestCase("eq", false)]
        [TestCase("in", false)]
        public async Task 日付の列と時刻のある日時の比較は日付が空の行を返さない(string kind, bool notNullRows)
        {
            //時刻のある日時はどの日付とも等しくない (同じ日の 2021-07-15 の商品もある)
            Assert.That(_h.Rows("Products").Count(e => ReleaseDate(e) == DateOnly.FromDateTime(WithTime)), Is.GreaterThan(0));
            Assert.That(_h.Rows("Products").Count(e => ReleaseDate(e) == null), Is.EqualTo(1));

            var codes = await ProductCodesAsync(DateCondition(kind, null));

            Assert.That(codes, Is.EqualTo(notNullRows ? ProductCodes(e => ReleaseDate(e) != null) : new List<string>()));
        }

        [Test]
        public async Task 日付の列と時刻のある日時の比較をorとandの中に置く()
        {
            //(合わない or 真) は真: 発売日が空の P-310 (ファイル) も返る
            var or = await ProductCodesAsync(Or(Ne("発売日", WithTime), Eq("Category", "ファイル")));
            //not ((発売日 = 時刻つき) or (Category = 紙)) を押し下げた形: 発売日が空の行は返らない
            var and = await ProductCodesAsync(And(Ne("発売日", WithTime), Ne("Category", "紙")));

            Assert.That(or, Is.EqualTo(ProductCodes(e => ReleaseDate(e) != null || e.Text("Category") == "ファイル")));
            Assert.That(or, Does.Contain("P-310"));
            Assert.That(and, Is.EqualTo(ProductCodes(e => ReleaseDate(e) != null && e.Text("Category") is { } category && category != "紙")));
            Assert.That(and, Does.Not.Contain("P-310"));
        }

        [Test]
        public async Task 日付の列のInの一部だけが時刻入り()
        {
            var date = new DateTime(2020, 4, 1);

            var inList = await ProductCodesAsync(In("発売日", false, null, WithTime, date));
            var notInList = await ProductCodesAsync(In("発売日", true, null, WithTime, date));

            //0:00 の日時はその日付と等しい
            Assert.That(inList, Is.EqualTo(ProductCodes(e => ReleaseDate(e) == new DateOnly(2020, 4, 1))));
            Assert.That(inList, Has.Count.EqualTo(2));
            Assert.That(notInList, Is.EqualTo(ProductCodes(e => ReleaseDate(e) != null && ReleaseDate(e) != new DateOnly(2020, 4, 1))));
        }

        static ConnectorJoin ProductJoin => new() { JoinId = 0, TableName = "Products", FromColumn = C("ProductCode"), ToColumnName = "ProductCode" };

        [TestCase("ne", true)]
        [TestCase("notin", true)]
        [TestCase("eq", false)]
        public async Task 結合先の日付の列と時刻のある日時の比較は結合先の日付が空の行を返さない(string kind, bool notNullRows)
        {
            //商品の無い明細 (結合先が無い) と、発売日が空の商品 (P-310) の明細は合わない
            var noProduct = (string)_h.Mock.AddRow("OrderLines", new Dictionary<string, object?> { ["OrderID"] = 1001m, ["ProductCode"] = null, ["Quantity"] = 1m });

            var ids = (await SelectAsync("OrderLines", DateCondition(kind, 0), ProductJoin, C("LineID"))).Select(e => KeyText(e[0])).ToHashSet();

            var dated = _h.Rows("Products").Where(e => ReleaseDate(e) != null).Select(e => e.Text("ProductCode")).ToHashSet();
            var expected = _h.Rows("OrderLines").Where(e => notNullRows && dated.Contains(e.Text("ProductCode"))).Select(e => KeyText(e.Value("LineID"))).ToHashSet();
            Assert.That(ids, Is.EquivalentTo(expected));
            Assert.That(ids, Does.Not.Contain(noProduct));
            Assert.That(_h.Rows("OrderLines").Any(e => e.Text("ProductCode") == "P-310"), Is.True);
        }

        [Test]
        public async Task 結合先の日付の列の比較で集めた値が1回の要求に入らなくても同じ意味()
        {
            //発売日のある商品を 1 回の要求 (URL 8,000 バイト) に入らない数だけ作り、明細の条件を要求を分ける経路 (メモリでの評価) で処理させる
            for (var i = 0; i < 400; i++)
            {
                var code = "Q-" + i.ToString("000", System.Globalization.CultureInfo.InvariantCulture);
                _h.Mock.AddRow("Products", new Dictionary<string, object?> { ["ProductCode"] = code, ["ProductName"] = code, ["UnitPrice"] = 1m, ["発売日"] = i % 5 == 0 ? null : new DateOnly(2026, 1, 1).AddDays(i) });
                _h.Mock.AddRow("OrderLines", new Dictionary<string, object?> { ["OrderID"] = 1001m, ["ProductCode"] = code, ["Quantity"] = (decimal)(i % 13) });
            }

            var where = Or(Ne("発売日", WithTime, 0), Cmp("Quantity", ConnectorComparison.GreaterThan, 10m));
            var ids = (await SelectAsync("OrderLines", where, ProductJoin, C("LineID"))).Select(e => KeyText(e[0])).ToHashSet();

            //(合わない or 真) は真・(合わない or 偽) は合わない
            var dated = _h.Rows("Products").Where(e => ReleaseDate(e) != null).Select(e => e.Text("ProductCode")).ToHashSet();
            var expected = _h.Rows("OrderLines").Where(e => dated.Contains(e.Text("ProductCode")) || e.Number("Quantity") > 10).Select(e => KeyText(e.Value("LineID"))).ToHashSet();
            Assert.That(ids, Is.EquivalentTo(expected));
            Assert.That(dated.Count, Is.GreaterThan(300));
            //要求を分けた (1 回の要求の $filter に全部の値を書いていない)
            Assert.That(_h.ListRequests("OrderLines").Count, Is.GreaterThan(1));
        }

        // ---------------------------------------------------------------- 集めた日時の値を日付の列に当てる (exists)

        [Test]
        public async Task 一覧をまたぐ条件で集めた日時の値は日付の列には0時のものだけが一致する()
        {
            //顧客の更新日時 (タイムスタンプ) と同じ日の商品: C-001 の 2026-01-01T00:00 は 2026-01-01 と等しい。時刻のある 2021-07-15T09:00 はどの日付とも等しくない
            _h.Mock.AddRow("Products", new Dictionary<string, object?> { ["ProductCode"] = "P-900", ["ProductName"] = "新商品", ["UnitPrice"] = 1m, ["発売日"] = new DateOnly(2026, 1, 1) });
            _h.Mock.AddRow("Customers", new Dictionary<string, object?> { ["CustomerID"] = "C-900", ["会社名"] = "時刻つき", ["UpdatedAt"] = WithTime });
            ConnectorExistsCondition Exists(bool isNot) => new()
            {
                Source = new ConnectorRowSource
                {
                    TableName = "Customers",
                    Where = new ConnectorOuterColumnCondition { Column = C("UpdatedAt"), Comparison = ConnectorComparison.Equal, OuterColumn = C("発売日") },
                },
                IsNot = isNot,
            };

            var matched = await ProductCodesAsync(Exists(false));
            var notMatched = await ProductCodesAsync(Exists(true));

            Assert.That(matched, Is.EqualTo(new[] { "P-900" }));
            //exists の否定は発売日が空の商品も真 (一致する顧客が無い)
            Assert.That(notMatched, Is.EqualTo(ProductCodes(e => e.Text("ProductCode") != "P-900")));
            Assert.That(notMatched, Does.Contain("P-310").And.Contain("P-200"));
        }

        // ---------------------------------------------------------------- 結合 (日時の列と日付の列)

        [Test]
        public async Task 日時の列から日付の列への結合は0時の日時がその日付の行に結合する()
        {
            //C-001 の更新日時は 2026-01-01T00:00。時刻のある日時 (C-900) は結合先が無い
            _h.Mock.AddRow("Products", new Dictionary<string, object?> { ["ProductCode"] = "P-900", ["ProductName"] = "新商品", ["UnitPrice"] = 1m, ["発売日"] = new DateOnly(2026, 1, 1) });
            _h.Mock.AddRow("Customers", new Dictionary<string, object?> { ["CustomerID"] = "C-900", ["会社名"] = "時刻つき", ["UpdatedAt"] = WithTime });
            var join = new ConnectorJoin { JoinId = 0, TableName = "Products", FromColumn = C("UpdatedAt"), ToColumnName = "発売日" };

            var rows = (await SelectAsync("Customers", null, join, C("CustomerID"), C("ProductName", 0))).ToDictionary(e => (string)e[0]!, e => (string?)e[1]);

            Assert.That(rows["C-001"], Is.EqualTo("新商品"));
            Assert.That(rows["C-900"], Is.Null);
            Assert.That(rows.Where(e => e.Value != null).Select(e => e.Key), Is.EqualTo(new[] { "C-001" }));
        }

        [Test]
        public async Task 日付の列から日時の列への結合はその日の0時の行に結合する()
        {
            _h.Mock.AddRow("Products", new Dictionary<string, object?> { ["ProductCode"] = "P-900", ["ProductName"] = "新商品", ["UnitPrice"] = 1m, ["発売日"] = new DateOnly(2026, 1, 1) });
            var join = new ConnectorJoin { JoinId = 0, TableName = "Customers", FromColumn = C("発売日"), ToColumnName = "UpdatedAt" };

            var rows = (await SelectAsync("Products", null, join, C("ProductCode"), C("会社名", 0))).ToDictionary(e => (string)e[0]!, e => (string?)e[1]);

            var c001 = _h.Rows("Customers").Single(e => e.Text("CustomerID") == "C-001").Text("会社名");
            Assert.That(rows["P-900"], Is.EqualTo(c001));
            Assert.That(rows.Where(e => e.Value != null).Select(e => e.Key), Is.EqualTo(new[] { "P-900" }));
        }
    }
}
