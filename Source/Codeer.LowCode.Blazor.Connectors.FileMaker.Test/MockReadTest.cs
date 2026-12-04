using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Match;
using FileMaker.Mock;
using static Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness.MockTestUtil;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>
    /// モック + 本物のコネクター + 本体の ModuleDataIO で、定義・一覧・検索・詳細・結合を端から端まで確かめる。
    /// 期待値はモックの中身 (GetRows) から計算する (応答をそのまま信じない)。
    /// </summary>
    public class MockReadTest
    {
        MockHarness _h = null!;

        [SetUp]
        public async Task SetUp() => _h = await MockHarness.StartAsync();

        [TearDown]
        public async Task TearDown() => await _h.DisposeAsync();

        Task<List<ModuleData>> ListAsync(SearchCondition condition, int page = 0) => _h.IO.GetListAsync(condition, page).ContinueWith(e => e.Result.Items);

        async Task<List<string>> IdsAsync(string module, MatchConditionBase? condition, params SortCondition[] sorts)
        {
            var search = new SearchCondition(module) { Condition = condition };
            search.SortConditions.AddRange(sorts);
            return (await _h.IO.GetListAsync(search, 0)).Items.Select(Id).ToList();
        }

        async Task<ModuleData?> DetailAsync(string module, string id)
            => (await ListAsync(new SearchCondition(module) { Condition = Match("Id.Value", MatchComparison.Equal, new StringValue { Value = id }) })).SingleOrDefault();

        IEnumerable<IReadOnlyDictionary<string, object?>> Customers => _h.Rows("Customers");

        //既定の並び (Id の降順)
        static List<string> ByIdDesc(IEnumerable<IReadOnlyDictionary<string, object?>> rows, string key)
            => rows.OrderByDescending(e => e[key] is decimal d ? d.ToString("000000000000.0000", System.Globalization.CultureInfo.InvariantCulture) : (string?)e[key], StringComparer.Ordinal)
                .Select(e => KeyText(e[key])).ToList();

        // ---------------------------------------------------------------- 定義

        [Test]
        public async Task 定義はmetadataから作り列は全部nullableで計算フィールドとROWIDは読み取り専用()
        {
            var tables = (await _h.Connector.GetTableDefinitionsAsync())!;

            Assert.That(tables.Select(e => e.Name), Is.EqualTo(new[] { "Customers", "Products", "Orders", "OrderLines", "Staff", "AuditLog" }));
            var customers = tables[0].Columns.ToDictionary(e => e.Name);
            Assert.That(customers.Keys, Is.EqualTo(new[] { "CustomerID", "会社名", "Contact Name", "Prefecture", "Status", "CreditLimit", "IsActive", "UpdatedAt" }));
            Assert.That(customers["CreditLimit"].NetTypeFullName, Is.EqualTo(typeof(decimal).FullName));
            Assert.That(customers["UpdatedAt"].NetTypeFullName, Is.EqualTo(typeof(DateTime).FullName));
            Assert.That(tables.SelectMany(e => e.Columns).Select(e => e.IsNullable), Is.All.True);
            var products = tables[1].Columns.ToDictionary(e => e.Name);
            Assert.That(products["発売日"].NetTypeFullName, Is.EqualTo(typeof(DateOnly).FullName));
            var lines = tables[3].Columns.ToDictionary(e => e.Name);
            Assert.That(lines["受け取り時刻"].NetTypeFullName, Is.EqualTo(typeof(TimeOnly).FullName));

            var orders = await _h.Connection.GetTableDefinitionAsync("Orders");
            Assert.That(orders.KeyColumns, Is.EqualTo(new[] { "OrderID" }));
            Assert.That(orders.Columns.Where(e => e.IsReadOnly).Select(e => e.Name), Is.EqualTo(new[] { "AmountWithTax" }));
            var log = await _h.Connection.GetTableDefinitionAsync("AuditLog");
            Assert.That(log.KeyColumns, Is.EqualTo(new[] { "ROWID" }));
            Assert.That(log.Columns.Where(e => e.IsReadOnly).Select(e => e.Name), Is.EqualTo(new[] { "ROWID" }));
        }

        // ---------------------------------------------------------------- 全件・比較

        [Test]
        public async Task 全件は既定でIdの降順で値は列の型で返る()
        {
            var items = await ListAsync(new SearchCondition("Customer"));

            Assert.That(items.Select(Id), Is.EqualTo(ByIdDesc(Customers, "CustomerID")));
            var byId = items.ToDictionary(Id);
            foreach (var row in Customers)
            {
                var item = byId[row.Text("CustomerID")!];
                Assert.That(Field<TextFieldData>(item, "CompanyName")!.Value, Is.EqualTo(row["会社名"]));
                Assert.That(Field<TextFieldData>(item, "ContactName")?.Value, Is.EqualTo(row["Contact Name"]));
                Assert.That(Field<TextFieldData>(item, "Prefecture")?.Value, Is.EqualTo(row["Prefecture"]));
                Assert.That(Field<NumberFieldData>(item, "CreditLimit")?.Value, Is.EqualTo(row["CreditLimit"]));
                Assert.That(Field<BooleanFieldData>(item, "IsActive")?.Value, Is.EqualTo(row.Number("IsActive") == 1m));
                Assert.That(Field<DateTimeFieldData>(item, "LastUpdated")?.Value, Is.EqualTo(row["UpdatedAt"]));
            }
        }

        static bool Compare(decimal? value, MatchComparison comparison, decimal operand)
            => value != null && comparison switch
            {
                MatchComparison.Equal => value == operand,
                MatchComparison.NotEqual => value != operand,
                MatchComparison.LessThan => value < operand,
                MatchComparison.LessThanOrEqual => value <= operand,
                MatchComparison.GreaterThan => value > operand,
                _ => value >= operand,
            };

        [TestCase(MatchComparison.Equal)]
        [TestCase(MatchComparison.NotEqual)]
        [TestCase(MatchComparison.LessThan)]
        [TestCase(MatchComparison.LessThanOrEqual)]
        [TestCase(MatchComparison.GreaterThan)]
        [TestCase(MatchComparison.GreaterThanOrEqual)]
        public async Task 数字の各比較は空欄の行を返さない(MatchComparison comparison)
        {
            var ids = await IdsAsync("Customer", Match("CreditLimit.Value", comparison, new DecimalValue { Value = 600000 }));

            var expected = ByIdDesc(Customers.Where(e => Compare(e.Number("CreditLimit"), comparison, 600000)), "CustomerID");
            Assert.That(expected, Is.Not.Empty);
            Assert.That(ids, Is.EqualTo(expected));
        }

        [TestCase(MatchComparison.Equal)]
        [TestCase(MatchComparison.NotEqual)]
        public async Task 文字の等しい等しくない(MatchComparison comparison)
        {
            var ids = await IdsAsync("Customer", Match("Status.Value", comparison, new StringValue { Value = "Active" }));

            var expected = ByIdDesc(Customers.Where(e => e["Status"] != null && (comparison == MatchComparison.Equal) == (e.Text("Status") == "Active")), "CustomerID");
            Assert.That(ids, Is.EqualTo(expected));
        }

        [Test]
        public async Task 真偽の項目は数字の1と0で比べる()
        {
            var inactive = await IdsAsync("Customer", Match("IsActive.Value", MatchComparison.Equal, new BooleanValue { Value = false }));
            var active = await IdsAsync("Customer", Match("IsActive.Value", MatchComparison.Equal, new BooleanValue { Value = true }));

            Assert.That(inactive, Is.EqualTo(ByIdDesc(Customers.Where(e => e.Number("IsActive") == 0m), "CustomerID")));
            Assert.That(active, Has.Count.EqualTo(16));
            Assert.That(_h.ListRequests("Customers")[0].Query["$filter"], Is.EqualTo("\"IsActive\" eq 0"));
        }

        [Test]
        public async Task ゼロと負の数で比べる()
        {
            Assert.That(await IdsAsync("Customer", Match("CreditLimit.Value", MatchComparison.Equal, new DecimalValue { Value = 0 })), Is.EqualTo(new[] { "C-004" }));
            _h.Mock.AddRow("Customers", new Dictionary<string, object?> { ["CustomerID"] = "C-900", ["会社名"] = "負の与信", ["CreditLimit"] = -12.5m });
            Assert.That(await IdsAsync("Customer", Match("CreditLimit.Value", MatchComparison.LessThan, new DecimalValue { Value = -1 })), Is.EqualTo(new[] { "C-900" }));
        }

        [Test]
        public async Task 空のInは要求を送らずに0行()
        {
            var ids = await IdsAsync("Customer", Match("Prefecture.Value", MatchComparison.In, MultiTypeValue.Create(new List<string>())));

            Assert.That(ids, Is.Empty);
            Assert.That(_h.ListRequests("Customers"), Is.Empty);
        }

        [Test]
        public async Task 小数の値で比べる()
        {
            var ids = await IdsAsync("Customer", Match("CreditLimit.Value", MatchComparison.Equal, new DecimalValue { Value = 50000.5m }));

            Assert.That(ids, Is.EqualTo(new[] { "C-008" }));
        }

        // ---------------------------------------------------------------- 部分一致

        [TestCase("株式会社")]
        [TestCase("製")]
        [TestCase("O'Hara")]
        [TestCase("(O'")]
        public async Task 部分一致は日本語とアポストロフィを含む値でも探せる(string text)
        {
            var ids = await IdsAsync("Customer", Match("CompanyName.Value", MatchComparison.Like, new StringValue { Value = text }));

            var expected = ByIdDesc(Customers.Where(e => e.Text("会社名")!.Contains(text, StringComparison.Ordinal)), "CustomerID");
            Assert.That(expected, Is.Not.Empty);
            Assert.That(ids, Is.EqualTo(expected));
            Assert.That(_h.ListRequests("Customers").Single().Query["$filter"], Does.StartWith("contains(\"会社名\","));
        }

        [Test]
        public async Task URLで意味を持つ文字を含む値で探す()
        {
            _h.Mock.AddRow("Customers", new Dictionary<string, object?> { ["CustomerID"] = "C-903", ["会社名"] = "A&B+C #1 = 50% ?x" });

            Assert.That(await IdsAsync("Customer", Match("CompanyName.Value", MatchComparison.Like, new StringValue { Value = "&B+C #1 = 50% ?" })), Is.EqualTo(new[] { "C-903" }));
            Assert.That(await IdsAsync("Customer", Match("CompanyName.Value", MatchComparison.Equal, new StringValue { Value = "A&B+C #1 = 50% ?x" })), Is.EqualTo(new[] { "C-903" }));
        }

        [Test]
        public async Task 数字の列へのリンクの値で探す()
        {
            var ids = await IdsAsync("OrderLine", Match("Order.Value", MatchComparison.Equal, new StringValue { Value = "1004" }));
            var inIds = await IdsAsync("OrderLine", Match("Order.Value", MatchComparison.In, MultiTypeValue.Create(new List<string> { "1001", "1013" })));

            Assert.That(ids, Is.EquivalentTo(_h.Rows("OrderLines").Where(e => e.Number("OrderID") == 1004m).Select(e => e.Text("LineID"))));
            Assert.That(inIds, Is.EquivalentTo(_h.Rows("OrderLines").Where(e => e.Number("OrderID") is 1001m or 1013m).Select(e => e.Text("LineID"))));
            Assert.That(_h.ListRequests("OrderLines")[0].Query["$filter"], Is.EqualTo("\"OrderID\" eq 1004"));
        }

        [Test]
        public async Task 部分一致の記号はそのままの文字として探す()
        {
            _h.Mock.AddRow("Customers", new Dictionary<string, object?> { ["CustomerID"] = "C-901", ["会社名"] = "100%_オフ商店" });
            _h.Mock.AddRow("Customers", new Dictionary<string, object?> { ["CustomerID"] = "C-902", ["会社名"] = "1000オフ商店" });

            Assert.That(await IdsAsync("Customer", Match("CompanyName.Value", MatchComparison.Like, new StringValue { Value = "%_" })), Is.EqualTo(new[] { "C-901" }));
            Assert.That(await IdsAsync("Customer", Match("CompanyName.Value", MatchComparison.Like, new StringValue { Value = "0%" })), Is.EqualTo(new[] { "C-901" }));
        }

        [TestCase("a%c", "C-911")]
        [TestCase("a_c", "C-912")]
        [TestCase("a\\c", "C-913")]
        [TestCase("abc", "C-914")]
        public async Task 部分一致のパーセントと下線とバックスラッシュは文字として効き大文字小文字を区別する(string text, string expected)
        {
            //実物の contains は % _ をワイルドカード、\ をエスケープとして読む (モックも同じ)。コネクターは \ を付けて文字にする
            var values = new Dictionary<string, string> { ["C-911"] = "xa%cx", ["C-912"] = "xa_cx", ["C-913"] = "xa\\cx", ["C-914"] = "xabcx", ["C-915"] = "xABCx", ["C-916"] = "xaZcx" };
            foreach (var (id, value) in values) _h.Mock.AddRow("Customers", new Dictionary<string, object?> { ["CustomerID"] = id, ["会社名"] = value });

            Assert.That(await IdsAsync("Customer", Match("CompanyName.Value", MatchComparison.Like, new StringValue { Value = text })), Is.EqualTo(new[] { expected }));
        }

        //長さ 0 の文字との比較 (本体の部品を直接渡す。'' は実物の $filter に書けないので、空の値の比較になる)。空はどの文字よりも小さい
        [TestCase(ConnectorComparison.Equal, "null")]
        [TestCase(ConnectorComparison.LessThanOrEqual, "null")]
        [TestCase(ConnectorComparison.NotEqual, "notnull")]
        [TestCase(ConnectorComparison.GreaterThan, "notnull")]
        [TestCase(ConnectorComparison.GreaterThanOrEqual, "all")]
        [TestCase(ConnectorComparison.LessThan, "none")]
        public async Task 長さ0の文字との比較は空の値との比較になる(ConnectorComparison comparison, string expected)
        {
            var ids = await SelectIdsAsync(new ConnectorCompareCondition { Column = new ConnectorColumnRef { Name = "Prefecture" }, Comparison = comparison, Value = string.Empty });

            Assert.That(ids, Is.EqualTo(PrefectureIds(expected)));
            Assert.That(_h.Mock.Requests.Select(e => e.PathAndQuery), Has.None.Contains("%27%27"));
        }

        [Test]
        public async Task 長さ0の文字を含むInとNotIn()
        {
            var values = new List<object> { string.Empty, "東京都" };

            var inIds = await SelectIdsAsync(new ConnectorInCondition { Column = new ConnectorColumnRef { Name = "Prefecture" }, Values = values });
            var notInIds = await SelectIdsAsync(new ConnectorInCondition { Column = new ConnectorColumnRef { Name = "Prefecture" }, Values = values, IsNot = true });
            var onlyEmpty = await SelectIdsAsync(new ConnectorInCondition { Column = new ConnectorColumnRef { Name = "Prefecture" }, Values = new List<object> { string.Empty }, IsNot = true });

            Assert.That(inIds, Is.EqualTo(Customers.Where(e => e.Text("Prefecture") is null or "東京都").Select(e => e.Text("CustomerID"))));
            Assert.That(notInIds, Is.EqualTo(Customers.Where(e => e.Text("Prefecture") is { } p && p != "東京都").Select(e => e.Text("CustomerID"))));
            Assert.That(onlyEmpty, Is.EqualTo(PrefectureIds("notnull")));
        }

        //顧客の Id (作った順)。条件は部品で直接渡す
        async Task<List<string>> SelectIdsAsync(ConnectorCondition where)
        {
            var result = await _h.Connector.SelectAsync(new ConnectorSelectQuery
            {
                Source = new ConnectorRowSource { TableName = "Customers", Where = where },
                Columns = new() { new ConnectorColumnRef { Name = "CustomerID" } },
                OrderBy = new() { new ConnectorColumnOrder { Column = new ConnectorColumnRef { Name = "CustomerID" } } },
            });
            return result.Rows.Select(e => (string)e[0]!).ToList();
        }

        List<string> PrefectureIds(string kind)
            => Customers.Where(e => kind switch
            {
                "null" => e.Text("Prefecture") == null,
                "notnull" => e.Text("Prefecture") != null,
                "all" => true,
                _ => false,
            }).Select(e => e.Text("CustomerID")!).ToList();

        // ---------------------------------------------------------------- In / NotIn / null

        [Test]
        public async Task InとNotIn()
        {
            var values = new List<string> { "東京都", "大阪府" };

            var inIds = await IdsAsync("Customer", Match("Prefecture.Value", MatchComparison.In, MultiTypeValue.Create(values)));
            var notInIds = await IdsAsync("Customer", Match("Prefecture.Value", MatchComparison.NotIn, MultiTypeValue.Create(values)));

            Assert.That(inIds, Is.EqualTo(ByIdDesc(Customers.Where(e => values.Contains(e.Text("Prefecture")!)), "CustomerID")));
            //SQL と同じ意味 (空欄の行は Not In に入らない)
            Assert.That(notInIds, Is.EqualTo(ByIdDesc(Customers.Where(e => e["Prefecture"] != null && !values.Contains(e.Text("Prefecture")!)), "CustomerID")));
        }

        [Test]
        public async Task 数字のIn()
        {
            var ids = await IdsAsync("Order", Match("Amount.Value", MatchComparison.In, MultiTypeValue.Create(new List<decimal> { 44380, 600, 2663.5m })));

            Assert.That(ids, Is.EqualTo(ByIdDesc(_h.Rows("Orders").Where(e => e.Number("Amount") is 44380m or 600m or 2663.5m), "OrderID")));
        }

        [Test]
        public async Task 空欄と空欄でない()
        {
            var nullIds = await IdsAsync("Customer", Match("Prefecture.Value", MatchComparison.Equal, new NullValue()));
            var notNullIds = await IdsAsync("Customer", Match("Status.Value", MatchComparison.NotEqual, new NullValue()));

            Assert.That(nullIds, Is.EqualTo(new[] { "C-005" }));
            Assert.That(notNullIds, Is.EqualTo(ByIdDesc(Customers.Where(e => e["Status"] != null), "CustomerID")));
        }

        [Test]
        public async Task Inのnullの要素は落としNotInにnullがあれば0行()
        {
            //MultiTypeValue.Create は null の要素を落とすが、クライアントから JSON で届いた条件には残る
            var values = new ListValue<string> { Value = new List<string> { "東京都", null! } };

            var inIds = await IdsAsync("Customer", Match("Prefecture.Value", MatchComparison.In, values));
            var notInIds = await IdsAsync("Customer", Match("Prefecture.Value", MatchComparison.NotIn, values));

            //SQL と同じ意味 (null の要素には何も一致せず、Not In は真にならない)
            Assert.That(inIds, Is.EqualTo(ByIdDesc(Customers.Where(e => e.Text("Prefecture") == "東京都"), "CustomerID")));
            Assert.That(notInIds, Is.Empty);
        }

        [TestCase(MatchComparison.LessThan)]
        [TestCase(MatchComparison.GreaterThanOrEqual)]
        public async Task 値がnullの大小の比較は要求を送らずに0行(MatchComparison comparison)
        {
            var ids = await IdsAsync("Customer", Match("CreditLimit.Value", comparison, new NullValue()));

            Assert.That(ids, Is.Empty);
            Assert.That(_h.ListRequests("Customers"), Is.Empty);
        }

        [Test]
        public async Task 小数秒つきのタイムスタンプで比べる()
        {
            _h.Mock.AddRow("Customers", new Dictionary<string, object?> { ["CustomerID"] = "Z-1", ["会社名"] = "x", ["UpdatedAt"] = new DateTime(2030, 1, 1, 0, 0, 0, 100) });

            var equal = await IdsAsync("Customer", Match("LastUpdated.Value", MatchComparison.Equal, MultiTypeValue.Create(new DateTime(2030, 1, 1, 0, 0, 0, 100))));
            var later = await IdsAsync("Customer", Match("LastUpdated.Value", MatchComparison.GreaterThan, MultiTypeValue.Create(new DateTime(2030, 1, 1, 0, 0, 0, 50))));
            var notLater = await IdsAsync("Customer", Match("LastUpdated.Value", MatchComparison.GreaterThan, MultiTypeValue.Create(new DateTime(2030, 1, 1, 0, 0, 0, 500))));

            Assert.That(equal, Is.EqualTo(new[] { "Z-1" }));
            Assert.That(later, Is.EqualTo(new[] { "Z-1" }));
            Assert.That(notLater, Is.Empty);
            var row = (await DetailAsync("Customer", "Z-1"))!;
            Assert.That(Field<DateTimeFieldData>(row, "LastUpdated")!.Value, Is.EqualTo(new DateTime(2030, 1, 1, 0, 0, 0, 100)));
        }

        // ---------------------------------------------------------------- and / or / not

        [Test]
        public async Task andとorとnotの入れ子()
        {
            //Status = Active and (Prefecture = 東京都 or CreditLimit >= 1000000) and not (Contact Name に "Sato" を含む)
            var notSato = MultiMatchCondition.And(Match("ContactName.Value", MatchComparison.Like, new StringValue { Value = "Sato" }));
            ((MultiMatchCondition)notSato).IsNot = true;
            var condition = MultiMatchCondition.And(
                Match("Status.Value", MatchComparison.Equal, new StringValue { Value = "Active" }),
                MultiMatchCondition.Or(
                    Match("Prefecture.Value", MatchComparison.Equal, new StringValue { Value = "東京都" }),
                    Match("CreditLimit.Value", MatchComparison.GreaterThanOrEqual, new DecimalValue { Value = 1000000 })),
                notSato);

            var ids = await IdsAsync("Customer", condition);

            var expected = ByIdDesc(Customers.Where(e => e.Text("Status") == "Active" &&
                (e.Text("Prefecture") == "東京都" || e.Number("CreditLimit") >= 1000000) &&
                e["Contact Name"] != null && !e.Text("Contact Name")!.Contains("Sato")), "CustomerID");
            Assert.That(expected.Count, Is.GreaterThan(2));
            Assert.That(ids, Is.EqualTo(expected));
        }

        // ---------------------------------------------------------------- 名前・並び

        [Test]
        public async Task 日本語の列名で検索して並べる()
        {
            var ids = await IdsAsync("Customer", Match("CompanyName.Value", MatchComparison.Like, new StringValue { Value = "株式会社" }),
                new SortCondition { Variable = "CompanyName.Value", IsDescending = true });

            var expected = Customers.Where(e => e.Text("会社名")!.Contains("株式会社")).OrderByDescending(e => e.Text("会社名"), StringComparer.Ordinal).Select(e => e.Text("CustomerID")).ToList();
            Assert.That(ids, Is.EqualTo(expected));
            Assert.That(_h.ListRequests("Customers").Single().Query["$orderby"], Is.EqualTo("\"会社名\" desc"));
        }

        [Test]
        public async Task 空白入りの列名で検索して並べる()
        {
            var ids = await IdsAsync("Customer", Match("ContactName.Value", MatchComparison.Like, new StringValue { Value = "a" }),
                new SortCondition { Variable = "ContactName.Value" });

            //モックの contains は英字の大文字・小文字を区別しない
            var expected = Customers.Where(e => e["Contact Name"] != null && e.Text("Contact Name")!.Contains('a', StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => e.Text("Contact Name"), StringComparer.Ordinal).Select(e => e.Text("CustomerID")).ToList();
            Assert.That(ids, Is.EqualTo(expected));
            Assert.That(_h.ListRequests("Customers").Single().Query["$orderby"], Is.EqualTo("\"Contact Name\""));
        }

        [Test]
        public async Task 複数列の並び()
        {
            var ids = await IdsAsync("Customer", Match("Prefecture.Value", MatchComparison.NotEqual, new NullValue()),
                new SortCondition { Variable = "Prefecture.Value" }, new SortCondition { Variable = "CreditLimit.Value", IsDescending = true },
                new SortCondition { Variable = "Id.Value" });

            //空欄の CreditLimit (C-012) は降順の最後 (モックの並び)
            var expected = Customers.Where(e => e["Prefecture"] != null)
                .OrderBy(e => e.Text("Prefecture"), StringComparer.Ordinal).ThenByDescending(e => e.Number("CreditLimit") ?? decimal.MinValue)
                .ThenBy(e => e.Text("CustomerID"), StringComparer.Ordinal).Select(e => e.Text("CustomerID")).ToList();
            Assert.That(ids, Is.EqualTo(expected));
        }

        // ---------------------------------------------------------------- ページング

        [Test]
        public async Task ページングは件数つきで最後のページは残りだけ()
        {
            var condition = new SearchCondition("Customer") { LimitCount = 7 };
            condition.SortConditions.Add(new SortCondition { Variable = "CompanyName.Value" });

            var pages = new List<List<string>>();
            int? total = null;
            for (var page = 0; page < 3; page++)
            {
                var result = await _h.IO.GetListAsync(condition, page);
                total ??= result.TotalCount;
                pages.Add(result.Items.Select(Id).ToList());
            }

            var expected = Customers.OrderBy(e => e.Text("会社名"), StringComparer.Ordinal).Select(e => e.Text("CustomerID")).ToList();
            Assert.That(total, Is.EqualTo(20));
            Assert.That(pages.Select(e => e.Count), Is.EqualTo(new[] { 7, 7, 6 }));
            Assert.That(pages.SelectMany(e => e), Is.EqualTo(expected));
            //並びの最後にキーを足し、$top / $skip で読む
            var last = _h.ListRequests("Customers").Last();
            Assert.That(last.Query["$orderby"], Is.EqualTo("\"会社名\",\"CustomerID\""));
            Assert.That((last.Query["$top"], last.Query["$skip"]), Is.EqualTo(("7", "14")));
            //件数は {表}/$count で読む
            var count = _h.Mock.Requests.First(e => e.Segments.Count == 3 && e.Segments[2] == "$count");
            Assert.That(count.Segments[1], Is.EqualTo("Customers"));
            Assert.That(count.Query.Keys, Is.EquivalentTo(new[] { "$filter" }).Or.Empty);
        }

        [Test]
        public async Task ページングなしはMaxPageSizeを小さくするとnextLinkをたどって全部読む()
        {
            _h.Mock.MaxPageSize = 4;

            var ids = await IdsAsync("Order", null);

            Assert.That(ids, Is.EqualTo(ByIdDesc(_h.Rows("Orders"), "OrderID")));
            Assert.That(_h.ListRequests("Orders"), Has.Count.EqualTo(7));
        }

        [Test]
        public async Task ページングつきでもページの途中でnextLinkが来ればたどる()
        {
            _h.Mock.MaxPageSize = 4;
            var condition = new SearchCondition("Order") { LimitCount = 10 };
            condition.SortConditions.Add(new SortCondition { Variable = "Id.Value" });

            var result = await _h.IO.GetListAsync(condition, 1);

            var expected = _h.Rows("Orders").Select(e => KeyText(e["OrderID"])).Skip(10).Take(10).ToList();
            Assert.That(result.Items.Select(Id), Is.EqualTo(expected));
            Assert.That(result.TotalCount, Is.EqualTo(25));
        }

        [Test]
        public async Task 件数を絞らない一覧がMaxRowsを超えたらエラー()
        {
            await _h.DisposeAsync();
            //Active の顧客は 11 件
            _h = await MockHarness.StartAsync(edit: e => e.MaxRows = 11);

            var ex = Assert.ThrowsAsync<FileMakerException>(() => _h.IO.GetListAsync(new SearchCondition("Customer"), 0));
            Assert.That(ex!.Message, Does.Contain("MaxRows"));
            //ちょうど上限なら読める
            Assert.That(await IdsAsync("Customer", Match("Status.Value", MatchComparison.Equal, new StringValue { Value = "Active" })), Has.Count.EqualTo(11));
        }

        [Test]
        public async Task ページングつきの一覧はMaxRowsに縛られない()
        {
            await _h.DisposeAsync();
            _h = await MockHarness.StartAsync(edit: e => e.MaxRows = 5);

            var result = await _h.IO.GetListAsync(new SearchCondition("Customer") { LimitCount = 8 }, 0);

            Assert.That(result.Items, Has.Count.EqualTo(8));
            Assert.That(result.TotalCount, Is.EqualTo(20));
        }

        [Test]
        public async Task 読み出しのタイムアウトはやり直す()
        {
            await _h.DisposeAsync();
            _h = await MockHarness.StartAsync(edit: e => e.TimeoutSeconds = 1);
            await _h.Connection.GetTableDefinitionsAsync();
            _h.Mock.DelayNext(TimeSpan.FromSeconds(3), 1, "GET");

            var ids = await IdsAsync("Product", null);

            Assert.That(ids, Has.Count.EqualTo(8));
            Assert.That(_h.Delays, Has.Count.EqualTo(1));
        }

        // ---------------------------------------------------------------- 詳細

        [Test]
        public async Task 詳細は文字のキーで読む()
        {
            var item = (await DetailAsync("Customer", "C-018"))!;

            var row = _h.Mock.GetRow("Customers", "C-018")!;
            Assert.That(Field<TextFieldData>(item, "CompanyName")!.Value, Is.EqualTo(row["会社名"]));
            Assert.That(Field<NumberFieldData>(item, "CreditLimit")!.Value, Is.EqualTo(150000.5m));
            Assert.That(await DetailAsync("Customer", "C-999"), Is.Null);
        }

        [TestCase("C-'01")]
        [TestCase("顧客/01 (仮)")]
        public async Task 詳細はアポストロフィや記号を含むキーでも読む(string key)
        {
            _h.Mock.AddRow("Customers", new Dictionary<string, object?> { ["CustomerID"] = key, ["会社名"] = "記号のキー" });

            var item = (await DetailAsync("Customer", key))!;

            Assert.That(Id(item), Is.EqualTo(key));
            Assert.That(Field<TextFieldData>(item, "CompanyName")!.Value, Is.EqualTo("記号のキー"));
        }

        [Test]
        public async Task 詳細は数字のキーで読む()
        {
            var item = (await DetailAsync("Order", "1007"))!;

            var row = _h.Mock.GetRow("Orders", 1007)!;
            Assert.That(Id(item), Is.EqualTo("1007"));
            Assert.That(Field<NumberFieldData>(item, "Amount")!.Value, Is.EqualTo(row["Amount"]));
            Assert.That(Field<TextFieldData>(item, "Note")!.Value, Is.EqualTo(row["Note"]));
            Assert.That(Field<DateFieldData>(item, "OrderDate")!.Value, Is.EqualTo(row["OrderDate"]));
        }

        // ---------------------------------------------------------------- 日付・時刻・タイムスタンプ

        [Test]
        public async Task 日付と時刻とタイムスタンプは壁時計の値で読み条件に使える()
        {
            var products = await IdsAsync("Product", Match("ReleaseDate.Value", MatchComparison.GreaterThanOrEqual, new DateOnlyValue { Value = new DateOnly(2022, 1, 10) }));
            Assert.That(products, Is.EqualTo(ByIdDesc(_h.Rows("Products").Where(e => e["発売日"] is DateOnly d && d >= new DateOnly(2022, 1, 10)), "ProductCode")));

            var customers = await IdsAsync("Customer", Match("LastUpdated.Value", MatchComparison.LessThan, new DateTimeValue { Value = new DateTime(2026, 3, 1) }));
            Assert.That(customers, Is.EqualTo(ByIdDesc(Customers.Where(e => e["UpdatedAt"] is DateTime t && t < new DateTime(2026, 3, 1)), "CustomerID")));

            var lines = await ListAsync(new SearchCondition("OrderLine") { Condition = Match("ReceivedTime.Value", MatchComparison.Equal, new TimeOnlyValue { Value = new TimeOnly(10, 15) }) });
            Assert.That(lines.Select(Id), Is.EquivalentTo(_h.Rows("OrderLines").Where(e => e["受け取り時刻"] is TimeOnly t && t == new TimeOnly(10, 15)).Select(e => e.Text("LineID"))));
            Assert.That(lines.Select(e => Field<TimeFieldData>(e, "ReceivedTime")!.Value), Is.All.EqualTo(new TimeOnly(10, 15)));

            var c002 = (await DetailAsync("Customer", "C-002"))!;
            Assert.That(Field<DateTimeFieldData>(c002, "LastUpdated")!.Value, Is.EqualTo(new DateTime(2026, 2, 8, 5, 13, 0)));
            var p310 = (await DetailAsync("Product", "P-310"))!;
            Assert.That(Field<DateFieldData>(p310, "ReleaseDate")?.Value, Is.Null);
        }

        // ---------------------------------------------------------------- 結合 (LinkField)

        [Test]
        public async Task リンクの表示名は結合先の行から読む()
        {
            var items = await ListAsync(new SearchCondition("Order"));

            var companies = Customers.ToDictionary(e => e.Text("CustomerID")!, e => e.Text("会社名"));
            Assert.That(items, Has.Count.EqualTo(25));
            foreach (var item in items)
            {
                var link = Field<LinkFieldData>(item, "Customer")!;
                Assert.That(link.DisplayText, Is.EqualTo(companies[link.Value!]));
            }
            //結合先は 1 回の要求で読む (値は URL に収まる分ずつ)
            Assert.That(_h.ListRequests("Customers"), Has.Count.EqualTo(1));
        }

        [Test]
        public async Task 二段の結合は明細から注文を経て顧客の会社名を読む()
        {
            var items = await ListAsync(new SearchCondition("OrderLine"));

            var orders = _h.Rows("Orders").ToDictionary(e => KeyText(e["OrderID"]));
            var companies = Customers.ToDictionary(e => e.Text("CustomerID")!, e => e.Text("会社名"));
            Assert.That(items, Has.Count.EqualTo(30));
            foreach (var item in items)
            {
                var order = orders[Field<LinkFieldData>(item, "Order")!.Value!];
                var customer = Field<LinkFieldData>(item, "Order.Customer")!;
                Assert.That(customer.Value, Is.EqualTo(order["CustomerID"]));
                Assert.That(customer.DisplayText, Is.EqualTo(companies[customer.Value!]));
                Assert.That(Field<LinkFieldData>(item, "Order")!.DisplayText ?? string.Empty, Is.EqualTo(order.Text("Note") ?? string.Empty));
            }
        }

        [Test]
        public async Task 結合元が空欄や相手の無い値なら表示名は空()
        {
            var order = _h.Mock.AddRow("Orders", new Dictionary<string, object?> { ["CustomerID"] = "C-999", ["OrderDate"] = new DateOnly(2026, 11, 1) });
            var nullProduct = _h.Mock.AddRow("OrderLines", new Dictionary<string, object?> { ["OrderID"] = order, ["ProductCode"] = null });
            var missingProduct = _h.Mock.AddRow("OrderLines", new Dictionary<string, object?> { ["OrderID"] = 1001, ["ProductCode"] = "P-999" });

            var lines = (await ListAsync(new SearchCondition("OrderLine"))).ToDictionary(Id);
            var orders = (await ListAsync(new SearchCondition("Order"))).ToDictionary(Id);

            Assert.That(Field<LinkFieldData>(lines[(string)nullProduct], "Product")?.Value, Is.Null);
            Assert.That(Field<LinkFieldData>(lines[(string)nullProduct], "Product")?.DisplayText, Is.Null.Or.Empty);
            Assert.That(Field<LinkFieldData>(lines[(string)missingProduct], "Product")!.Value, Is.EqualTo("P-999"));
            Assert.That(Field<LinkFieldData>(lines[(string)missingProduct], "Product")!.DisplayText, Is.Null.Or.Empty);
            //2 段目の相手が無い
            Assert.That(Field<LinkFieldData>(lines[(string)nullProduct], "Order.Customer")!.DisplayText, Is.Null.Or.Empty);
            Assert.That(Field<LinkFieldData>(orders[KeyText(order)], "Customer")!.DisplayText, Is.Null.Or.Empty);
        }

        [Test]
        public async Task テキストの列から数字のキーへのリンクも結合できる()
        {
            var items = (await ListAsync(new SearchCondition("AuditLogLinks"))).ToDictionary(Id);

            var orders = _h.Rows("Orders").ToDictionary(e => KeyText(e["OrderID"]));
            var staff = _h.Rows("Staff").ToDictionary(e => e.Text("StaffID")!);
            foreach (var row in _h.Rows("AuditLog"))
            {
                var item = items[KeyText(row["ROWID"])];
                var key = row.Text("RecordKey");
                //数字でない値 (C-002 など) は相手が無い
                var expected = key != null && orders.TryGetValue(key, out var order) ? order.Text("Note") : null;
                Assert.That(Field<LinkFieldData>(item, "Order")?.DisplayText ?? string.Empty, Is.EqualTo(expected ?? string.Empty), key);
                Assert.That(Field<LinkFieldData>(item, "Staff")!.DisplayText, Is.EqualTo(staff[row.Text("StaffID")!]["氏名"]));
            }
            Assert.That(Field<LinkFieldData>(items["7"], "Order")!.DisplayText, Is.EqualTo("倉庫 B から出荷"));
        }

        [Test]
        public async Task 結合先の値はURLに収まる分ずつ読む()
        {
            //キー 1 つが URL で 190 バイトほど。60 社 (と既存の 20 社) は 1 回の要求に入らない
            for (var i = 0; i < 60; i++)
            {
                var key = $"X-{i:D3}" + new string('x', 150);
                _h.Mock.AddRow("Customers", new Dictionary<string, object?> { ["CustomerID"] = key, ["会社名"] = "会社 " + key });
                _h.Mock.AddRow("Orders", new Dictionary<string, object?> { ["CustomerID"] = key, ["OrderDate"] = new DateOnly(2026, 1, 1) });
            }

            var items = await ListAsync(new SearchCondition("Order"));

            Assert.That(items, Has.Count.EqualTo(85));
            var companies = Customers.ToDictionary(e => e.Text("CustomerID")!, e => e.Text("会社名"));
            Assert.That(items.Select(e => Field<LinkFieldData>(e, "Customer")!.DisplayText), Is.EqualTo(items.Select(e => companies[Field<LinkFieldData>(e, "Customer")!.Value!])));
            //顧客は 80 社 → URL の長さで 2 回 (どの URL も上限以内)
            Assert.That(_h.ListRequests("Customers"), Has.Count.EqualTo(2));
            Assert.That(_h.Mock.Requests.Select(e => System.Text.Encoding.UTF8.GetByteCount(e.PathAndQuery)), Has.All.LessThanOrEqualTo(MockFileMaker.MaxUrlBytes));
        }

        [Test]
        public async Task 結合先の読み出しもnextLinkをたどる()
        {
            _h.Mock.MaxPageSize = 3;

            var items = await ListAsync(new SearchCondition("Order"));

            var companies = Customers.ToDictionary(e => e.Text("CustomerID")!, e => e.Text("会社名"));
            Assert.That(items, Has.Count.EqualTo(25));
            Assert.That(items.Select(e => Field<LinkFieldData>(e, "Customer")!.DisplayText), Is.EqualTo(items.Select(e => companies[Field<LinkFieldData>(e, "Customer")!.Value!])));
            //注文 25 行 → 9 ページ、顧客 20 社 → 7 ページ
            Assert.That((_h.ListRequests("Orders").Count, _h.ListRequests("Customers").Count), Is.EqualTo((9, 7)));
        }

        // ---------------------------------------------------------------- 一覧の中の子の一覧 (ListField)

        [Test]
        public async Task 注文の行に明細の一覧を入れて読む()
        {
            var items = await ListAsync(new SearchCondition("Order") { SelectFields = new() { "Id", "Note", "Lines" } });

            var expected = _h.Rows("OrderLines").GroupBy(e => KeyText(e["OrderID"])).ToDictionary(e => e.Key, e => e.Select(x => x.Text("LineID")).ToList());
            Assert.That(items, Has.Count.EqualTo(25));
            foreach (var item in items)
            {
                var children = Field<ListFieldData>(item, "Lines")!.Children.Select(e => Id(e!)).ToList();
                Assert.That(children, Is.EquivalentTo(expected.GetValueOrDefault(Id(item)) ?? new List<string?>()), Id(item));
            }
        }

        // ---------------------------------------------------------------- 主キーの無い表・論理削除

        [Test]
        public async Task 主キーの無い表はROWIDで一覧と詳細を読む()
        {
            var items = await ListAsync(new SearchCondition("AuditLog"));

            var rows = _h.Rows("AuditLog");
            Assert.That(items.Select(Id), Is.EqualTo(rows.Select(e => KeyText(e["ROWID"])).Reverse()));
            var detail = (await DetailAsync("AuditLog", "4"))!;
            var row = _h.Mock.GetRow("AuditLog", 4L)!;
            Assert.That(Field<TextFieldData>(detail, "Action")!.Value, Is.EqualTo(row["Action"]));
            Assert.That(Field<DateTimeFieldData>(detail, "EventTime")!.Value, Is.EqualTo(row["EventTime"]));
            Assert.That(Field<TextFieldData>(detail, "RecordKey")!.Value, Is.EqualTo("1004"));
        }

        [Test]
        public async Task 論理削除した行は一覧と件数に出ない()
        {
            var condition = new SearchCondition("OrderSoft") { LimitCount = 100 };
            var result = await _h.IO.GetListAsync(condition, 0);

            var expected = _h.Rows("Orders").Where(e => e.Number("Deleted") != 1m).Select(e => KeyText(e["OrderID"])).ToList();
            Assert.That(expected, Has.Count.EqualTo(22));
            Assert.That(result.Items.Select(Id), Is.EquivalentTo(expected));
            Assert.That(result.TotalCount, Is.EqualTo(22));
            Assert.That(await DetailAsync("OrderSoft", "1006"), Is.Null);
        }

        // ---------------------------------------------------------------- 日本語と空白の名前 (ファイル・表・列)

        [Test]
        public async Task 日本語と空白を含むファイル名と表名と列名で読み書きできる()
        {
            await _h.DisposeAsync();
            var mock = MockFileMaker.FromObject(new
            {
                database = "販売 管理",
                account = new { user = "mock_user", password = "mock-password" },
                tables = new Dictionary<string, object>
                {
                    ["顧客 一覧"] = new
                    {
                        key = "顧客 番号",
                        fields = new Dictionary<string, object> { ["顧客 番号"] = "text", ["名前 (カナ)"] = "text", ["順"] = "number" },
                        rows = Enumerable.Range(1, 7).Select(i => new Dictionary<string, object> { ["顧客 番号"] = $"K {i}", ["名前 (カナ)"] = $"ナマエ {i}", ["順"] = 8 - i }).ToArray(),
                    },
                },
            });
            mock.MaxPageSize = 3;
            _h = await MockHarness.StartAsync(mock, editDesign: d =>
            {
                var m = new Codeer.LowCode.Blazor.Repository.Design.ModuleDesign
                {
                    Name = "Kokyaku", DataSourceName = TestConnections.DataSourceName, DbTable = "顧客 一覧", CanCreate = true, CanUpdate = true, CanDelete = true,
                };
                m.Fields.Add(new Codeer.LowCode.Blazor.Repository.Design.IdFieldDesign { Name = "Id", DbColumn = "顧客 番号", IsManualInput = true });
                m.Fields.Add(new Codeer.LowCode.Blazor.Repository.Design.TextFieldDesign { Name = "Kana", DbColumn = "名前 (カナ)" });
                m.Fields.Add(new Codeer.LowCode.Blazor.Repository.Design.NumberFieldDesign { Name = "Order", DbColumn = "順" });
                ((Codeer.LowCode.Blazor.DesignLogic.IEditableModuleDesign)d.Modules).Add(m);
            });

            //nextLink をたどる一覧・並び・検索
            Assert.That(await IdsAsync("Kokyaku", null, new SortCondition { Variable = "Order.Value" }), Is.EqualTo(Enumerable.Range(1, 7).Reverse().Select(i => $"K {i}")));
            Assert.That(await IdsAsync("Kokyaku", Match("Kana.Value", MatchComparison.Like, new StringValue { Value = "エ 3" })), Is.EqualTo(new[] { "K 3" }));

            //作成・更新・削除
            var add = new ModuleData { Name = "Kokyaku" };
            add.Fields["Id"] = new IdFieldData { Value = "K 8" };
            add.Fields["Kana"] = new TextFieldData { Value = "アタラシイ" };
            var update = new ModuleData { Name = "Kokyaku" };
            update.Fields["Id"] = new IdFieldData { Value = "K 1" };
            update.Fields["Kana"] = new TextFieldData { Value = "カワッタ" };
            var results = await _h.IO.SubmitWithTransactionAsync(new()
            {
                new Codeer.LowCode.Blazor.DataIO.ModuleSubmitData { ModuleName = "Kokyaku", Id = "K 8", Add = new() { add } },
                new Codeer.LowCode.Blazor.DataIO.ModuleSubmitData { ModuleName = "Kokyaku", Id = "K 1", Update = new() { update } },
                new Codeer.LowCode.Blazor.DataIO.ModuleSubmitData { ModuleName = "Kokyaku", Id = "K 2", Delete = new() { new Codeer.LowCode.Blazor.DataIO.ModuleDeleteInfo { ModuleName = "Kokyaku", Id = "K 2" } } },
            });

            Assert.That(results.Select(e => e.ExceptionMessage), Is.All.Empty);
            Assert.That(results[0].DestinationId, Is.EqualTo("K 8"));
            Assert.That(_h.Mock.GetRow("顧客 一覧", "K 8")!["名前 (カナ)"], Is.EqualTo("アタラシイ"));
            Assert.That(_h.Mock.GetRow("顧客 一覧", "K 1")!["名前 (カナ)"], Is.EqualTo("カワッタ"));
            Assert.That(_h.Mock.GetRow("顧客 一覧", "K 2"), Is.Null);
        }
    }
}
