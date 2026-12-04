using Codeer.LowCode.Blazor.Aggregation;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using FileMaker.Mock;
using System.Globalization;
using System.Text;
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

        //値を集めると 1 回の要求 (URL 8,000 バイト) に入らない商品の数 (キー 1 つが URL で 44 バイト)
        const int SplitCount = 400;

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
            if (split) AddProducts(h, SplitCount);

            var isNull = await IdsAsync(h, "OrderLine", Value("Product.ProductName.Value", MatchComparison.Equal, null));
            var notIsNotNull = await IdsAsync(h, "OrderLine", Not(Value("Product.ProductName.Value", MatchComparison.NotEqual, null)));

            Assert.That(isNull, Is.EquivalentTo(new[] { (string)nullProduct, (string)missingProduct }));
            Assert.That(notIsNotNull, Is.EquivalentTo(isNull));
            //FileMaker の not が空の行を返すかに頼らず、空の行を明示して書く
            if (!split) Assert.That(h.ListRequests("OrderLines").First().Query["$filter"], Does.StartWith("(\"ProductCode\" eq null) or not ("));
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task 結合先の列が空でない条件は結合元が空の行を返さない(bool split)
        {
            await using var h = await StartAsync();
            AddLine(h, null, 7);
            AddLine(h, "P-999", 5);
            if (split) AddProducts(h, SplitCount);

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
            if (split) AddProducts(h, SplitCount);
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
            if (split) AddProducts(h, SplitCount);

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
            AssertUrlsFit(h);
        }

        // ---------------------------------------------------------------- 値の多い・長い条件と URL の長さ (実物 26.0.3 は 8,176 バイトを超えると 414)

        //受けた要求の URL が全部 8,176 バイト以内 (モックも超えれば 414 を返す)
        static void AssertUrlsFit(MockHarness h)
            => Assert.That(h.Mock.Requests.Select(e => Encoding.UTF8.GetByteCount(e.PathAndQuery)), Has.All.LessThanOrEqualTo(MockFileMaker.MaxUrlBytes));

        static string LongText(string head, char fill) => head + new string(fill, 3000);

        [TestCase(300)]
        [TestCase(3000)]
        public async Task 値の多いInは要求を分けて正しい行を返す(int count)
        {
            await using var h = await MockHarness.StartAsync();
            static string Key(int i) => "K-" + i.ToString("0000", CultureInfo.InvariantCulture);
            for (var i = 0; i < 400; i++) h.Mock.AddRow("Customers", new Dictionary<string, object?> { ["CustomerID"] = Key(i), ["会社名"] = "多数 " + i });
            //400 未満の偶数は有る顧客・ほかは無い値
            var values = Enumerable.Range(0, count).Select(i => i < 400 && i % 2 == 0 ? Key(i) : "Z-" + i.ToString(CultureInfo.InvariantCulture)).ToList();

            var ids = await IdsAsync(h, "Customer", Match("Id.Value", MatchComparison.In, MultiTypeValue.Create(values)));

            Assert.That(ids, Is.EquivalentTo(Enumerable.Range(0, Math.Min(count, 400)).Where(i => i % 2 == 0).Select(Key)));
            //値 1 つは URL で 50 バイト ("(\"CustomerID\" eq 'K-0000') or " を符号化した長さ)。組は URL の長さで分けるので、要求の数は合わせた長さを 1 回の上限で割った数以上
            var total = values.Sum(e => Encoding.UTF8.GetByteCount(OData.EscapeQueryValue($"(\"CustomerID\" eq '{e}') or ")));
            Assert.That(h.ListRequests("Customers"), Has.Count.GreaterThanOrEqualTo((total + MockFileMaker.MaxUrlBytes - 1) / MockFileMaker.MaxUrlBytes));
            //値は全部どれかの要求に入っている
            var written = h.ListRequests("Customers").SelectMany(e => e.Query["$filter"].Split(" or ")).Select(e => e.Trim('(', ')')).ToHashSet();
            Assert.That(values.Select(e => $"\"CustomerID\" eq '{e}'"), Is.SubsetOf(written));
            AssertUrlsFit(h);
        }

        [Test]
        public async Task 長い値のInは量で要求を分けてURLの長さを超えない()
        {
            await using var h = await MockHarness.StartAsync();
            var values = Enumerable.Range(0, 6).Select(i => LongText("長い会社 " + i, 'x')).Append("短い").ToList();
            for (var i = 0; i < 4; i++) h.Mock.AddRow("Customers", new Dictionary<string, object?> { ["CustomerID"] = "L-" + i, ["会社名"] = values[i] });

            var ids = await IdsAsync(h, "Customer", Match("CompanyName.Value", MatchComparison.In, MultiTypeValue.Create(values)));

            Assert.That(ids, Is.EquivalentTo(new[] { "L-0", "L-1", "L-2", "L-3" }));
            //値 1 つで URL の 3,000 バイトを超えるので、1 回の要求に 2 つまで (6 つで 3 回以上)
            Assert.That(h.ListRequests("Customers"), Has.Count.GreaterThanOrEqualTo(3));
            AssertUrlsFit(h);
        }

        //キーが長い (URL で 3,000 バイトを超える) 商品と、その明細
        static List<(string Code, object LineId)> AddLongCodeProducts(MockHarness h, int count)
        {
            var added = new List<(string, object)>();
            for (var i = 0; i < count; i++)
            {
                var code = LongText("LP-" + i, 'p');
                h.Mock.AddRow("Products", new Dictionary<string, object?> { ["ProductCode"] = code, ["ProductName"] = "長いコード " + i, ["UnitPrice"] = 9000m + i });
                added.Add((code, AddLine(h, code, i)));
            }
            return added;
        }

        [Test]
        public async Task 長い値の結合先の読み出しは量で要求を分けてURLの長さを超えない()
        {
            await using var h = await StartAsync();
            var added = AddLongCodeProducts(h, 4);

            var items = (await h.IO.GetListAsync(new SearchCondition("OrderLine"), 0)).Items.ToDictionary(Id);

            for (var i = 0; i < added.Count; i++)
            {
                var item = items[(string)added[i].LineId];
                Assert.That(Field<LinkFieldData>(item, "Product")!.DisplayText, Is.EqualTo("長いコード " + i));
                Assert.That(Field<TextFieldData>(item, "Product.ProductName")!.Value, Is.EqualTo("長いコード " + i));
            }
            //キー 1 つが URL で 3,000 バイトを超えるので、1 回の要求に 2 つまで
            Assert.That(h.ListRequests("Products"), Has.Count.GreaterThanOrEqualTo(2));
            AssertUrlsFit(h);
        }

        [Test]
        public async Task 長い値のexistsは量で要求を分けてURLの長さを超えない()
        {
            await using var h = await StartAsync();
            var added = AddLongCodeProducts(h, 4);

            //同じ商品の単価が 5000 より大きい明細 (= 長いコードの商品の明細だけ)。集めた値 (長いコード) で明細を絞る
            var ids = await IdsAsync(h, "OrderLine", Value("Same.UnitPrice.Value", MatchComparison.GreaterThan, 5000m));
            var idRequests = h.ListRequests("OrderLines").Count;
            var notIds = await IdsAsync(h, "OrderLine", Not(Value("Same.UnitPrice.Value", MatchComparison.GreaterThan, 5000m)));

            Assert.That(ids, Is.EquivalentTo(added.Select(e => (string)e.LineId)));
            Assert.That(notIds, Is.EquivalentTo(h.Rows("OrderLines").Select(e => e.Text("LineID")!).Except(ids)));
            //集めたキー 4 つは URL で 1 つ 3,000 バイトを超えるので、一致は 1 回の要求に 2 つまで (2 回以上)。not はメモリで評価する
            Assert.That(idRequests, Is.GreaterThanOrEqualTo(2));
            AssertUrlsFit(h);
        }

        [Test]
        public async Task URLに入らない長さの値1つの完全一致はURLが長すぎるエラー()
        {
            await using var h = await MockHarness.StartAsync();
            //日本語 2,000 字は URL で 18,000 バイト (実物は 414)
            var text = new string('あ', 2000);

            var ex = Assert.ThrowsAsync<FileMakerException>(() => h.IO.GetListAsync(new SearchCondition("Customer") { Condition = Match("CompanyName.Value", MatchComparison.Equal, new StringValue { Value = text }) }, 0));

            Assert.That(ex!.Kind, Is.EqualTo(FileMakerErrorKind.InvalidRequest));
            Assert.That(ex.Message, Does.Contain("URL is too long"));
        }

        // ---------------------------------------------------------------- 短い値の多い In は 1 回の要求 (数でなく URL の長さで分ける)

        //count 個の値 (短い架空の値と、実在する値 real)。Status の値 1 つは URL で 44 バイトほど (列の名前を "..." で囲むので "(\"Status\" eq 'V000') or " を符号化した長さ)
        static List<string> ShortValues(int count, params string[] real)
            => Enumerable.Range(0, count - real.Length).Select(i => "V" + i.ToString("000", CultureInfo.InvariantCulture)).Concat(real).ToList();

        static List<MockRecordedRequest> CountRequests(MockHarness h, string table)
            => h.Mock.Requests.Where(e => e.Segments.Count == 3 && e.Segments[1] == table && e.Segments[2] == "$count").ToList();

        //本体の既定の並び (Id の降順) の顧客のキー
        static List<string> CustomerIds(MockHarness h, Func<IReadOnlyDictionary<string, object?>, bool> match)
            => h.Rows("Customers").Where(match).Select(e => e.Text("CustomerID")!).OrderByDescending(e => e, StringComparer.Ordinal).ToList();

        [Test]
        public async Task 短い値150個のInはページングと件数も1回ずつの要求()
        {
            await using var h = await MockHarness.StartAsync();
            var values = ShortValues(150, "Active", "Prospect");
            var search = new SearchCondition("Customer") { Condition = Match("Status.Value", MatchComparison.In, MultiTypeValue.Create(values)), LimitCount = 5 };

            var result = await h.IO.GetListAsync(search, 1);

            var expected = CustomerIds(h, e => e.Text("Status") is "Active" or "Prospect");
            Assert.That(result.TotalCount, Is.EqualTo(expected.Count));
            Assert.That(result.Items.Select(Id), Is.EqualTo(expected.Skip(5).Take(5)));
            //全部読む経路に落ちず、一覧は $top / $skip 付きの 1 回 (値は 150 個とも書く)・件数は $count の 1 回
            var list = h.ListRequests("Customers").Single();
            Assert.That((list.Query.GetValueOrDefault("$top"), list.Query.GetValueOrDefault("$skip")), Is.EqualTo(("5", "5")));
            Assert.That(list.Query["$filter"].Split(" or "), Has.Length.EqualTo(150));
            Assert.That(CountRequests(h, "Customers"), Has.Count.EqualTo(1));
            AssertUrlsFit(h);
        }

        [Test]
        public async Task 短い値150個のNotInも1回の要求()
        {
            await using var h = await MockHarness.StartAsync();
            var values = ShortValues(150, "Active");
            var search = new SearchCondition("Customer") { Condition = Match("Status.Value", MatchComparison.NotIn, MultiTypeValue.Create(values)), LimitCount = 5 };

            var result = await h.IO.GetListAsync(search, 0);

            //空の行は合わない (本体の約束)
            var expected = CustomerIds(h, e => e.Text("Status") is { } status && !values.Contains(status));
            Assert.That(expected, Is.Not.Empty);
            Assert.That(result.TotalCount, Is.EqualTo(expected.Count));
            Assert.That(result.Items.Select(Id), Is.EqualTo(expected.Take(5)));
            var list = h.ListRequests("Customers").Single();
            Assert.That(list.Query.GetValueOrDefault("$top"), Is.EqualTo("5"));
            Assert.That(CountRequests(h, "Customers"), Has.Count.EqualTo(1));
            AssertUrlsFit(h);
        }

        [Test]
        public async Task 短い値150個のInの集計はapplyの1回の要求()
        {
            await using var h = await MockHarness.StartAsync();
            var values = ShortValues(150, "Active", "Prospect");
            var condition = new AggregateCondition("Customer") { Condition = Match("Status.Value", MatchComparison.In, MultiTypeValue.Create(values)) };
            condition.Groups.Add(new ValueGroup { Variable = "Status.Value" });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Count });

            var result = await h.IO.AggregateAsync(condition);

            var expected = h.Rows("Customers").Where(e => e.Text("Status") is "Active" or "Prospect").GroupBy(e => e.Text("Status")!).ToDictionary(e => e.Key, e => (decimal?)e.Count());
            Assert.That(result.Rows.ToDictionary(e => (string)e.Key(0)!, e => e.Number(0)), Is.EquivalentTo(expected));
            //行を読んでメモリで集計せず、$filter + $apply の 1 回
            var requests = h.DataRequests;
            Assert.That(requests, Has.Count.EqualTo(1));
            Assert.That(requests[0].Query.ContainsKey("$apply"), Is.True);
            Assert.That(requests[0].Query["$filter"].Split(" or "), Has.Length.EqualTo(150));
            AssertUrlsFit(h);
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
            if (split) AddProducts(h, SplitCount, 3);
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
