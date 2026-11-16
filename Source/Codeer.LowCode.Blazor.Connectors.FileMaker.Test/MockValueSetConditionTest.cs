using Codeer.LowCode.Blazor.Aggregation;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using System.Globalization;
using static Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness.MockTestUtil;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>
    /// 別の表を読んで集めた値との一致 (結合先の列の条件・一覧をまたぐ条件) を、結合元・親の列が空の行を含めて、
    /// 1 回の要求の経路・要求を分ける経路・集計 ($apply) のどれでも SQL の 3 値の論理と同じ結果になるかを確かめる。
    /// 要求を分けるときの要求の数・結合先の読み出しの MaxRows も。期待値はモックの中身から SQL の意味で計算する。
    /// </summary>
    public class MockValueSetConditionTest
    {
        // ---------------------------------------------------------------- 道具

        //明細に「商品の名前」(結合先の列) と、同じ商品を指す一覧 Same (子 = 商品・商品の Id = 明細の商品) を足す
        static void AddProductFields(DesignData d)
        {
            var line = d.Modules.Find("OrderLine")!;
            line.Fields.Add(new TextFieldDesign { Name = "Product.ProductName", DbColumn = "ProductName" });
            line.Fields.Add(new ListFieldDesign
            {
                Name = "Same",
                SearchCondition = new SearchCondition("Product")
                {
                    Condition = MultiMatchCondition.And(new FieldVariableMatchCondition { SearchTargetVariable = "Id.Value", Comparison = MatchComparison.Equal, Variable = "Product.Value" }),
                },
            });
        }

        static Task<MockHarness> StartAsync(Action<FileMakerConnectionSettings>? edit = null) => MockHarness.StartAsync(edit: edit, editDesign: AddProductFields);

        static object AddLine(MockHarness h, string? productCode, decimal? quantity)
            => h.Mock.AddRow("OrderLines", new Dictionary<string, object?> { ["OrderID"] = 1001m, ["ProductCode"] = productCode, ["Quantity"] = quantity, ["UnitPrice"] = 100m });

        //名前が「大量 nnn」の商品を count 件 (値を集めると 1 回の要求に入らない数にする)。lineEvery 件ごとにその商品の明細も
        static void AddProducts(MockHarness h, int count, int lineEvery = 0)
        {
            for (var i = 0; i < count; i++)
            {
                var code = "Q-" + i.ToString("000", CultureInfo.InvariantCulture);
                h.Mock.AddRow("Products", new Dictionary<string, object?> { ["ProductCode"] = code, ["ProductName"] = "大量 " + i.ToString("000", CultureInfo.InvariantCulture), ["UnitPrice"] = 2000m + i });
                if (lineEvery != 0 && i % lineEvery == 0) AddLine(h, code, i % 4 == 0 ? null : i % 13);
            }
        }

        static MatchConditionBase Not(MatchConditionBase condition)
        {
            var not = MultiMatchCondition.And(condition);
            ((MultiMatchCondition)not).IsNot = true;
            return not;
        }

        static FieldValueMatchCondition Value(string variable, MatchComparison comparison, object? value)
            => new() { SearchTargetVariable = variable, Comparison = comparison, Value = value == null ? new NullValue() : MultiTypeValue.Create(value) };

        static async Task<HashSet<string>> IdsAsync(MockHarness h, string module, MatchConditionBase condition)
            => (await h.IO.GetListAsync(new SearchCondition(module) { Condition = condition }, 0)).Items.Select(Id).ToHashSet();

        static string? ProductNameOf(MockHarness h, IReadOnlyDictionary<string, object?> line)
            => line.Text("ProductCode") is { } code ? h.Rows("Products").FirstOrDefault(e => e.Text("ProductCode") == code)?.Text("ProductName") : null;

        // ---------------------------------------------------------------- 指摘 1: 結合元・親の列が空の行

        [TestCase(false)]
        [TestCase(true)]
        public async Task 結合先の列が空の条件は結合元が空の行と相手の無い行も返す(bool split)
        {
            await using var h = await StartAsync();
            var nullProduct = AddLine(h, null, 7);
            var missingProduct = AddLine(h, "P-999", 5);
            if (split) AddProducts(h, 120);

            var isNull = await IdsAsync(h, "OrderLine", Value("Product.ProductName.Value", MatchComparison.Equal, null));
            var notIsNotNull = await IdsAsync(h, "OrderLine", Not(Value("Product.ProductName.Value", MatchComparison.NotEqual, null)));

            Assert.That(isNull, Is.EquivalentTo(new[] { (string)nullProduct, (string)missingProduct }));
            Assert.That(notIsNotNull, Is.EquivalentTo(isNull));
            //FileMaker の not が空の行を返すかに頼らず、空の行を明示して書く
            if (!split) Assert.That(h.ListRequests("OrderLines").First().Query["$filter"], Does.StartWith("(ProductCode eq null) or not ("));
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task 結合先の列が空でない条件は結合元が空の行を返さない(bool split)
        {
            await using var h = await StartAsync();
            AddLine(h, null, 7);
            AddLine(h, "P-999", 5);
            if (split) AddProducts(h, 120);

            var ids = await IdsAsync(h, "OrderLine", Not(Value("Product.ProductName.Value", MatchComparison.Equal, null)));

            var expected = h.Rows("OrderLines").Where(e => ProductNameOf(h, e) != null).Select(e => e.Text("LineID")!).ToHashSet();
            Assert.That(ids, Is.EquivalentTo(expected));
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task 結合先の列が空の条件の集計は結合元が空の行も数える(bool split)
        {
            await using var h = await StartAsync();
            AddLine(h, null, 7);
            AddLine(h, "P-999", 5);
            if (split) AddProducts(h, 120);
            var condition = new AggregateCondition("OrderLine") { Condition = Value("Product.ProductName.Value", MatchComparison.Equal, null) };
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Count });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Sum, Variable = "Quantity.Value" });

            var row = (await h.IO.AggregateAsync(condition)).Rows.Single();

            Assert.That(row.Number(0), Is.EqualTo(2));
            Assert.That(row.Number(1), Is.EqualTo(12));
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task 一覧の条件のnotは親の列が空の行も返す(bool split)
        {
            await using var h = await StartAsync();
            var nullProduct = AddLine(h, null, 7);
            if (split) AddProducts(h, 120);

            var ids = await IdsAsync(h, "OrderLine", Not(Value("Same.UnitPrice.Value", MatchComparison.GreaterThan, 1000m)));

            var expensive = h.Rows("Products").Where(e => e.Number("UnitPrice") > 1000).Select(e => e.Text("ProductCode")).ToHashSet();
            var expected = h.Rows("OrderLines").Where(e => !(e.Text("ProductCode") is { } code && expensive.Contains(code))).Select(e => e.Text("LineID")!).ToHashSet();
            Assert.That(ids, Does.Contain((string)nullProduct));
            Assert.That(ids, Is.EquivalentTo(expected));
            if (!split) Assert.That(ids, Has.Count.EqualTo(22));
        }

        // ---------------------------------------------------------------- 指摘 2: 要求の数

        //会社名が「大量 000」〜「大量 199」の顧客と、その受注を 1 件ずつ
        static void AddCustomers(MockHarness h, int count)
        {
            for (var i = 0; i < count; i++)
            {
                var id = "M-" + i.ToString("000", CultureInfo.InvariantCulture);
                h.Mock.AddRow("Customers", new Dictionary<string, object?> { ["CustomerID"] = id, ["会社名"] = "大量 " + i.ToString("000", CultureInfo.InvariantCulture) });
                h.Mock.AddRow("Orders", new Dictionary<string, object?> { ["CustomerID"] = id, ["OrderDate"] = new DateOnly(2026, 1, 1), ["Amount"] = (decimal)i, ["Version"] = 1m, ["Deleted"] = 0m });
            }
        }

        [TestCase(3)]
        [TestCase(6)]
        [TestCase(10)]
        public async Task 値の多い条件のorがandに並んでも要求の数は増えない(int count)
        {
            await using var h = await MockHarness.StartAsync();
            AddCustomers(h, 200);
            //(会社名に「大量 00」 or 「大量 0i」) を count 個 and でつなぐ (1 つの or で値は 20 個。合わせると 1 回の要求に入らない)
            var ors = Enumerable.Range(1, count).Select(i => (MatchConditionBase)MultiMatchCondition.Or(
                Match("Customer.CompanyName.Value", MatchComparison.Like, new StringValue { Value = "大量 00" }),
                Match("Customer.CompanyName.Value", MatchComparison.Like, new StringValue { Value = "大量 " + i.ToString("00", CultureInfo.InvariantCulture) }))).ToArray();
            var search = new SearchCondition("Order") { Condition = MultiMatchCondition.And(ors), LimitCount = 10 };

            var result = await h.IO.GetListAsync(search, 0);

            //どの or も「大量 00」を含むので、当たるのは「大量 000」〜「大量 009」の 10 社の受注
            var customers = h.Rows("Customers").ToDictionary(e => e.Text("CustomerID")!, e => e.Text("会社名"));
            var expected = h.Rows("Orders").Where(e => customers.GetValueOrDefault(e.Text("CustomerID")!) is { } name && name.StartsWith("大量 00", StringComparison.Ordinal))
                .OrderByDescending(e => e.Number("OrderID")).Select(e => KeyText(e["OrderID"])).ToList();
            Assert.That(expected, Has.Count.EqualTo(10));
            Assert.That(result.TotalCount, Is.EqualTo(10));
            Assert.That(result.Items.Select(Id), Is.EqualTo(expected));
            //受注への要求 (件数と一覧) は条件の数に関わらず 1 回ずつ
            var orderRequests = h.Mock.Requests.Count(e => e.Segments.Count >= 2 && e.Segments[1] == "Orders");
            Assert.That(orderRequests, Is.LessThanOrEqualTo(2));
            Assert.That(h.ListRequests("Orders").Select(e => e.Query["$filter"].Split(" eq ").Length - 1), Is.All.LessThanOrEqualTo(ODataTranslator.JoinBatchSize));
        }

        // ---------------------------------------------------------------- 指摘 3: 結合先の読み出しの MaxRows

        [Test]
        public async Task 結合先の読み出しもMaxRowsを超えたらエラー()
        {
            await using var h = await MockHarness.StartAsync(edit: s => s.MaxRows = 5, editDesign: d =>
            {
                //Note (文字) を顧客の都道府県に結ぶリンク (都道府県は顧客ごとに重なる値)
                var module = new ModuleDesign { Name = "OrderByPrefecture", DataSourceName = TestConnections.DataSourceName, DbTable = "Orders" };
                module.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "OrderID" });
                module.Fields.Add(new LinkFieldDesign { Name = "Prefecture", DbColumn = "Note", SearchCondition = new SearchCondition("Customer"), ValueVariable = "Prefecture.Value", DisplayTextVariable = "CompanyName.Value" });
                ((IEditableModuleDesign)d.Modules).Add(module);
            });
            for (var i = 0; i < 30; i++)
                h.Mock.AddRow("Customers", new Dictionary<string, object?> { ["CustomerID"] = "T-" + i.ToString("00", CultureInfo.InvariantCulture), ["会社名"] = "テスト " + i, ["Prefecture"] = "テスト県" });
            h.Mock.AddRow("Orders", new Dictionary<string, object?> { ["CustomerID"] = "C-001", ["OrderDate"] = new DateOnly(2026, 1, 1), ["Note"] = "テスト県", ["Version"] = 1m, ["Deleted"] = 0m });
            var search = new SearchCondition("OrderByPrefecture") { Condition = Match("Prefecture.Value", MatchComparison.Equal, new StringValue { Value = "テスト県" }), LimitCount = 1 };

            var ex = Assert.ThrowsAsync<FileMakerException>(() => h.IO.GetListAsync(search, 0));

            Assert.That(ex!.Message, Does.Contain("MaxRows"));
        }

        // ---------------------------------------------------------------- 乱数の条件と SQL の 3 値の論理の突き合わせ

        //条件と、同じ意味の期待値の計算 (明細 1 行 → 真 true / 偽 false / unknown null)
        sealed record Case(MatchConditionBase Condition, Func<IReadOnlyDictionary<string, object?>, bool?> Evaluate, string Text);

        sealed class Generator
        {
            readonly Random _random;
            readonly Func<IReadOnlyDictionary<string, object?>, string?> _name;
            readonly Func<IReadOnlyDictionary<string, object?>, decimal, bool> _same;
            bool _usedSame;

            public Generator(int seed, Func<IReadOnlyDictionary<string, object?>, string?> name, Func<IReadOnlyDictionary<string, object?>, decimal, bool> same)
            {
                _random = new Random(seed);
                _name = name;
                _same = same;
            }

            public Case Next()
            {
                _usedSame = false;
                return Node(0);
            }

            Case Node(int depth)
            {
                var r = _random.Next(depth == 0 ? 3 : 5);
                if (depth >= 3 || r >= 3) return Leaf();
                if (r == 0)
                {
                    var child = Node(depth + 1);
                    return new Case(Not(child.Condition), row => !child.Evaluate(row), $"not ({child.Text})");
                }
                var children = Enumerable.Range(0, 2 + _random.Next(2)).Select(_ => Node(depth + 1)).ToList();
                if (r == 1)
                {
                    return new Case(MultiMatchCondition.And(children.Select(e => e.Condition).ToArray()), row =>
                    {
                        var values = children.Select(e => e.Evaluate(row)).ToList();
                        return values.Any(e => e == false) ? false : values.All(e => e == true) ? true : null;
                    }, "(" + string.Join(" and ", children.Select(e => e.Text)) + ")");
                }
                return new Case(MultiMatchCondition.Or(children.Select(e => e.Condition).ToArray()), row =>
                {
                    var values = children.Select(e => e.Evaluate(row)).ToList();
                    return values.Any(e => e == true) ? true : values.All(e => e == false) ? false : null;
                }, "(" + string.Join(" or ", children.Select(e => e.Text)) + ")");
            }

            Case Leaf()
            {
                while (true)
                {
                    switch (_random.Next(7))
                    {
                        case 0:
                            {
                                var text = Pick("コピー", "ボールペン", "大量", "大量 0", "該当なし");
                                return new Case(Value("Product.ProductName.Value", MatchComparison.Like, text), row => _name(row) is { } name ? name.Contains(text) : null, $"name like {text}");
                            }
                        case 1:
                            return new Case(Value("Product.ProductName.Value", MatchComparison.Equal, null), row => _name(row) == null, "name is null");
                        case 2:
                            return new Case(Value("Product.ProductName.Value", MatchComparison.NotEqual, null), row => _name(row) != null, "name is not null");
                        case 3:
                            {
                                var text = Pick("電卓 12 桁", "大量 005");
                                var comparison = _random.Next(2) == 0 ? MatchComparison.Equal : MatchComparison.NotEqual;
                                return new Case(Value("Product.ProductName.Value", comparison, text),
                                    row => _name(row) is { } name ? (name == text) == (comparison == MatchComparison.Equal) : null, $"name {comparison} {text}");
                            }
                        case 4:
                            {
                                var n = (decimal)Pick(3, 8);
                                return new Case(Value("Quantity.Value", MatchComparison.GreaterThan, n), row => row.Number("Quantity") is { } q ? q > n : null, $"quantity > {n}");
                            }
                        case 5:
                            return new Case(Value("Quantity.Value", MatchComparison.Equal, null), row => row.Number("Quantity") == null, "quantity is null");
                        default:
                            {
                                //同じ一覧の条件が and に並ぶと本体が 1 つの exists にまとめるので、1 つの条件に 1 つだけ
                                if (_usedSame) continue;
                                _usedSame = true;
                                var n = (decimal)Pick(500, 1000, 2050);
                                return new Case(Value("Same.UnitPrice.Value", MatchComparison.GreaterThan, n), row => _same(row, n), $"same.price > {n}");
                            }
                    }
                }
            }

            T Pick<T>(params T[] values) => values[_random.Next(values.Length)];
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task 乱数の条件でもSQLの3値の論理と同じ結果(bool split)
        {
            await using var h = await StartAsync();
            AddLine(h, null, 7);
            AddLine(h, null, null);
            AddLine(h, "P-999", 5);
            AddLine(h, "P-500", null);
            if (split) AddProducts(h, 120, 3);
            var lines = h.Rows("OrderLines");
            var products = h.Rows("Products").ToDictionary(e => e.Text("ProductCode")!);
            string? NameOf(IReadOnlyDictionary<string, object?> line) => line.Text("ProductCode") is { } code && products.TryGetValue(code, out var p) ? p.Text("ProductName") : null;
            bool Same(IReadOnlyDictionary<string, object?> line, decimal n) => line.Text("ProductCode") is { } code && products.TryGetValue(code, out var p) && p.Number("UnitPrice") > n;
            var generator = new Generator(split ? 7 : 3, NameOf, Same);

            for (var i = 0; i < 60; i++)
            {
                var c = generator.Next();
                var expected = lines.Where(e => c.Evaluate(e) == true).ToList();
                var expectedIds = expected.Select(e => e.Text("LineID")!).ToHashSet();

                var ids = await IdsAsync(h, "OrderLine", c.Condition);
                Assert.That(ids, Is.EquivalentTo(expectedIds), c.Text);

                var page = await h.IO.GetListAsync(new SearchCondition("OrderLine") { Condition = c.Condition, LimitCount = 7 }, 0);
                Assert.That(page.TotalCount, Is.EqualTo(expected.Count), c.Text);
                Assert.That(page.Items.Select(Id), Is.EqualTo(expectedIds.OrderByDescending(e => e, StringComparer.Ordinal).Take(7)), c.Text);

                var aggregate = new AggregateCondition("OrderLine") { Condition = c.Condition };
                aggregate.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Count });
                aggregate.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Sum, Variable = "Quantity.Value" });
                var row = (await h.IO.AggregateAsync(aggregate)).Rows.Single();
                var quantities = expected.Select(e => e.Number("Quantity")).Where(e => e != null).ToList();
                Assert.That(row.Number(0), Is.EqualTo(expected.Count), c.Text);
                Assert.That(row.Number(1), Is.EqualTo(quantities.Count == 0 ? null : quantities.Sum()), c.Text);
            }
        }
    }
}
