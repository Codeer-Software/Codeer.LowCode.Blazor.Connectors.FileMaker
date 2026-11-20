using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.DataIO.Db;
using static Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness.MockTestUtil;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>
    /// 日付の列と日時の値 (とその逆) の比較・突き合わせを、モック + 本物のコネクターで実行して、返る行が PostgreSQL と同じになるかを確かめる。
    /// SQL は本体が組む形を手で書いたもの (日付の列に日時のパラメータが来るのはスクリプトで書いた検索など)。
    /// 商品 (Products) の発売日は 1 件 (P-310) が空。期待値はモックの中身から PostgreSQL の意味 (日付は 0:00 の日時・空の比較は unknown) で計算する。
    /// </summary>
    public class MockDateComparisonTest
    {
        MockHarness _h = null!;

        [SetUp]
        public async Task SetUp() => _h = await MockHarness.StartAsync();

        [TearDown]
        public async Task TearDown() => await _h.DisposeAsync();

        static readonly DateTime WithTime = new(2021, 7, 15, 9, 0, 0);

        async Task<List<IDictionary<string, object>>> QueryAsync(string sql, Dictionary<string, object?> args)
            => await _h.Accessor.QueryAsync(TestConnections.DataSourceName, sql, args.ToDictionary(e => e.Key, e => new ParamAndRawDbTypeName { Value = e.Value! }));

        async Task<List<string>> ProductCodesAsync(string where, Dictionary<string, object?> args)
            => (await QueryAsync($"select \"Products\".\"ProductCode\" as \"Products_ProductCode\" from \"Products\" where {where}", args))
                .Select(e => (string)e["Products_ProductCode"]).OrderBy(e => e, StringComparer.Ordinal).ToList();

        List<string> ProductCodes(Func<IReadOnlyDictionary<string, object?>, bool> predicate)
            => _h.Rows("Products").Where(predicate).Select(e => e.Text("ProductCode")!).OrderBy(e => e, StringComparer.Ordinal).ToList();

        static DateOnly? ReleaseDate(IReadOnlyDictionary<string, object?> product) => (DateOnly?)product.Value("発売日");

        // ---------------------------------------------------------------- 日付の列 × 時刻のある日時

        [TestCase("\"Products\".\"発売日\" <> @p0", true)]
        [TestCase("not (\"Products\".\"発売日\" = @p0)", true)]
        [TestCase("\"Products\".\"発売日\" Not In(@p0)", true)]
        [TestCase("not (\"Products\".\"発売日\" <> @p0)", false)]
        [TestCase("\"Products\".\"発売日\" = @p0", false)]
        public async Task 日付の列と時刻のある日時の比較は日付が空の行を返さない(string where, bool notNullRows)
        {
            //時刻のある日時はどの日付とも等しくない (同じ日の 2021-07-15 の商品もある)
            Assert.That(_h.Rows("Products").Count(e => ReleaseDate(e) == DateOnly.FromDateTime(WithTime)), Is.GreaterThan(0));
            Assert.That(_h.Rows("Products").Count(e => ReleaseDate(e) == null), Is.EqualTo(1));

            var codes = await ProductCodesAsync(where, new() { ["@p0"] = WithTime });

            Assert.That(codes, Is.EqualTo(notNullRows ? ProductCodes(e => ReleaseDate(e) != null) : new List<string>()));
        }

        [Test]
        public async Task 日付の列と時刻のある日時の比較をorの中に置く()
        {
            var args = new Dictionary<string, object?> { ["@p0"] = WithTime, ["@p1"] = "紙", ["@p2"] = "ファイル" };

            //(unknown or 真) は真: 発売日が空の P-310 (ファイル) も返る
            var or = await ProductCodesAsync("(\"Products\".\"発売日\" <> @p0) or (\"Products\".\"Category\" = @p2)", args);
            //not (unknown or 偽) は unknown: 発売日が空の行は返らない
            var notOr = await ProductCodesAsync("not ((\"Products\".\"発売日\" = @p0) or (\"Products\".\"Category\" = @p1))", args);

            Assert.That(or, Is.EqualTo(ProductCodes(e => ReleaseDate(e) != null || e.Text("Category") == "ファイル")));
            Assert.That(or, Does.Contain("P-310"));
            Assert.That(notOr, Is.EqualTo(ProductCodes(e => ReleaseDate(e) != null && e.Text("Category") != "紙")));
            Assert.That(notOr, Does.Not.Contain("P-310"));
        }

        [Test]
        public async Task 日付の列のInの一部だけが時刻入り()
        {
            var args = new Dictionary<string, object?> { ["@p0"] = WithTime, ["@p1"] = new DateTime(2020, 4, 1) };

            var inList = await ProductCodesAsync("\"Products\".\"発売日\" In(@p0, @p1)", args);
            var notInList = await ProductCodesAsync("\"Products\".\"発売日\" Not In(@p0, @p1)", args);

            //0:00 の日時はその日付と等しい
            Assert.That(inList, Is.EqualTo(ProductCodes(e => ReleaseDate(e) == new DateOnly(2020, 4, 1))));
            Assert.That(inList, Has.Count.EqualTo(2));
            Assert.That(notInList, Is.EqualTo(ProductCodes(e => ReleaseDate(e) != null && ReleaseDate(e) != new DateOnly(2020, 4, 1))));
        }

        [TestCase("\"Products_0\".\"発売日\" <> @p0", true)]
        [TestCase("not (\"Products_0\".\"発売日\" = @p0)", true)]
        [TestCase("\"Products_0\".\"発売日\" Not In(@p0)", true)]
        [TestCase("not (\"Products_0\".\"発売日\" <> @p0)", false)]
        [TestCase("\"Products_0\".\"発売日\" = @p0", false)]
        public async Task 結合先の日付の列と時刻のある日時の比較は結合先の日付が空の行を返さない(string where, bool notNullRows)
        {
            //商品の無い明細 (結合先が無い) と、発売日が空の商品 (P-310) の明細は unknown
            var noProduct = (string)_h.Mock.AddRow("OrderLines", new Dictionary<string, object?> { ["OrderID"] = 1001m, ["ProductCode"] = null, ["Quantity"] = 1m });
            var sql = "select \"OrderLines\".\"LineID\" as \"OrderLines_LineID\" from \"OrderLines\" " +
                      "left join \"Products\" as \"Products_0\" on \"OrderLines\".\"ProductCode\"=\"Products_0\".\"ProductCode\" where " + where;

            var ids = (await QueryAsync(sql, new() { ["@p0"] = WithTime })).Select(e => (string)e["OrderLines_LineID"]).ToHashSet();

            var dated = _h.Rows("Products").Where(e => ReleaseDate(e) != null).Select(e => e.Text("ProductCode")).ToHashSet();
            var expected = _h.Rows("OrderLines").Where(e => notNullRows && dated.Contains(e.Text("ProductCode"))).Select(e => e.Text("LineID")!).ToHashSet();
            Assert.That(ids, Is.EquivalentTo(expected));
            Assert.That(ids, Does.Not.Contain(noProduct));
            Assert.That(_h.Rows("OrderLines").Any(e => e.Text("ProductCode") == "P-310"), Is.True);
        }

        [Test]
        public async Task 結合先の日付の列の比較で集めた値が1回の要求に入らなくても同じ意味()
        {
            //発売日のある商品を 1 回の要求に入る数 (50) より多く作り、明細の条件を要求を分ける経路 (メモリでの評価) で処理させる
            for (var i = 0; i < 120; i++)
            {
                var code = "Q-" + i.ToString("000", System.Globalization.CultureInfo.InvariantCulture);
                _h.Mock.AddRow("Products", new Dictionary<string, object?> { ["ProductCode"] = code, ["ProductName"] = code, ["UnitPrice"] = 1m, ["発売日"] = i % 5 == 0 ? null : new DateOnly(2026, 1, 1).AddDays(i) });
                _h.Mock.AddRow("OrderLines", new Dictionary<string, object?> { ["OrderID"] = 1001m, ["ProductCode"] = code, ["Quantity"] = (decimal)(i % 13) });
            }
            var sql = "select \"OrderLines\".\"LineID\" as \"OrderLines_LineID\" from \"OrderLines\" " +
                      "left join \"Products\" as \"Products_0\" on \"OrderLines\".\"ProductCode\"=\"Products_0\".\"ProductCode\" " +
                      "where (\"Products_0\".\"発売日\" <> @p0) or (\"OrderLines\".\"Quantity\" > @p1)";

            var ids = (await QueryAsync(sql, new() { ["@p0"] = WithTime, ["@p1"] = 10m })).Select(e => (string)e["OrderLines_LineID"]).ToHashSet();

            //(unknown or 真) は真・(unknown or 偽) は unknown
            var dated = _h.Rows("Products").Where(e => ReleaseDate(e) != null).Select(e => e.Text("ProductCode")).ToHashSet();
            var expected = _h.Rows("OrderLines").Where(e => dated.Contains(e.Text("ProductCode")) || e.Number("Quantity") > 10).Select(e => e.Text("LineID")!).ToHashSet();
            Assert.That(ids, Is.EquivalentTo(expected));
            Assert.That(dated.Count, Is.GreaterThan(50));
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
            const string exists = "exists(select 1 from \"Customers\" where \"Customers\".\"UpdatedAt\"=\"Products\".\"発売日\")";

            var matched = await ProductCodesAsync(exists, new());
            var notMatched = await ProductCodesAsync("not " + exists, new());

            Assert.That(matched, Is.EqualTo(new[] { "P-900" }));
            //not exists は発売日が空の商品も真 (一致する顧客が無い)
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
            var sql = "select \"Customers\".\"CustomerID\" as \"Customers_CustomerID\", \"Products_0\".\"ProductName\" as \"Products_0_ProductName\" from \"Customers\" " +
                      "left join \"Products\" as \"Products_0\" on \"Customers\".\"UpdatedAt\"=\"Products_0\".\"発売日\"";

            var rows = (await QueryAsync(sql, new())).ToDictionary(e => (string)e["Customers_CustomerID"], e => (string?)e["Products_0_ProductName"]);

            Assert.That(rows["C-001"], Is.EqualTo("新商品"));
            Assert.That(rows["C-900"], Is.Null);
            Assert.That(rows.Where(e => e.Value != null).Select(e => e.Key), Is.EqualTo(new[] { "C-001" }));
        }

        [Test]
        public async Task 日付の列から日時の列への結合はその日の0時の行に結合する()
        {
            _h.Mock.AddRow("Products", new Dictionary<string, object?> { ["ProductCode"] = "P-900", ["ProductName"] = "新商品", ["UnitPrice"] = 1m, ["発売日"] = new DateOnly(2026, 1, 1) });
            var sql = "select \"Products\".\"ProductCode\" as \"Products_ProductCode\", \"Customers_0\".\"会社名\" as \"Customers_0_会社名\" from \"Products\" " +
                      "left join \"Customers\" as \"Customers_0\" on \"Products\".\"発売日\"=\"Customers_0\".\"UpdatedAt\"";

            var rows = (await QueryAsync(sql, new())).ToDictionary(e => (string)e["Products_ProductCode"], e => (string?)e["Customers_0_会社名"]);

            var c001 = _h.Rows("Customers").Single(e => e.Text("CustomerID") == "C-001").Text("会社名");
            Assert.That(rows["P-900"], Is.EqualTo(c001));
            Assert.That(rows.Where(e => e.Value != null).Select(e => e.Key), Is.EqualTo(new[] { "P-900" }));
        }
    }
}
