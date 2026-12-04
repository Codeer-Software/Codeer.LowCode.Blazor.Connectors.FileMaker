using Codeer.LowCode.Blazor.Aggregation;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using static Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness.MockTestUtil;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>
    /// 実物の FileMaker Server で、別の表への結合 (リンク先の列での条件・並び・2 段のリンク)・一覧をまたぐ条件 (exists) と否定・
    /// 結合つきの集計 (合計・平均・最小・最大・重複なしの件数・件数・日付の期間の軸・空の軸・軸 2 つ・集計後の条件と並びと上限・行を選ぶ集計) を確かめる。
    /// 実物とモックに同じ行を入れ、本体の ModuleDataIO から同じ操作をして突き合わせる (期待 = モック)。
    /// </summary>
    [Explicit("専用の FileMaker Server が必要"), Category("Live"), NonParallelizable]
    public class LiveJoinAggregateTest
    {
        LiveDataset _set = null!;

        [OneTimeSetUp]
        public async Task Start() => _set = await LiveDataset.StartAsync(editDesign: d =>
        {
            //明細 → 受注 → 顧客の 2 段のリンク先の列
            d.Modules.Find("OrderLine")!.Fields.Add(new TextFieldDesign { Name = "Order.Customer.CompanyName", DbColumn = "会社名" });
            //明細の商品 (リンク先) の名前・受注の顧客 (リンク先) の都道府県
            d.Modules.Find("OrderLine")!.Fields.Add(new TextFieldDesign { Name = "Product.ProductName", DbColumn = "ProductName" });
            d.Modules.Find("Order")!.Fields.Add(new TextFieldDesign { Name = "Customer.Prefecture", DbColumn = "Prefecture" });
        });

        [OneTimeTearDown]
        public async Task Clean()
        {
            if (_set != null) await _set.DisposeAsync();
        }

        static FieldValueMatchCondition M(string variable, MatchComparison comparison, object? value) => Match(variable, comparison, MultiTypeValue.Create(value));

        static MatchConditionBase Not(MatchConditionBase condition)
        {
            var not = MultiMatchCondition.And(condition);
            ((MultiMatchCondition)not).IsNot = true;
            return not;
        }

        async Task<(List<string> Live, List<string> Mock)> ListAsync(string module, MatchConditionBase? condition, string[] fields, int? limit, int page, params SortCondition[] sorts)
        {
            async Task<List<string>> Read(ModuleDataIO io)
            {
                var search = new SearchCondition(module) { Condition = _set.And(module, condition == null ? Array.Empty<MatchConditionBase>() : new[] { condition }), LimitCount = limit };
                search.SortConditions.AddRange(sorts);
                var result = await io.GetListAsync(search, page);
                var rows = LiveCompare.Rows(result.Items, fields);
                rows.Add("TotalCount=" + result.TotalCount);
                return rows;
            }
            _set.Live.Recorder.Clear();
            var live = await Read(_set.Live.IO);
            _set.Live.DumpRequests("実物への要求");
            var mock = await Read(_set.Mock.IO);
            LiveEnv.Log("実物: " + string.Join(" / ", live));
            LiveEnv.Log("モック: " + string.Join(" / ", mock));
            return (live, mock);
        }

        async Task<(List<string> Live, List<string> Mock)> AggregateAsync(Func<AggregateCondition> create)
        {
            async Task<List<string>> Run(ModuleDataIO io) => LiveCompare.Rows(await io.AggregateAsync(create()));
            _set.Live.Recorder.Clear();
            var live = await Run(_set.Live.IO);
            _set.Live.DumpRequests("実物への要求");
            var mock = await Run(_set.Mock.IO);
            LiveEnv.Log("実物: " + string.Join(" / ", live));
            LiveEnv.Log("モック: " + string.Join(" / ", mock));
            Assert.That(mock.Count, Is.GreaterThan(1), "比べる行がある");
            return (live, mock);
        }

        // ---------------------------------------------------------------- 別の表への結合

        [TestCase(MatchComparison.Like, "アルファ")]
        [TestCase(MatchComparison.Equal, "ベータ")]
        [TestCase(MatchComparison.NotEqual, "ベータ")]
        [TestCase(MatchComparison.GreaterThan, "ガンマ")]
        public async Task リンク先の列での条件(MatchComparison comparison, string text)
        {
            var value = comparison == MatchComparison.Like ? text : $"実機{_set.Live.Run} {text}";
            var (live, mock) = await ListAsync("Order", M("Customer.CompanyName.Value", comparison, value), new[] { "Id", "Customer", "Customer.CompanyName" }, null, 0);
            Assert.That(live, Is.EqualTo(mock));
        }

        [Test]
        public async Task リンク先の列での条件の否定は結合先が無い行を返さない()
        {
            var (live, mock) = await ListAsync("Order", Not(M("Customer.CompanyName.Value", MatchComparison.Like, "アルファ")), new[] { "Id", "Customer", "Customer.CompanyName" }, null, 0);
            Assert.That(live, Is.EqualTo(mock));
        }

        [Test]
        public async Task リンク先の列が空の条件は結合先が無い行も返す()
        {
            var (live, mock) = await ListAsync("Order", M("Customer.Prefecture.Value", MatchComparison.Equal, null), new[] { "Id", "Customer" }, null, 0);
            Assert.That(live, Is.EqualTo(mock));
        }

        [TestCase(false, 0)]
        [TestCase(false, 1)]
        [TestCase(true, 0)]
        [TestCase(true, 2)]
        public async Task リンク先の列での並びとページ(bool descending, int page)
        {
            var (live, mock) = await ListAsync("Order", null, new[] { "Id", "Customer.CompanyName" }, 3, page, new SortCondition { Variable = "Customer.CompanyName.Value", IsDescending = descending });
            Assert.That(live, Is.EqualTo(mock));
        }

        [Test]
        public async Task 二段のリンク先の列での条件と並び()
        {
            var (live, mock) = await ListAsync("OrderLine", M("Order.Customer.CompanyName.Value", MatchComparison.Like, "アルファ"), new[] { "Id", "Order", "Order.Customer", "Order.Customer.CompanyName" }, null, 0,
                new SortCondition { Variable = "Order.Customer.CompanyName.Value", IsDescending = true }, new SortCondition { Variable = "Id.Value" });
            Assert.That(live, Is.EqualTo(mock));
        }

        // ---------------------------------------------------------------- 一覧をまたぐ条件 (exists)

        static IEnumerable<TestCaseData> ExistsCases()
        {
            yield return new TestCaseData("数量 > 5", false).SetArgDisplayNames("明細の数量 > 5");
            yield return new TestCaseData("数量 > 5", true).SetArgDisplayNames("明細の数量 > 5 の否定");
            yield return new TestCaseData("時刻 = 12:30:15", false).SetArgDisplayNames("明細の時刻 = 12:30:15");
            yield return new TestCaseData("商品名に用紙", false).SetArgDisplayNames("明細の商品 (リンク先) の名前に用紙");
            yield return new TestCaseData("商品名に用紙", true).SetArgDisplayNames("明細の商品 (リンク先) の名前に用紙 の否定");
            yield return new TestCaseData("商品をすべて含む", false).SetArgDisplayNames("明細の商品を P1 と P2 のすべて含む");
        }

        MatchConditionBase ExistsCondition(string name) => name switch
        {
            "数量 > 5" => M("Lines.Quantity.Value", MatchComparison.GreaterThan, 5m),
            "時刻 = 12:30:15" => M("Lines.ReceivedTime.Value", MatchComparison.Equal, new TimeOnly(12, 30, 15)),
            "商品名に用紙" => M("Lines.Product.ProductName.Value", MatchComparison.Like, "用紙"),
            "商品をすべて含む" => M("Lines.Product.Value", MatchComparison.ContainsAll, new List<string> { _set.Products[0], _set.Products[1] }),
            _ => throw new ArgumentException(name),
        };

        [TestCaseSource(nameof(ExistsCases))]
        public async Task 明細の一覧をまたぐ条件(string name, bool not)
        {
            var condition = ExistsCondition(name);
            var (live, mock) = await ListAsync("Order", not ? Not(condition) : condition, new[] { "Id", "Customer" }, null, 0);
            Assert.That(live, Is.EqualTo(mock));
        }

        [Test]
        public async Task 明細から受注の一覧をまたぐ条件()
        {
            var (live, mock) = await ListAsync("OrderLine", M("Order.Lines.Quantity.Value", MatchComparison.GreaterThanOrEqual, 10m), new[] { "Id", "Order" }, null, 0);
            Assert.That(live, Is.EqualTo(mock));
        }

        // ---------------------------------------------------------------- 結合つきの集計

        AggregateCondition Orders() => new("Order") { Condition = _set.OwnOrders };

        static AggregateMeasure Measure(AggregateFunction function, string? variable = null) => new() { Function = function, Variable = variable };

        [Test]
        public async Task リンク先の列の軸で全部の集計関数()
        {
            var (live, mock) = await AggregateAsync(() =>
            {
                var c = Orders();
                c.Groups.Add(new ValueGroup { Variable = "Customer.CompanyName.Value" });
                c.Measures.Add(Measure(AggregateFunction.Count));
                c.Measures.Add(Measure(AggregateFunction.Sum, "Amount.Value"));
                c.Measures.Add(Measure(AggregateFunction.Avg, "Amount.Value"));
                c.Measures.Add(Measure(AggregateFunction.Min, "Amount.Value"));
                c.Measures.Add(Measure(AggregateFunction.Max, "Amount.Value"));
                c.Measures.Add(Measure(AggregateFunction.CountDistinct, "Note.Value"));
                c.Measures.Add(Measure(AggregateFunction.Min, "OrderDate.Value"));
                c.Measures.Add(Measure(AggregateFunction.Max, "Customer.LastUpdated.Value"));
                c.SortConditions.Add(new AggregateSort { Target = AggregateSortTarget.Group, Index = 0 });
                return c;
            });
            Assert.That(live, Is.EqualTo(mock));
        }

        [Test]
        public async Task 軸なしでリンク先の列を集計()
        {
            var (live, mock) = await AggregateAsync(() =>
            {
                var c = Orders();
                c.Measures.Add(Measure(AggregateFunction.Count));
                c.Measures.Add(Measure(AggregateFunction.Sum, "Customer.CreditLimit.Value"));
                c.Measures.Add(Measure(AggregateFunction.Avg, "Customer.CreditLimit.Value"));
                c.Measures.Add(Measure(AggregateFunction.CountDistinct, "Customer.Prefecture.Value"));
                c.Measures.Add(Measure(AggregateFunction.Min, "Customer.CompanyName.Value"));
                return c;
            });
            Assert.That(live, Is.EqualTo(mock));
        }

        [Test]
        public async Task リンクの値の軸に表示名と空の軸()
        {
            var (live, mock) = await AggregateAsync(() =>
            {
                var c = Orders();
                c.Groups.Add(new ValueGroup { Variable = "Customer.Value" });
                c.Measures.Add(Measure(AggregateFunction.Count));
                c.Measures.Add(Measure(AggregateFunction.Sum, "Amount.Value"));
                c.SortConditions.Add(new AggregateSort { Target = AggregateSortTarget.Group, Index = 0 });
                return c;
            });
            Assert.That(live, Is.EqualTo(mock));
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task 空の値を含む軸(bool descending)
        {
            var (live, mock) = await AggregateAsync(() =>
            {
                var c = Orders();
                c.Groups.Add(new ValueGroup { Variable = "Note.Value" });
                c.Measures.Add(Measure(AggregateFunction.Count));
                c.Measures.Add(Measure(AggregateFunction.Sum, "Amount.Value"));
                c.SortConditions.Add(new AggregateSort { Target = AggregateSortTarget.Group, Index = 0, IsDescending = descending });
                return c;
            });
            Assert.That(live, Is.EqualTo(mock));
        }

        [TestCase(DateBucket.Day)]
        [TestCase(DateBucket.Week)]
        [TestCase(DateBucket.Month)]
        [TestCase(DateBucket.Quarter)]
        [TestCase(DateBucket.Year)]
        public async Task 日付の期間の軸(DateBucket bucket)
        {
            var (live, mock) = await AggregateAsync(() =>
            {
                var c = Orders();
                c.Groups.Add(new DateGroup { Variable = "OrderDate.Value", Bucket = bucket });
                c.Measures.Add(Measure(AggregateFunction.Count));
                c.Measures.Add(Measure(AggregateFunction.Sum, "Amount.Value"));
                c.Measures.Add(Measure(AggregateFunction.Max, "Amount.Value"));
                c.SortConditions.Add(new AggregateSort { Target = AggregateSortTarget.Group, Index = 0 });
                return c;
            });
            Assert.That(live, Is.EqualTo(mock));
        }

        [TestCase(DateBucket.Month)]
        [TestCase(DateBucket.Hour)]
        public async Task タイムスタンプのリンク先の列の期間の軸(DateBucket bucket)
        {
            var (live, mock) = await AggregateAsync(() =>
            {
                var c = Orders();
                c.Groups.Add(new DateGroup { Variable = "Customer.LastUpdated.Value", Bucket = bucket });
                c.Measures.Add(Measure(AggregateFunction.Count));
                c.SortConditions.Add(new AggregateSort { Target = AggregateSortTarget.Group, Index = 0 });
                return c;
            });
            Assert.That(live, Is.EqualTo(mock));
        }

        [Test]
        public async Task 軸2つ()
        {
            var (live, mock) = await AggregateAsync(() =>
            {
                var c = Orders();
                c.Groups.Add(new ValueGroup { Variable = "Customer.CompanyName.Value" });
                c.Groups.Add(new DateGroup { Variable = "OrderDate.Value", Bucket = DateBucket.Year });
                c.Measures.Add(Measure(AggregateFunction.Count));
                c.Measures.Add(Measure(AggregateFunction.Avg, "Amount.Value"));
                c.SortConditions.Add(new AggregateSort { Target = AggregateSortTarget.Group, Index = 0 });
                c.SortConditions.Add(new AggregateSort { Target = AggregateSortTarget.Group, Index = 1, IsDescending = true });
                return c;
            });
            Assert.That(live, Is.EqualTo(mock));
        }

        [Test]
        public async Task 集計後の条件と並びと上限()
        {
            var (live, mock) = await AggregateAsync(() =>
            {
                var c = Orders();
                c.LimitCount = 2;
                c.Groups.Add(new ValueGroup { Variable = "Customer.Value" });
                c.Measures.Add(Measure(AggregateFunction.Count));
                c.Measures.Add(Measure(AggregateFunction.Sum, "Amount.Value"));
                c.Having.Add(new AggregateHaving { MeasureIndex = 0, Comparison = MatchComparison.GreaterThanOrEqual, Value = 1 });
                c.SortConditions.Add(new AggregateSort { Target = AggregateSortTarget.Measure, Index = 1, IsDescending = true });
                return c;
            });
            Assert.That(live, Is.EqualTo(mock));
        }

        [Test]
        public async Task 明細から二段のリンク先の軸()
        {
            var (live, mock) = await AggregateAsync(() =>
            {
                var c = new AggregateCondition("OrderLine") { Condition = _set.OwnLines };
                c.Groups.Add(new ValueGroup { Variable = "Order.Customer.Value" });
                c.Measures.Add(Measure(AggregateFunction.Count));
                c.Measures.Add(Measure(AggregateFunction.Sum, "Quantity.Value"));
                c.Measures.Add(Measure(AggregateFunction.CountDistinct, "Product.Value"));
                c.SortConditions.Add(new AggregateSort { Target = AggregateSortTarget.Group, Index = 0 });
                return c;
            });
            Assert.That(live, Is.EqualTo(mock));
        }

        AggregateCondition TopCustomers(string variable) => new("Order")
        {
            Condition = _set.OwnOrders,
            Groups = { new ValueGroup { Variable = variable } },
            Measures = { Measure(AggregateFunction.Sum, "Amount.Value") },
            SortConditions = { new AggregateSort { Target = AggregateSortTarget.Measure, Index = 0, IsDescending = true } },
            LimitCount = 2,
        };

        [TestCase("Customer.Value")]
        [TestCase("Customer.CompanyName.Value")]
        public async Task 行を選ぶ集計(string variable)
        {
            var (live, mock) = await AggregateAsync(() =>
            {
                var c = Orders();
                c.WithinGroupsOf = TopCustomers(variable);
                c.Groups.Add(new ValueGroup { Variable = variable });
                c.Groups.Add(new ValueGroup { Variable = "Note.Value" });
                c.Measures.Add(Measure(AggregateFunction.Count));
                c.Measures.Add(Measure(AggregateFunction.Sum, "Amount.Value"));
                c.Measures.Add(Measure(AggregateFunction.Avg, "Amount.Value"));
                c.SortConditions.Add(new AggregateSort { Target = AggregateSortTarget.Group, Index = 0 });
                c.SortConditions.Add(new AggregateSort { Target = AggregateSortTarget.Group, Index = 1 });
                return c;
            });
            Assert.That(live, Is.EqualTo(mock));
        }
    }
}
