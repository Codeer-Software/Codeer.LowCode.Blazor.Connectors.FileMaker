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
            Assert.That(list.Query["$select"].Split(','), Does.Contain("ROWID").And.Contain("Action"));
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
            Assert.That(reread.Query["$select"], Is.EqualTo("ROWID"));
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
            Assert.That(join.Query["$select"].Split(','), Does.Contain("ROWID"));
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
    }
}
