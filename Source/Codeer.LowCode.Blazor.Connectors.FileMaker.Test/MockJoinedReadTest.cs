using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using FileMaker.Mock;
using static Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness.MockTestUtil;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>
    /// 別の表を読んで値を集める読み出し (結合先の列での検索・並び、一覧をまたぐ条件、1 回の要求に入らない数の値) を、
    /// モック + 本物のコネクター + 本体の ModuleDataIO で確かめる。期待値はモックの中身から SQL の意味で計算する。
    /// </summary>
    public class MockJoinedReadTest
    {
        MockHarness _h = null!;

        [SetUp]
        public async Task SetUp() => _h = await MockHarness.StartAsync();

        [TearDown]
        public async Task TearDown() => await _h.DisposeAsync();

        IReadOnlyList<IReadOnlyDictionary<string, object?>> Orders => _h.Rows("Orders");
        IReadOnlyList<IReadOnlyDictionary<string, object?>> Lines => _h.Rows("OrderLines");
        Dictionary<string, IReadOnlyDictionary<string, object?>> CustomersById => _h.Rows("Customers").ToDictionary(e => e.Text("CustomerID")!);

        //受注の顧客の会社名 (顧客が無ければ null = SQL の left join)
        string? CompanyOf(IReadOnlyDictionary<string, object?> order)
            => order.Text("CustomerID") is { } id && CustomersById.TryGetValue(id, out var customer) ? customer.Text("会社名") : null;

        IEnumerable<IReadOnlyDictionary<string, object?>> LinesOf(IReadOnlyDictionary<string, object?> order)
            => Lines.Where(e => e.Number("OrderID") == order.Number("OrderID"));

        static List<string> ByIdDesc(IEnumerable<IReadOnlyDictionary<string, object?>> rows, string key)
            => rows.OrderByDescending(e => e.Number(key)).Select(e => KeyText(e[key])).ToList();

        async Task<List<string>> IdsAsync(string module, MatchConditionBase? condition, params SortCondition[] sorts)
        {
            var search = new SearchCondition(module) { Condition = condition };
            search.SortConditions.AddRange(sorts);
            return (await _h.IO.GetListAsync(search, 0)).Items.Select(Id).ToList();
        }

        static MatchConditionBase Not(MatchConditionBase condition)
        {
            var not = MultiMatchCondition.And(condition);
            ((MultiMatchCondition)not).IsNot = true;
            return not;
        }

        static StringValue Text(string value) => new() { Value = value };

        object AddOrder(string customerId, decimal? amount, string? note = null)
            => _h.Mock.AddRow("Orders", new Dictionary<string, object?> { ["CustomerID"] = customerId, ["OrderDate"] = new DateOnly(2026, 1, 1), ["Amount"] = amount, ["Note"] = note, ["Version"] = 1m, ["Deleted"] = 0m });

        // ---------------------------------------------------------------- 結合先の列での検索

        [TestCase("株式会社")]
        [TestCase("アルファ")]
        [TestCase("O'Hara")]
        public async Task 結合先の列の部分一致で絞れる(string text)
        {
            var ids = await IdsAsync("Order", Match("Customer.CompanyName.Value", MatchComparison.Like, Text(text)));

            var expected = ByIdDesc(Orders.Where(e => CompanyOf(e)?.Contains(text) == true), "OrderID");
            Assert.That(expected, Is.Not.Empty);
            Assert.That(ids, Is.EqualTo(expected));
            //顧客を条件で読んで会社コードを集め、受注は会社コードの一致で読む
            Assert.That(_h.ListRequests("Customers").First().Query["$filter"], Does.StartWith("contains(\"会社名\","));
            Assert.That(_h.ListRequests("Orders").Single().Query["$filter"], Does.Contain("\"CustomerID\" eq '"));
        }

        [Test]
        public async Task 結合先の列のnotは結合先が無い行を返さない()
        {
            //顧客の無い受注 (SQL では会社名が null。not (null like ...) は unknown で返らない)
            AddOrder("C-999", 100);

            var notIds = await IdsAsync("Order", Not(Match("Customer.CompanyName.Value", MatchComparison.Like, Text("株式会社"))));
            var ids = await IdsAsync("Order", Match("Customer.CompanyName.Value", MatchComparison.Like, Text("株式会社")));

            var expectedNot = ByIdDesc(Orders.Where(e => CompanyOf(e) is { } name && !name.Contains("株式会社")), "OrderID");
            Assert.That(expectedNot, Is.Not.Empty);
            Assert.That(notIds, Is.EqualTo(expectedNot));
            Assert.That(ids.Concat(notIds).Count(), Is.EqualTo(Orders.Count - 1));
        }

        [Test]
        public async Task 結合先の列の比較と主表の比較をorでつなげる()
        {
            var condition = MultiMatchCondition.Or(
                Match("Customer.CompanyName.Value", MatchComparison.Like, Text("アルファ")),
                Match("Amount.Value", MatchComparison.GreaterThan, new DecimalValue { Value = 40000 }));

            var ids = await IdsAsync("Order", condition);

            var expected = ByIdDesc(Orders.Where(e => CompanyOf(e)?.Contains("アルファ") == true || e.Number("Amount") > 40000), "OrderID");
            Assert.That(ids, Is.EqualTo(expected));
        }

        [TestCase(MatchComparison.Equal)]
        [TestCase(MatchComparison.NotEqual)]
        public async Task 結合先の列の一致と不一致(MatchComparison comparison)
        {
            AddOrder("C-999", 100);
            var ids = await IdsAsync("Order", Match("Customer.CompanyName.Value", comparison, Text("株式会社アルファ商事")));

            var expected = ByIdDesc(Orders.Where(e => CompanyOf(e) is { } name && (name == "株式会社アルファ商事") == (comparison == MatchComparison.Equal)), "OrderID");
            Assert.That(expected, Is.Not.Empty);
            Assert.That(ids, Is.EqualTo(expected));
        }

        [Test]
        public async Task 結合先で当たりが無ければ主表を読まない()
        {
            var ids = await IdsAsync("Order", Match("Customer.CompanyName.Value", MatchComparison.Like, Text("該当なし")));

            Assert.That(ids, Is.Empty);
            Assert.That(_h.ListRequests("Orders"), Is.Empty);
        }

        [Test]
        public async Task 二段の結合先の列で絞れる()
        {
            await using var h = await MockHarness.StartAsync(editDesign: d =>
            {
                var line = d.Modules.Find("OrderLine")!;
                line.Fields.Add(new TextFieldDesign { Name = "Order.Customer.CompanyName", DbColumn = "会社名" });
            });
            var search = new SearchCondition("OrderLine") { Condition = Match("Order.Customer.CompanyName.Value", MatchComparison.Like, Text("アルファ")) };

            var ids = (await h.IO.GetListAsync(search, 0)).Items.Select(Id).ToHashSet();

            var orders = h.Rows("Orders").Where(e => CompanyOf(e)?.Contains("アルファ") == true).Select(e => e.Number("OrderID")).ToHashSet();
            var expected = h.Rows("OrderLines").Where(e => orders.Contains(e.Number("OrderID"))).Select(e => e.Text("LineID")!).ToHashSet();
            Assert.That(expected, Is.Not.Empty);
            Assert.That(ids, Is.EquivalentTo(expected));
            //顧客 → 受注 → 明細の順に値を集める
            Assert.That(h.ListRequests("Orders").First().Query["$filter"], Does.Contain("\"CustomerID\" eq '"));
            Assert.That(h.ListRequests("OrderLines").Single().Query["$filter"], Does.Contain("\"OrderID\" eq "));
        }

        // ---------------------------------------------------------------- 結合先の列での並び

        [TestCase(false, 0)]
        [TestCase(false, 1)]
        [TestCase(true, 2)]
        public async Task 結合先の列で並べてページを切る(bool descending, int page)
        {
            AddOrder("C-999", 100);
            var search = new SearchCondition("Order") { LimitCount = 5 };
            search.SortConditions.Add(new SortCondition { Variable = "Customer.CompanyName.Value", IsDescending = descending });

            var result = await _h.IO.GetListAsync(search, page);

            //空の値は昇順で先・降順で後 (メモリで並べる規則)。同じ値はキーの昇順
            var sorted = Orders.OrderBy(e => CompanyOf(e) == null ? 0 : 1).ThenBy(e => CompanyOf(e), StringComparer.Ordinal).ThenBy(e => e.Number("OrderID")).ToList();
            if (descending)
                sorted = Orders.OrderByDescending(e => CompanyOf(e) == null ? 0 : 1).ThenByDescending(e => CompanyOf(e), StringComparer.Ordinal).ThenBy(e => e.Number("OrderID")).ToList();
            var expected = sorted.Skip(page * 5).Take(5).Select(e => KeyText(e["OrderID"])).ToList();
            Assert.That(result.Items.Select(Id), Is.EqualTo(expected));
            Assert.That(result.TotalCount, Is.EqualTo(Orders.Count));
            Assert.That(result.Items.Select(e => Field<TextFieldData>(e, "Customer.CompanyName")?.Value),
                Is.EqualTo(sorted.Skip(page * 5).Take(5).Select(CompanyOf)));
            //$expand や結合先の並びは使わず、主表は並びもページも付けずに読む
            var request = _h.ListRequests("Orders").Single();
            Assert.That(request.Query.ContainsKey("$orderby") || request.Query.ContainsKey("$top") || request.Query.ContainsKey("$expand"), Is.False);
        }

        [Test]
        public async Task 結合先の列で並べるとき行がMaxRowsを超えたらエラー()
        {
            await using var h = await MockHarness.StartAsync(edit: s => s.MaxRows = 10);
            var search = new SearchCondition("Order") { LimitCount = 5 };
            search.SortConditions.Add(new SortCondition { Variable = "Customer.CompanyName.Value" });

            var ex = Assert.ThrowsAsync<FileMakerException>(() => h.IO.GetListAsync(search, 0));

            Assert.That(ex!.Message, Does.Contain("MaxRows"));
        }

        // ---------------------------------------------------------------- 一覧をまたぐ条件

        [TestCase(10)]
        [TestCase(100)]
        public async Task 明細の条件で受注を絞れる(int quantity)
        {
            var ids = await IdsAsync("Order", Match("Lines.Quantity.Value", MatchComparison.GreaterThan, new DecimalValue { Value = quantity }));

            var expected = ByIdDesc(Orders.Where(e => LinesOf(e).Any(l => l.Number("Quantity") > quantity)), "OrderID");
            Assert.That(ids, Is.EqualTo(expected));
            if (quantity == 100)
            {
                Assert.That(ids, Is.Empty);
                Assert.That(_h.ListRequests("Orders"), Is.Empty);
            }
        }

        [Test]
        public async Task 明細の条件のnotは明細の無い受注も返す()
        {
            AddOrder("C-001", 10);

            var ids = await IdsAsync("Order", Not(Match("Lines.Quantity.Value", MatchComparison.GreaterThan, new DecimalValue { Value = 10 })));

            var expected = ByIdDesc(Orders.Where(e => !LinesOf(e).Any(l => l.Number("Quantity") > 10)), "OrderID");
            Assert.That(ids, Is.EqualTo(expected));
            Assert.That(ids, Does.Contain(KeyText(Orders[^1]["OrderID"])));
        }

        [Test]
        public async Task 明細の値をすべて含む受注()
        {
            var ids = await IdsAsync("Order", Match("Lines.Product.Value", MatchComparison.ContainsAll, MultiTypeValue.Create(new List<string> { "P-300", "P-500" })));

            var expected = ByIdDesc(Orders.Where(e => LinesOf(e).Any(l => l.Text("ProductCode") == "P-300") && LinesOf(e).Any(l => l.Text("ProductCode") == "P-500")), "OrderID");
            Assert.That(expected, Is.Not.Empty);
            Assert.That(ids, Is.EqualTo(expected));
        }

        [Test]
        public async Task 明細の結合先の列で受注を絞れる()
        {
            await using var h = await MockHarness.StartAsync(editDesign: d =>
            {
                var line = d.Modules.Find("OrderLine")!;
                line.Fields.Add(new TextFieldDesign { Name = "Product.ProductName", DbColumn = "ProductName" });
            });
            var search = new SearchCondition("Order") { Condition = Match("Lines.Product.ProductName.Value", MatchComparison.Like, Text("コピー用紙")) };

            var ids = (await h.IO.GetListAsync(search, 0)).Items.Select(Id).ToList();

            var products = h.Rows("Products").Where(e => e.Text("ProductName")!.Contains("コピー用紙")).Select(e => e.Text("ProductCode")).ToHashSet();
            var expected = ByIdDesc(h.Rows("Orders").Where(o => h.Rows("OrderLines").Any(l => l.Number("OrderID") == o.Number("OrderID") && products.Contains(l.Text("ProductCode")))), "OrderID");
            Assert.That(expected, Is.Not.Empty);
            Assert.That(ids, Is.EqualTo(expected));
        }

        [Test]
        public async Task リンク先の一覧の条件で明細を絞れる()
        {
            var search = new SearchCondition("OrderLine") { Condition = Match("Order.Lines.Quantity.Value", MatchComparison.GreaterThan, new DecimalValue { Value = 10 }) };

            var ids = (await _h.IO.GetListAsync(search, 0)).Items.Select(Id).ToHashSet();

            var orders = Orders.Where(e => LinesOf(e).Any(l => l.Number("Quantity") > 10)).Select(e => e.Number("OrderID")).ToHashSet();
            var expected = Lines.Where(e => orders.Contains(e.Number("OrderID"))).Select(e => e.Text("LineID")!).ToHashSet();
            Assert.That(expected, Is.Not.Empty);
            Assert.That(ids, Is.EquivalentTo(expected));
        }

        // ---------------------------------------------------------------- 1 回の要求に入らない数の値

        //会社名に「大量」を含む顧客 count 社と、その受注を 1 件ずつ
        void AddMany(int count)
        {
            for (var i = 0; i < count; i++)
            {
                var id = "M-" + i.ToString("000", System.Globalization.CultureInfo.InvariantCulture);
                _h.Mock.AddRow("Customers", new Dictionary<string, object?> { ["CustomerID"] = id, ["会社名"] = "大量 " + i.ToString("000", System.Globalization.CultureInfo.InvariantCulture) });
                AddOrder(id, i, i % 2 == 0 ? "偶数" : null);
            }
        }

        [Test]
        public async Task 集めた値がURLに収まらないと要求を分けて全部読む()
        {
            //顧客のキー 1 つが URL で 43 バイト。300 社 (13,000 バイトほど) は 1 回の要求に入らない
            AddMany(300);

            var ids = await IdsAsync("Order", Match("Customer.CompanyName.Value", MatchComparison.Like, Text("大量")));

            var expected = ByIdDesc(Orders.Where(e => CompanyOf(e)?.Contains("大量") == true), "OrderID");
            Assert.That(expected, Has.Count.EqualTo(300));
            Assert.That(ids, Is.EqualTo(expected));
            Assert.That(_h.ListRequests("Orders"), Has.Count.GreaterThanOrEqualTo(2));
            Assert.That(_h.Mock.Requests.Select(e => System.Text.Encoding.UTF8.GetByteCount(e.PathAndQuery)), Has.All.LessThanOrEqualTo(MockFileMaker.MaxUrlBytes));
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(11)]
        public async Task 要求を分けたときの件数とページ(int page)
        {
            AddMany(300);
            var condition = MultiMatchCondition.And(
                Match("Customer.CompanyName.Value", MatchComparison.Like, Text("大量")),
                Match("Amount.Value", MatchComparison.GreaterThanOrEqual, new DecimalValue { Value = 7 }));
            var search = new SearchCondition("Order") { Condition = condition, LimitCount = 10 };

            var result = await _h.IO.GetListAsync(search, page);

            var all = ByIdDesc(Orders.Where(e => CompanyOf(e)?.Contains("大量") == true && e.Number("Amount") >= 7), "OrderID");
            Assert.That(result.TotalCount, Is.EqualTo(all.Count));
            Assert.That(result.Items.Select(Id), Is.EqualTo(all.Skip(page * 10).Take(10)));
        }

        [Test]
        public async Task 要求を分けるときもnotとorの意味を保つ()
        {
            AddMany(300);
            AddOrder("C-999", 5);
            //not (会社名に「大量」) or Note が「偶数」: 顧客の無い受注は not の側では返らない
            var condition = MultiMatchCondition.Or(
                Not(Match("Customer.CompanyName.Value", MatchComparison.Like, Text("大量"))),
                Match("Note.Value", MatchComparison.Equal, Text("偶数")));

            var ids = await IdsAsync("Order", condition);

            var expected = ByIdDesc(Orders.Where(e => (CompanyOf(e) is { } name && !name.Contains("大量")) || e.Text("Note") == "偶数"), "OrderID");
            Assert.That(ids, Is.EqualTo(expected));
        }

        [Test]
        public async Task 値の多い条件が2つあっても全部読む()
        {
            AddMany(300);
            //会社名に「大量」(300 社) かつ「大量 0」(100 社): 合わせると 1 回の要求に入らない
            var condition = MultiMatchCondition.And(
                Match("Customer.CompanyName.Value", MatchComparison.Like, Text("大量")),
                Match("Customer.CompanyName.Value", MatchComparison.Like, Text("大量 0")));

            var ids = await IdsAsync("Order", condition);

            var expected = ByIdDesc(Orders.Where(e => CompanyOf(e)?.Contains("大量 0") == true), "OrderID");
            Assert.That(expected, Has.Count.EqualTo(100));
            Assert.That(ids, Is.EqualTo(expected));
        }

        [Test]
        public async Task 集めた値がMaxRowsを超えたらエラー()
        {
            AddMany(60);
            await using var h = await MockHarness.StartAsync(_h.Mock, s => s.MaxRows = 30);

            var ex = Assert.ThrowsAsync<FileMakerException>(() => h.IO.GetListAsync(new SearchCondition("Order") { Condition = Match("Customer.CompanyName.Value", MatchComparison.Like, Text("大量")) }, 0));

            Assert.That(ex!.Message, Does.Contain("MaxRows"));
        }

        [Test]
        public async Task 要求を分けて読んだ行がMaxRowsを超えたらエラー()
        {
            AddMany(60);
            await using var h = await MockHarness.StartAsync(_h.Mock, s => s.MaxRows = 70);
            //顧客は 60 社 (MaxRows 以内) だが、分けて読んだ受注を合わせると MaxRows を超える
            var condition = MultiMatchCondition.Or(
                Match("Customer.CompanyName.Value", MatchComparison.Like, Text("大量")),
                Match("Amount.Value", MatchComparison.GreaterThan, new DecimalValue { Value = 0 }));

            var ex = Assert.ThrowsAsync<FileMakerException>(() => h.IO.GetListAsync(new SearchCondition("Order") { Condition = condition }, 0));

            Assert.That(ex!.Message, Does.Contain("MaxRows"));
        }
    }
}
