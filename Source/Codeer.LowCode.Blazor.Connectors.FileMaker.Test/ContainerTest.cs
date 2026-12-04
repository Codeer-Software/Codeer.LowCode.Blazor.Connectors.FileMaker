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
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using static Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness.MockTestUtil;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>
    /// オブジェクトフィールド (Products の「カタログ」): 一覧・詳細では中身を読まず値は {}、書くと PATCH / POST の本文に Base64 と注釈 (ファイル名・種類)、消すと null。
    /// 中身は GetContainerAsync が {表}(キー)/{フィールド}/$value で読む (本体の通常の読み出しで権限を確かめてから)。
    /// </summary>
    public class ContainerTest
    {
        const string Column = "カタログ";
        static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

        MockHarness _h = null!;

        static void AddFields(DesignData d)
        {
            var product = d.Modules.Find("Product")!;
            product.Fields.Add(new FileMakerContainerFieldDesign { Name = "Catalog", DbColumn = Column });
            //オブジェクトフィールドに文字のフィールドを置いたもの (ダウンロードの対象にならない)
            product.Fields.Add(new TextFieldDesign { Name = "CatalogText", DbColumn = Column });
        }

        [SetUp]
        public async Task SetUp() => _h = await MockHarness.StartAsync(editDesign: AddFields);

        [TearDown]
        public async Task TearDown() => await _h.DisposeAsync();

        static string Text(byte[] bytes) => Encoding.UTF8.GetString(bytes);
        static string Base64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

        static ConnectorColumnValue ColumnValue(string column, object? value) => new() { ColumnName = column, Value = value };

        //コネクターの更新 (書けた行の数: 1 か 0)
        async Task<int> UpdateColumnsAsync(string code, params ConnectorColumnValue[] values)
            => (await _h.Connector.UpdateAsync(new ConnectorUpdateCommand { TableName = "Products", Values = values.ToList(), Key = new() { ColumnValue("ProductCode", code) } })).IsUpdated ? 1 : 0;

        Task<int> UpdateAsync(object? value, string code = "P-100") => UpdateColumnsAsync(code, ColumnValue(Column, value));

        Task<ConnectorInsertResult> InsertAsync(string code, string name, object? container)
            => _h.Connector.InsertAsync(new ConnectorInsertCommand
            {
                TableName = "Products",
                KeyColumnNames = new() { "ProductCode" },
                Values = new() { ColumnValue("ProductCode", code), ColumnValue("ProductName", name), ColumnValue(Column, container) },
            });

        MockContainer? Stored(string code) => (MockContainer?)_h.Mock.GetRow("Products", code)![Column];

        List<MockRecordedRequest> ValueRequests => _h.Mock.Requests.Where(e => e.Segments.Count == 4 && e.Segments[3] == "$value").ToList();

        // ---------------------------------------------------------------- 列の定義

        [Test]
        public async Task 表の定義ではオブジェクトの種類で本体には型の名前の文字の列()
        {
            var definition = await _h.Connection.GetTableDefinitionAsync("Products");
            Assert.That(definition.FindColumn(Column)!.Kind, Is.EqualTo(FileMakerColumnKind.Container));
            var table = (await _h.Connector.GetTableDefinitionAsync("Products"))!;
            var dbColumn = table.Columns.Single(e => e.Name == Column);
            Assert.That((dbColumn.RawDbTypeName, dbColumn.NetTypeFullName), Is.EqualTo(("filemaker_container", typeof(string).FullName)));
        }

        [Test]
        public async Task メタ情報のファイルにオブジェクトの種類で入り読み直しても同じ()
        {
            var directory = Path.Combine(Path.GetTempPath(), "fm-container-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                await FileMakerMetadataFile.UpdateAsync(_h.Connection, directory);
                var text = Encoding.UTF8.GetString(DesignDataFileManager.ReadProjectServerFile(directory, FileMakerMetadataFile.GetFileName(TestConnections.DataSourceName))!);
                Assert.That(text, Does.Contain("\"Kind\": \"Container\""));
                var loaded = FileMakerMetadataFile.FromProject(directory).Load(TestConnections.DataSourceName).Single(e => e.Name == "Products");
                Assert.That(loaded.FindColumn(Column)!.Kind, Is.EqualTo(FileMakerColumnKind.Container));
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        [Test]
        public void 主キーがオブジェクトフィールドの表はROWIDをキーにする()
        {
            var tables = FileMakerTableDefinition.ParseEdmx(TestMetadata.Edmx.Replace(
                "<Key><PropertyRef Name=\"OrderID\" /><PropertyRef Name=\"LineNo\" /></Key>", "<Key><PropertyRef Name=\"Photo\" /></Key><Property Name=\"Photo\" Type=\"Edm.Binary\" />"));
            Assert.That(tables.Single(e => e.Name == "OrderLine").KeyColumns, Is.EqualTo(new[] { "ROWID" }));
        }

        // ---------------------------------------------------------------- 読む

        [Test]
        public async Task 一覧と詳細では中身を読まず値はファイルの有無の分からない形()
        {
            var items = (await _h.IO.GetListAsync(new SearchCondition("Product"), 0)).Items;
            Assert.That(items.Select(e => Field<FileMakerContainerFieldData>(e, "Catalog")!.Value).Distinct(), Is.EqualTo(new[] { "{}" }));
            var one = new SearchCondition("Product") { Condition = MultiMatchCondition.And(Match("Id.Value", MatchComparison.Equal, MultiTypeValue.Create("P-100"))) };
            Assert.That(Field<FileMakerContainerFieldData>((await _h.IO.GetListAsync(one, 0)).Items.Single(), "Catalog")!.Value, Is.EqualTo("{}"));

            //$select にオブジェクトフィールドを書かない・中身の要求 ($value) を出さない (行の数だけ要求が増えない)
            Assert.That(_h.ListRequests("Products").All(e => !e.Query.TryGetValue("$select", out var s) || !s.Contains(Column)), Is.True);
            Assert.That(ValueRequests, Is.Empty);
            Assert.That(_h.ListRequests("Products"), Has.Count.EqualTo(2));
        }

        // ---------------------------------------------------------------- 書く

        [TestCase("{}")]
        [TestCase(null)]
        [TestCase("")]
        [TestCase("{\"HasFile\":true,\"Name\":\"a.png\"}")]
        [TestCase("{\"HasFile\":false}")]
        [TestCase("{\"Deleted\":false}")]
        public async Task 差し替えでも削除でもない値は送らない(string? value)
        {
            Assert.That(await UpdateAsync(value), Is.EqualTo(1));
            Assert.That(_h.WriteRequests, Is.Empty);
            Assert.That(Stored("P-100")!.Name, Is.EqualTo("catalog-p100.png"));
            //無い行は 0
            Assert.That(await UpdateAsync(value, "P-999"), Is.EqualTo(0));
        }

        [Test]
        public async Task 差し替えはほかの列と同じ本文にBase64とファイル名と種類の注釈で送る()
        {
            var value = new JsonObject { ["Name"] = "spec.pdf", ["ContentType"] = "application/pdf", ["Base64"] = Base64("%PDF-1.4"), ["Size"] = 8, ["HasFile"] = true, ["Guid"] = "x" }.ToJsonString();
            Assert.That(await UpdateColumnsAsync("P-100", ColumnValue("ProductName", "新しい名前"), ColumnValue(Column, value)), Is.EqualTo(1));

            var body = JsonNode.Parse(_h.WriteRequests.Single().Body!)!.AsObject();
            //送るのは Name・ContentType・Base64 だけ (余計なキーは届かない)
            Assert.That(body.Select(e => e.Key), Is.EquivalentTo(new[] { "ProductName", Column, Column + "@com.filemaker.odata.Filename", Column + "@com.filemaker.odata.ContentType" }));
            Assert.That(body[Column]!.GetValue<string>(), Is.EqualTo(Base64("%PDF-1.4")));
            var stored = Stored("P-100")!;
            Assert.That((stored.Name, stored.ContentType, Text(stored.Content)), Is.EqualTo(("spec.pdf", "application/pdf", "%PDF-1.4")));
            Assert.That(_h.Mock.GetRow("Products", "P-100")!.Text("ProductName"), Is.EqualTo("新しい名前"));
        }

        [TestCase(null)]
        [TestCase(" ")]
        public async Task 種類を判別できない添付はバイナリとして送る(string? contentType)
        {
            var value = new JsonObject { ["Name"] = "probe.txt", ["Base64"] = Base64("添付") };
            if (contentType != null) value["ContentType"] = contentType;
            await UpdateAsync(value.ToJsonString());
            var body = JsonNode.Parse(_h.WriteRequests.Single().Body!)!.AsObject();
            Assert.That(body[Column + "@com.filemaker.odata.ContentType"]!.GetValue<string>(), Is.EqualTo("application/octet-stream"));
            var stored = Stored("P-100")!;
            Assert.That((stored.Name, Text(stored.Content)), Is.EqualTo(("probe.txt", "添付")));
        }

        [Test]
        public async Task 種類が未指定のPNGはFileMakerが中身から決める()
        {
            await UpdateAsync(new JsonObject { ["Name"] = "photo.png", ["Base64"] = Convert.ToBase64String(Png) }.ToJsonString(), "P-110");
            var body = JsonNode.Parse(_h.WriteRequests.Single().Body!)!.AsObject();
            Assert.That(body.Select(e => e.Key), Is.EquivalentTo(new[] { Column, Column + "@com.filemaker.odata.Filename" }));
            var stored = Stored("P-110")!;
            Assert.That((stored.Name, stored.ContentType, stored.Content), Is.EqualTo(("photo.png", "image/png", Png)));
        }

        [Test]
        public async Task 消すとnullを送る()
        {
            Assert.That(await UpdateAsync("{\"Deleted\":true}"), Is.EqualTo(1));
            var body = JsonNode.Parse(_h.WriteRequests.Single().Body!)!.AsObject();
            Assert.That((body.Count, body.ContainsKey(Column), body[Column]), Is.EqualTo((1, true, (JsonNode?)null)));
            Assert.That(Stored("P-100"), Is.Null);
        }

        [Test]
        public async Task 作成では差し替えだけ送る()
        {
            await InsertAsync("P-900", "新規", new JsonObject { ["Name"] = "a.txt", ["ContentType"] = "text/plain", ["Base64"] = Base64("abc") }.ToJsonString());
            await InsertAsync("P-901", "新規 2", "{\"Deleted\":true}");

            var posts = _h.WriteRequests.Where(e => e.Method == "POST").Select(e => JsonNode.Parse(e.Body!)!.AsObject()).ToList();
            Assert.That(posts[0].Select(e => e.Key), Does.Contain(Column).And.Contain(Column + "@com.filemaker.odata.Filename"));
            Assert.That(posts[1].Select(e => e.Key), Is.EquivalentTo(new[] { "ProductCode", "ProductName" }));
            Assert.That(Text(Stored("P-900")!.Content), Is.EqualTo("abc"));
            Assert.That(Stored("P-901"), Is.Null);
        }

        [TestCase("not json")]
        [TestCase("[]")]
        [TestCase("1")]
        [TestCase("{\"Base64\":\"YWJj\"}")]
        [TestCase("{\"Name\":\" \",\"Base64\":\"YWJj\"}")]
        [TestCase("{\"Name\":\"x\",\"Base64\":\"***\"}")]
        [TestCase("{\"Name\":\"x\",\"Base64\":1}")]
        [TestCase("{\"Name\":\"x\",\"Base64\":\"\"}", Description = "空のファイル")]
        [TestCase("{\"Name\":\"x\",\"Base64\":\"YWJj\",\"Deleted\":true}")]
        public void 形が不正ならエラーで送らない(string value)
        {
            var e = Assert.ThrowsAsync<FileMakerException>(() => UpdateAsync(value))!;
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.InvalidRequest));
            Assert.That(_h.WriteRequests, Is.Empty);
        }

        [Test]
        public async Task 空のファイルは作成でも本体の保存でもエラーで送らない()
        {
            var empty = new JsonObject { ["Name"] = "empty.txt", ["ContentType"] = "text/plain", ["Base64"] = string.Empty }.ToJsonString();
            var e = Assert.ThrowsAsync<FileMakerException>(() => InsertAsync("P-902", "空", empty))!;
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.InvalidRequest));

            var data = new ModuleData { Name = "Product" };
            data.Fields["Id"] = new IdFieldData { Value = "P-100" };
            data.Fields["Catalog"] = new FileMakerContainerFieldData { Value = empty };
            var result = (await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "Product", Id = "P-100", Update = new() { data } } })).Single();
            Assert.That(result.ExceptionMessage, Is.Not.Empty);

            Assert.That(_h.WriteRequests, Is.Empty);
            Assert.That(_h.Mock.GetRow("Products", "P-902"), Is.Null);
            Assert.That(Stored("P-100")!.Name, Is.EqualTo("catalog-p100.png"));
        }

        [Test]
        public void 条件と並びと集計と結合には使えない()
        {
            Assert.ThrowsAsync<FileMakerException>(() => _h.IO.GetListAsync(new SearchCondition("Product")
            {
                Condition = MultiMatchCondition.And(Match("CatalogText.Value", MatchComparison.Like, MultiTypeValue.Create("a"))),
            }, 0));
            var sorted = new SearchCondition("Product");
            sorted.SortConditions.Add(new SortCondition { Variable = "Catalog.Value" });
            Assert.ThrowsAsync<FileMakerException>(() => _h.IO.GetListAsync(sorted, 0));
            var aggregate = new AggregateCondition("Product");
            aggregate.Groups.Add(new ValueGroup { Variable = "CatalogText.Value" });
            aggregate.Measures.Add(new AggregateMeasure { Function = AggregateFunction.Count });
            Assert.ThrowsAsync<FileMakerException>(() => _h.IO.AggregateAsync(aggregate));
            var joined = new ConnectorSelectQuery
            {
                Source = new ConnectorRowSource
                {
                    TableName = "Products",
                    Joins = new() { new ConnectorJoin { JoinId = 0, TableName = "Products", FromColumn = new() { Name = Column }, ToColumnName = Column } },
                },
                Columns = new() { new ConnectorColumnRef { Name = "ProductCode" } },
            };
            Assert.That(async () => await _h.Connector.SelectAsync(joined), Throws.InstanceOf<FileMakerException>());
            Assert.That(ValueRequests, Is.Empty);
        }

        [Test]
        public async Task 本体の保存で差し替えて消せる()
        {
            async Task<string> SubmitAsync(string value)
            {
                var data = new ModuleData { Name = "Product" };
                data.Fields["Id"] = new IdFieldData { Value = "P-110" };
                data.Fields["Catalog"] = new FileMakerContainerFieldData { Value = value };
                return (await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "Product", Id = "P-110", Update = new() { data } } })).Single().ExceptionMessage;
            }
            Assert.That(await SubmitAsync(new JsonObject { ["Name"] = "b.txt", ["Base64"] = Base64("bb") }.ToJsonString()), Is.Empty);
            Assert.That((Stored("P-110")!.Name, Text(Stored("P-110")!.Content)), Is.EqualTo(("b.txt", "bb")));
            Assert.That(await SubmitAsync("{\"Deleted\":true}"), Is.Empty);
            Assert.That(Stored("P-110"), Is.Null);
        }

        // ---------------------------------------------------------------- ダウンロード

        Task<FileMakerContainerFile?> DownloadAsync(string? module = "Product", string? id = "P-100", string? field = "Catalog")
            => FileMakerContainers.GetContainerAsync(_h.Accessor, _h.IO, _h.Design, module, id, field);

        [Test]
        public async Task ダウンロードは名前と中身を返す()
        {
            var file = await DownloadAsync();
            Assert.That(file!.Content, Is.EqualTo(Png));
            //名前は応答の Content-Disposition のファイル名 (保存したときの名前)
            Assert.That(file.FileName, Is.EqualTo("catalog-p100.png"));
            var request = ValueRequests.Single();
            Assert.That(request.Segments.Skip(1), Is.EqualTo(new[] { "Products('P-100')", Column, "$value" }));
            Assert.That(request.Accept, Is.EqualTo("*/*"));
        }

        //実物 26.0.3 は Content-Disposition の filename="..." に UTF-8 のバイトをそのまま入れる (モックも同じ)。コネクターは UTF-8 として読み直す。
        //注釈の名前は % と ' だけを %XX にして送る (実物は %XX を戻して保存し、生の ' は 400 / 8310 で断る)
        [TestCase("日本語 ファイル (1).txt", "日本語 ファイル (1).txt")]
        [TestCase("a b+c&#=;,!.txt", "a b+c&#=;,!.txt")]
        [TestCase("a b+c%20&#=;,!.txt", "a b+c%2520&#=;,!.txt")]
        [TestCase("見積書_2026年.pdf", "見積書_2026年.pdf")]
        [TestCase("O'Neil.txt", "O%27Neil.txt")]
        [TestCase("100%.txt", "100%25.txt")]
        [TestCase("x%y.txt", "x%25y.txt")]
        [TestCase("%E3%83%A1.txt", "%25E3%2583%25A1.txt")]
        public async Task 日本語と空白と記号のファイル名は書いて読んでも同じ名前(string name, string sent)
        {
            Assert.That(await UpdateAsync(new JsonObject { ["Name"] = name, ["ContentType"] = "text/plain", ["Base64"] = Base64("中身") }.ToJsonString()), Is.EqualTo(1));
            var body = JsonNode.Parse(_h.WriteRequests.Single().Body!)!.AsObject();
            Assert.That(body[Column + "@com.filemaker.odata.Filename"]!.GetValue<string>(), Is.EqualTo(sent));
            Assert.That(Stored("P-100")!.Name, Is.EqualTo(name));

            var file = await DownloadAsync();
            Assert.That((file!.FileName, Text(file.Content)), Is.EqualTo((name, "中身")));
        }

        //FileMaker の仕様による制限 (実物 26.0.3): "・\ は _ に置き換えて保存される (%22 などで送っても同じなので、コネクターはそのまま送る)。
        //生の / はパスの区切りになり、最後の / より後ろだけが名前になる (%2F で送れば - になる。コネクターは / をそのまま送る)
        [TestCase("a\"b\".txt", "a_b_.txt")]
        [TestCase("a/b.txt", "b.txt")]
        [TestCase("d/e/f.txt", "f.txt")]
        [TestCase("a\\b.txt", "a_b.txt")]
        public async Task ファイル名の二重引用符と円記号は下線になりスラッシュは前が落ちて保存される(string name, string stored)
        {
            Assert.That(await UpdateAsync(new JsonObject { ["Name"] = name, ["ContentType"] = "text/plain", ["Base64"] = Base64("中身") }.ToJsonString()), Is.EqualTo(1));
            var body = JsonNode.Parse(_h.WriteRequests.Single().Body!)!.AsObject();
            Assert.That(body[Column + "@com.filemaker.odata.Filename"]!.GetValue<string>(), Is.EqualTo(name));
            Assert.That(Stored("P-100")!.Name, Is.EqualTo(stored));
            Assert.That((await DownloadAsync())!.FileName, Is.EqualTo(stored));
        }

        [Test]
        public async Task ファイルが無ければ見つからない()
            => Assert.That(await DownloadAsync(id: "P-110"), Is.Null);

        [TestCase("Product", "P-100", "CatalogText", Description = "オブジェクトのフィールドでない")]
        [TestCase("Product", "P-100", "ProductName", Description = "オブジェクトの列でない")]
        [TestCase("Product", "P-100", "Nothing", Description = "フィールドが無い")]
        [TestCase("Nothing", "P-100", "Catalog", Description = "モジュールが無い")]
        [TestCase("Product", "P-999", "Catalog", Description = "行が無い")]
        [TestCase("Product", "P-100')/ProductName/$value?x=('", "Catalog", Description = "Id に URL を混ぜる")]
        [TestCase(null, null, null, Description = "何も無い")]
        public async Task 対象が違えば見つからない(string? module, string? id, string? field)
        {
            Assert.That(await DownloadAsync(module, id, field), Is.Null);
            Assert.That(ValueRequests, Is.Empty);
        }

        [Test]
        public async Task FileMakerでないモジュールは見つからない()
        {
            await _h.DisposeAsync();
            _h = await MockHarness.StartAsync(editDesign: d =>
            {
                var module = new ModuleDesign { Name = "Local", DataSourceName = "Other", DbTable = "Products" };
                module.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "ProductCode" });
                module.Fields.Add(new FileMakerContainerFieldDesign { Name = "Catalog", DbColumn = Column });
                ((IEditableModuleDesign)d.Modules).Add(module);
            });
            Assert.That(await FileMakerContainers.GetContainerAsync(_h.Accessor, _h.IO, _h.Design, "Local", "P-100", "Catalog"), Is.Null);
            Assert.That(ValueRequests, Is.Empty);
        }

        [TestCase("電卓 12 桁", false, Description = "行の ProductName が読み取りの条件に合わない")]
        [TestCase("A4 コピー用紙 500 枚", true, Description = "条件に合えば読める (対照)")]
        public async Task フィールドの権限で読めないフィールドのダウンロードは見つからない(string readableName, bool found)
        {
            await _h.DisposeAsync();
            _h = await MockHarness.StartAsync(editDesign: d =>
            {
                AddFields(d);
                var permission = new PermissionFieldDesign { Name = "CatalogPermission", TargetFields = new() { "Catalog" } };
                permission.ReadCondition.ModuleName = "Product";
                permission.ReadCondition.Condition = MultiMatchCondition.And(Match("ProductName.Value", MatchComparison.Equal, MultiTypeValue.Create(readableName)));
                d.Modules.Find("Product")!.Fields.Add(permission);
            });
            var file = await DownloadAsync();
            Assert.That(file != null, Is.EqualTo(found));
            if (!found) Assert.That(ValueRequests, Is.Empty, "中身を読みに行かない");
        }

        [TestCase("P-210", false, Description = "論理削除の行 (Discontinued = 1)")]
        [TestCase("P-100", true, Description = "削除されていない行 (対照)")]
        public async Task 論理削除の行のダウンロードは見つからない(string code, bool found)
        {
            await _h.DisposeAsync();
            _h = await MockHarness.StartAsync(editDesign: d =>
            {
                var module = new ModuleDesign { Name = "ProductSoft", DataSourceName = TestConnections.DataSourceName, DbTable = "Products", CanCreate = true, CanUpdate = true, CanDelete = true };
                module.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "ProductCode", IsManualInput = true });
                module.Fields.Add(new BooleanFieldDesign { Name = SystemFieldNames.LogicalDelete, DbColumn = "Discontinued" });
                module.Fields.Add(new FileMakerContainerFieldDesign { Name = "Catalog", DbColumn = Column });
                ((IEditableModuleDesign)d.Modules).Add(module);
            });
            await UpdateAsync(new JsonObject { ["Name"] = "a.txt", ["Base64"] = Base64("abc") }.ToJsonString(), "P-210");

            var file = await FileMakerContainers.GetContainerAsync(_h.Accessor, _h.IO, _h.Design, "ProductSoft", code, "Catalog");
            Assert.That(file != null, Is.EqualTo(found));
        }

        // ---------------------------------------------------------------- モック ($value の形)

        Task<MockResponse> RawAsync(string method, IEnumerable<string> path, string? query = null, string? accept = null)
        {
            var segments = new List<string> { _h.Mock.Database };
            segments.AddRange(path);
            var pairs = (query ?? string.Empty).Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Select(e => e.Split('=', 2)).Select(e => new KeyValuePair<string, string>(e[0], e.Length == 2 ? e[1] : string.Empty)).ToList();
            return _h.Mock.HandleAsync(new MockRequest
            {
                Method = method,
                Segments = segments,
                Query = pairs,
                PathAndQuery = "/fmi/odata/v4/" + string.Join("/", segments) + (query == null ? string.Empty : "?" + query),
                Accept = accept,
                Authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(_h.Mock.User + ":" + _h.Mock.Password)),
                BaseUrl = MockHarness.Host,
            });
        }

        [Test]
        public async Task モックはオブジェクトの中身を保存した種類で返し空なら204()
        {
            var found = await RawAsync("GET", new[] { "Products('P-100')", Column, "$value" });
            Assert.That((found.Status, found.ContentType, found.BodyBytes), Is.EqualTo((200, "image/png", Png)));
            //実物 26.0.3 と同じく、保存したときの名前を Content-Disposition で返す
            Assert.That(found.Headers["Content-Disposition"], Is.EqualTo("attachment; filename=\"catalog-p100.png\""));
            Assert.That((await RawAsync("GET", new[] { "Products('P-110')", Column, "$value" })).Status, Is.EqualTo(204));
            Assert.That((await RawAsync("GET", new[] { "Products('P-999')", Column, "$value" })).Status, Is.EqualTo(404));
            Assert.That((await RawAsync("GET", new[] { "Products('P-100')", "ProductName", "$value" })).Status, Is.EqualTo(400));
        }

        [Test]
        public async Task モックはファイル名の百分率の符号を戻し記号を置き換え生の単引用符は400と8310()
        {
            var patch = (string name) => _h.Mock.HandleAsync(new MockRequest
            {
                Method = "PATCH",
                Segments = new[] { _h.Mock.Database, "Products('P-110')" },
                PathAndQuery = "/fmi/odata/v4/" + _h.Mock.Database + "/Products('P-110')",
                Body = new JsonObject { [Column] = Base64("abc"), [Column + "@com.filemaker.odata.Filename"] = name, [Column + "@com.filemaker.odata.ContentType"] = "text/plain" }.ToJsonString(),
                Authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(_h.Mock.User + ":" + _h.Mock.Password)),
                BaseUrl = MockHarness.Host,
            });
            //実物 26.0.3 で確かめた形
            foreach (var (name, stored) in new[]
            {
                ("a%20b.txt", "a b.txt"), ("a%25b.txt", "a%b.txt"), ("x%25y%2520z.txt", "x%y%20z.txt"), ("p%2Bq+r.txt", "p+q+r.txt"),
                ("%E3%83%A1%E3%83%A2.txt", "メモ.txt"), ("bad%ZZ%.txt", "bad%ZZ%.txt"), ("100%.txt", "100%.txt"), ("O%27Neil.txt", "O'Neil.txt"),
                ("x\"y.txt", "x_y.txt"), ("\"q\".txt", "_q_.txt"), ("%22q%22.txt", "_q_.txt"), ("a%2Fb.txt", "a-b.txt"), ("d/e/f.txt", "f.txt"), ("a\\b/c.txt", "c.txt"), ("a\\b%5Cc.txt", "a_b_c.txt"),
            })
            {
                Assert.That((await patch(name)).Status, Is.EqualTo(200), name);
                Assert.That(Stored("P-110")!.Name, Is.EqualTo(stored), name);
            }
            var quote = await patch("O'Neil.txt");
            Assert.That((quote.Status, quote.Body), Is.EqualTo((400, "{\"error\":{\"code\":\"8310\",\"message\":\"An internal data formatting error occurred (1)\"}}")));
        }

        [TestCase("メモ.txt", "text/plain; charset=utf-8")]
        [TestCase("メモ.TXT", "text/plain; charset=utf-8")]
        [TestCase("メモ.bin", "application/octet-stream")]
        public async Task モックは種類をoctet_streamと指定しても名前がtxtならtext_plainで保存する(string name, string expectedType)
        {
            //実物 26.0.3 で確かめた形 (コネクターは種類の分からない中身に application/octet-stream を付けて送る)
            await UpdateAsync(new JsonObject { ["Name"] = name, ["Base64"] = Base64("abc") }.ToJsonString(), "P-110");
            Assert.That(_h.WriteRequests.Single().Body, Does.Contain("application/octet-stream"));
            var read = await RawAsync("GET", new[] { "Products('P-110')", Column, "$value" });
            Assert.That((read.Status, read.ContentType, Stored("P-110")!.Name, Text(Stored("P-110")!.Content)), Is.EqualTo((200, expectedType, name, "abc")));
        }

        [Test]
        public async Task モックはAcceptがoctet_streamだけなら中身でなくファイル名を返す()
        {
            var response = await RawAsync("GET", new[] { "Products('P-100')", Column, "$value" }, accept: "application/octet-stream");
            Assert.That((response.Status, response.ContentType, response.Body), Is.EqualTo((200, "text/plain", "catalog-p100.png")));
        }

        [Test]
        public async Task モックはオブジェクトフィールドを既定の応答に入れずselectとfilterとorderbyに書くと400()
        {
            var rows = await RawAsync("GET", new[] { "Products" });
            Assert.That(rows.Body, Does.Not.Contain(Column));
            Assert.That((await RawAsync("GET", new[] { "Products" }, $"$select={Column}")).Status, Is.EqualTo(400));
            Assert.That((await RawAsync("GET", new[] { "Products" }, $"$filter={Column} eq null")).Status, Is.EqualTo(400));
            Assert.That((await RawAsync("GET", new[] { "Products" }, $"$orderby={Column}")).Status, Is.EqualTo(400));
        }

        [Test]
        public async Task モックはファイル名が無ければUntitled_pngで種類の分からない中身はBase64の文字のまま保存し注釈だけや知らない注釈は400()
        {
            await UpdateAsync(new JsonObject { ["Name"] = "x", ["Base64"] = Base64("abc") }.ToJsonString());
            Assert.That(_h.WriteRequests, Has.Count.EqualTo(1));
            var patch = (string body) => _h.Mock.HandleAsync(new MockRequest
            {
                Method = "PATCH",
                Segments = new[] { _h.Mock.Database, "Products('P-110')" },
                PathAndQuery = "/fmi/odata/v4/" + _h.Mock.Database + "/Products('P-110')",
                Body = body,
                Authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(_h.Mock.User + ":" + _h.Mock.Password)),
                BaseUrl = MockHarness.Host,
            });
            Assert.That((await patch(new JsonObject { [Column] = Convert.ToBase64String(Png) }.ToJsonString())).Status, Is.EqualTo(200));
            Assert.That((Stored("P-110")!.Name, Stored("P-110")!.Content), Is.EqualTo(("Untitled.png", Png)));
            //種類の注釈が無く画像・PDF でない中身は、Base64 の文字そのものを text/plain の中身として保存し、名前もその文字 (実物 26.0.3)
            Assert.That((await patch(new JsonObject { [Column] = Base64("abc") }.ToJsonString())).Status, Is.EqualTo(200));
            Assert.That((Stored("P-110")!.Name, Text(Stored("P-110")!.Content)), Is.EqualTo((Base64("abc"), Base64("abc"))));
            Assert.That((await patch(new JsonObject { [Column + "@com.filemaker.odata.Filename"] = "a.txt" }.ToJsonString())).Status, Is.EqualTo(400));
            Assert.That((await patch(new JsonObject { [Column] = Base64("abc"), [Column + "@com.filemaker.odata.Other"] = "x" }.ToJsonString())).Status, Is.EqualTo(400));
            Assert.That((await patch(new JsonObject { ["ProductName"] = "x", ["ProductName@com.filemaker.odata.Filename"] = "a.txt" }.ToJsonString())).Status, Is.EqualTo(400));
            Assert.That((await patch(new JsonObject { [Column] = string.Empty }.ToJsonString())).Status, Is.EqualTo(400));
        }
    }

    /// <summary>
    /// ROWID がキーの表のダウンロード: 行の指し方は書き込み (PATCH) と同じ。
    /// 主キーの無い表は ROWID が主キーなので 表(n)、主キーがオブジェクトフィールドの表は 表(ROWID=n) (表(n) は FileMaker の主キーの値と読まれる)。
    /// </summary>
    public class ContainerRowIdKeyTest
    {
        FileMakerHarness _h = null!;

        [SetUp]
        public void SetUp()
        {
            _h = new FileMakerHarness();
            _h.Fake.Metadata = TestMetadata.Edmx
                //主キーの無い表にオブジェクトフィールドを足す
                .Replace("<Property Name=\"Message\" Type=\"Edm.String\" />", "<Property Name=\"Message\" Type=\"Edm.String\" /><Property Name=\"Attachment\" Type=\"Edm.Binary\" />")
                //主キーがオブジェクトフィールドの表
                .Replace("<EntityContainer Name=\"Sales\">",
                    "<EntityType Name=\"Doc\"><Key><PropertyRef Name=\"File\" /></Key><Property Name=\"File\" Type=\"Edm.Binary\" /><Property Name=\"Title\" Type=\"Edm.String\" /></EntityType>" +
                    "<EntityContainer Name=\"Sales\"><EntitySet Name=\"Doc\" EntityType=\"Sales.Doc\" />");
            var modules = (IEditableModuleDesign)_h.Design.Modules;
            modules.Add(Module("LogFile", "Log", "Attachment", "Message"));
            modules.Add(Module("Doc", "Doc", "File", "Title"));
            _h.Fake.Rows["Log"] = new() { new JsonObject { ["ROWID"] = 5, ["Message"] = "hello" } };
            _h.Fake.Rows["Doc"] = new() { new JsonObject { ["ROWID"] = 7, ["Title"] = "spec" } };
            _h.Fake.Override(e => e.Path.EndsWith("/$value"), _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[] { 1, 2, 3 }) }, times: 100);
        }

        [TearDown]
        public void TearDown() => _h.Dispose();

        static ModuleDesign Module(string name, string table, string container, string text)
        {
            var module = new ModuleDesign { Name = name, DataSourceName = TestConnections.DataSourceName, DbTable = table, CanCreate = true, CanUpdate = true, CanDelete = true };
            module.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "ROWID" });
            module.Fields.Add(new FileMakerContainerFieldDesign { Name = "File", DbColumn = container });
            module.Fields.Add(new TextFieldDesign { Name = "Text", DbColumn = text });
            return module;
        }

        async Task<string> UpdatePathAsync(string module, string id)
        {
            var data = new ModuleData { Name = module };
            data.Fields["Id"] = new IdFieldData { Value = id };
            data.Fields["Text"] = new TextFieldData { Value = "x" };
            var result = (await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = module, Id = id, Update = new() { data } } })).Single();
            Assert.That(result.ExceptionMessage, Is.Empty);
            return _h.Fake.WriteRequests.Single().Resource;
        }

        [TestCase("LogFile", "5", "Log(5)", "Attachment", Description = "主キーの無い表")]
        [TestCase("Doc", "7", "Doc(ROWID=7)", "File", Description = "主キーがオブジェクトフィールドの表")]
        public async Task ダウンロードは書き込みと同じ形で行を指す(string module, string id, string record, string column)
        {
            var file = await FileMakerContainers.GetContainerAsync(_h.Accessor, _h.IO, _h.Design, module, id, "File");
            Assert.That(file!.Content, Is.EqualTo(new byte[] { 1, 2, 3 }));
            Assert.That(_h.Fake.ReadRequests.Single(e => e.Path.EndsWith("/$value")).Resource, Is.EqualTo($"{record}/{column}/$value"));

            Assert.That(await UpdatePathAsync(module, id), Is.EqualTo(record));
        }
    }

    /// <summary>オブジェクトフィールドの中身の読み出し (接続の口) のうち、偽物の応答で確かめるところ。</summary>
    public class ContainerConnectionTest
    {
        FakeFileMaker _fake = null!;

        [SetUp]
        public void SetUp() => _fake = new FakeFileMaker();

        [TearDown]
        public void TearDown() => _fake.Dispose();

        static HttpResponseMessage Bytes(byte[] content, string? contentType, string? fileName = null)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };
            if (contentType != null) response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
            if (fileName != null) response.Content.Headers.ContentDisposition = new System.Net.Http.Headers.ContentDispositionHeaderValue("attachment") { FileNameStar = fileName };
            return response;
        }

        [Test]
        public async Task 応答のファイル名と種類を読みAcceptは何でも受ける形()
        {
            _fake.Override(e => e.Path.EndsWith("/$value"), _ => Bytes(new byte[] { 1, 2 }, "application/pdf", "見積 書.pdf"));
            var connection = TestConnections.Create(_fake);
            var content = (await connection.ReadContainerAsync("Customer", "'C 1'", "写 真"))!;
            Assert.That((content.Content, content.ContentType, content.FileName), Is.EqualTo((new byte[] { 1, 2 }, "application/pdf", "見積 書.pdf")));
            var request = _fake.Requests.Single();
            Assert.That(request.Path, Is.EqualTo(FakeFileMaker.DatabasePath + "/Customer('C 1')/写 真/$value"));
            Assert.That(request.Header("Accept"), Is.EqualTo("*/*"));
        }

        [Test]
        public async Task 空の応答と404と204はファイルなし()
        {
            var connection = TestConnections.Create(_fake);
            _fake.Override(e => e.Path.EndsWith("/$value"), _ => Bytes(Array.Empty<byte>(), "application/octet-stream"));
            Assert.That(await connection.ReadContainerAsync("Customer", "'C1'", "Photo"), Is.Null);
            _fake.Override(e => e.Path.EndsWith("/$value"), _ => FakeFileMaker.Status(HttpStatusCode.NoContent));
            Assert.That(await connection.ReadContainerAsync("Customer", "'C1'", "Photo"), Is.Null);
            _fake.Override(e => e.Path.EndsWith("/$value"), _ => FakeFileMaker.Error(HttpStatusCode.NotFound, "-1023", "missing"));
            Assert.That(await connection.ReadContainerAsync("Customer", "'C1'", "Photo"), Is.Null);
        }

        [Test]
        public void ファイルを開けない802はファイルなしにせず例外()
        {
            //802 は種類が NotFound でも「そのファイル (オブジェクト) が無い」ではない
            var connection = TestConnections.Create(_fake);
            _fake.Override(e => e.Path.EndsWith("/$value"), _ => FakeFileMaker.Error(HttpStatusCode.NotImplemented, "802", "(802): Unable to open file"));
            var e = Assert.ThrowsAsync<FileMakerException>(() => connection.ReadContainerAsync("Customer", "'C1'", "Photo"))!;
            Assert.That((e.Kind, e.ErrorCode), Is.EqualTo((FileMakerErrorKind.NotFound, "802")));
            //404 は今までどおりファイルなし
            _fake.Override(e => e.Path.EndsWith("/$value"), _ => FakeFileMaker.Error(HttpStatusCode.NotFound, "-1023", "missing"));
            Assert.That(connection.ReadContainerAsync("Customer", "'C1'", "Photo").Result, Is.Null);
        }

        [Test]
        public void 読み出しの失敗は例外で接続の失敗はやり直す()
        {
            var delays = new List<TimeSpan>();
            var connection = TestConnections.Create(_fake, delays);
            _fake.Override(e => e.Path.EndsWith("/$value"), _ => FakeFileMaker.Error(HttpStatusCode.ServiceUnavailable, "-1", "busy"), times: 100);
            Assert.ThrowsAsync<FileMakerException>(() => connection.ReadContainerAsync("Customer", "'C1'", "Photo"));
            Assert.That(delays, Is.Not.Empty);
        }
    }
}
