using Codeer.LowCode.Blazor.Aggregation;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.DataIO.Db;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Match;
using Codeer.LowCode.Blazor.SystemSettings;
using System.Net;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>
    /// 本体の ModuleDataIO を通して (本体が実際に組む問い合わせの部品を FileMakerConnector に渡して)、FileMaker への要求と戻りを確かめる。
    /// 本体を通さない形 (キーの読み直し・件数・値の解釈) はコネクターを直接呼ぶ。
    /// </summary>
    public class FileMakerConnectorTest
    {
        FileMakerHarness _h = null!;

        [SetUp]
        public void SetUp() => _h = new FileMakerHarness();

        [TearDown]
        public void TearDown() => _h.Dispose();

        static FieldValueMatchCondition Value(string variable, MatchComparison comparison, object? value)
            => new() { SearchTargetVariable = variable, Comparison = comparison, Value = value == null ? new NullValue() : MultiTypeValue.Create(value) };

        static string Unescape(string url) => Uri.UnescapeDataString(url);

        // ---------------------------------------------------------------- 一覧

        [Test]
        public async Task 条件と並びとページつきの一覧と件数()
        {
            var rows = Enumerable.Range(0, 100).Select(i => FileMakerHarness.CustomerRow($"X{i}", "x")).ToList();
            rows.Add(new JsonObject
            {
                ["CustomerID"] = "C1", ["Name"] = "Acme", ["CreditLimit"] = 1234.5m, ["IsActive"] = 1, ["StartDate"] = "2026-01-01",
                ["OpenTime"] = "09:30:00", ["LastModified"] = "2026-03-04T05:06:07+09:00", ["RegionCode"] = "R1", ["ROWID"] = 77,
            });
            rows.Add(new JsonObject { ["CustomerID"] = "C2", ["Name"] = "Beta", ["IsActive"] = 0, ["CreditLimit"] = null });
            _h.Fake.Rows["Customer"] = rows;
            _h.Fake.Rows["Region"] = new() { new JsonObject { ["RegionCode"] = "R1", ["RegionName"] = "East" } };

            var condition = new SearchCondition("Customer") { LimitCount = 50 };
            condition.Condition = MultiMatchCondition.And(
                Value("Name.Value", MatchComparison.Like, "ab%c"),
                Value("IsActive.Value", MatchComparison.Equal, false),
                Value("CreditLimit.Value", MatchComparison.GreaterThanOrEqual, 10m),
                Value("StartDate.Value", MatchComparison.LessThan, new DateOnly(2026, 1, 2)));
            condition.SortConditions.Add(new SortCondition { Variable = "Name.Value", IsDescending = true });

            //ページは 0 始まり。2 ページ目 = $skip 100
            var result = await _h.IO.GetListAsync(condition, 2);

            //contains の % は実物ではワイルドカードなので \ で文字にする
            const string filter = "(contains(\"Name\",'ab\\%c')) and (\"IsActive\" eq 0) and (\"CreditLimit\" ge 10) and (\"StartDate\" lt 2026-01-02)";
            var reads = _h.Fake.ReadRequests;
            Assert.That(reads.Select(e => e.Table), Is.EqualTo(new[] { "Customer", "Customer", "Region" }));

            //件数 (GET {表}/$count?$filter=...)
            Assert.That(reads[0].IsCount, Is.True);
            Assert.That(reads[0].Url, Does.StartWith(FakeFileMaker.DatabaseUrl + "/Customer/$count?"));
            Assert.That(reads[0].Query("$filter"), Is.EqualTo(filter));
            Assert.That(reads[0].QueryKeys(), Is.EqualTo(new[] { "$filter" }));

            //一覧
            Assert.That(reads[1].Query("$select"), Is.EqualTo(string.Join(",", new[] { "CustomerID", "Name", "CreditLimit", "IsActive", "StartDate", "OpenTime", "LastModified", "RegionCode" }.Select(e => $"\"{e}\""))));
            Assert.That(reads[1].Query("$filter"), Is.EqualTo(filter));
            Assert.That(reads[1].Query("$orderby"), Is.EqualTo("\"Name\" desc,\"CustomerID\""));
            Assert.That(reads[1].Query("$top"), Is.EqualTo("50"));
            Assert.That(reads[1].Query("$skip"), Is.EqualTo("100"));
            //カンマは符号化しない (実物は区切りの %2C を断る)
            Assert.That(reads.Select(e => e.Url), Has.None.Contains("%2C"));
            Assert.That(reads[1].Url, Does.Contain("$select=%22CustomerID%22,%22Name%22,"));
            Assert.That(reads[1].Url, Does.StartWith(FakeFileMaker.DatabaseUrl + "/Customer?"));

            //結合先 (LinkField の表示名) は値を集めて読む
            Assert.That(reads[2].Query("$filter"), Is.EqualTo("\"RegionCode\" eq 'R1'"));
            Assert.That(reads[2].Query("$select"), Is.EqualTo("\"RegionCode\",\"RegionName\""));

            Assert.That(result.TotalCount, Is.EqualTo(102));
            Assert.That(result.PageCount, Is.EqualTo(3));
            Assert.That(result.Items, Has.Count.EqualTo(2));

            var first = result.Items[0].Fields;
            Assert.That(((IdFieldData)first["Id"]).Value, Is.EqualTo("C1"));
            Assert.That(((TextFieldData)first["Name"]).Value, Is.EqualTo("Acme"));
            Assert.That(((NumberFieldData)first["CreditLimit"]).Value, Is.EqualTo(1234.5m));
            Assert.That(((BooleanFieldData)first["IsActive"]).Value, Is.True);
            Assert.That(((DateFieldData)first["StartDate"]).Value, Is.EqualTo(new DateOnly(2026, 1, 1)));
            Assert.That(((TimeFieldData)first["OpenTime"]).Value, Is.EqualTo(new TimeOnly(9, 30, 0)));
            //タイムスタンプは時差を捨てた壁時計の値
            Assert.That(((DateTimeFieldData)first["LastModified"]).Value, Is.EqualTo(new DateTime(2026, 3, 4, 5, 6, 7)));
            var link = (LinkFieldData)first["Region"];
            Assert.That(link.Value, Is.EqualTo("R1"));
            Assert.That(link.DisplayText, Is.EqualTo("East"));

            var second = result.Items[1].Fields;
            Assert.That(((BooleanFieldData)second["IsActive"]).Value, Is.False);
            Assert.That(second.TryGetValue("CreditLimit", out var creditLimit) ? ((NumberFieldData)creditLimit).Value : null, Is.Null);
            Assert.That(second.TryGetValue("Region", out var region) ? ((LinkFieldData)region).Value : null, Is.Null.Or.Empty);

        }

        [Test]
        public async Task 件数を絞らない一覧はnextLinkをたどる()
        {
            _h.Fake.PageSize = 3;
            _h.Fake.Rows["Customer"] = Enumerable.Range(0, 7).Select(i => FileMakerHarness.CustomerRow($"C{i}", $"n{i}")).ToList();

            var result = await _h.IO.GetListAsync(new SearchCondition("Customer"), 0);

            Assert.That(result.Items.Select(e => ((IdFieldData)e.Fields["Id"]).Value), Is.EqualTo(Enumerable.Range(0, 7).Select(i => $"C{i}")));
            var lists = _h.ListRequests("Customer");
            Assert.That(lists, Has.Count.EqualTo(3));
            //ページングが無いので並びは本体の既定 (Id の降順) だけ・$top を付けない
            Assert.That(lists[0].Query("$orderby"), Is.EqualTo("\"CustomerID\" desc"));
            Assert.That(lists[0].Query("$top"), Is.Null);
            Assert.That(lists[1].Query("$skip"), Is.EqualTo("3"));
            Assert.That(lists[2].Query("$skip"), Is.EqualTo("6"));
        }

        [Test]
        public async Task nextLinkと件数は短い名前でも読む()
        {
            _h.Fake.PageSize = 2;
            _h.Fake.UseShortAnnotations = true;
            _h.Fake.Rows["Customer"] = Enumerable.Range(0, 3).Select(i => FileMakerHarness.CustomerRow($"C{i}", $"n{i}")).ToList();

            var all = await _h.IO.GetListAsync(new SearchCondition("Customer"), 0);
            Assert.That(all.Items, Has.Count.EqualTo(3));

            var paged = await _h.IO.GetListAsync(new SearchCondition("Customer") { LimitCount = 2 }, 0);
            Assert.That(paged.TotalCount, Is.EqualTo(3));
        }

        [Test]
        public void 件数を絞らない一覧がMaxRowsを超えたらエラー()
        {
            _h.Dispose();
            _h = new FileMakerHarness(e => e.MaxRows = 5);
            _h.Fake.PageSize = 3;
            _h.Fake.Rows["Customer"] = Enumerable.Range(0, 9).Select(i => FileMakerHarness.CustomerRow($"C{i}", "x")).ToList();

            Assert.That(async () => await _h.IO.GetListAsync(new SearchCondition("Customer"), 0),
                Throws.InstanceOf<Exception>().With.Message.Contains("MaxRows"));
            //黙って切り捨てず、超えた時点で止める
            Assert.That(_h.ListRequests("Customer"), Has.Count.EqualTo(2));
        }

        [Test]
        public async Task 一覧の検索の各形()
        {
            _h.Fake.Rows["Customer"] = new() { FileMakerHarness.CustomerRow("C1", "A") };

            async Task<string?> FilterOf(MatchConditionBase condition)
            {
                _h.Fake.Requests.Clear();
                await _h.IO.GetListAsync(new SearchCondition("Customer") { Condition = condition, SelectFields = new() { "Id", "Name" } }, 0);
                return _h.ListRequests("Customer").Single().Query("$filter");
            }

            Assert.That(await FilterOf(Value("Name.Value", MatchComparison.Equal, "A")), Is.EqualTo("\"Name\" eq 'A'"));
            Assert.That(await FilterOf(Value("Name.Value", MatchComparison.NotEqual, "A")), Is.EqualTo("(\"Name\" ne null) and (\"Name\" ne 'A')"));
            Assert.That(await FilterOf(Value("CreditLimit.Value", MatchComparison.LessThan, 1m)), Is.EqualTo("\"CreditLimit\" lt 1"));
            Assert.That(await FilterOf(Value("CreditLimit.Value", MatchComparison.LessThanOrEqual, 1m)), Is.EqualTo("\"CreditLimit\" le 1"));
            Assert.That(await FilterOf(Value("CreditLimit.Value", MatchComparison.GreaterThan, 1m)), Is.EqualTo("\"CreditLimit\" gt 1"));
            Assert.That(await FilterOf(Value("Name.Value", MatchComparison.Equal, null)), Is.EqualTo("\"Name\" eq null"));
            Assert.That(await FilterOf(Value("Name.Value", MatchComparison.NotEqual, null)), Is.EqualTo("\"Name\" ne null"));
            Assert.That(await FilterOf(Value("LastModified.Value", MatchComparison.GreaterThanOrEqual, new DateTime(2026, 3, 4, 5, 6, 7))),
                Is.EqualTo("\"LastModified\" ge 2026-03-04T05:06:07Z"));
            Assert.That(await FilterOf(Value("OpenTime.Value", MatchComparison.Equal, new TimeOnly(9, 30))), Is.EqualTo("\"OpenTime\" eq 09:30:00"));
            Assert.That(await FilterOf(Value("Region.Value", MatchComparison.In, new List<string> { "R1", "R2" })),
                Is.EqualTo("(\"RegionCode\" eq 'R1') or (\"RegionCode\" eq 'R2')"));
            Assert.That(await FilterOf(Value("Region.Value", MatchComparison.NotIn, new List<string> { "R1", "R2" })),
                Is.EqualTo("(\"RegionCode\" ne null) and ((\"RegionCode\" eq null) or not ((\"RegionCode\" eq 'R1') or (\"RegionCode\" eq 'R2')))"));
            //contains の _ は実物ではワイルドカードなので \ で文字にする
            Assert.That(await FilterOf(Value("Name.Value", MatchComparison.Like, "O'Ne_il")), Is.EqualTo("contains(\"Name\",'O''Ne\\_il')"));

            var or = new MultiMatchCondition { IsOrMatch = true };
            or.Children.Add(Value("Name.Value", MatchComparison.Equal, "A"));
            or.Children.Add(Value("Name.Value", MatchComparison.Equal, "B"));
            var not = new MultiMatchCondition { IsNot = true };
            not.Children.Add(Value("CreditLimit.Value", MatchComparison.Equal, 0m));
            Assert.That(await FilterOf(MultiMatchCondition.And(or, not)), Is.EqualTo("((\"Name\" eq 'A') or (\"Name\" eq 'B')) and ((\"CreditLimit\" ne null) and (\"CreditLimit\" ne 0))"));
        }

        [Test]
        public async Task 空のInは要求を送らずに0行()
        {
            var result = await _h.IO.GetListAsync(new SearchCondition("Customer") { Condition = Value("Region.Value", MatchComparison.In, new List<string>()) }, 0);
            Assert.That(result.Items, Is.Empty);
            Assert.That(_h.Fake.DataRequests, Is.Empty);
        }

        [Test]
        public async Task 詳細はキーの条件で読む()
        {
            _h.Fake.Rows["Customer"] = new() { FileMakerHarness.CustomerRow("O'B", "Quote") };

            var result = await _h.IO.GetListAsync(new SearchCondition("Customer") { Condition = Value("Id.Value", MatchComparison.Equal, "O'B") }, 0);

            Assert.That(((TextFieldData)result.Items.Single().Fields["Name"]).Value, Is.EqualTo("Quote"));
            Assert.That(_h.ListRequests("Customer").Single().Query("$filter"), Is.EqualTo("\"CustomerID\" eq 'O''B'"));
        }

        [Test]
        public async Task 結合先の値はURLに収まる分ずつ読み同じ値は最初の行()
        {
            //値 1 つが URL で 140 バイトほど。120 個は 1 回に入らない
            static string Code(int i) => "R" + i + new string('r', 100);
            _h.Fake.Rows["Customer"] = Enumerable.Range(0, 120).Select(i => FileMakerHarness.CustomerRow($"C{i}", "x", Code(i))).Append(FileMakerHarness.CustomerRow("CN", "no region")).ToList();
            _h.Fake.Rows["Region"] = Enumerable.Range(0, 120).Select(i => new JsonObject { ["RegionCode"] = Code(i), ["RegionName"] = $"name{i}" })
                .Append(new JsonObject { ["RegionCode"] = Code(0), ["RegionName"] = "duplicate" }).ToList();

            var result = await _h.IO.GetListAsync(new SearchCondition("Customer"), 0);

            var regionReads = _h.Fake.ReadRequests.Where(e => e.Table == "Region").ToList();
            Assert.That(regionReads, Has.Count.InRange(3, 4));
            Assert.That(regionReads.Select(e => new Uri(e.Url).PathAndQuery.Length), Is.All.LessThanOrEqualTo(8176));
            //本体の既定の並び (Id の降順) は FileMaker が返した順のまま
            var byId = result.Items.ToDictionary(e => ((IdFieldData)e.Fields["Id"]).Value!, e => e);
            Assert.That(((LinkFieldData)byId["C0"].Fields["Region"]).DisplayText, Is.EqualTo("name0"));
            Assert.That(((LinkFieldData)byId["C119"].Fields["Region"]).DisplayText, Is.EqualTo("name119"));
            Assert.That(byId["CN"].Fields.TryGetValue("Region", out var none) ? ((LinkFieldData)none).DisplayText : null, Is.Null.Or.Empty);
            Assert.That(regionReads.Sum(e => e.Query("$filter")!.Split(" or ").Length), Is.EqualTo(120));
        }

        [Test]
        public async Task 二段の結合は親の結合を先に読む()
        {
            _h.Fake.Rows["Customer"] = new()
            {
                FileMakerHarness.CustomerRow("C1", "A", "R1"),
                FileMakerHarness.CustomerRow("C2", "B", "R2"),
                FileMakerHarness.CustomerRow("C3", "C"),
            };
            _h.Fake.Rows["Region"] = new()
            {
                new JsonObject { ["RegionCode"] = "R1", ["RegionName"] = "East", ["CountryID"] = "81" },
                new JsonObject { ["RegionCode"] = "R2", ["RegionName"] = "West", ["CountryID"] = null },
            };
            _h.Fake.Rows["Country"] = new() { new JsonObject { ["CountryID"] = 81, ["CountryName"] = "Japan" } };

            var result = await _h.IO.GetListAsync(new SearchCondition("CustomerWithCountry"), 0);

            var reads = _h.Fake.ReadRequests;
            Assert.That(reads.Select(e => e.Table), Is.EqualTo(new[] { "Customer", "Region", "Country" }));
            Assert.That(reads[1].Query("$filter"), Is.EqualTo("(\"RegionCode\" eq 'R1') or (\"RegionCode\" eq 'R2')"));
            //文字の CountryID を数字の CountryID に当てる (本体は結合の片側に CAST を付ける)
            Assert.That(reads[2].Query("$filter"), Is.EqualTo("\"CountryID\" eq 81"));

            var byId = result.Items.ToDictionary(e => ((IdFieldData)e.Fields["Id"]).Value!, e => e.Fields);
            Assert.That(((LinkFieldData)byId["C1"]["Region"]).DisplayText, Is.EqualTo("East"));
            var country = (LinkFieldData)byId["C1"]["Region.Country"];
            Assert.That(country.Value, Is.EqualTo("81"));
            Assert.That(country.DisplayText, Is.EqualTo("Japan"));
            Assert.That(byId["C2"].TryGetValue("Region.Country", out var none) ? ((LinkFieldData)none).DisplayText : null, Is.Null.Or.Empty);
            Assert.That(byId["C3"].TryGetValue("Region", out var noRegion) ? ((LinkFieldData)noRegion).DisplayText : null, Is.Null.Or.Empty);
        }

        // ---------------------------------------------------------------- 別の表を読んで値を集める条件・集計

        //リンク越しの項目 (結合先の列) を検索に使うにはモジュールにその項目が要る (本体の決まり)
        void AddRegionName() => _h.Design.Modules.Find("Customer")!.Fields.Add(new Codeer.LowCode.Blazor.Repository.Design.TextFieldDesign { Name = "Region.Name", DbColumn = "RegionName" });

        [Test]
        public async Task 結合先の列の条件は結合先を読んで値を集めてから主表を読む()
        {
            _h.Fake.Rows["Region"] = new() { new JsonObject { ["RegionCode"] = "R1", ["RegionName"] = "East" }, new JsonObject { ["RegionCode"] = "R2", ["RegionName"] = "Eastern" } };
            _h.Fake.Rows["Customer"] = new() { FileMakerHarness.CustomerRow("C1", "A", "R1"), FileMakerHarness.CustomerRow("C2", "B", "R2") };
            AddRegionName();

            await _h.IO.GetListAsync(new SearchCondition("Customer") { Condition = Value("Region.Name.Value", MatchComparison.Like, "East") }, 0);

            var reads = _h.Fake.ReadRequests;
            Assert.That(reads[0].Table, Is.EqualTo("Region"));
            Assert.That(reads[0].Query("$filter"), Is.EqualTo("contains(\"RegionName\",'East')"));
            Assert.That(reads[0].Query("$select"), Is.EqualTo("\"RegionCode\""));
            Assert.That(reads[1].Table, Is.EqualTo("Customer"));
            Assert.That(reads[1].Query("$filter"), Is.EqualTo("(\"RegionCode\" eq 'R1') or (\"RegionCode\" eq 'R2')"));
        }

        [Test]
        public async Task 集めた値がURLに収まらないと要求を分けキーで重ねを除く()
        {
            //モックの代わりの Fake は条件で絞らない (どの要求にも全部の行を返す)。分けた要求の結果をキーで重ねずにまとめることを見る。
            //値 1 つが URL で 140 バイトほどなので、120 個 (17,000 バイトほど) は 1 回に入らない
            static string Code(int i) => "R" + i.ToString("000") + new string('r', 100);
            _h.Fake.Rows["Region"] = Enumerable.Range(0, 120).Select(i => new JsonObject { ["RegionCode"] = Code(i), ["RegionName"] = "x" }).ToList();
            _h.Fake.Rows["Customer"] = Enumerable.Range(0, 120).Select(i => FileMakerHarness.CustomerRow($"C{i}", "x", Code(i))).ToList();
            AddRegionName();

            var result = await _h.IO.GetListAsync(new SearchCondition("Customer") { Condition = Value("Region.Name.Value", MatchComparison.Like, "x") }, 0);

            var customerReads = _h.Fake.ReadRequests.Where(e => e.Table == "Customer" && e.Query("$filter") != null).ToList();
            Assert.That(customerReads, Has.Count.InRange(3, 4));
            //どの要求も URL (パス + 問い合わせ) が実物の上限 8,176 バイト以内
            Assert.That(customerReads.Select(e => new Uri(e.Url).PathAndQuery.Length), Is.All.LessThanOrEqualTo(8176));
            //値は全部どれか 1 つの要求に入っている
            var written = customerReads.SelectMany(e => e.Query("$filter")!.Split(" or ")).Select(e => e.Trim('(', ')')).ToList();
            Assert.That(written, Is.EquivalentTo(Enumerable.Range(0, 120).Select(i => $"\"RegionCode\" eq '{Code(i)}'")));
            //分けて読むときは並び・ページを FileMaker に頼まない
            Assert.That(customerReads.Select(e => e.Query("$orderby") ?? e.Query("$top")), Is.All.Null);
            Assert.That(result.Items.Select(e => ((IdFieldData)e.Fields["Id"]).Value), Is.Unique);
            Assert.That(result.Items, Has.Count.EqualTo(120));
        }

        [Test]
        public async Task 集計の応答の数値は文字でも数値でも読み空の軸もグループにする()
        {
            _h.Fake.Rows["Region"] = new() { new JsonObject { ["RegionCode"] = "R1", ["RegionName"] = "East" } };
            _h.Fake.Override(e => e.Table == "Customer" && e.Query("$apply") != null, _ => FakeFileMaker.Status(HttpStatusCode.OK, new JsonObject
            {
                ["value"] = new JsonArray
                {
                    new JsonObject { ["RegionCode"] = "R1", ["clb_n"] = "3", ["clb_m0"] = "12.5" },
                    new JsonObject { ["RegionCode"] = null, ["clb_n"] = 2, ["clb_m0"] = null },
                },
            }.ToJsonString()));
            var condition = new AggregateCondition("Customer");
            condition.Groups.Add(new ValueGroup { Variable = "Region.Value" });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Count });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Sum, Variable = "CreditLimit.Value" });

            var result = await _h.IO.AggregateAsync(condition);

            var apply = _h.Fake.ReadRequests.Single(e => e.Query("$apply") != null);
            Assert.That(apply.Query("$apply"), Is.EqualTo("groupby((\"RegionCode\"),aggregate(\"CustomerID\" with countdistinct as clb_n,\"CreditLimit\" with sum as clb_m0))"));
            //集計の結果は 1 回の応答に 10,000 グループまでなので、軸で並べてページで読む
            Assert.That(apply.QueryKeys(), Is.EqualTo(new[] { "$apply", "$orderby", "$top", "$skip" }));
            Assert.That((apply.Query("$orderby"), apply.Query("$top"), apply.Query("$skip")), Is.EqualTo(("\"RegionCode\"", "10000", "0")));
            var rows = result.Rows.ToDictionary(e => e.Key(0) as string ?? "(null)");
            Assert.That(rows["R1"].Number(0), Is.EqualTo(3));
            Assert.That(rows["R1"].Number(1), Is.EqualTo(12.5m));
            Assert.That(rows["R1"].Keys[0].DisplayText, Is.EqualTo("East"));
            Assert.That(rows["(null)"].Number(0), Is.EqualTo(2));
            Assert.That(rows["(null)"].Value(1), Is.Null);
            Assert.That(result.TotalCount, Is.EqualTo(5));
        }

        [Test]
        public async Task 軸なしの集計は応答が空でも1行()
        {
            _h.Fake.Override(e => e.Query("$apply") != null, _ => FakeFileMaker.Status(HttpStatusCode.OK, "{\"value\":[]}"));
            var condition = new AggregateCondition("Customer");
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Count });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Max, Variable = "StartDate.Value" });

            var result = await _h.IO.AggregateAsync(condition);

            Assert.That(result.Rows.Single().Number(0), Is.EqualTo(0));
            Assert.That(result.Rows.Single().Value(1), Is.Null);
        }

        [Test]
        public void 集計の値が数値として読めなければFileMakerException()
        {
            _h.Fake.Override(e => e.Query("$apply") != null, _ => FakeFileMaker.Status(HttpStatusCode.OK, "{\"value\":[{\"clb_n\":\"many\"}]}"));
            var condition = new AggregateCondition("Customer");
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Count });

            Assert.That(async () => await _h.IO.AggregateAsync(condition), Throws.InstanceOf<FileMakerException>().With.Message.Contains("clb_n"));
        }

        [Test]
        public async Task 複合キーの表の集計は行を読んでメモリで集計する()
        {
            _h.Fake.Rows["OrderLine"] = new()
            {
                new JsonObject { ["OrderID"] = 1, ["LineNo"] = 1, ["Product"] = "A" },
                new JsonObject { ["OrderID"] = 1, ["LineNo"] = 2, ["Product"] = "B" },
                new JsonObject { ["OrderID"] = 2, ["LineNo"] = 1, ["Product"] = "A" },
            };
            var condition = new AggregateCondition("OrderLine");
            condition.Groups.Add(new ValueGroup { Variable = "Product.Value" });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Count });

            var result = await _h.IO.AggregateAsync(condition);

            Assert.That(_h.Fake.ReadRequests.Where(e => e.Query("$apply") != null), Is.Empty);
            Assert.That(result.Rows.ToDictionary(e => (string)e.Key(0)!, e => e.Number(0)), Is.EquivalentTo(new Dictionary<string, decimal?> { ["A"] = 2, ["B"] = 1 }));
        }

        [Test]
        public async Task 主キーの無い表はROWIDがId()
        {
            _h.Fake.Rows["Log"] = new() { new JsonObject { ["ROWID"] = 5, ["Message"] = "hello" } };

            var result = await _h.IO.GetListAsync(new SearchCondition("Log"), 0);

            Assert.That(((IdFieldData)result.Items.Single().Fields["Id"]).Value, Is.EqualTo("5"));
            Assert.That(_h.ListRequests("Log").Single().Query("$select"), Is.EqualTo("\"ROWID\",\"Message\""));
        }

        // ---------------------------------------------------------------- 論理削除

        [Test]
        public async Task 論理削除の一覧は削除済みを除く()
        {
            await _h.IO.GetListAsync(new SearchCondition("CustomerSoft"), 0);
            Assert.That(_h.ListRequests("Customer").Single().Query("$filter"), Is.EqualTo("((\"Deleted\" ne null) and (\"Deleted\" ne 1)) or (\"Deleted\" eq null)"));
        }

        [Test]
        public async Task 論理削除は条件つきのPATCH1回で書く()
        {
            _h.Fake.Rows["Customer"] = new() { FileMakerHarness.CustomerRow("C5", "x") };

            var results = await _h.IO.SubmitWithTransactionAsync(new()
            {
                new ModuleSubmitData { ModuleName = "CustomerSoft", Delete = new() { new ModuleDeleteInfo { ModuleName = "CustomerSoft", Id = "C5" } } },
            });

            Assert.That(results.Single().ExceptionMessage, Is.Empty);
            //先に件数を数えない。キーと「削除済みでない」の条件を $filter に書いた PATCH {表} だけ
            var patch = _h.Fake.DataRequests.Single();
            Assert.That(patch.Method, Is.EqualTo(HttpMethod.Patch));
            Assert.That(patch.Path, Is.EqualTo(FakeFileMaker.DatabasePath + "/Customer"));
            Assert.That(patch.Query("$filter"), Is.EqualTo("(\"CustomerID\" eq 'C5') and (((\"Deleted\" ne null) and (\"Deleted\" ne 1)) or (\"Deleted\" eq null))"));
            Assert.That(patch.Header("If-Match"), Is.Null);
            Assert.That(patch.Body, Is.EqualTo("""{"Deleted":"1"}"""));
        }

        [Test]
        public async Task 論理削除済みの行の論理削除は0件で失敗()
        {
            _h.Fake.AffectedRows = 0;

            var results = await _h.IO.SubmitWithTransactionAsync(new()
            {
                new ModuleSubmitData { ModuleName = "CustomerSoft", Delete = new() { new ModuleDeleteInfo { ModuleName = "CustomerSoft", Id = "C5" } } },
            });

            Assert.That(results.Single().ExceptionMessage, Is.Not.Empty);
            //最初に送るのは条件つきの PATCH 1 回だけ (0 件 = 削除済みの行は書かれていない)
            Assert.That(_h.Fake.DataRequests[0].Method, Is.EqualTo(HttpMethod.Patch));
            Assert.That(_h.Fake.WriteRequests.Single().IsFilteredWrite, Is.True);
        }

        // ---------------------------------------------------------------- 追加

        [Test]
        public async Task 追加はPOSTで採番されたキーを返す()
        {
            _h.Fake.Override(e => e.Method == HttpMethod.Post, r =>
            {
                var row = r.Json!.AsObject();
                row["CustomerID"] = "C-100";
                row["Total"] = 0;
                return FakeFileMaker.Status(HttpStatusCode.Created, row.ToJsonString());
            });
            var tempId = IdFieldData.NewId();
            var add = new ModuleData { Name = "Customer" };
            add.Fields["Id"] = tempId;
            add.Fields["Name"] = new TextFieldData { Value = "New" };
            add.Fields["CreditLimit"] = new NumberFieldData { Value = 12.5m };
            add.Fields["IsActive"] = new BooleanFieldData { Value = true };
            add.Fields["StartDate"] = new DateFieldData { Value = new DateOnly(2026, 3, 4) };
            add.Fields["OpenTime"] = new TimeFieldData { Value = new TimeOnly(9, 30) };
            add.Fields["LastModified"] = new DateTimeFieldData { Value = new DateTime(2026, 3, 4, 5, 6, 7) };
            add.Fields["Region"] = new LinkFieldData { Value = "R1" };

            var results = await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "Customer", Id = tempId.Value!, Add = new() { add } } });

            Assert.That(results.Single().ExceptionMessage, Is.Empty);
            Assert.That(results.Single().DestinationId, Is.EqualTo("C-100"));

            var post = _h.Fake.WriteRequests.Single();
            Assert.That(post.Method, Is.EqualTo(HttpMethod.Post));
            Assert.That(post.Url, Is.EqualTo(FakeFileMaker.DatabaseUrl + "/Customer"));
            Assert.That(post.Header("Prefer"), Is.EqualTo("return=representation"));
            //数字は文字で送り、IEEE754Compatible=true で文字の数と伝える (JSON の数にすると実物は 6 桁に丸める)
            Assert.That(post.Header("Content-Type"), Is.EqualTo("application/json; IEEE754Compatible=true"));
            var body = post.Json!.AsObject();
            Assert.That(body.Select(e => e.Key), Is.EquivalentTo(new[] { "Name", "CreditLimit", "IsActive", "StartDate", "OpenTime", "LastModified", "RegionCode" }));
            Assert.That(body["Name"]!.GetValue<string>(), Is.EqualTo("New"));
            Assert.That(body["CreditLimit"]!.GetValue<string>(), Is.EqualTo("12.5"));
            Assert.That(body["IsActive"]!.GetValue<string>(), Is.EqualTo("1"));
            Assert.That(body["StartDate"]!.GetValue<string>(), Is.EqualTo("2026-03-04"));
            Assert.That(body["OpenTime"]!.GetValue<string>(), Is.EqualTo("09:30:00"));
            //壁時計の値に Z を付ける (UTC に変換しない)
            Assert.That(body["LastModified"]!.GetValue<string>(), Is.EqualTo("2026-03-04T05:06:07Z"));
            Assert.That(body["RegionCode"]!.GetValue<string>(), Is.EqualTo("R1"));
        }

        [Test]
        public async Task 追加でキーが返らなければ結果不明()
        {
            _h.Fake.Override(e => e.Method == HttpMethod.Post, _ => FakeFileMaker.Status(HttpStatusCode.Created, """{"Name":"New"}"""));
            var add = new ModuleData { Name = "Customer" };
            add.Fields["Name"] = new TextFieldData { Value = "New" };

            var results = await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "Customer", Add = new() { add } } });

            Assert.That(results.Single().ExceptionMessage, Does.Contain("did not return its key"));
        }

        [Test]
        public async Task 追加の失敗は結果のExceptionMessageになる()
        {
            _h.Fake.Override(e => e.Method == HttpMethod.Post, _ => FakeFileMaker.Error(HttpStatusCode.BadRequest, "504", "Field value does not meet validation."));
            var add = new ModuleData { Name = "Customer" };
            add.Fields["Name"] = new TextFieldData { Value = "New" };

            var results = await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "Customer", Add = new() { add } } });

            Assert.That(results.Single().ExceptionMessage, Does.Contain("Field value does not meet validation."));
            Assert.That(_h.Fake.WriteRequests, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task 読み取り専用の列は追加でnullなら送らず値があればエラー()
        {
            var add = new ModuleData { Name = "CustomerCalc" };
            add.Fields["Name"] = new TextFieldData { Value = "New" };
            add.Fields["Total"] = new NumberFieldData { Value = null };
            var results = await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "CustomerCalc", Add = new() { add } } });
            Assert.That(results.Single().ExceptionMessage, Is.Empty);
            Assert.That(_h.Fake.WriteRequests.Single().Body, Is.EqualTo("""{"Name":"New"}"""));

            _h.Fake.Requests.Clear();
            add.Fields["Total"] = new NumberFieldData { Value = 5 };
            results = await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "CustomerCalc", Add = new() { add } } });
            Assert.That(results.Single().ExceptionMessage, Does.Contain("read-only"));
            Assert.That(_h.Fake.WriteRequests, Is.Empty);
        }

        [Test]
        public async Task 一括追加は1件ずつPOSTし途中で失敗したら書き込み済みのレコードが結果に載る()
        {
            var threshold = ModuleDataIO.BulkAddThreshold;
            ModuleDataIO.BulkAddThreshold = 1;
            try
            {
                //2 件目で失敗
                _h.Fake.Override(e => e.Method == HttpMethod.Post && e.Body.Contains("\"B\""), _ => FakeFileMaker.Error(HttpStatusCode.BadRequest, "504", "Validation failed."));
                var adds = new[] { "A", "B", "C" }.Select(name =>
                {
                    var data = new ModuleData { Name = "Customer" };
                    data.Fields["Name"] = new TextFieldData { Value = name };
                    return data;
                }).ToList();

                var results = await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "Customer", Add = adds, NoTemporaryIdResolution = true } });

                Assert.That(results.Single().ExceptionMessage, Does.Contain("Validation failed."));
                //FileMaker への書き込みは取り消されない。作成済みの 1 件は本体が結果に載せる (利用者向けの文言はホストが作る)
                Assert.That(results.Single().UnrevertedRecords.Select(e => (e.ModuleName, e.Kind)), Is.EqualTo(new[] { ("Customer", ChangedRecordKind.Add) }));
                //失敗したところで止める
                Assert.That(_h.Fake.WriteRequests.Select(e => e.Json!["Name"]!.GetValue<string>()), Is.EqualTo(new[] { "A", "B" }));
            }
            finally
            {
                ModuleDataIO.BulkAddThreshold = threshold;
            }
        }

        [Test]
        public async Task 一括追加は全部作れれば件数を返す()
        {
            var threshold = ModuleDataIO.BulkAddThreshold;
            ModuleDataIO.BulkAddThreshold = 1;
            try
            {
                var adds = new[] { "A", "B" }.Select(name =>
                {
                    var data = new ModuleData { Name = "Customer" };
                    data.Fields["Name"] = new TextFieldData { Value = name };
                    data.Fields["CreditLimit"] = new NumberFieldData { Value = 1 };
                    return data;
                }).ToList();

                var results = await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "Customer", Add = adds, NoTemporaryIdResolution = true } });

                Assert.That(results.Single().ExceptionMessage, Is.Empty);
                Assert.That(_h.Fake.WriteRequests.Select(e => e.Body), Is.EqualTo(new[] { """{"Name":"A","CreditLimit":"1"}""", """{"Name":"B","CreditLimit":"1"}""" }));
            }
            finally
            {
                ModuleDataIO.BulkAddThreshold = threshold;
            }
        }

        // ---------------------------------------------------------------- 更新・削除

        [Test]
        public async Task 更新はPATCHで変えた項目だけを送る()
        {
            var update = new ModuleData { Name = "Customer" };
            update.Fields["Id"] = new IdFieldData { Value = "O'B" };
            update.Fields["Name"] = new TextFieldData { Value = null };
            update.Fields["CreditLimit"] = new NumberFieldData { Value = 0 };

            var results = await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "Customer", Id = "O'B", Update = new() { update } } });

            Assert.That(results.Single().ExceptionMessage, Is.Empty);
            var patch = _h.Fake.DataRequests.Single();
            Assert.That(patch.Method, Is.EqualTo(HttpMethod.Patch));
            Assert.That(patch.Path, Is.EqualTo(FakeFileMaker.DatabasePath + "/Customer('O''B')"));
            Assert.That(patch.Url, Is.EqualTo(FakeFileMaker.DatabaseUrl + "/Customer('O''B')"));
            Assert.That(patch.Body, Is.EqualTo("""{"Name":null,"CreditLimit":"0"}"""));
            //無いキーへの PATCH で行が作られないように
            Assert.That(patch.Header("If-Match"), Is.EqualTo("*"));
        }

        [Test]
        public async Task 数字のキーの行はキーを引用符なしで書く()
        {
            var update = new ModuleData { Name = "Log" };
            update.Fields["Id"] = new IdFieldData { Value = "5" };
            update.Fields["Message"] = new TextFieldData { Value = "x" };
            var results = await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "Log", Id = "5", Update = new() { update } } });

            Assert.That(results.Single().ExceptionMessage, Is.Empty);
            Assert.That(_h.Fake.WriteRequests.Single().Path, Is.EqualTo(FakeFileMaker.DatabasePath + "/Log(5)"));
        }

        [Test]
        public async Task 読み取り専用の列の更新はエラー()
        {
            var update = new ModuleData { Name = "CustomerCalc" };
            update.Fields["Id"] = new IdFieldData { Value = "C5" };
            update.Fields["Total"] = new NumberFieldData { Value = 1 };
            var results = await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "CustomerCalc", Id = "C5", Update = new() { update } } });

            Assert.That(results.Single().ExceptionMessage, Does.Contain("read-only"));
            Assert.That(_h.Fake.WriteRequests, Is.Empty);
        }

        [Test]
        public async Task 複合キーの表は書き込めない()
        {
            var update = new ModuleData { Name = "OrderLine" };
            update.Fields["Id"] = new IdFieldData { Value = "1" };
            update.Fields["Product"] = new TextFieldData { Value = "x" };
            var results = await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "OrderLine", Id = "1", Update = new() { update } } });

            Assert.That(results.Single().ExceptionMessage, Does.Contain("composite key"));
            Assert.That(_h.Fake.WriteRequests, Is.Empty);
        }

        [Test]
        public async Task 無い行の更新は結果のExceptionMessageになる()
        {
            _h.Fake.Override(e => e.Method == HttpMethod.Patch, _ => FakeFileMaker.Error(HttpStatusCode.NotFound, "101", "Record is missing"));
            var update = new ModuleData { Name = "Customer" };
            update.Fields["Id"] = new IdFieldData { Value = "C9" };
            update.Fields["Name"] = new TextFieldData { Value = "X" };

            var results = await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "Customer", Id = "C9", Update = new() { update } } });

            Assert.That(results.Single().ExceptionMessage, Is.Not.Empty);
            Assert.That(_h.Fake.WriteRequests, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task 削除はDELETE()
        {
            var results = await _h.IO.SubmitWithTransactionAsync(new()
            {
                new ModuleSubmitData { ModuleName = "Customer", Delete = new() { new ModuleDeleteInfo { ModuleName = "Customer", Id = "C5" } } },
            });

            Assert.That(results.Single().ExceptionMessage, Is.Empty);
            var delete = _h.Fake.DataRequests.Single();
            Assert.That(delete.Method, Is.EqualTo(HttpMethod.Delete));
            Assert.That(delete.Path, Is.EqualTo(FakeFileMaker.DatabasePath + "/Customer('C5')"));
            Assert.That(delete.Header("If-Match"), Is.Null);
        }

        static ModuleData LockedUpdate()
        {
            var update = new ModuleData { Name = "CustomerLocked" };
            update.Fields["Id"] = new IdFieldData { Value = "C5" };
            update.Fields["Name"] = new TextFieldData { Value = "X" };
            update.Fields[SystemFieldNames.OptimisticLocking] = new OptimisticLockingFieldData { Value = MultiTypeValue.Create(new DateTime(2026, 3, 4, 5, 6, 7)) };
            return update;
        }

        [Test]
        public async Task 楽観ロックつきの更新は版が古ければ0件で失敗する()
        {
            _h.Fake.Rows["Customer"] = new() { FileMakerHarness.CustomerRow("C5", "x") };
            //版の条件つきの PATCH は 0 件、キーだけの件数は 1 件 (= 別の更新が入った)
            _h.Fake.AffectedRows = 0;

            var results = await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "CustomerLocked", Id = "C5", Update = new() { LockedUpdate() } } });

            Assert.That(results.Single().ExceptionMessage, Is.Not.Empty);
            var data = _h.Fake.DataRequests;
            //最初に送るのは条件つきの PATCH (先に件数を数えない)
            Assert.That(data[0].Method, Is.EqualTo(HttpMethod.Patch));
            Assert.That(data[0].Path, Is.EqualTo(FakeFileMaker.DatabasePath + "/Customer"));
            Assert.That(data[0].Query("$filter"), Is.EqualTo("(\"CustomerID\" eq 'C5') and (\"LastModified\" eq 2026-03-04T05:06:07Z)"));
            Assert.That(data[0].Header("If-Match"), Is.Null);
            Assert.That(_h.Fake.WriteRequests, Has.Count.EqualTo(1));
            //本体が失敗の理由を確かめる件数 (キーだけ)
            Assert.That(_h.Fake.ReadRequests.Single().Query("$filter"), Is.EqualTo("\"CustomerID\" eq 'C5'"));
        }

        [Test]
        public async Task 楽観ロックつきの更新は条件つきのPATCH1回で書く()
        {
            _h.Fake.Rows["Customer"] = new() { FileMakerHarness.CustomerRow("C5", "x") };

            var results = await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "CustomerLocked", Id = "C5", Update = new() { LockedUpdate() } } });

            Assert.That(results.Single().ExceptionMessage, Is.Empty);
            //$count を送らず、キーと版を $filter に書いた PATCH {表} だけ。If-Match は付けない (実物は条件つきの PATCH の If-Match を見ない)
            var patch = _h.Fake.DataRequests.Single();
            Assert.That(patch.Method, Is.EqualTo(HttpMethod.Patch));
            Assert.That(patch.Path, Is.EqualTo(FakeFileMaker.DatabasePath + "/Customer"));
            Assert.That(patch.QueryKeys(), Is.EqualTo(new[] { "$filter" }));
            Assert.That(patch.Query("$filter"), Is.EqualTo("(\"CustomerID\" eq 'C5') and (\"LastModified\" eq 2026-03-04T05:06:07Z)"));
            Assert.That(patch.Header("If-Match"), Is.Null);
            Assert.That(patch.Body, Is.EqualTo("""{"Name":"X"}"""));
        }

        // ---------------------------------------------------------------- 振り分け

        [Test]
        public void FileMakerのデータソースはコネクターを返しDBの種別と接続文字列を返さない()
        {
            Assert.That(_h.Accessor.GetConnector("FM"), Is.SameAs(_h.Connector));
            Assert.That(_h.Connector.DataSourceName, Is.EqualTo("FM"));
            Assert.That(_h.Accessor.GetConnector("Main"), Is.Null);
            //SQL のデータソースではない (設定に同じ名前のデータソースがあっても返さない)
            Assert.That(_h.Accessor.GetDataSource("FM"), Is.Null);
        }

        [Test]
        public async Task 表の定義はmetadataを1回だけ読む()
        {
            var tables = (await _h.Connector.GetTableDefinitionsAsync())!;
            Assert.That(tables.Select(e => e.Name), Is.EqualTo(new[] { "Customer", "Region", "Country", "Log", "OrderLine" }));
            var customer = (await _h.Connector.GetTableDefinitionAsync("Customer"))!;
            Assert.That(customer.Columns.Select(e => e.Name), Does.Contain("顧客 名").And.Contain("Photo"));
            Assert.That(customer.Columns.All(e => e.IsNullable), Is.True);
            Assert.That(_h.Fake.Requests.Count(e => e.IsMetadata), Is.EqualTo(1));
        }

        [Test]
        public void SQLの直接実行とGetConnectionは例外()
        {
            //コネクターのデータソースへの SQL・コマンドは DbAccessor が断る (ストアドプロシージャは本体が ExecuteSqlField から CallProcedureAsync へ流す。MockScriptTest)
            Assert.That(async () => await _h.Accessor.ExecuteSqlCommandAsync("FM", new DbSqlCommand { CommandText = "select 1" }), Throws.InstanceOf<LowCodeException>());
            Assert.That(() => _h.Accessor.GetConnection("FM"), Throws.InstanceOf<LowCodeException>());
            Assert.That(async () => await _h.Accessor.ExecuteAsync("FM", "truncate table \"Customer\"", new()), Throws.InstanceOf<LowCodeException>());
            Assert.That(async () => await _h.Accessor.QueryAsync("FM", "select * from \"Customer\"", new()), Throws.InstanceOf<LowCodeException>());
            Assert.That(async () => await _h.Accessor.InsertAsync("FM", "insert into \"Customer\"(\"Name\") values(@p0)", new()), Throws.InstanceOf<LowCodeException>());
            Assert.That(_h.Fake.Requests, Is.Empty);
        }

        [Test]
        public async Task 保存した定義のファイルから答える()
        {
            var directory = Path.Combine(Path.GetTempPath(), "fm-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                await FileMakerMetadataFile.UpdateAsync(_h.Connection, directory);
                _h.Fake.Requests.Clear();
                var connector = new FileMakerConnector(_h.Connection, FileMakerMetadataFile.FromProject(directory));
                var customer = (await connector.GetTableDefinitionAsync("Customer"))!;
                Assert.That(customer.Columns.Select(e => e.Name), Does.Contain("CreditLimit"));
                Assert.That(async () => await connector.GetTableDefinitionAsync("Nothing"), Throws.InstanceOf<FileMakerException>().With.Message.Contains("Update the FileMaker metadata"));
                Assert.That(_h.Fake.Requests, Is.Empty);
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        // ---------------------------------------------------------------- 読んだ値の解釈

        static object? ReadValue(FileMakerColumnKind kind, string json)
        {
            using var document = System.Text.Json.JsonDocument.Parse(json);
            return FileMakerConnector.ConvertResult("T", new FileMakerColumnDefinition { Name = "F", Kind = kind }, document.RootElement);
        }

        [Test]
        public void 決まった書式の値を読む()
        {
            Assert.That(ReadValue(FileMakerColumnKind.Number, "1234.5"), Is.EqualTo(1234.5m));
            Assert.That(ReadValue(FileMakerColumnKind.Number, "\"-1234.5\""), Is.EqualTo(-1234.5m));
            Assert.That(ReadValue(FileMakerColumnKind.Number, "\"1.5E+3\""), Is.EqualTo(1500m));
            Assert.That(ReadValue(FileMakerColumnKind.Date, "\"2026-01-02\""), Is.EqualTo(new DateOnly(2026, 1, 2)));
            Assert.That(ReadValue(FileMakerColumnKind.Time, "\"09:05:07\""), Is.EqualTo(new TimeOnly(9, 5, 7)));
            Assert.That(ReadValue(FileMakerColumnKind.Time, "\"09:05:07.1234567\""), Is.EqualTo(new TimeOnly(9, 5, 7).Add(TimeSpan.FromTicks(1234567))));
            Assert.That(ReadValue(FileMakerColumnKind.DateTime, "\"2026-03-04T05:06:07Z\""), Is.EqualTo(new DateTime(2026, 3, 4, 5, 6, 7)));
            Assert.That(ReadValue(FileMakerColumnKind.DateTime, "\"2026-03-04T05:06:07\""), Is.EqualTo(new DateTime(2026, 3, 4, 5, 6, 7)));
            //時差は捨てて壁時計の値・小数秒は保つ
            Assert.That(ReadValue(FileMakerColumnKind.DateTime, "\"2026-03-04T05:06:07.25+09:00\""), Is.EqualTo(new DateTime(2026, 3, 4, 5, 6, 7, 250)));
            Assert.That(ReadValue(FileMakerColumnKind.DateTime, "\"2026-03-04T05:06:07.5-05:00\""), Is.EqualTo(new DateTime(2026, 3, 4, 5, 6, 7, 500)));
            Assert.That(ReadValue(FileMakerColumnKind.String, "\"abc\""), Is.EqualTo("abc"));
            //null と空文字は null
            foreach (var kind in Enum.GetValues<FileMakerColumnKind>())
            {
                Assert.That(ReadValue(kind, "null"), Is.Null);
                Assert.That(ReadValue(kind, "\"\""), Is.Null);
            }
        }

        [TestCase("Number", "\"1,234\"")]
        [TestCase("Number", "\" 12\"")]
        [TestCase("Number", "\"12 \"")]
        [TestCase("Number", "\"１２\"")]
        [TestCase("Number", "\"abc\"")]
        [TestCase("Number", "\"1e30\"")]
        [TestCase("Number", "1e30")]
        [TestCase("Number", "true")]
        [TestCase("Date", "\"01/02/2026\"")]
        [TestCase("Date", "\"2026/01/02\"")]
        [TestCase("Date", "\"2026-01-02T00:00:00Z\"")]
        [TestCase("Date", "\"2026-02-30\"")]
        [TestCase("Date", "20260102")]
        [TestCase("Time", "\"9:30 PM\"")]
        [TestCase("Time", "\"25:00:00\"")]
        [TestCase("Time", "\"09:30\"")]
        [TestCase("Time", "\"09:30:00.12345678\"")]
        [TestCase("DateTime", "\"01/02/2026 03:04:05\"")]
        [TestCase("DateTime", "\"2026-03-04 05:06:07\"")]
        [TestCase("DateTime", "\"2026-03-04\"")]
        [TestCase("DateTime", "\"2026-03-04T05:06:07+0900\"")]
        [TestCase("String", "{\"a\":1}")]
        [TestCase("String", "[1]")]
        public void 決まった書式でない値はFileMakerException(string kind, string json)
        {
            var e = Assert.Throws<FileMakerException>(() => ReadValue(Enum.Parse<FileMakerColumnKind>(kind), json))!;
            Assert.That(e.Message, Does.Contain("table 'T'").And.Contain("field 'F'"));
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.Unknown));
        }

        [Test]
        public void 読めない値のメッセージの値は長ければ切る()
        {
            var e = Assert.Throws<FileMakerException>(() => ReadValue(FileMakerColumnKind.Date, "\"" + new string('x', 500) + "\""))!;
            Assert.That(e.Message, Does.Contain(new string('x', 100) + "...").And.Not.Contain(new string('x', 101)));
        }

        [Test]
        public void 一覧に読めない値があればFileMakerException()
        {
            _h.Fake.Rows["Customer"] = new() { new JsonObject { ["CustomerID"] = "C1", ["Name"] = "A", ["StartDate"] = "01/02/2026" } };

            var e = Assert.ThrowsAsync<FileMakerException>(() => _h.IO.GetListAsync(new SearchCondition("Customer"), 0))!;

            Assert.That(e.Message, Does.Contain("table 'Customer'").And.Contain("field 'StartDate'").And.Contain("01/02/2026"));
        }

        [Test]
        public async Task 小数秒を落とさずに読んで書く()
        {
            _h.Fake.Rows["Customer"] = new() { new JsonObject { ["CustomerID"] = "C1", ["Name"] = "A", ["LastModified"] = "2026-03-04T05:06:07.25Z", ["OpenTime"] = "09:30:00.5" } };
            var row = (await _h.IO.GetListAsync(new SearchCondition("Customer"), 0)).Items.Single();
            Assert.That(((DateTimeFieldData)row.Fields["LastModified"]).Value, Is.EqualTo(new DateTime(2026, 3, 4, 5, 6, 7, 250)));
            Assert.That(((TimeFieldData)row.Fields["OpenTime"]).Value, Is.EqualTo(new TimeOnly(9, 30, 0, 500)));

            var data = new ModuleData { Name = "Customer" };
            data.Fields["Id"] = new IdFieldData { Value = "C1" };
            data.Fields["LastModified"] = new DateTimeFieldData { Value = new DateTime(2026, 3, 4, 5, 6, 7, 125) };
            var results = await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "Customer", Id = "C1", Update = new() { data } } });

            Assert.That(results.Single().ExceptionMessage, Is.Empty);
            Assert.That(_h.Fake.WriteRequests.Single().Json!["LastModified"]!.GetValue<string>(), Is.EqualTo("2026-03-04T05:06:07.125Z"));
        }

        [Test]
        public async Task 楽観ロックは小数秒つきの値で確かめる()
        {
            _h.Fake.Rows["Customer"] = new() { new JsonObject { ["CustomerID"] = "C1", ["Name"] = "A", ["LastModified"] = "2026-03-04T05:06:07.25Z" } };
            var row = (await _h.IO.GetListAsync(new SearchCondition("CustomerLocked"), 0)).Items.Single();
            var data = new ModuleData { Name = "CustomerLocked" };
            data.Fields["Id"] = new IdFieldData { Value = "C1" };
            data.Fields["Name"] = new TextFieldData { Value = "B" };
            data.Fields[SystemFieldNames.OptimisticLocking] = row.Fields[SystemFieldNames.OptimisticLocking];
            _h.Fake.Requests.Clear();

            await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "CustomerLocked", Id = "C1", Update = new() { data } } });

            var check = _h.Fake.WriteRequests.Single();
            Assert.That(check.IsFilteredWrite, Is.True);
            Assert.That(check.Query("$filter"), Does.Contain("\"LastModified\" eq 2026-03-04T05:06:07.25Z"));
        }

        [Test]
        public void 追加で返ったキーが読めなければ結果不明()
        {
            _h.Fake.Override(e => e.Method == HttpMethod.Post, _ => FakeFileMaker.Status(HttpStatusCode.Created, """{"CountryID":"abc","CountryName":"X"}"""));

            var e = Assert.ThrowsAsync<FileMakerException>(() => _h.Connector.InsertAsync(Insert("Country", "CountryID", ("CountryName", "X"))))!;

            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.WriteResultUnknown));
            Assert.That(e.InnerException, Is.InstanceOf<FileMakerException>());
        }

        // ---------------------------------------------------------------- 調査の回答を反映したところ (Docs/05)

        [Test]
        public async Task 主キーの無い表はROWIDをselectに書いて読む()
        {
            _h.Fake.Rows["Log"] = new() { new JsonObject { ["ROWID"] = 5, ["Message"] = "hello" } };
            var result = await _h.Connector.SelectAsync(Select("Log", Equal("ROWID", 5m), "ROWID", "Message"));
            //行は求めた列の順の値
            Assert.That(result.Rows.Single(), Is.EqualTo(new object?[] { 5m, "hello" }));
            Assert.That(result.TotalCount, Is.Null);
            Assert.That(_h.ListRequests("Log").Single().Query("$select"), Is.EqualTo("\"ROWID\",\"Message\""));
            Assert.That(_h.ListRequests("Log").Single().Query("$filter"), Is.EqualTo("\"ROWID\" eq 5"));

            //求めた列だけを $select に書く (列の順は求めた順)
            _h.Fake.Rows["Region"] = new() { new JsonObject { ["RegionCode"] = "R1", ["RegionName"] = "East", ["CountryID"] = "81" } };
            var region = await _h.Connector.SelectAsync(Select("Region", null, "RegionName", "RegionCode"));
            Assert.That(region.Rows.Single(), Is.EqualTo(new object?[] { "East", "R1" }));
            Assert.That(_h.ListRequests("Region").Single().Query("$select"), Is.EqualTo("\"RegionName\",\"RegionCode\""));
        }

        static ConnectorCompareCondition Equal(string column, object value)
            => new() { Column = new() { Name = column }, Comparison = ConnectorComparison.Equal, Value = value };

        static ConnectorSelectQuery Select(string table, ConnectorCondition? where, params string[] columns)
            => new() { Source = new ConnectorRowSource { TableName = table, Where = where }, Columns = columns.Select(e => new ConnectorColumnRef { Name = e }).ToList() };

        static ConnectorInsertCommand Insert(string table, string idColumn, params (string Column, object? Value)[] values)
            => new() { TableName = table, KeyColumnNames = new() { idColumn }, Values = values.Select(e => new ConnectorColumnValue { ColumnName = e.Column, Value = e.Value }).ToList() };

        [Test]
        public async Task 件数はcountのパスで読む()
        {
            _h.Fake.Rows["Customer"] = Enumerable.Range(0, 3).Select(i => FileMakerHarness.CustomerRow($"C{i}", "x")).ToList();
            var query = Select("Customer", Equal("Name", "x"), "CustomerID");
            query.Limit = 2;
            query.IncludeTotalCount = true;
            var result = await _h.Connector.SelectAsync(query);
            Assert.That(result.TotalCount, Is.EqualTo(3));
            var count = _h.Fake.ReadRequests.Single(e => e.IsCount);
            Assert.That(count.Path, Is.EqualTo(FakeFileMaker.DatabasePath + "/Customer/$count"));
            Assert.That(count.Query("$filter"), Is.EqualTo("\"Name\" eq 'x'"));
            Assert.That(count.Header("Accept"), Does.Not.Contain("text/plain"));
        }

        [Test]
        public async Task 一覧の行の注釈は列にしない()
        {
            _h.Fake.Override(e => e.Table == "Customer" && !e.IsCount, _ => FakeFileMaker.Status(HttpStatusCode.OK,
                """{"@context":"x","value":[{"@id":"Customer('C1')","@editLink":"Customer('C1')","@etag":"W/1","CustomerID":"C1","Name":"A"}]}"""));
            var result = await _h.Connector.SelectAsync(Select("Customer", null, "CustomerID", "Name", "RegionCode"));
            //行は求めた列だけ (注釈は入らない・応答に無い列は空)
            Assert.That(result.Rows.Single(), Is.EqualTo(new object?[] { "C1", "A", null }));
        }

        [Test]
        public void 数字はdoubleを経由せずに読む()
        {
            //double を経由すると 17 桁目以降が変わる
            Assert.That(ReadValue(FileMakerColumnKind.Number, "12345678901234567.123456789"), Is.EqualTo(12345678901234567.123456789m));
            Assert.That(ReadValue(FileMakerColumnKind.Number, "0.1"), Is.EqualTo(0.1m));
            Assert.That(ReadValue(FileMakerColumnKind.Number, "-1234.5"), Is.EqualTo(-1234.5m));
            //文字の列に数値が来たら書かれたまま
            Assert.That(ReadValue(FileMakerColumnKind.String, "12345678901234567.123456789"), Is.EqualTo("12345678901234567.123456789"));
        }

        [Test]
        public async Task 追加ではnullの列を送らない()
        {
            var add = new ModuleData { Name = "Customer" };
            add.Fields["Name"] = new TextFieldData { Value = null };
            add.Fields["CreditLimit"] = new NumberFieldData { Value = null };
            add.Fields["StartDate"] = new DateFieldData { Value = null };
            add.Fields["Region"] = new LinkFieldData { Value = "R1" };
            var results = await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "Customer", Add = new() { add } } });
            Assert.That(results.Single().ExceptionMessage, Is.Empty);
            Assert.That(_h.Fake.WriteRequests.Single().Body, Is.EqualTo("""{"RegionCode":"R1"}"""));
        }

        static HttpResponseMessage Created(HttpStatusCode status, string? body, string? location)
        {
            var response = body == null ? new HttpResponseMessage(status) : FakeFileMaker.Status(status, body);
            if (location != null) response.Headers.TryAddWithoutValidation("Location", location);
            return response;
        }

        [Test]
        public async Task 主キーの無い表の追加は本文にROWIDが無ければLocationで読む()
        {
            _h.Fake.Override(e => e.Method == HttpMethod.Post, r => Created(HttpStatusCode.Created, r.Body, FakeFileMaker.DatabaseUrl + "/Log(ROWID=7)"));
            _h.Fake.Override(e => e.Method == HttpMethod.Get && e.Resource == "Log(ROWID=7)", _ => FakeFileMaker.Status(HttpStatusCode.OK, """{"ROWID":7}"""));

            var id = await _h.Connector.InsertAsync(Insert("Log", "ROWID", ("Message", "hi")));

            //Id の列の値 (列の型のまま。文字にするのは本体)
            Assert.That(id.KeyValues, Is.EqualTo(new object[] { 7m }));
            var reads = _h.Fake.ReadRequests;
            Assert.That(reads.Single().Url, Is.EqualTo(FakeFileMaker.DatabaseUrl + "/Log(ROWID=7)?$select=%22ROWID%22"));
            Assert.That(_h.Fake.WriteRequests, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task 追加の204はLocationでキーを読む()
        {
            _h.Fake.Override(e => e.Method == HttpMethod.Post, _ => Created(HttpStatusCode.NoContent, null, FakeFileMaker.DatabaseUrl + "/Customer(ROWID=11)"));
            _h.Fake.Override(e => e.Method == HttpMethod.Get && !e.IsMetadata, _ => FakeFileMaker.Status(HttpStatusCode.OK, """{"@context":"x","CustomerID":"C-200"}"""));
            var tempId = IdFieldData.NewId();
            var add = new ModuleData { Name = "Customer" };
            add.Fields["Id"] = tempId;
            add.Fields["Name"] = new TextFieldData { Value = "New" };

            var results = await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "Customer", Id = tempId.Value!, Add = new() { add } } });

            Assert.That(results.Single().ExceptionMessage, Is.Empty);
            Assert.That(results.Single().DestinationId, Is.EqualTo("C-200"));
            Assert.That(_h.Fake.ReadRequests.Single().Url, Is.EqualTo(FakeFileMaker.DatabaseUrl + "/Customer(ROWID=11)?$select=%22CustomerID%22"));
        }

        [TestCase("https://evil.example.net/fmi/odata/v4/Sales/Customer(ROWID=11)")]
        [TestCase("https://fms.example.com/fmi/odata/v4/Other/Customer(ROWID=11)")]
        [TestCase(null)]
        public void 追加でキーが読めずLocationも使えなければ結果不明で再送しない(string? location)
        {
            _h.Fake.Override(e => e.Method == HttpMethod.Post, _ => Created(HttpStatusCode.NoContent, null, location));

            var e = Assert.ThrowsAsync<FileMakerException>(() => _h.Connector.InsertAsync(Insert("Customer", "CustomerID", ("Name", "X"))))!;

            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.WriteResultUnknown));
            Assert.That(e.Message, Does.Contain("created a record"));
            Assert.That(_h.Fake.WriteRequests, Has.Count.EqualTo(1));
            Assert.That(_h.Fake.ReadRequests, Is.Empty);
        }

        [Test]
        public void 追加のあとLocationの読み直しに失敗しても結果不明で再送しない()
        {
            _h.Fake.Override(e => e.Method == HttpMethod.Post, _ => Created(HttpStatusCode.NoContent, null, FakeFileMaker.DatabaseUrl + "/Customer(ROWID=11)"));
            _h.Fake.Override(e => e.Method == HttpMethod.Get && !e.IsMetadata, _ => FakeFileMaker.Error(HttpStatusCode.NotFound, "-1023", "Record is missing"));

            var e = Assert.ThrowsAsync<FileMakerException>(() => _h.Connector.InsertAsync(Insert("Customer", "CustomerID", ("Name", "X"))))!;

            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.WriteResultUnknown));
            Assert.That(e.InnerException, Is.InstanceOf<FileMakerException>());
            Assert.That(_h.Fake.WriteRequests, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task 更新で201が返れば保存の失敗にする()
        {
            _h.Fake.Override(e => e.Method == HttpMethod.Patch, _ => FakeFileMaker.Status(HttpStatusCode.Created, """{"CustomerID":"C9"}"""));
            var update = new ModuleData { Name = "Customer" };
            update.Fields["Id"] = new IdFieldData { Value = "C9" };
            update.Fields["Name"] = new TextFieldData { Value = "X" };

            var results = await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "Customer", Id = "C9", Update = new() { update } } });

            Assert.That(results.Single().ExceptionMessage, Does.Contain("created a new record"));
        }

        [Test]
        public void decimalに入らない値を書けばFileMakerException()
        {
            var update = new ConnectorUpdateCommand
            {
                TableName = "Customer",
                Values = new() { new ConnectorColumnValue { ColumnName = "CreditLimit", Value = 1e300 } },
                Key = new() { new ConnectorColumnValue { ColumnName = "CustomerID", Value = "C1" } },
            };
            Assert.That(async () => await _h.Connector.UpdateAsync(update), Throws.InstanceOf<FileMakerException>());
            Assert.That(_h.Fake.WriteRequests, Is.Empty);
        }

        // ---------------------------------------------------------------- 書き込みの部品をコネクターに直接渡す

        static ConnectorColumnValue ColumnValue(string column, object? value) => new() { ColumnName = column, Value = value };

        static ConnectorUpdateCommand Update(string table, string keyColumn, object? key, params (string Column, object? Value)[] values)
            => new() { TableName = table, Key = new() { ColumnValue(keyColumn, key) }, Values = values.Select(e => ColumnValue(e.Column, e.Value)).ToList() };

        [Test]
        public async Task 値の無い追加は空の本文でPOSTする()
        {
            var id = await _h.Connector.InsertAsync(Insert("Customer", "CustomerID"));

            Assert.That(id.KeyValues, Has.Length.EqualTo(1));
            Assert.That(_h.Fake.WriteRequests.Single().Body, Is.EqualTo("{}"));
        }

        [Test]
        public void 複合キーの表とキーでない列をIdにした追加は送らない()
        {
            Assert.That(async () => await _h.Connector.InsertAsync(Insert("OrderLine", "OrderID", ("Product", "x"))),
                Throws.InstanceOf<FileMakerException>().With.Message.Contains("composite key"));
            var twoIds = Insert("Customer", "CustomerID", ("Name", "x"));
            twoIds.KeyColumnNames.Add("Name");
            Assert.That(async () => await _h.Connector.InsertAsync(twoIds), Throws.InstanceOf<FileMakerException>().With.Message.Contains("composite key"));
            Assert.That(async () => await _h.Connector.InsertAsync(Insert("Customer", "Name", ("Name", "x"))),
                Throws.InstanceOf<FileMakerException>().With.Message.Contains("only be written by its key"));
            Assert.That(_h.Fake.WriteRequests, Is.Empty);
        }

        [Test]
        public void キーの列でない列や空のキーでの更新と削除は送らない()
        {
            Assert.That(async () => await _h.Connector.UpdateAsync(Update("Customer", "Name", "A", ("CreditLimit", 1m))),
                Throws.InstanceOf<FileMakerException>().With.Message.Contains("only be written by its key"));
            Assert.That(async () => await _h.Connector.UpdateAsync(Update("Customer", "CustomerID", null, ("CreditLimit", 1m))),
                Throws.InstanceOf<FileMakerException>().With.Message.Contains("missing or invalid"));
            Assert.That(async () => await _h.Connector.UpdateAsync(Update("Customer", "CustomerID", "", ("CreditLimit", 1m))),
                Throws.InstanceOf<FileMakerException>().With.Message.Contains("missing or invalid"));
            Assert.That(async () => await _h.Connector.DeleteAsync(new ConnectorDeleteCommand { TableName = "Customer", Key = new() { ColumnValue("Name", "A") } }),
                Throws.InstanceOf<FileMakerException>().With.Message.Contains("only be written by its key"));
            Assert.That(async () => await _h.Connector.DeleteAsync(new ConnectorDeleteCommand { TableName = "OrderLine", Key = new() { ColumnValue("OrderID", 1), ColumnValue("LineNo", 1) } }),
                Throws.InstanceOf<FileMakerException>().With.Message.Contains("composite key"));
            Assert.That(_h.Fake.WriteRequests, Is.Empty);
        }

        [Test]
        public async Task 版が空の値の楽観ロックは列が空であることを条件に書く()
        {
            _h.Fake.Rows["Customer"] = new() { FileMakerHarness.CustomerRow("C5", "x") };
            var update = Update("Customer", "CustomerID", "C5", ("Name", "X"));
            update.ExpectedVersion = ColumnValue("LastModified", null);

            Assert.That((await _h.Connector.UpdateAsync(update)).IsUpdated, Is.True);

            var patch = _h.Fake.DataRequests.Single();
            Assert.That(patch.IsFilteredWrite, Is.True);
            Assert.That(patch.Query("$filter"), Is.EqualTo("(\"CustomerID\" eq 'C5') and (\"LastModified\" eq null)"));
        }

        [Test]
        public async Task 条件つきの更新は条件に合う行が無ければ0件でfalse()
        {
            _h.Fake.AffectedRows = 0;
            var update = Update("Customer", "CustomerID", "C5", ("Name", "X"));
            update.ExpectedVersion = ColumnValue("ROWMODID", 3m);
            update.Where = new ConnectorIsNullCondition { Column = new() { Name = "Deleted" } };

            Assert.That((await _h.Connector.UpdateAsync(update)).IsUpdated, Is.False);

            //件数を読まずに条件つきの PATCH 1 回
            var patch = _h.Fake.DataRequests.Single();
            Assert.That(patch.Method, Is.EqualTo(HttpMethod.Patch));
            Assert.That(patch.Path, Is.EqualTo(FakeFileMaker.DatabasePath + "/Customer"));
            Assert.That(patch.Query("$filter"), Is.EqualTo("(\"CustomerID\" eq 'C5') and (\"ROWMODID\" eq 3) and (\"Deleted\" eq null)"));
            Assert.That(patch.Header("If-Match"), Is.Null);
            Assert.That(patch.Body, Is.EqualTo("""{"Name":"X"}"""));
        }

        [Test]
        public async Task 条件つきの更新は変わった行の数をヘッダーで読む()
        {
            var update = Update("Customer", "CustomerID", "C5", ("Name", "X"));
            update.Where = new ConnectorIsNullCondition { Column = new() { Name = "Deleted" } };

            _h.Fake.AffectedRows = 1;
            Assert.That((await _h.Connector.UpdateAsync(update)).IsUpdated, Is.True);
            _h.Fake.AffectedRows = 0;
            Assert.That((await _h.Connector.UpdateAsync(update)).IsUpdated, Is.False);
            Assert.That(_h.Fake.DataRequests.Select(e => e.IsFilteredWrite), Is.EqualTo(new[] { true, true }));
        }

        [Test]
        public void 条件つきの更新の応答に件数のヘッダーが無ければ結果不明()
        {
            _h.Fake.Override(e => e.IsFilteredWrite, _ => FakeFileMaker.Status(HttpStatusCode.OK));
            var update = Update("Customer", "CustomerID", "C5", ("Name", "X"));
            update.ExpectedVersion = ColumnValue("ROWMODID", 3m);

            var e = Assert.ThrowsAsync<FileMakerException>(() => _h.Connector.UpdateAsync(update))!;

            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.WriteResultUnknown));
            Assert.That(e.Message, Does.Contain("fmodata.affected_rows"));
            //書き込みは送り直さない
            Assert.That(_h.Fake.WriteRequests, Has.Count.EqualTo(1));
        }

        [TestCase("abc")]
        [TestCase("-1")]
        [TestCase("1.5")]
        [TestCase(" ")]
        public void 条件つきの更新の件数のヘッダーが数字でなければ結果不明(string header)
        {
            _h.Fake.Override(e => e.IsFilteredWrite, _ =>
            {
                var response = FakeFileMaker.Status(HttpStatusCode.OK);
                response.Headers.TryAddWithoutValidation("fmodata.affected_rows", header);
                return response;
            });
            var update = Update("Customer", "CustomerID", "C5", ("Name", "X"));
            update.Where = new ConnectorIsNullCondition { Column = new() { Name = "Deleted" } };

            var e = Assert.ThrowsAsync<FileMakerException>(() => _h.Connector.UpdateAsync(update))!;

            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.WriteResultUnknown));
            Assert.That(_h.Fake.WriteRequests, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task 条件が必ず偽の更新は要求を送らずにfalse()
        {
            var update = Update("Customer", "CustomerID", "C5", ("Name", "X"));
            update.Where = new ConnectorNoRowsCondition();

            Assert.That((await _h.Connector.UpdateAsync(update)).IsUpdated, Is.False);

            //列の種類で書けない値 (日付の列に時刻のある日時) だけの In (全部外れて偽) も同じ
            var noValues = Update("Customer", "CustomerID", "C5", ("Name", "X"));
            noValues.Where = new ConnectorInCondition { Column = new() { Name = "StartDate" }, Values = new() { new DateTime(2026, 1, 1, 9, 0, 0) } };
            Assert.That((await _h.Connector.UpdateAsync(noValues)).IsUpdated, Is.False);

            Assert.That(_h.Fake.DataRequests, Is.Empty);
        }

        [Test]
        public async Task 送る列の無い条件つきの更新は書かずに条件に合う行があるかを数える()
        {
            //実物は本文 {} の条件つきの PATCH を 400 にするので送らない
            _h.Fake.Rows["Customer"] = new() { FileMakerHarness.CustomerRow("C5", "x") };
            var update = Update("Customer", "CustomerID", "C5");
            update.ExpectedVersion = ColumnValue("ROWMODID", 3m);
            update.Where = new ConnectorIsNullCondition { Column = new() { Name = "Deleted" } };

            Assert.That((await _h.Connector.UpdateAsync(update)).IsUpdated, Is.True);
            var count = _h.Fake.DataRequests.Single();
            Assert.That(count.IsCount, Is.True);
            Assert.That(count.Query("$filter"), Is.EqualTo("(\"CustomerID\" eq 'C5') and (\"ROWMODID\" eq 3) and (\"Deleted\" eq null)"));

            _h.Fake.Override(e => e.IsCount, _ => FakeFileMaker.Count(0));
            Assert.That((await _h.Connector.UpdateAsync(update)).IsUpdated, Is.False);
            Assert.That(_h.Fake.WriteRequests, Is.Empty);
        }

        [Test]
        public async Task 送る列の無い更新は書かずに行があるかを返す()
        {
            _h.Fake.Rows["Customer"] = new() { FileMakerHarness.CustomerRow("C5", "x") };
            Assert.That((await _h.Connector.UpdateAsync(Update("Customer", "CustomerID", "C5"))).IsUpdated, Is.True);
            Assert.That(_h.Fake.ReadRequests.Single(e => e.IsCount).Query("$filter"), Is.EqualTo("\"CustomerID\" eq 'C5'"));

            _h.Fake.Override(e => e.IsCount, _ => FakeFileMaker.Count(0));
            Assert.That((await _h.Connector.UpdateAsync(Update("Customer", "CustomerID", "C9"))).IsUpdated, Is.False);
            Assert.That(_h.Fake.WriteRequests, Is.Empty);
        }

        [Test]
        public async Task 表の定義は求めた名前で返し無い表は理由つきの例外()
        {
            var customer = (await _h.Connector.GetTableDefinitionAsync("Customer"))!;
            Assert.That(customer.Name, Is.EqualTo("Customer"));
            Assert.That((await _h.Connector.GetTableDefinitionsAsync()).Select(e => e.Name), Does.Contain("Customer").And.Contain("OrderLine"));
            Assert.That(async () => await _h.Connector.GetTableDefinitionAsync("Nothing"), Throws.InstanceOf<FileMakerException>());
        }
    }
}
