using Codeer.LowCode.Blazor.Aggregation;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Match;
using static Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness.MockTestUtil;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>
    /// 集計 (本体の AggregateAsync → $apply) を、モック + 本物のコネクター + 本体の ModuleDataIO で確かめる。
    /// 期待値はモックの中身から SQL の意味 (空の値は件数以外で数えない・値が無ければ null) で計算する。
    /// </summary>
    public class MockAggregateTest
    {
        MockHarness _h = null!;

        [SetUp]
        public async Task SetUp() => _h = await MockHarness.StartAsync();

        [TearDown]
        public async Task TearDown() => await _h.DisposeAsync();

        IReadOnlyList<IReadOnlyDictionary<string, object?>> Orders => _h.Rows("Orders");
        Dictionary<string, IReadOnlyDictionary<string, object?>> CustomersById => _h.Rows("Customers").ToDictionary(e => e.Text("CustomerID")!);

        string? CompanyOf(IReadOnlyDictionary<string, object?> order)
            => order.Text("CustomerID") is { } id && CustomersById.TryGetValue(id, out var customer) ? customer.Text("会社名") : null;

        Task<AggregateResult> AggregateAsync(AggregateCondition condition) => _h.IO.AggregateAsync(condition);

        List<MockRecordedRequestView> ApplyRequests(string table)
            => _h.ListRequests(table).Where(e => e.Query.ContainsKey("$apply")).Select(e => new MockRecordedRequestView(e.Query["$apply"])).ToList();

        record MockRecordedRequestView(string Apply);

        static decimal? Sum(IEnumerable<decimal?> values) => values.Any(e => e != null) ? values.Where(e => e != null).Sum() : null;

        [Test]
        public async Task 軸ごとの件数と合計と重ならない件数を集計後の条件と並びと上限で()
        {
            var condition = new AggregateCondition("Order") { LimitCount = 3 };
            condition.Groups.Add(new ValueGroup { Variable = "Customer.Value" });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Count });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Sum, Variable = "Amount.Value" });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.CountDistinct, Variable = "Note.Value" });
            condition.Condition = Match("Amount.Value", MatchComparison.GreaterThan, new DecimalValue { Value = 1000 });
            condition.Having.Add(new AggregateHaving { MeasureIndex = 1, Comparison = MatchComparison.GreaterThan, Value = 10000 });
            condition.SortConditions.Add(new AggregateSort { Target = AggregateSortTarget.Measure, Index = 1, IsDescending = true });

            var result = await AggregateAsync(condition);

            var rows = Orders.Where(e => e.Number("Amount") > 1000).ToList();
            var groups = rows.GroupBy(e => e.Text("CustomerID")!)
                .Select(g => (Key: g.Key, Count: g.Count(), Sum: Sum(g.Select(e => e.Number("Amount"))), Notes: g.Select(e => e.Text("Note")).Where(e => e != null).Distinct().Count()))
                .Where(e => e.Sum > 10000).OrderByDescending(e => e.Sum).ToList();
            Assert.That(groups, Has.Count.GreaterThan(3));
            Assert.That(result.Rows.Select(e => e.Key(0)), Is.EqualTo(groups.Take(3).Select(e => e.Key)));
            Assert.That(result.Rows.Select(e => e.Number(0)), Is.EqualTo(groups.Take(3).Select(e => (decimal?)e.Count)));
            Assert.That(result.Rows.Select(e => e.Number(1)), Is.EqualTo(groups.Take(3).Select(e => e.Sum)));
            Assert.That(result.Rows.Select(e => e.Number(2)), Is.EqualTo(groups.Take(3).Select(e => (decimal?)e.Notes)));
            //軸の表示名は結合先 (顧客) の会社名
            Assert.That(result.Rows.Select(e => e.Keys[0].DisplayText), Is.EqualTo(groups.Take(3).Select(e => CustomersById[e.Key].Text("会社名"))));
            Assert.That(result.TotalCount, Is.EqualTo(rows.Count));
            Assert.That(result.GroupCount, Is.EqualTo(groups.Count));
            Assert.That(result.IsLimited, Is.True);
            //FileMaker で集計する (行を読まない)
            var apply = ApplyRequests("Orders");
            Assert.That(apply, Is.Not.Empty);
            Assert.That(apply[0].Apply, Does.StartWith("filter(Amount gt 1000)/groupby((CustomerID),aggregate(OrderID with countdistinct as "));
            Assert.That(_h.ListRequests("Orders").Where(e => !e.Query.ContainsKey("$apply")), Is.Empty);
        }

        [Test]
        public async Task 軸なしの件数と合計と平均と最小と最大()
        {
            var condition = new AggregateCondition("Order");
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Count });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Sum, Variable = "Amount.Value" });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Avg, Variable = "Amount.Value" });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Min, Variable = "OrderDate.Value" });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Max, Variable = "Note.Value" });

            var result = await AggregateAsync(condition);

            var amounts = Orders.Select(e => e.Number("Amount")).Where(e => e != null).Select(e => e!.Value).ToList();
            var row = result.Rows.Single();
            Assert.That(row.Number(0), Is.EqualTo(Orders.Count));
            Assert.That(row.Number(1), Is.EqualTo(amounts.Sum()));
            Assert.That(row.Number(2), Is.EqualTo(amounts.Sum() / amounts.Count).Within(0.0001m));
            Assert.That(row.Value(3), Is.EqualTo(Orders.Select(e => (DateOnly)e["OrderDate"]!).Min()));
            Assert.That(row.Value(4), Is.EqualTo(Orders.Select(e => e.Text("Note")).Where(e => e != null).Max(StringComparer.Ordinal)));
            Assert.That(result.TotalCount, Is.EqualTo(Orders.Count));
        }

        [Test]
        public async Task 条件に合う行が無くても軸なしは1行()
        {
            var condition = new AggregateCondition("Order") { Condition = Match("Amount.Value", MatchComparison.GreaterThan, new DecimalValue { Value = 99999999 }) };
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Count });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Sum, Variable = "Amount.Value" });

            var result = await AggregateAsync(condition);

            var row = result.Rows.Single();
            Assert.That(row.Number(0), Is.EqualTo(0));
            Assert.That(row.Value(1), Is.Null);
            Assert.That(result.TotalCount, Is.EqualTo(0));
        }

        [Test]
        public async Task 結合先の列を軸にすると主表の結合元の列で集計してからまとめる()
        {
            //同じ会社名の別の顧客 (会社名の軸では 1 つにまとまる)
            _h.Mock.AddRow("Customers", new Dictionary<string, object?> { ["CustomerID"] = "C-900", ["会社名"] = "株式会社アルファ商事" });
            _h.Mock.AddRow("Orders", new Dictionary<string, object?> { ["CustomerID"] = "C-900", ["OrderDate"] = new DateOnly(2026, 1, 1), ["Amount"] = 99999m, ["Version"] = 1m, ["Deleted"] = 0m });
            var condition = new AggregateCondition("Order");
            condition.Groups.Add(new ValueGroup { Variable = "Customer.CompanyName.Value" });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Count });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Max, Variable = "Amount.Value" });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Sum, Variable = "Amount.Value" });

            var result = await AggregateAsync(condition);

            var expected = Orders.GroupBy(e => CompanyOf(e) ?? "")
                .ToDictionary(g => g.Key, g => (Count: (decimal?)g.Count(), Max: g.Select(e => e.Number("Amount")).Max(), Sum: Sum(g.Select(e => e.Number("Amount")))));
            var actual = result.Rows.ToDictionary(e => (string?)e.Key(0) ?? "", e => (Count: e.Number(0), Max: e.Number(1), Sum: e.Number(2)));
            Assert.That(actual, Is.EquivalentTo(expected));
            Assert.That(actual["株式会社アルファ商事"].Count, Is.EqualTo(3));
            Assert.That(ApplyRequests("Orders").Single().Apply, Does.StartWith("groupby((CustomerID),aggregate("));
        }

        [Test]
        public async Task 二段の結合先を軸にする()
        {
            var condition = new AggregateCondition("OrderLine");
            condition.Groups.Add(new ValueGroup { Variable = "Order.Customer.Value" });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Sum, Variable = "Quantity.Value" });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Count });

            var result = await AggregateAsync(condition);

            var customerOfOrder = Orders.ToDictionary(e => e.Number("OrderID")!.Value, e => e.Text("CustomerID"));
            var expected = _h.Rows("OrderLines").GroupBy(e => customerOfOrder[e.Number("OrderID")!.Value] ?? "")
                .ToDictionary(g => g.Key, g => (Sum: Sum(g.Select(e => e.Number("Quantity"))), Count: (decimal?)g.Count()));
            var actual = result.Rows.ToDictionary(e => (string?)e.Key(0) ?? "", e => (Sum: e.Number(0), Count: e.Number(1)));
            Assert.That(actual, Is.EquivalentTo(expected));
        }

        [Test]
        public async Task 結合先の列を軸にした平均は行を読んでメモリで集計する()
        {
            var condition = new AggregateCondition("Order");
            condition.Groups.Add(new ValueGroup { Variable = "Customer.Prefecture.Value" });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Avg, Variable = "Amount.Value" });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.CountDistinct, Variable = "Note.Value" });

            AggregateResult result;
            await using (var h = await MockHarness.StartAsync(editDesign: d => d.Modules.Find("Order")!.Fields.Add(new Codeer.LowCode.Blazor.Repository.Design.TextFieldDesign { Name = "Customer.Prefecture", DbColumn = "Prefecture" })))
            {
                result = await h.IO.AggregateAsync(condition);
                Assert.That(h.ListRequests("Orders").Where(e => e.Query.ContainsKey("$apply")), Is.Empty);
            }

            string? PrefectureOf(IReadOnlyDictionary<string, object?> order) => order.Text("CustomerID") is { } id && CustomersById.TryGetValue(id, out var c) ? c.Text("Prefecture") : null;
            var expected = Orders.GroupBy(e => PrefectureOf(e) ?? "").ToDictionary(g => g.Key, g =>
            {
                var amounts = g.Select(e => e.Number("Amount")).Where(e => e != null).Select(e => e!.Value).ToList();
                return (Avg: amounts.Count == 0 ? (decimal?)null : Math.Round(amounts.Sum() / amounts.Count, 6), Notes: (decimal?)g.Select(e => e.Text("Note")).Where(e => e != null).Distinct().Count());
            });
            var actual = result.Rows.ToDictionary(e => (string?)e.Key(0) ?? "", e => (Avg: e.Number(0) is { } a ? Math.Round(a, 6) : (decimal?)null, Notes: e.Number(1)));
            Assert.That(actual, Is.EquivalentTo(expected));
        }

        [Test]
        public async Task 結合先の列の合計と平均と重複なしの件数は行を読んでメモリで集計する()
        {
            var condition = new AggregateCondition("Order");
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Sum, Variable = "Customer.CreditLimit.Value" });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Avg, Variable = "Customer.CreditLimit.Value" });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.CountDistinct, Variable = "Customer.Prefecture.Value" });

            var result = await AggregateAsync(condition);

            //SQL の left join と同じく、受注の行ごとに顧客の値を数える (同じ顧客の受注が 2 件なら 2 回)
            var limits = Orders.Select(e => CustomersById[e.Text("CustomerID")!].Number("CreditLimit")).Where(e => e != null).Select(e => e!.Value).ToList();
            var row = result.Rows.Single();
            Assert.That(row.Number(0), Is.EqualTo(limits.Sum()));
            Assert.That(row.Number(1), Is.EqualTo(limits.Sum() / limits.Count).Within(0.0001m));
            Assert.That(row.Number(2), Is.EqualTo(Orders.Select(e => CustomersById[e.Text("CustomerID")!].Text("Prefecture")).Where(e => e != null).Distinct().Count()));
            Assert.That(ApplyRequests("Orders"), Is.Empty);
        }

        [Test]
        public async Task 結合先の列の条件で絞って集計する()
        {
            var condition = new AggregateCondition("Order") { Condition = Match("Customer.CompanyName.Value", MatchComparison.Like, new StringValue { Value = "アルファ" }) };
            condition.Groups.Add(new ValueGroup { Variable = "Customer.Value" });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Sum, Variable = "Amount.Value" });

            var result = await AggregateAsync(condition);

            var expected = Orders.Where(e => CompanyOf(e)?.Contains("アルファ") == true).GroupBy(e => e.Text("CustomerID")!)
                .ToDictionary(g => g.Key, g => Sum(g.Select(e => e.Number("Amount"))));
            Assert.That(expected, Is.Not.Empty);
            Assert.That(result.Rows.ToDictionary(e => (string)e.Key(0)!, e => e.Number(0)), Is.EquivalentTo(expected));
            Assert.That(ApplyRequests("Orders").Single().Apply, Does.StartWith("filter(CustomerID eq 'C-001')/groupby((CustomerID),"));
        }

        [Test]
        public async Task 集計後の条件で全部外れると0行()
        {
            var condition = new AggregateCondition("Order");
            condition.Groups.Add(new ValueGroup { Variable = "Customer.Value" });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Sum, Variable = "Amount.Value" });
            condition.Having.Add(new AggregateHaving { MeasureIndex = 0, Comparison = MatchComparison.GreaterThan, Value = 99999999 });

            var result = await AggregateAsync(condition);

            Assert.That(result.Rows, Is.Empty);
            Assert.That(result.TotalCount, Is.EqualTo(Orders.Count));
        }

        //合計の上位 3 件の顧客
        static AggregateCondition TopCustomers(string variable) => new("Order")
        {
            Groups = { new ValueGroup { Variable = variable } },
            Measures = { new AggregateMeasure { Function = AggregateFunction.Sum, Variable = "Amount.Value" } },
            SortConditions = { new AggregateSort { Target = AggregateSortTarget.Measure, Index = 0, IsDescending = true } },
            LimitCount = 3,
        };

        //合計の降順で上位 3 件 (PostgreSQL と同じく空の合計は降順で先・同じ合計は軸の昇順)
        static HashSet<string> Top(IEnumerable<(string Key, decimal? Sum)> groups)
            => groups.OrderBy(e => e.Sum == null ? 0 : 1).ThenByDescending(e => e.Sum).ThenBy(e => e.Key, StringComparer.Ordinal).Take(3).Select(e => e.Key).ToHashSet();

        [Test]
        public async Task 別の集計の結果で行を選んで集計する()
        {
            var condition = new AggregateCondition("Order") { WithinGroupsOf = TopCustomers("Customer.Value") };
            condition.Groups.Add(new ValueGroup { Variable = "Customer.Value" });
            condition.Groups.Add(new ValueGroup { Variable = "Note.Value" });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Count });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Sum, Variable = "Amount.Value" });

            var result = await AggregateAsync(condition);

            var top = Top(Orders.GroupBy(e => e.Text("CustomerID")!).Select(g => (g.Key, Sum: Sum(g.Select(e => e.Number("Amount"))))));
            var expected = Orders.Where(e => top.Contains(e.Text("CustomerID")!)).GroupBy(e => (e.Text("CustomerID")!, e.Text("Note") ?? ""))
                .ToDictionary(g => g.Key, g => (Count: (decimal?)g.Count(), Sum: Sum(g.Select(e => e.Number("Amount")))));
            var actual = result.Rows.ToDictionary(e => ((string)e.Key(0)!, (string?)e.Key(1) ?? ""), e => (Count: e.Number(0), Sum: e.Number(1)));
            Assert.That(actual, Is.EquivalentTo(expected));
            Assert.That(result.TotalCount, Is.EqualTo(Orders.Count(e => top.Contains(e.Text("CustomerID")!))));
        }

        [Test]
        public async Task 別の集計の結果で選んだ行の総計を集計後の条件つきで()
        {
            //集計後の条件があると、本体は条件に合った行数を select count(*) ... inner join (...) で数え直す
            var condition = new AggregateCondition("Order") { WithinGroupsOf = TopCustomers("Customer.CompanyName.Value") };
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Sum, Variable = "Amount.Value" });
            condition.Having.Add(new AggregateHaving { MeasureIndex = 0, Comparison = MatchComparison.GreaterThan, Value = 0 });

            var result = await AggregateAsync(condition);

            var top = Top(Orders.GroupBy(e => CompanyOf(e) ?? "").Select(g => (g.Key, Sum: Sum(g.Select(e => e.Number("Amount"))))));
            var selected = Orders.Where(e => top.Contains(CompanyOf(e) ?? "")).ToList();
            Assert.That(result.Rows.Single().Number(0), Is.EqualTo(Sum(selected.Select(e => e.Number("Amount")))));
            Assert.That(result.TotalCount, Is.EqualTo(selected.Count));
        }

        [Test]
        public async Task 別の集計が1行も返さなければ何も選ばない()
        {
            var within = TopCustomers("Customer.Value");
            within.Having.Add(new AggregateHaving { MeasureIndex = 0, Comparison = MatchComparison.GreaterThan, Value = 99999999 });
            var condition = new AggregateCondition("Order") { WithinGroupsOf = within };
            condition.Groups.Add(new ValueGroup { Variable = "Customer.Value" });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Count });

            var result = await AggregateAsync(condition);

            Assert.That(result.Rows, Is.Empty);
        }

        [TestCase(DateBucket.Month)]
        [TestCase(DateBucket.Year)]
        [TestCase(DateBucket.Day)]
        public void 日付の期間での集計は要求を送る前に拒否する(DateBucket bucket)
        {
            var condition = new AggregateCondition("Order");
            condition.Groups.Add(new DateGroup { Variable = "OrderDate.Value", Bucket = bucket });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Sum, Variable = "Amount.Value" });

            var ex = Assert.ThrowsAsync<FileMakerException>(() => AggregateAsync(condition));

            Assert.That(ex!.Kind, Is.EqualTo(FileMakerErrorKind.NotSupported));
            Assert.That(ex.Message, Does.Contain("calculation field"));
            Assert.That(_h.DataRequests, Is.Empty);
        }

        [Test]
        public async Task クロス集計で上位の行だけを選ぶと選んだ行の分だけ集計する()
        {
            //Example の「顧客別の売上」と同じ形: 明細を 顧客 (受注の先) × 商品の分類 で数量の合計。数量の多い顧客 3 社だけ
            var condition = new AggregateCondition("OrderLine") { LimitCount = 3 };
            condition.Groups.Add(new ValueGroup { Variable = "Order.Customer.Value" });
            condition.Groups.Add(new ValueGroup { Variable = "Product.Category.Value" });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Sum, Variable = "Quantity.Value" });
            condition.SortConditions.Add(new AggregateSort { Target = AggregateSortTarget.Measure, Index = 0, IsDescending = true });

            var table = await CrossTabBuilder.BuildAsync(condition, 1, async conditions =>
            {
                //行を選ぶ定義 (WithinGroupsOf) が付いた集計が出る
                Assert.That(conditions.Count(e => e.WithinGroupsOf != null), Is.GreaterThan(0));
                var results = new List<AggregateResult>();
                foreach (var e in conditions) results.Add(await AggregateAsync(e));
                return results;
            });

            var customerOfOrder = Orders.ToDictionary(e => e.Number("OrderID")!.Value, e => e.Text("CustomerID"));
            var categoryOfProduct = _h.Rows("Products").ToDictionary(e => e.Text("ProductCode")!, e => e.Text("Category"));
            var lines = _h.Rows("OrderLines").Select(e => (
                Customer: e.Number("OrderID") is { } id && customerOfOrder.TryGetValue(id, out var c) ? c ?? "" : "",
                Category: e.Text("ProductCode") is { } code && categoryOfProduct.TryGetValue(code, out var g) ? g ?? "" : "",
                Quantity: e.Number("Quantity"))).ToList();
            var top = Top(lines.GroupBy(e => e.Customer).Select(g => (g.Key, Sum: Sum(g.Select(e => e.Quantity)))));
            var expected = lines.Where(e => top.Contains(e.Customer)).GroupBy(e => (e.Customer, e.Category))
                .ToDictionary(g => g.Key, g => Sum(g.Select(e => e.Quantity)));

            Assert.That(table, Is.Not.Null);
            Assert.That(table!.Rows.Select(e => KeyText(e.Keys[0].Value.GetValue())), Is.EquivalentTo(top));
            var actual = new Dictionary<(string, string), decimal?>();
            for (var r = 0; r < table.Rows.Count; r++)
            {
                for (var c = 0; c < table.Columns.Count; c++)
                {
                    var value = table.Cell(0, r, c).GetValue();
                    if (value == null) continue;
                    actual[(KeyText(table.Rows[r].Keys[0].Value.GetValue()), KeyText(table.Columns[c].Keys[0].Value.GetValue()))] = Convert.ToDecimal(value);
                }
            }
            Assert.That(actual, Is.EquivalentTo(expected));
            Assert.That(Convert.ToDecimal(table.GrandTotals[0].GetValue()), Is.EqualTo(Sum(lines.Where(e => top.Contains(e.Customer)).Select(e => e.Quantity))));
        }
    }
}
