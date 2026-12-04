using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using FileMaker.Mock;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using static Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness.MockTestUtil;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>
    /// 実物の FileMaker の形 ($metadata・ROWID / ROWMODID・$count・作成の Location・PATCH と If-Match) をモックが返し、
    /// コネクターがその形で端から端まで動くことを確かめる。
    /// </summary>
    public class MockRealShapeTest
    {
        MockHarness _h = null!;

        [SetUp]
        public async Task SetUp() => _h = await MockHarness.StartAsync();

        [TearDown]
        public async Task TearDown() => await _h.DisposeAsync();

        /// <summary>モックへ要求を直接送る (path は {db} より後ろ。query は "名前=値&..." をデコードした形)。</summary>
        Task<MockResponse> RawAsync(string method, string path, string? query = null, string? body = null, string? ifMatch = null, string? prefer = null)
        {
            var segments = new List<string> { _h.Mock.Database };
            segments.AddRange(path.Split('/'));
            var pairs = (query ?? string.Empty).Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Select(e => e.Split('=', 2)).Select(e => new KeyValuePair<string, string>(e[0], e.Length == 2 ? e[1] : string.Empty)).ToList();
            return _h.Mock.HandleAsync(new MockRequest
            {
                Method = method,
                Segments = segments,
                Query = pairs,
                PathAndQuery = "/fmi/odata/v4/" + string.Join("/", segments) + (query == null ? string.Empty : "?" + query),
                Body = body,
                IfMatch = ifMatch,
                Prefer = prefer,
                Authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(_h.Mock.User + ":" + _h.Mock.Password)),
                BaseUrl = MockHarness.Host,
            });
        }

        static JsonElement Json(MockResponse response) => JsonDocument.Parse(response.Body!).RootElement.Clone();

        Task<List<ModuleSubmitResult>> SubmitAsync(ModuleSubmitData data) => _h.IO.SubmitWithTransactionAsync(new() { data });

        async Task<ModuleSubmitResult> AddAsync(string module, Action<ModuleData> fill)
        {
            var tempId = IdFieldData.NewId();
            var data = new ModuleData { Name = module };
            data.Fields["Id"] = tempId;
            fill(data);
            return (await SubmitAsync(new ModuleSubmitData { ModuleName = module, Id = tempId.Value!, Add = new() { data } })).Single();
        }

        async Task<ModuleSubmitResult> UpdateAsync(string module, string id, Action<ModuleData> fill)
        {
            var data = new ModuleData { Name = module };
            data.Fields["Id"] = new IdFieldData { Value = id };
            fill(data);
            return (await SubmitAsync(new ModuleSubmitData { ModuleName = module, Id = id, Update = new() { data } })).Single();
        }

        async Task<ModuleSubmitResult> DeleteAsync(string module, string id)
            => (await SubmitAsync(new ModuleSubmitData { ModuleName = module, Id = id, Delete = new() { new ModuleDeleteInfo { ModuleName = module, Id = id } } })).Single();

        static void AssertSucceeded(ModuleSubmitResult result) => Assert.That(result.ExceptionMessage, Is.Empty, result.ExceptionMessage);

        // ---------------------------------------------------------------- $metadata

        [Test]
        public async Task metadataは実物の形で型名は集合名に下線を足しキーの無い表はKeyを書かない()
        {
            var response = await RawAsync("GET", "$metadata");

            Assert.That(response.Status, Is.EqualTo(200));
            var xml = XDocument.Parse(response.Body!);
            var schema = xml.Descendants().Single(e => e.Name.LocalName == "Schema");
            Assert.That((string?)schema.Attribute("Namespace"), Is.EqualTo("com.filemaker.odata.Sales.fmp12"));
            var types = schema.Elements().Where(e => e.Name.LocalName == "EntityType").ToDictionary(e => (string)e.Attribute("Name")!);
            Assert.That(types.Keys, Is.EquivalentTo(new[] { "Customers_", "Products_", "Orders_", "OrderLines_", "Staff_", "AuditLog_" }));
            //集合は名前空間つきの EntityType 属性で型を指す
            var sets = xml.Descendants().Where(e => e.Name.LocalName == "EntitySet").ToDictionary(e => (string)e.Attribute("Name")!, e => (string)e.Attribute("EntityType")!);
            Assert.That(sets["AuditLog"], Is.EqualTo("com.filemaker.odata.Sales.fmp12.AuditLog_"));
            Assert.That(types["AuditLog_"].Elements().Any(e => e.Name.LocalName == "Key"), Is.False);
            Assert.That(types["Orders_"].Elements().Any(e => e.Name.LocalName == "Key"), Is.True);
            //ROWID / ROWMODID は Property に並ばない
            var properties = types.Values.SelectMany(e => e.Elements().Where(p => p.Name.LocalName == "Property")).Select(e => (string)e.Attribute("Name")!).ToList();
            Assert.That(properties, Has.None.EqualTo("ROWID").And.None.EqualTo("ROWMODID"));
            //計算フィールドは Calculation と Permissions (子要素の EnumMember) の注釈
            var calc = types["Orders_"].Elements().Single(e => e.Name.LocalName == "Property" && (string?)e.Attribute("Name") == "AmountWithTax");
            var terms = calc.Elements().Where(e => e.Name.LocalName == "Annotation").Select(e => (string)e.Attribute("Term")!).ToList();
            Assert.That(terms, Does.Contain("com.filemaker.odata.Calculation").And.Contain("Org.OData.Core.V1.Permissions"));

            //コネクターはこの形から読み取り専用とキーを決める
            var orders = await _h.Connection.GetTableDefinitionAsync("Orders");
            Assert.That(orders.Columns.Where(e => e.IsReadOnly).Select(e => e.Name), Is.EqualTo(new[] { "AmountWithTax" }));
            var log = await _h.Connection.GetTableDefinitionAsync("AuditLog");
            Assert.That(log.KeyColumns, Is.EqualTo(new[] { "ROWID" }));
        }

        // ---------------------------------------------------------------- ROWID / ROWMODID

        [Test]
        public async Task 既定の応答にROWIDとROWMODIDは入らずselectに書けば返る()
        {
            var plain = Json(await RawAsync("GET", "AuditLog"));
            var selected = Json(await RawAsync("GET", "AuditLog", "$select=ROWID,ROWMODID,Action"));

            var row = plain.GetProperty("value")[0];
            Assert.That(row.TryGetProperty("ROWID", out _), Is.False);
            Assert.That(row.TryGetProperty("ROWMODID", out _), Is.False);
            var picked = selected.GetProperty("value")[0];
            Assert.That(picked.GetProperty("ROWID").GetInt64(), Is.EqualTo(1));
            Assert.That(picked.GetProperty("ROWMODID").GetInt64(), Is.EqualTo(0));
        }

        [Test]
        public async Task ROWMODIDは更新のたびに1増える()
        {
            async Task<long> RowModIdAsync() => Json(await RawAsync("GET", "Orders(1001)", "$select=ROWMODID")).GetProperty("ROWMODID").GetInt64();
            var before = await RowModIdAsync();

            AssertSucceeded(await UpdateAsync("Order", "1001", e => e.Fields["Note"] = new TextFieldData { Value = "a" }));
            AssertSucceeded(await UpdateAsync("Order", "1001", e => e.Fields["Note"] = new TextFieldData { Value = "b" }));

            Assert.That(await RowModIdAsync(), Is.EqualTo(before + 2));
        }

        [Test]
        public async Task 主キーの無い表は一覧と件数と詳細と作成と更新と削除がROWIDで通しで動く()
        {
            //一覧: ROWID は既定では返らないので $select に全列 + ROWID を書く
            var condition = new SearchCondition("AuditLog") { LimitCount = 5 };
            var page = await _h.IO.GetListAsync(condition, 0);
            Assert.That(page.TotalCount, Is.EqualTo(_h.Rows("AuditLog").Count));
            Assert.That(page.Items.Select(Id), Has.All.Matches<string>(e => long.TryParse(e, out _)));
            var list = _h.ListRequests("AuditLog").Last();
            Assert.That(list.Query["$select"].Split(','), Does.Contain("\"ROWID\"").And.Contain("\"Action\""));
            Assert.That(_h.Mock.Requests.Any(e => e.Segments.Count == 3 && e.Segments[1] == "AuditLog" && e.Segments[2] == "$count"), Is.True);

            //作成: 本文に ROWID が無いので Location の行を $select=ROWID で読み直す
            _h.Mock.ClearRequests();
            var added = await AddAsync("AuditLog", e =>
            {
                e.Fields["EventTime"] = new DateTimeFieldData { Value = new DateTime(2026, 11, 16, 9, 0, 0) };
                e.Fields["Action"] = new TextFieldData { Value = "Create" };
            });
            AssertSucceeded(added);
            var newId = added.DestinationId;
            Assert.That(_h.Mock.GetRow("AuditLog", long.Parse(newId))!["Action"], Is.EqualTo("Create"));
            var reread = _h.Mock.Requests.Single(e => e.Method == "GET" && e.Segments.Count == 2 && e.Segments[1] == $"AuditLog(ROWID={newId})");
            Assert.That(reread.Query["$select"], Is.EqualTo("\"ROWID\""));
            //作成の本文に null の項目は入れない
            var post = _h.WriteRequests.Single();
            Assert.That(JsonDocument.Parse(post.Body!).RootElement.EnumerateObject().Select(e => e.Name), Is.EquivalentTo(new[] { "EventTime", "Action" }));

            //詳細・更新・削除
            var detail = (await _h.IO.GetListAsync(new SearchCondition("AuditLog") { Condition = Match("Id.Value", MatchComparison.Equal, new StringValue { Value = newId }) }, 0)).Items.Single();
            Assert.That(Field<TextFieldData>(detail, "Action")!.Value, Is.EqualTo("Create"));
            AssertSucceeded(await UpdateAsync("AuditLog", newId, e => e.Fields["Action"] = new TextFieldData { Value = "Update" }));
            Assert.That(_h.Mock.GetRow("AuditLog", long.Parse(newId))!["Action"], Is.EqualTo("Update"));
            AssertSucceeded(await DeleteAsync("AuditLog", newId));
            Assert.That(_h.Mock.GetRow("AuditLog", long.Parse(newId)), Is.Null);
        }

        [Test]
        public async Task 主キーの無い表を結合先にしてもROWIDで読める()
        {
            await _h.DisposeAsync();
            _h = await MockHarness.StartAsync(editDesign: d =>
            {
                //Orders.Version (数字) を AuditLog の ROWID へのリンクにする
                var module = new ModuleDesign { Name = "OrderToLog", DataSourceName = TestConnections.DataSourceName, DbTable = "Orders" };
                module.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "OrderID" });
                module.Fields.Add(new LinkFieldDesign { Name = "Log", DbColumn = "Version", SearchCondition = new SearchCondition("AuditLog"), ValueVariable = "Id.Value", DisplayTextVariable = "Action.Value" });
                ((IEditableModuleDesign)d.Modules).Add(module);
            });

            var items = (await _h.IO.GetListAsync(new SearchCondition("OrderToLog"), 0)).Items.ToDictionary(Id);

            var logs = _h.Rows("AuditLog").ToDictionary(e => (long)e["ROWID"]!);
            foreach (var order in _h.Rows("Orders"))
            {
                var version = (long?)order.Number("Version");
                var expected = version != null && logs.TryGetValue(version.Value, out var log) ? log.Text("Action") : null;
                Assert.That(Field<LinkFieldData>(items[KeyText(order["OrderID"])], "Log")?.DisplayText ?? string.Empty, Is.EqualTo(expected ?? string.Empty));
            }
            Assert.That(Field<LinkFieldData>(items["1003"], "Log")!.DisplayText, Is.EqualTo(logs[3].Text("Action")));
            //結合先の読みは ROWID で絞り、ROWID を $select に書く
            var join = _h.ListRequests("AuditLog").Last();
            Assert.That(join.Query["$filter"], Does.Contain("ROWID"));
            Assert.That(join.Query["$select"].Split(','), Does.Contain("\"ROWID\""));
        }

        // ---------------------------------------------------------------- $count

        [Test]
        public async Task countはtext_plainの数字を返しfilterで絞れる()
        {
            var all = await RawAsync("GET", "AuditLog/$count");
            var filtered = await RawAsync("GET", "AuditLog/$count", "$filter=Action eq 'Update'");

            Assert.That((all.Status, all.ContentType.Split(';')[0], all.Body), Is.EqualTo((200, "text/plain", _h.Rows("AuditLog").Count.ToString())));
            Assert.That(filtered.Body, Is.EqualTo(_h.Rows("AuditLog").Count(e => e.Text("Action") == "Update").ToString()));
        }

        // ---------------------------------------------------------------- 作成の Location

        [Test]
        public async Task minimalの作成は204でLocationはROWIDの形になりそのURLとキーのURLで読める()
        {
            var created = await RawAsync("POST", "Customers", body: "{\"CustomerID\":\"C-900\",\"会社名\":\"テスト\"}", prefer: "return=minimal");

            Assert.That(created.Status, Is.EqualTo(204));
            Assert.That(created.Body, Is.Null.Or.Empty);
            var rowId = _h.Rows("Customers").Count;
            Assert.That(created.Headers["Location"], Is.EqualTo($"{MockHarness.Host}/fmi/odata/v4/Sales/Customers(ROWID={rowId})"));
            Assert.That(created.Headers["OData-EntityId"], Is.EqualTo(created.Headers["Location"]));
            var byRowId = Json(await RawAsync("GET", $"Customers(ROWID={rowId})", "$select=CustomerID"));
            Assert.That(byRowId.GetProperty("CustomerID").GetString(), Is.EqualTo("C-900"));
            var byKey = Json(await RawAsync("GET", "Customers('C-900')"));
            Assert.That(byKey.GetProperty("会社名").GetString(), Is.EqualTo("テスト"));
        }

        // ---------------------------------------------------------------- PATCH と If-Match

        [Test]
        public async Task 無いキーへのPATCHはIfMatchなしなら201で作りIfMatchありなら404と1023()
        {
            var before = _h.Rows("Orders").Count;

            var created = await RawAsync("PATCH", "Orders(9999)", body: "{\"CustomerID\":\"C-001\",\"OrderDate\":\"2026-01-01\"}");
            var missing = await RawAsync("PATCH", "Orders(9998)", body: "{\"Note\":\"x\"}", ifMatch: "*");

            Assert.That(created.Status, Is.EqualTo(201));
            Assert.That(_h.Mock.GetRow("Orders", 9999m), Is.Not.Null);
            Assert.That(missing.Status, Is.EqualTo(404));
            Assert.That(Json(missing).GetProperty("error").GetProperty("code").GetString(), Is.EqualTo("-1023"));
            Assert.That(_h.Rows("Orders"), Has.Count.EqualTo(before + 1));
        }

        [Test]
        public async Task コネクターはPATCHにIfMatchを付けるので無い行の更新で行が作られない()
        {
            var updated = await UpdateAsync("Order", "9999", e => e.Fields["Note"] = new TextFieldData { Value = "x" });
            AssertSucceeded(await UpdateAsync("Order", "1001", e => e.Fields["Note"] = new TextFieldData { Value = "y" }));
            AssertSucceeded(await DeleteAsync("Order", "1002"));

            Assert.That(updated.ExceptionMessage, Is.Not.Empty);
            Assert.That(_h.Mock.GetRow("Orders", 9999m), Is.Null);
            Assert.That(_h.WriteRequests.Select(e => (e.Method, e.IfMatch)), Is.EqualTo(new[] { ("PATCH", (string?)"*"), ("PATCH", "*"), ("DELETE", null) }));
        }

        // ---------------------------------------------------------------- 実物 26.0.3 で測った形

        /// <summary>
        /// モックへ要求を直接送る。query は URL エンコードしたままの "名前=値&amp;..." (記録の PathAndQuery もこの形で、モックはこれで符号化と長さを見る)。
        /// database を変えれば無いファイル、password を変えれば誤ったパスワード。
        /// </summary>
        Task<MockResponse> EncodedAsync(string method, string path, string query = "", string? database = null, string? password = null,
            string? ifMatch = null, string? body = null)
        {
            var segments = new List<string> { database ?? _h.Mock.Database };
            segments.AddRange(path.Split('/'));
            var pairs = query.Split('&', StringSplitOptions.RemoveEmptyEntries).Select(e => e.Split('=', 2))
                .Select(e => new KeyValuePair<string, string>(Uri.UnescapeDataString(e[0]), e.Length == 2 ? Uri.UnescapeDataString(e[1]) : string.Empty)).ToList();
            return _h.Mock.HandleAsync(new MockRequest
            {
                Method = method,
                Segments = segments,
                Query = pairs,
                PathAndQuery = "/fmi/odata/v4/" + string.Join("/", segments.Select(Uri.EscapeDataString)) + (query.Length == 0 ? string.Empty : "?" + query),
                Body = body,
                IfMatch = ifMatch,
                Authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(_h.Mock.User + ":" + (password ?? _h.Mock.Password))),
                BaseUrl = MockHarness.Host,
            });
        }

        //コネクターと同じ符号化 (カンマとコロンは生) の "名前=値"
        static string Q(string name, string value) => name + "=" + Server.OData.EscapeQueryValue(value);

        static (int Status, string? Code, string? Message) ErrorOf(MockResponse response)
        {
            if (response.Status < 400) return (response.Status, null, null);
            var error = Json(response).GetProperty("error");
            return (response.Status, error.GetProperty("code").GetString(), error.GetProperty("message").GetString());
        }

        List<string> Keys(MockResponse response, string key)
        {
            Assert.That(response.Status, Is.EqualTo(200), response.Body);
            return Json(response).GetProperty("value").EnumerateArray().Select(e => e.GetProperty(key).GetString()!).ToList();
        }

        [Test]
        public async Task applyのfilterの変換は断り条件はfilterで集計の前に当てる()
        {
            var transformation = await EncodedAsync("GET", "Orders", Q("$apply", "filter(Amount gt 1000)/aggregate(OrderID with countdistinct as n)"));
            var grouped = await EncodedAsync("GET", "Orders", Q("$apply", "filter(Amount gt 1000)/groupby((CustomerID),aggregate(OrderID with countdistinct as n))"));
            var filtered = await EncodedAsync("GET", "Orders", Q("$filter", "Amount gt 1000") + "&" + Q("$apply", "aggregate(OrderID with countdistinct as n,Amount with sum as s,OrderDate with max as d)"));

            Assert.That(ErrorOf(transformation), Is.EqualTo((400, "-1002", "Error: syntax error in URL at: 'filter'")));
            Assert.That(ErrorOf(grouped).Code, Is.EqualTo("-1002"));
            var row = Json(filtered).GetProperty("value").EnumerateArray().Single();
            var rows = _h.Rows("Orders").Where(e => e.Number("Amount") > 1000).ToList();
            Assert.That(row.GetProperty("n").GetDecimal(), Is.EqualTo(rows.Count));
            Assert.That(row.GetProperty("s").GetDecimal(), Is.EqualTo(rows.Sum(e => e.Number("Amount")!.Value)));
            //集計値には型の注釈 (最小・最大は列の型)
            Assert.That(row.GetProperty("n@type").GetString(), Is.EqualTo("Edm.Decimal"));
            Assert.That(row.GetProperty("s@type").GetString(), Is.EqualTo("Edm.Decimal"));
            Assert.That(row.GetProperty("d@type").GetString(), Is.EqualTo("Edm.Date"));
        }

        [Test]
        public async Task 行の無い集計は軸なしなら1行で軸ありなら0行()
        {
            const string none = "Amount gt 999999999";
            var aggregate = await EncodedAsync("GET", "Orders", Q("$filter", none) + "&" + Q("$apply", "aggregate(OrderID with countdistinct as n,Amount with min as m)"));
            var groupby = await EncodedAsync("GET", "Orders", Q("$filter", none) + "&" + Q("$apply", "groupby((CustomerID),aggregate(OrderID with countdistinct as n))"));

            var row = Json(aggregate).GetProperty("value").EnumerateArray().Single();
            Assert.That(row.GetProperty("n").GetDecimal(), Is.EqualTo(0));
            Assert.That(row.GetProperty("m").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(Json(groupby).GetProperty("value").GetArrayLength(), Is.EqualTo(0));
        }

        [TestCase("aggregate($count as N)")]
        [TestCase("aggregate(OrderID with count as N)")]
        public async Task 公式の一覧に無い件数の書き方は断る(string apply)
        {
            Assert.That(ErrorOf(await EncodedAsync("GET", "Orders", Q("$apply", apply))).Code, Is.EqualTo("-1002"));
        }

        [TestCase("Prefecture eq ''")]
        [TestCase("Prefecture ne ''")]
        [TestCase("contains(Prefecture,'')")]
        public async Task 長さ0の文字のリテラルは断る(string filter)
        {
            var (status, code, message) = ErrorOf(await EncodedAsync("GET", "Customers", Q("$filter", filter)));
            Assert.That((status, code), Is.EqualTo((400, "-1002")));
            Assert.That(message, Does.StartWith("Error: parse failure in URL at:"));
        }

        [Test]
        public async Task 書き込みの長さ0の文字は空として保存する()
        {
            var response = await EncodedAsync("PATCH", "Customers('C-001')", body: "{\"Prefecture\":\"\"}", ifMatch: "*");

            Assert.That(response.Status, Is.EqualTo(200));
            Assert.That(_h.Mock.GetRow("Customers", "C-001")!["Prefecture"], Is.Null);
        }

        [Test]
        public async Task 区切りのカンマが符号化されていれば断る()
        {
            var select = await EncodedAsync("GET", "Customers", "$select=CustomerID%2CPrefecture");
            var orderBy = await EncodedAsync("GET", "Customers", "$orderby=Prefecture%2CCustomerID");
            var argument = await EncodedAsync("GET", "Customers", "$filter=contains(Prefecture%2C%27%E6%9D%B1%27)");

            Assert.That(ErrorOf(select), Is.EqualTo((400, "8309", "The field named 'CustomerID,Prefecture' does not exist in a specified table (9)")));
            Assert.That(ErrorOf(orderBy).Code, Is.EqualTo("8309"));
            Assert.That(ErrorOf(argument).Code, Is.EqualTo("-1002"));
            //生のカンマは通る
            Assert.That(Keys(await EncodedAsync("GET", "Customers", Q("$select", "CustomerID,Prefecture") + "&" + Q("$filter", "contains(Prefecture,'東')")), "CustomerID"),
                Is.EqualTo(_h.Rows("Customers").Where(e => e.Text("Prefecture")?.Contains('東') == true).Select(e => e.Text("CustomerID"))));
        }

        [Test]
        public async Task 日時の値のコロンが符号化されていれば断り文字の値の中は通る()
        {
            var encoded = await EncodedAsync("GET", "Customers", "$filter=UpdatedAt%20ge%202026-12-02T00%3A00%3A00Z");
            var raw = await EncodedAsync("GET", "Customers", "$filter=UpdatedAt%20ge%202026-09-01T00:00:00Z&$select=CustomerID");
            _h.Mock.AddRow("Customers", new Dictionary<string, object?> { ["CustomerID"] = "C-950", ["会社名"] = "x", ["Prefecture"] = "a,b:c" });
            var inString = await EncodedAsync("GET", "Customers", "$filter=Prefecture%20eq%20%27a%2Cb%3Ac%27&$select=CustomerID");

            Assert.That(ErrorOf(encoded).Code, Is.EqualTo("-1002"));
            Assert.That(Keys(raw, "CustomerID"), Is.EqualTo(_h.Rows("Customers").Where(e => e.Value("UpdatedAt") is DateTime t && t >= new DateTime(2026, 9, 1)).Select(e => e.Text("CustomerID"))));
            Assert.That(Keys(inString, "CustomerID"), Is.EqualTo(new[] { "C-950" }));
        }

        [TestCase("2026-09-01T00:00:00+09:00", "-1002")]
        [TestCase("2026-09-01T00:00:00", "-1002")]
        [TestCase("2026-09-01T00:00:00Z", null)]
        [TestCase("2026-09-01T00:00:00.5Z", null)]
        [TestCase("2026-09-01", null)]
        public async Task 日時のリテラルはZで終わるものと日付だけを受け付ける(string literal, string? code)
        {
            var response = await EncodedAsync("GET", "Customers", Q("$filter", "UpdatedAt ge " + literal) + "&$select=CustomerID");

            Assert.That(ErrorOf(response).Code, Is.EqualTo(code));
            if (code == null) Assert.That(Keys(response, "CustomerID"), Has.Count.EqualTo(_h.Rows("Customers").Count(e => e.Value("UpdatedAt") is DateTime t && t >= new DateTime(2026, 9, 1))));
        }

        [Test]
        public async Task URLは8176バイトまで通り超えると414()
        {
            //HTTP を通して確かめる (TestServer が受けたままの URL の長さ)
            using var client = new HttpClient(_h.Handler, false);
            client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes(_h.Mock.User + ":" + _h.Mock.Password)));
            string Url(int length)
            {
                var head = $"{MockFileMaker.BasePath}/{_h.Mock.Database}/Customers?$filter=CustomerID%20eq%20%27";
                return MockHarness.Host + head + new string('x', length - head.Length - 3) + "%27";
            }

            using var fits = await client.GetAsync(Url(MockFileMaker.MaxUrlBytes));
            using var tooLong = await client.GetAsync(Url(MockFileMaker.MaxUrlBytes + 1));

            Assert.That(fits.StatusCode, Is.EqualTo(System.Net.HttpStatusCode.OK));
            Assert.That(tooLong.StatusCode, Is.EqualTo(System.Net.HttpStatusCode.RequestUriTooLong));
            Assert.That(tooLong.Content.Headers.ContentType?.MediaType, Is.EqualTo("text/html"));
            Assert.That(_h.Mock.Requests.Select(e => Encoding.UTF8.GetByteCount(e.PathAndQuery)), Is.EqualTo(new[] { MockFileMaker.MaxUrlBytes, MockFileMaker.MaxUrlBytes + 1 }));
        }

        [Test]
        public async Task 無いファイルは501と802でmetadataはXMLのエラー()
        {
            var table = await EncodedAsync("GET", "Customers", database: "NoSuchFile");
            var metadata = await EncodedAsync("GET", "$metadata", database: "NoSuchFile");

            Assert.That(ErrorOf(table), Is.EqualTo((501, "802", "(802): Unable to open file")));
            Assert.That(metadata.Status, Is.EqualTo(501));
            var error = XDocument.Parse(metadata.Body!).Root!;
            Assert.That(error.Name, Is.EqualTo(XName.Get("error", "http://docs.oasis-open.org/odata/ns/metadata")));
            Assert.That(error.Elements().Select(e => (e.Name.LocalName, e.Value)), Is.EqualTo(new[] { ("code", "802"), ("message", "(802): Unable to open file") }));

            //コネクターは JSON でも XML でも NotFound と 802 にする
            await _h.DisposeAsync();
            _h = await MockHarness.StartAsync(edit: e => e.Database = "NoSuchFile");
            var e1 = Assert.ThrowsAsync<Server.FileMakerException>(() => _h.Connection.GetTableDefinitionsAsync())!;
            Assert.That((e1.Kind, e1.ErrorCode, e1.Message.Contains("Unable to open file")), Is.EqualTo((Server.FileMakerErrorKind.NotFound, "802", true)));
        }

        [Test]
        public async Task 無い表と無い列と誤ったパスワードのエラーは実物の形()
        {
            Assert.That(ErrorOf(await EncodedAsync("GET", "Invoices")), Is.EqualTo((404, "-1020", "Table 'Invoices' not defined in database")));
            Assert.That(ErrorOf(await EncodedAsync("GET", "Customers", "$select=NoSuchField")), Is.EqualTo((400, "8309", "The field named 'NoSuchField' does not exist in a specified table (9)")));
            Assert.That(ErrorOf(await EncodedAsync("GET", "Customers", password: "wrong")), Is.EqualTo((401, "212", "(212): Invalid account/password")));
        }

        [Test]
        public async Task 無いキーの削除とIfMatchつきの更新は404と1023()
        {
            Assert.That(ErrorOf(await EncodedAsync("DELETE", "Orders(9999)")), Is.EqualTo((404, "-1023", "Specified record to be deleted not found")));
            Assert.That(ErrorOf(await EncodedAsync("PATCH", "Orders(9999)", body: "{\"Note\":\"x\"}", ifMatch: "*")), Is.EqualTo((404, "-1023", "Specified record to be updated not found")));
        }

        [Test]
        public async Task 条件つきの更新は200と件数のヘッダーで0件でも行を作らずIfMatchは見ない()
        {
            var before = _h.Rows("Orders").Count;
            var targets = _h.Rows("Orders").Where(e => e.Number("Amount") > 40000).Select(e => e.Number("OrderID")).ToList();

            var updated = await EncodedAsync("PATCH", "Orders", Q("$filter", "Amount gt 40000"), ifMatch: "\"3\"", body: "{\"Note\":\"大口\"}");
            var none = await EncodedAsync("PATCH", "Orders", Q("$filter", "OrderID eq 9999"), body: "{\"Note\":\"x\"}");

            Assert.That(targets, Is.Not.Empty);
            Assert.That((updated.Status, updated.Headers["fmodata.affected_rows"]), Is.EqualTo((200, targets.Count.ToString())));
            Assert.That(updated.Headers.ContainsKey("ETag"), Is.False);
            Assert.That(_h.Rows("Orders").Where(e => e.Text("Note") == "大口").Select(e => e.Number("OrderID")), Is.EquivalentTo(targets));
            Assert.That((none.Status, none.Headers["fmodata.affected_rows"]), Is.EqualTo((200, "0")));
            Assert.That(_h.Rows("Orders"), Has.Count.EqualTo(before));
        }

        [Test]
        public async Task 条件つきの削除は204と件数のヘッダー()
        {
            var targets = _h.Rows("AuditLog").Where(e => e.Text("Action") == "Update").ToList();

            var deleted = await EncodedAsync("DELETE", "AuditLog", Q("$filter", "Action eq 'Update'"));
            var none = await EncodedAsync("DELETE", "AuditLog", Q("$filter", "Action eq 'NoSuchAction'"));

            Assert.That(targets, Is.Not.Empty);
            Assert.That((deleted.Status, deleted.Headers["fmodata.affected_rows"]), Is.EqualTo((204, targets.Count.ToString())));
            Assert.That((none.Status, none.Headers["fmodata.affected_rows"]), Is.EqualTo((204, "0")));
            Assert.That(_h.Rows("AuditLog").Any(e => e.Text("Action") == "Update"), Is.False);
        }

        [Test]
        public async Task containsはパーセントと下線がワイルドカードでバックスラッシュがエスケープ()
        {
            var values = new Dictionary<string, string>
            {
                ["C-801"] = "abc", ["C-802"] = "ABC", ["C-803"] = "a%c", ["C-804"] = "a_c", ["C-805"] = "a\\c", ["C-806"] = "ａｂｃ", ["C-807"] = "アイウ", ["C-808"] = "あいう",
            };
            foreach (var (id, value) in values) _h.Mock.AddRow("Customers", new Dictionary<string, object?> { ["CustomerID"] = id, ["会社名"] = "x", ["Prefecture"] = value });
            async Task<List<string>> Find(string filter)
                => Keys(await EncodedAsync("GET", "Customers", Q("$filter", filter) + "&" + Q("$select", "CustomerID")), "CustomerID");

            //大文字小文字・全角半角・ひらがなカタカナを区別する
            Assert.That(await Find("contains(Prefecture,'abc')"), Is.EqualTo(new[] { "C-801" }));
            Assert.That(await Find("contains(Prefecture,'アイ')"), Is.EqualTo(new[] { "C-807" }));
            //% は任意の文字の並び・_ は任意の 1 文字
            Assert.That(await Find("contains(Prefecture,'a%c')"), Is.EqualTo(new[] { "C-801", "C-803", "C-804", "C-805" }));
            Assert.That(await Find("contains(Prefecture,'a_c')"), Is.EqualTo(new[] { "C-801", "C-803", "C-804", "C-805" }));
            //\ を前に付ければ文字
            Assert.That(await Find("contains(Prefecture,'a\\%c')"), Is.EqualTo(new[] { "C-803" }));
            Assert.That(await Find("contains(Prefecture,'a\\_c')"), Is.EqualTo(new[] { "C-804" }));
            Assert.That(await Find("contains(Prefecture,'a\\\\c')"), Is.EqualTo(new[] { "C-805" }));
            //eq は文字どおり (大文字小文字を区別する)
            Assert.That(await Find("Prefecture eq 'a%c'"), Is.EqualTo(new[] { "C-803" }));
            Assert.That(await Find("Prefecture eq 'abc'"), Is.EqualTo(new[] { "C-801" }));
        }

        [Test]
        public async Task neとnotの比較は列が空の行を返さず並びは序数で空は昇順の先頭()
        {
            var ne = await EncodedAsync("GET", "Customers", Q("$filter", "Prefecture ne '東京都'") + "&" + Q("$select", "CustomerID"));
            var not = await EncodedAsync("GET", "Customers", Q("$filter", "not (Prefecture eq '東京都')") + "&" + Q("$select", "CustomerID"));
            var asc = await EncodedAsync("GET", "Customers", Q("$orderby", "Prefecture,CustomerID") + "&" + Q("$select", "CustomerID"));
            var desc = await EncodedAsync("GET", "Customers", Q("$orderby", "Prefecture desc,CustomerID") + "&" + Q("$select", "CustomerID"));

            var rows = _h.Rows("Customers");
            var expected = rows.Where(e => e.Text("Prefecture") is { } p && p != "東京都").Select(e => e.Text("CustomerID")!).ToList();
            Assert.That(rows.Any(e => e.Text("Prefecture") == null), Is.True);
            Assert.That(Keys(ne, "CustomerID"), Is.EqualTo(expected));
            Assert.That(Keys(not, "CustomerID"), Is.EqualTo(expected));
            var ordered = rows.OrderBy(e => e.Text("Prefecture"), StringComparer.Ordinal).ThenBy(e => e.Text("CustomerID"), StringComparer.Ordinal).Select(e => e.Text("CustomerID")).ToList();
            Assert.That(Keys(asc, "CustomerID"), Is.EqualTo(ordered));
            Assert.That(Keys(desc, "CustomerID"), Is.EqualTo(rows.OrderByDescending(e => e.Text("Prefecture"), StringComparer.Ordinal).ThenBy(e => e.Text("CustomerID"), StringComparer.Ordinal).Select(e => e.Text("CustomerID"))));
        }
    }
}
