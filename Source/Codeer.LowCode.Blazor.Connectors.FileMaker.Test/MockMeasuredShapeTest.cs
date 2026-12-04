using Codeer.LowCode.Blazor.Aggregation;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using FileMaker.Mock;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using static Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness.MockTestUtil;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>
    /// 実物 (FileMaker Server 26.0.3) で確かめた形をモックに写したところと、それに合わせたコネクターの動きを確かめる。
    /// 列の名前の "..."・数字を文字で送る (IEEE754Compatible)・$apply の結果のページ・記号のある名前のスクリプト・ロック中の行・アカウントの状態・続きのリンク。
    /// </summary>
    public class MockMeasuredShapeTest
    {
        MockHarness _h = null!;

        [SetUp]
        public async Task SetUp() => _h = await MockHarness.StartAsync();

        [TearDown]
        public async Task TearDown()
        {
            if (_h != null) await _h.DisposeAsync();
        }

        Task<MockResponse> RawAsync(string method, string resource, string? query = null, string? body = null, string? contentType = null, string? user = null, string? password = null)
            => _h.Mock.HandleAsync(new MockRequest
            {
                Method = method,
                Segments = new[] { _h.Mock.Database, resource },
                Query = query == null ? Array.Empty<KeyValuePair<string, string>>() : query.Split('&').Select(e => e.Split('=', 2))
                    .Select(e => new KeyValuePair<string, string>(Uri.UnescapeDataString(e[0]), e.Length < 2 ? string.Empty : Uri.UnescapeDataString(e[1]))).ToArray(),
                PathAndQuery = "/fmi/odata/v4/" + _h.Mock.Database + "/" + resource + (query == null ? string.Empty : "?" + query),
                Body = body,
                ContentType = contentType,
                Authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes((user ?? _h.Mock.User) + ":" + (password ?? _h.Mock.Password))),
                BaseUrl = MockHarness.Host,
            });

        static string ErrorCode(MockResponse response) => JsonDocument.Parse(response.Body!).RootElement.GetProperty("error").GetProperty("code").GetString()!;

        static string ErrorMessage(MockResponse response) => JsonDocument.Parse(response.Body!).RootElement.GetProperty("error").GetProperty("message").GetString()!;

        // ---------------------------------------------------------------- 1. 列の名前はいつも "..." で囲む (Id・Count は囲まないと実物が読めない)

        //列の名前が Id と Count の表 (実物は囲まない Id / Count を -1002 で断る)
        async Task StartReservedNamesAsync()
        {
            await _h.DisposeAsync();
            var mock = MockFileMaker.FromObject(new
            {
                database = "Sales",
                account = new { user = "mock_user", password = "mock-password" },
                tables = new Dictionary<string, object>
                {
                    ["Items"] = new
                    {
                        key = "Id",
                        fields = new Dictionary<string, object> { ["Id"] = "text", ["Count"] = "number", ["Name"] = "text" },
                        rows = new[]
                        {
                            new Dictionary<string, object> { ["Id"] = "I-1", ["Count"] = 3, ["Name"] = "a" },
                            new Dictionary<string, object> { ["Id"] = "I-2", ["Count"] = 1, ["Name"] = "b" },
                            new Dictionary<string, object> { ["Id"] = "I-3", ["Count"] = 3, ["Name"] = "c" },
                            new Dictionary<string, object> { ["Id"] = "I-4", ["Count"] = 2, ["Name"] = "d" },
                        },
                    },
                },
            });
            _h = await MockHarness.StartAsync(mock, editDesign: d =>
            {
                var m = new ModuleDesign { Name = "Item", DataSourceName = TestConnections.DataSourceName, DbTable = "Items", CanCreate = true, CanUpdate = true, CanDelete = true };
                m.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "Id", IsManualInput = true });
                m.Fields.Add(new NumberFieldDesign { Name = "Quantity", DbColumn = "Count" });
                m.Fields.Add(new TextFieldDesign { Name = "Name", DbColumn = "Name" });
                ((IEditableModuleDesign)d.Modules).Add(m);
            });
        }

        [TestCase("$select=Id")]
        [TestCase("$select=count")]
        [TestCase("$filter=Count%20gt%201")]
        [TestCase("$orderby=Id")]
        public async Task モックは囲まないIdとCountを実物と同じく400と1002で断る(string query)
        {
            await StartReservedNamesAsync();
            var response = await RawAsync("GET", "Items", query);
            Assert.That((response.Status, ErrorCode(response)), Is.EqualTo((400, "-1002")));
            Assert.That(ErrorMessage(response), Does.StartWith("Error: parse failure in URL at: '"));
            //囲めば読める
            Assert.That((await RawAsync("GET", "Items", "$select=%22Id%22,%22Count%22&$filter=%22Count%22%20gt%201&$orderby=%22Id%22")).Status, Is.EqualTo(200));
        }

        [Test]
        public async Task 列の名前がIdとCountの表を読み絞り並べ集計し書ける()
        {
            await StartReservedNamesAsync();

            var list = await _h.IO.GetListAsync(new SearchCondition("Item")
            {
                Condition = Match("Quantity.Value", MatchComparison.GreaterThanOrEqual, MultiTypeValue.Create(2m)),
                SortConditions = { new SortCondition { Variable = "Quantity.Value" }, new SortCondition { Variable = "Id.Value", IsDescending = true } },
            }, 0);
            Assert.That(list.Items.Select(Id), Is.EqualTo(new[] { "I-4", "I-3", "I-1" }));
            var read = _h.ListRequests("Items").Last();
            Assert.That(read.Query["$filter"], Is.EqualTo("\"Count\" ge 2"));
            Assert.That(read.Query["$orderby"], Does.StartWith("\"Count\",\"Id\" desc"));

            var condition = new AggregateCondition("Item");
            condition.Groups.Add(new ValueGroup { Variable = "Quantity.Value" });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Count });
            var result = await _h.IO.AggregateAsync(condition);
            Assert.That(result.Rows.ToDictionary(e => Convert.ToDecimal(e.Key(0), CultureInfo.InvariantCulture), e => e.Number(0)),
                Is.EquivalentTo(new Dictionary<decimal, decimal?> { [1m] = 1m, [2m] = 1m, [3m] = 2m }));
            Assert.That(_h.Mock.Requests.Last(e => e.Query.ContainsKey("$apply")).Query["$apply"], Does.StartWith("groupby((\"Count\"),aggregate(\"Id\" with countdistinct"));

            var data = new ModuleData { Name = "Item" };
            data.Fields["Id"] = new IdFieldData { Value = "I-2" };
            data.Fields["Quantity"] = new NumberFieldData { Value = 9m };
            var submit = await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "Item", Id = "I-2", Update = new() { data } } });
            Assert.That(submit.Single().ExceptionMessage, Is.Null.Or.Empty);
            Assert.That(_h.Mock.GetRow("Items", "I-2")!.Number("Count"), Is.EqualTo(9m));
        }

        // ---------------------------------------------------------------- 2. 数字は文字で送る (JSON の数は実物が 6 桁に丸める)

        [TestCase("1234567.5")]
        [TestCase("0.123456789")]
        [TestCase("-0.000001234567891")]
        [TestCase("123456789012345")]
        [TestCase("12345.1234567890")]
        [TestCase("-98765.4321098765")]
        public async Task 数字は桁を落とさずに書いて読める(string text)
        {
            var value = decimal.Parse(text, CultureInfo.InvariantCulture);
            var updated = await _h.Connector.UpdateAsync(new ConnectorUpdateCommand
            {
                TableName = "Customers",
                Key = new() { new() { ColumnName = "CustomerID", Value = "C-001" } },
                Values = new() { new() { ColumnName = "CreditLimit", Value = value } },
            });
            Assert.That(updated.IsUpdated, Is.True);

            var patch = _h.WriteRequests.Single();
            Assert.That(patch.ContentType, Is.EqualTo("application/json; IEEE754Compatible=true"));
            Assert.That(JsonDocument.Parse(patch.Body!).RootElement.GetProperty("CreditLimit").GetString(), Is.EqualTo(value.ToString(CultureInfo.InvariantCulture)));
            Assert.That(_h.Mock.GetRow("Customers", "C-001")!.Number("CreditLimit"), Is.EqualTo(value));

            var rows = (await _h.Connector.SelectAsync(new ConnectorSelectQuery
            {
                Source = new() { TableName = "Customers", Where = new ConnectorCompareCondition { Column = new() { Name = "CustomerID" }, Comparison = ConnectorComparison.Equal, Value = "C-001" } },
                Columns = new() { new() { Name = "CreditLimit" } },
            })).Rows;
            Assert.That(rows.Single()[0], Is.EqualTo(value));
        }

        [Test]
        public async Task 作成でも数字を文字で送る()
        {
            var data = new ModuleData { Name = "Customer" };
            data.Fields["Id"] = new IdFieldData { Value = "C-900" };
            data.Fields["CompanyName"] = new TextFieldData { Value = "桁の確認" };
            data.Fields["CreditLimit"] = new NumberFieldData { Value = 1234567.5m };
            var result = await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "Customer", Add = new() { data } } });

            Assert.That(result.Single().ExceptionMessage, Is.Null.Or.Empty);
            var post = _h.WriteRequests.Single();
            Assert.That(post.ContentType, Is.EqualTo("application/json; IEEE754Compatible=true"));
            Assert.That(JsonDocument.Parse(post.Body!).RootElement.GetProperty("CreditLimit").GetString(), Is.EqualTo("1234567.5"));
            Assert.That(_h.Mock.GetRow("Customers", "C-900")!.Number("CreditLimit"), Is.EqualTo(1234567.5m));
        }

        [Test]
        public async Task モックはJSONの数の整数でない値を有効数字6桁に丸め文字の数はIEEE754Compatibleのときだけ受け付ける()
        {
            //JSON の数: 整数はそのまま・整数でない値は有効数字 6 桁 (実物 26.0.3)
            Assert.That((await RawAsync("PATCH", "Customers('C-001')", body: """{"CreditLimit":1234567.5}""", contentType: "application/json")).Status, Is.EqualTo(200));
            Assert.That(_h.Mock.GetRow("Customers", "C-001")!.Number("CreditLimit"), Is.EqualTo(1234570m));
            Assert.That((await RawAsync("PATCH", "Customers('C-001')", body: """{"CreditLimit":0.123456789}""", contentType: "application/json")).Status, Is.EqualTo(200));
            Assert.That(_h.Mock.GetRow("Customers", "C-001")!.Number("CreditLimit"), Is.EqualTo(0.123457m));
            Assert.That((await RawAsync("PATCH", "Customers('C-001')", body: """{"CreditLimit":123456789012345}""", contentType: "application/json")).Status, Is.EqualTo(200));
            Assert.That(_h.Mock.GetRow("Customers", "C-001")!.Number("CreditLimit"), Is.EqualTo(123456789012345m));

            //文字の数: IEEE754Compatible=true ならそのまま・無ければ 400 / 8309
            Assert.That((await RawAsync("PATCH", "Customers('C-001')", body: """{"CreditLimit":"1234567.5"}""", contentType: "application/json; IEEE754Compatible=true")).Status, Is.EqualTo(200));
            Assert.That(_h.Mock.GetRow("Customers", "C-001")!.Number("CreditLimit"), Is.EqualTo(1234567.5m));
            var plain = await RawAsync("PATCH", "Customers('C-001')", body: """{"CreditLimit":"1"}""", contentType: "application/json");
            Assert.That((plain.Status, ErrorCode(plain), ErrorMessage(plain)), Is.EqualTo((400, "8309", "Incompatible types in assignment.")));
            //数として読めない文字も 8309
            var text = await RawAsync("PATCH", "Customers('C-001')", body: """{"CreditLimit":"abc"}""", contentType: "application/json; IEEE754Compatible=true");
            Assert.That((text.Status, ErrorCode(text)), Is.EqualTo((400, "8309")));
            Assert.That(_h.Mock.GetRow("Customers", "C-001")!.Number("CreditLimit"), Is.EqualTo(1234567.5m));
        }

        // ---------------------------------------------------------------- 3. $apply の結果は 1 回 10,000 組まで → 軸で並べてページで読む

        async Task<AggregateResult> AggregateByKeyAsync(int rows)
        {
            for (var i = 0; i < rows; i++)
                _h.Mock.AddRow("Staff", new Dictionary<string, object?> { ["StaffID"] = "G" + i.ToString("00000", CultureInfo.InvariantCulture), ["氏名"] = "x" });
            _h.Mock.ClearRequests();
            var condition = new AggregateCondition("Staff");
            condition.Groups.Add(new ValueGroup { Variable = "Id.Value" });
            condition.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Count });
            return await _h.IO.AggregateAsync(condition);
        }

        List<MockRecordedRequest> ApplyRequests => _h.Mock.Requests.Where(e => e.Query.ContainsKey("$apply")).ToList();

        [Test]
        public async Task 一万組を超える集計はページに分けて全部読む()
        {
            //MaxRows (既定 10,000) を上げておく
            await _h.DisposeAsync();
            _h = await MockHarness.StartAsync(edit: s => s.MaxRows = 20000);
            var before = _h.Rows("Staff").Count;
            var result = await AggregateByKeyAsync(10050);

            Assert.That(result.Rows, Has.Count.EqualTo(before + 10050));
            Assert.That(result.Rows.Select(e => (string)e.Key(0)!).Distinct().Count(), Is.EqualTo(before + 10050));
            Assert.That(result.Rows.All(e => e.Number(0) == 1m), Is.True);
            var applies = ApplyRequests;
            Assert.That(applies.Select(e => (e.Query["$orderby"], e.Query["$top"], e.Query["$skip"])),
                Is.EqualTo(new[] { ("\"StaffID\"", "10000", "0"), ("\"StaffID\"", "10000", "10000") }));
        }

        [Test]
        public async Task ちょうど一万組の集計は続きが空なのを確かめて終わる()
        {
            var before = _h.Rows("Staff").Count;
            var result = await AggregateByKeyAsync(10000 - before);

            Assert.That(result.Rows, Has.Count.EqualTo(10000));
            Assert.That(ApplyRequests.Select(e => e.Query["$skip"]), Is.EqualTo(new[] { "0", "10000" }));
        }

        [Test]
        public async Task 集計の組がMaxRowsを超えたらエラーで黙って切らない()
        {
            //MaxRows は既定の 10,000
            Assert.That(_h.Connection.Settings.MaxRows, Is.EqualTo(10000));
            var ex = Assert.ThrowsAsync<FileMakerException>(() => AggregateByKeyAsync(10050));
            Assert.That(ex!.Message, Does.Contain("10000"));
        }

        [Test]
        public async Task モックはapplyの結果を1回10000組までにし並びとtopとskipを当てる()
        {
            for (var i = 0; i < 10005; i++)
                _h.Mock.AddRow("Staff", new Dictionary<string, object?> { ["StaffID"] = "G" + i.ToString("00000", CultureInfo.InvariantCulture), ["氏名"] = "x" });
            var all = await RawAsync("GET", "Staff", "$apply=" + OData.EscapeQueryValue("groupby((\"StaffID\"),aggregate(\"StaffID\" with countdistinct as n))"));
            Assert.That(all.Status, Is.EqualTo(200), all.Body);
            var values = JsonDocument.Parse(all.Body!).RootElement;
            Assert.That(values.GetProperty("value").GetArrayLength(), Is.EqualTo(10000));
            //続きのリンクは付かない (実物 26.0.3)
            Assert.That(values.TryGetProperty("@nextLink", out _) || values.TryGetProperty("@odata.nextLink", out _), Is.False);

            var page = await RawAsync("GET", "Staff", "$apply=" + OData.EscapeQueryValue("groupby((\"StaffID\"),aggregate(\"StaffID\" with countdistinct as n))") + "&$orderby=" + Uri.EscapeDataString("\"StaffID\" desc") + "&$top=2&$skip=1");
            Assert.That(page.Status, Is.EqualTo(200), page.Body);
            Assert.That(JsonDocument.Parse(page.Body!).RootElement.GetProperty("value").EnumerateArray().Select(e => e.GetProperty("StaffID").GetString()),
                Is.EqualTo(_h.Rows("Staff").Select(e => e.Text("StaffID")).OrderByDescending(e => e, StringComparer.Ordinal).Skip(1).Take(2)));
        }

        // ---------------------------------------------------------------- 5. 名前に ( ) / & のあるスクリプトは $metadata の ID で呼ぶ

        List<MockRecordedRequest> ScriptPosts => _h.Mock.Requests.Where(e => e.Method == "POST").ToList();

        [Test]
        public async Task 記号のある名前のスクリプトは1002のあとmetadataのIDで1回だけ呼び直す()
        {
            _h.Mock.ClearRequests();
            var result = await _h.Connection.RunScriptAsync("月次集計 (前月&当月)", null);

            Assert.That((result.Code, result.ResultParameter), Is.EqualTo((0, "集計しました")));
            var posts = ScriptPosts;
            Assert.That(posts.Select(e => e.Segments[1]), Is.EqualTo(new[] { "Script.月次集計 (前月&当月)", "Script.FMSID:6" }));
            Assert.That(_h.Mock.Requests.Count(e => e.Segments.Count == 2 && e.Segments[1] == "$metadata"), Is.EqualTo(1));

            //ID は 1 回読めば覚えている
            _h.Mock.ClearRequests();
            await _h.Connection.RunScriptAsync("月次集計 (前月&当月)", null);
            Assert.That(_h.Mock.Requests.Count(e => e.Segments.Count == 2 && e.Segments[1] == "$metadata"), Is.EqualTo(0));
        }

        [Test]
        public async Task 記号のある名前でmetadataに無いスクリプトは元の1002のエラー()
        {
            _h.Mock.ClearRequests();
            var ex = Assert.ThrowsAsync<FileMakerException>(() => _h.Connection.RunScriptAsync("無い (スクリプト)", null));
            Assert.That(ex!.ErrorCode, Is.EqualTo("-1002"));
            Assert.That(ScriptPosts, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task 名前で呼べるスクリプトの1002以外の失敗は呼び直さない()
        {
            _h.Mock.ClearRequests();
            var ex = Assert.ThrowsAsync<FileMakerException>(() => _h.Connection.RunScriptAsync("NoSuchScript", null));
            Assert.That(ex!.ErrorCode, Is.EqualTo("-1029"));
            Assert.That(ScriptPosts, Has.Count.EqualTo(1));
            Assert.That(_h.Mock.Requests.Any(e => e.Segments.Count == 2 && e.Segments[1] == "$metadata"), Is.False);
        }

        [Test]
        public async Task モックは記号のある名前のスクリプトを名前では400と1002で断りIDなら実行する()
        {
            var byName = await RawAsync("POST", "Script." + "月次集計 (前月&当月)");
            Assert.That((byName.Status, ErrorCode(byName), ErrorMessage(byName)), Is.EqualTo((400, "-1002", "Error: parse failure in URL at: ')'")));
            var byId = await RawAsync("POST", "Script.FMSID:6");
            Assert.That(byId.Status, Is.EqualTo(200));
            Assert.That(JsonDocument.Parse(byId.Body!).RootElement.GetProperty("scriptResult").GetProperty("resultParameter").GetString(), Is.EqualTo("集計しました"));
            //$metadata の Action の注釈に ID・EnumType に値一覧
            var metadata = await RawAsync("GET", "$metadata");
            Assert.That(metadata.Body, Does.Contain("<Action Name=\"Script.月次集計 (前月&amp;当月)\">"));
            Assert.That(metadata.Body, Does.Contain("<Annotation Term=\"com.filemaker.odata.ScriptID\" String=\"FMSID:6\" />"));
            Assert.That(metadata.Body, Does.Contain("<EnumType Name=\"区分 A/B (テスト)\">"));
            Assert.That(metadata.Body, Does.Contain("<Member Name=\"C &amp; D\" />"));
        }

        // ---------------------------------------------------------------- アカウントの状態 (スクリプトの権限・無効)

        [Test]
        public async Task スクリプトを実行できないアカウントは200でコード9()
        {
            _h.Mock.Accounts.Add(new MockAccount { User = "noscript@example.com", Password = "mock-noscript", CanRunScripts = false });
            var response = await RawAsync("POST", "Script.Ping", user: "noscript@example.com", password: "mock-noscript");
            Assert.That(response.Status, Is.EqualTo(200));
            Assert.That(JsonDocument.Parse(response.Body!).RootElement.GetProperty("scriptResult").GetProperty("code").GetInt32(), Is.EqualTo(9));

            //ログインの確認: アカウントを返すスクリプトが 9 なら Failed
            var result = await _h.Connection.VerifyAccountAsync("noscript@example.com", "mock-noscript", "CLBIdentity");
            Assert.That(result.Status, Is.EqualTo(FileMakerAccountStatus.Failed));
            Assert.That(result.Message, Does.Contain("error 9"));
        }

        [Test]
        public async Task 無効にしたアカウントは正しいパスワードでも401と210()
        {
            _h.Mock.Accounts.Add(new MockAccount { User = "inactive@example.com", Password = "mock-inactive", Inactive = true });
            var response = await RawAsync("GET", "Customers", user: "inactive@example.com", password: "mock-inactive");
            Assert.That((response.Status, ErrorCode(response)), Is.EqualTo((401, "210")));

            var result = await _h.Connection.VerifyAccountAsync("inactive@example.com", "mock-inactive");
            Assert.That(result.Status, Is.EqualTo(FileMakerAccountStatus.InvalidCredentials));
        }

        // ---------------------------------------------------------------- 入力値の制限と値一覧のシステムの表

        [Test]
        public async Task モックの入力値の制限は実物と同じコード()
        {
            await _h.DisposeAsync();
            var mock = MockFileMaker.FromObject(new
            {
                database = "Sales",
                account = new { user = "mock_user", password = "mock-password" },
                valueLists = new Dictionary<string, object> { ["区分"] = new[] { "A", "C & D" } },
                tables = new Dictionary<string, object>
                {
                    ["Validations"] = new
                    {
                        key = "ValidationID",
                        fields = new Dictionary<string, object>
                        {
                            ["ValidationID"] = "text",
                            ["Required"] = new { type = "text", required = true },
                            ["UniqueText"] = new { type = "text", unique = true },
                            ["MaxLength"] = new { type = "text", maxLength = 5 },
                            ["Kubun"] = new { type = "text", valueList = "区分", memberOfValueList = true },
                            ["Shown"] = new { type = "text", valueList = "区分" },
                        },
                        rows = new[] { new Dictionary<string, object> { ["ValidationID"] = "V-1", ["Required"] = "x", ["UniqueText"] = "u1" } },
                    },
                },
            });
            _h = await MockHarness.StartAsync(mock);
            async Task<(int, string)> Post(string body)
            {
                var response = await RawAsync("POST", "Validations", body: body, contentType: "application/json");
                return (response.Status, response.Status < 300 ? string.Empty : ErrorCode(response));
            }
            async Task<(int, string)> Patch(string body)
            {
                var response = await RawAsync("PATCH", "Validations('V-1')", body: body, contentType: "application/json");
                return (response.Status, response.Status < 300 ? string.Empty : ErrorCode(response));
            }

            Assert.Multiple(async () =>
            {
                Assert.That(await Post("""{"ValidationID":"V-2"}"""), Is.EqualTo((400, "509")), "作成で必須の列が無い");
                Assert.That(await Post("""{"ValidationID":"V-2","Required":"x","UniqueText":"u1"}"""), Is.EqualTo((400, "504")), "一意の重複");
                Assert.That(await Post("""{"ValidationID":"V-1","Required":"x"}"""), Is.EqualTo((400, "504")), "主キーの重複");
                Assert.That(await Post("""{"ValidationID":"V-2","Required":"x","MaxLength":"あいうえおか"}"""), Is.EqualTo((400, "511")), "最大文字数");
                Assert.That(await Post("""{"ValidationID":"V-2","Required":"x","Kubun":"c & d"}"""), Is.EqualTo((400, "506")), "値一覧の外 (大文字小文字違い)");
                //値一覧を付けただけ (入力値の制限なし) の列は値一覧の外の値も書ける
                Assert.That(await Post("""{"ValidationID":"V-2","Required":"x","Kubun":"C & D","Shown":"Z","MaxLength":"あいうえお"}"""), Is.EqualTo((201, string.Empty)), "制限を満たす");
                //更新で必須の列を空にすると 509 でなく 8309
                Assert.That(await Patch("""{"Required":null}"""), Is.EqualTo((400, "8309")), "更新で必須を null");
                Assert.That(await Patch("""{"Required":""}"""), Is.EqualTo((400, "8309")), "更新で必須を長さ 0 の文字");
            });
        }

        [Test]
        public async Task モックは記号のある名前の値一覧のシステムの表を400と1002で断る()
        {
            var response = await RawAsync("GET", "FileMaker_ValueList_区分 A/B (テスト)");
            Assert.That((response.Status, ErrorCode(response)), Is.EqualTo((400, "-1002")));
            Assert.That((await RawAsync("GET", "FileMaker_ValueList_商品分類")).Status, Is.EqualTo(200));
        }

        // ---------------------------------------------------------------- ロック中の行 (ほかの利用者が編集中)

        [Test]
        public async Task ロック中の行への更新と削除は301の例外で読み出しは通る()
        {
            _h.Mock.LockRow("Customers", "C-001");
            var key = new ConnectorColumnValue { ColumnName = "CustomerID", Value = "C-001" };

            var plain = Assert.ThrowsAsync<FileMakerException>(() => _h.Connector.UpdateAsync(new ConnectorUpdateCommand
            {
                TableName = "Customers", Key = new() { key }, Values = new() { new() { ColumnName = "Prefecture", Value = "大阪府" } },
            }));
            var conditional = Assert.ThrowsAsync<FileMakerException>(() => _h.Connector.UpdateAsync(new ConnectorUpdateCommand
            {
                TableName = "Customers", Key = new() { key }, Values = new() { new() { ColumnName = "Prefecture", Value = "大阪府" } },
                ExpectedVersion = new() { ColumnName = "Status", Value = "Active" },
            }));
            var delete = Assert.ThrowsAsync<FileMakerException>(() => _h.Connector.DeleteAsync(new ConnectorDeleteCommand { TableName = "Customers", Key = new() { key } }));
            Assert.That(new[] { plain!.ErrorCode, conditional!.ErrorCode, delete!.ErrorCode }, Is.All.EqualTo("301"));
            Assert.That(plain.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));

            var before = _h.Mock.GetRow("Customers", "C-001")!.Text("Prefecture");
            var rows = (await _h.Connector.SelectAsync(new ConnectorSelectQuery
            {
                Source = new() { TableName = "Customers", Where = new ConnectorCompareCondition { Column = new() { Name = "CustomerID" }, Comparison = ConnectorComparison.Equal, Value = "C-001" } },
                Columns = new() { new() { Name = "Prefecture" } },
            })).Rows;
            Assert.That(rows.Single()[0], Is.EqualTo(before));

            _h.Mock.UnlockRow("Customers", "C-001");
            Assert.That((await _h.Connector.UpdateAsync(new ConnectorUpdateCommand
            {
                TableName = "Customers", Key = new() { key }, Values = new() { new() { ColumnName = "Prefecture", Value = "大阪府" } },
            })).IsUpdated, Is.True);
        }

        // ---------------------------------------------------------------- 条件つきの PATCH・続きのリンク・件数

        [Test]
        public async Task モックの条件つきのPATCHは更新後も条件に合う行をvalueに入れて返す()
        {
            var hit = await RawAsync("PATCH", "Customers", "$filter=" + Uri.EscapeDataString("\"CustomerID\" eq 'C-001'"), """{"Prefecture":"京都府"}""", "application/json");
            var json = JsonDocument.Parse(hit.Body!).RootElement;
            Assert.That(hit.Status, Is.EqualTo(200));
            Assert.That(json.GetProperty("value").EnumerateArray().Select(e => (e.GetProperty("CustomerID").GetString(), e.GetProperty("Prefecture").GetString())),
                Is.EqualTo(new[] { ("C-001", "京都府") }));

            var none = await RawAsync("PATCH", "Customers", "$filter=" + Uri.EscapeDataString("\"CustomerID\" eq 'C-999'"), """{"Prefecture":"京都府"}""", "application/json");
            Assert.That(JsonDocument.Parse(none.Body!).RootElement.GetProperty("value").GetArrayLength(), Is.EqualTo(0));

            //更新したフィールドの条件: 書いた (affected_rows 1) が、更新後は条件に合わないので value は空 (実物 26.0.3 と同じ)
            var changed = await RawAsync("PATCH", "Customers", "$filter=" + Uri.EscapeDataString("(\"CustomerID\" eq 'C-001') and (\"Prefecture\" eq '京都府')"), """{"Prefecture":"奈良県"}""", "application/json");
            Assert.That(changed.Headers["fmodata.affected_rows"], Is.EqualTo("1"));
            Assert.That(JsonDocument.Parse(changed.Body!).RootElement.GetProperty("value").GetArrayLength(), Is.EqualTo(0));
            Assert.That(_h.Rows("Customers").Single(e => (string?)e["CustomerID"] == "C-001")["Prefecture"], Is.EqualTo("奈良県"));
        }

        [Test]
        public async Task モックの続きのリンクはnextLinkとskiptokenで件数はcount()
        {
            _h.Mock.MaxPageSize = 7;
            var first = await RawAsync("GET", "Customers", "$count=true&$orderby=%22CustomerID%22");
            var json = JsonDocument.Parse(first.Body!).RootElement;
            Assert.That(json.GetProperty("@count").GetInt32(), Is.EqualTo(_h.Rows("Customers").Count));
            Assert.That(json.GetProperty("value").GetArrayLength(), Is.EqualTo(7));
            var next = json.GetProperty("@nextLink").GetString()!;
            Assert.That(next, Does.Contain("$skiptoken=7"));

            //コネクターは続きのリンクをたどって全部読む
            var all = await _h.IO.GetListAsync(new SearchCondition("Customer"), 0);
            Assert.That(all.Items, Has.Count.EqualTo(_h.Rows("Customers").Count));
            Assert.That(_h.ListRequests("Customers").Any(e => e.Query.ContainsKey("$skiptoken")), Is.True);
        }
    }
}
