using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Match;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>
    /// 表の定義の保存ファイル。デザイナがプロジェクトのサーバー専用ファイルに書き、デザインと一緒に配られ (App.zip)、
    /// デザイナも Web アプリもそこから表の定義を読む (FileMaker に取りに行かない)。
    /// </summary>
    [NonParallelizable]
    public class FileMakerMetadataFileTest
    {
        FakeFileMaker _fake = null!;
        FileMakerConnection _connection = null!;
        string _directory = null!;

        [SetUp]
        public void SetUp()
        {
            _fake = new FakeFileMaker();
            _connection = TestConnections.Create(_fake);
            _directory = Path.Combine(Path.GetTempPath(), "fm-metadata-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
        }

        [TearDown]
        public void TearDown()
        {
            _fake.Dispose();
            Directory.Delete(_directory, true);
        }

        static string FileName => FileMakerMetadataFile.GetFileName(TestConnections.DataSourceName);

        string ReadText() => Encoding.UTF8.GetString(DesignDataFileManager.ReadProjectServerFile(_directory, FileName)!);

        void WriteText(string text) => DesignDataFileManager.WriteProjectServerFile(_directory, FileName, Encoding.UTF8.GetBytes(text));

        List<FileMakerTableDefinition> Load() => FileMakerMetadataFile.FromProject(_directory).Load(TestConnections.DataSourceName);

        [Test]
        public void ファイル名はOSに依らずデータソース名から決まる()
        {
            Assert.That(FileName, Is.EqualTo("filemaker.FM.metadata.json"));
            //文字 (日本語なども)・数字・_・-・. 以外は _ (Windows で使えない文字かどうかに依らない)
            Assert.That(FileMakerMetadataFile.GetFileName("a/b:c"), Is.EqualTo("filemaker.a_b_c.metadata.json"));
            Assert.That(FileMakerMetadataFile.GetFileName("a\\b c*d"), Is.EqualTo("filemaker.a_b_c_d.metadata.json"));
            Assert.That(FileMakerMetadataFile.GetFileName("販売-1.x_y"), Is.EqualTo("filemaker.販売-1.x_y.metadata.json"));
        }

        [Test]
        public async Task 保存して読み直すと同じ定義()
        {
            await FileMakerMetadataFile.UpdateAsync(_connection, _directory);

            var text = ReadText();
            Assert.That(text, Does.Contain("\"Kind\": \"Number\"").And.Contain("顧客 名"));
            Assert.That(text, Does.Not.Contain("test-password").And.Not.Contain("fms.example.com").And.Not.Contain("clb_api"));
            //プロジェクトの直下には書かない (サーバー専用ファイルだけ)・一時ファイルは残らない
            Assert.That(Directory.GetFiles(_directory), Is.Empty);
            Assert.That(Directory.GetFiles(_directory, "*", SearchOption.AllDirectories), Has.Length.EqualTo(1));

            var expected = await _connection.GetTableDefinitionsAsync();
            var loaded = Load();
            Assert.That(loaded.Select(e => e.Name), Is.EquivalentTo(expected.Select(e => e.Name)));
            foreach (var table in expected)
            {
                var other = loaded.Single(e => e.Name == table.Name);
                Assert.That(other.KeyColumns, Is.EqualTo(table.KeyColumns));
                Assert.That(other.Columns.Select(e => (e.Name, e.Kind, e.IsReadOnly)), Is.EqualTo(table.Columns.Select(e => (e.Name, e.Kind, e.IsReadOnly))));
            }
        }

        [Test]
        public async Task 主キーがあるのにROWIDをキーにした表はその印も保存する()
        {
            _fake.Metadata = TestMetadata.Edmx.Replace("<EntityContainer Name=\"Sales\">",
                "<EntityType Name=\"Doc\"><Key><PropertyRef Name=\"File\" /></Key><Property Name=\"File\" Type=\"Edm.Binary\" /></EntityType>" +
                "<EntityContainer Name=\"Sales\"><EntitySet Name=\"Doc\" EntityType=\"Sales.Doc\" />");
            await FileMakerMetadataFile.UpdateAsync(_connection, _directory);

            //印は付く表だけに書く
            Assert.That(ReadText().Split("\"RowIdByName\"").Length - 1, Is.EqualTo(1));
            var loaded = Load();
            Assert.That(loaded.Single(e => e.Name == "Doc").KeyLiteral("7"), Is.EqualTo("ROWID=7"));
            Assert.That(loaded.Single(e => e.Name == "Log").KeyLiteral("7"), Is.EqualTo("7"));
        }

        [Test]
        public async Task 更新はmetadataを読み直す()
        {
            await FileMakerMetadataFile.UpdateAsync(_connection, _directory);
            _fake.Metadata = TestMetadata.Edmx.Replace("<EntitySet Name=\"Log\" EntityType=\"Sales.Log\" />", string.Empty);
            await FileMakerMetadataFile.UpdateAsync(_connection, _directory);

            Assert.That(_fake.Requests.Count(e => e.IsMetadata), Is.EqualTo(2));
            Assert.That(Load().Select(e => e.Name), Does.Not.Contain("Log"));
        }

        [Test]
        public void ファイルが無ければ表は無い()
            => Assert.That(FileMakerMetadataFile.FromProject(_directory).Load("None"), Is.Empty);

        [Test]
        public async Task FileMakerに届かなければ前のファイルを残す()
        {
            await FileMakerMetadataFile.UpdateAsync(_connection, _directory);
            var before = ReadText();

            _fake.Override(e => e.IsMetadata, _ => FakeFileMaker.Status(System.Net.HttpStatusCode.Unauthorized));
            Assert.ThrowsAsync<FileMakerException>(() => FileMakerMetadataFile.UpdateAsync(_connection, _directory));
            Assert.That(ReadText(), Is.EqualTo(before));
        }

        [Test]
        public void FileMakerに届かなければファイルを作らない()
        {
            _fake.Override(e => e.IsMetadata, _ => FakeFileMaker.Status(System.Net.HttpStatusCode.Unauthorized));
            Assert.ThrowsAsync<FileMakerException>(() => FileMakerMetadataFile.UpdateAsync(_connection, _directory));
            Assert.That(Directory.GetFiles(_directory, "*", SearchOption.AllDirectories), Is.Empty);
        }

        [Test]
        public void 壊れたファイルは読めないとエラー()
        {
            WriteText("not json");
            var e = Assert.Throws<FileMakerException>(() => Load())!;
            Assert.That(e.Message, Does.Contain("cannot be read").And.Contain("Update the FileMaker metadata again"));
        }

        // ---------------------------------------------------------------- 値一覧

        static JsonObject ValueRow(string first, string? second)
            => new() { ["FirstValues"] = first, ["SecondValues"] = second };

        void SetValueLists()
        {
            //属性の形と子要素の形の両方
            _fake.Metadata = TestMetadata.Edmx
                .Replace("<Property Name=\"RegionCode\" Type=\"Edm.String\" />",
                    "<Property Name=\"RegionCode\" Type=\"Edm.String\"><Annotation Term=\"com.filemaker.odata.EnumType\" String=\"地域\" /></Property>")
                .Replace("<Property Name=\"RegionName\" Type=\"Edm.String\" />",
                    "<Property Name=\"RegionName\" Type=\"Edm.String\"><Annotation Term=\"com.filemaker.odata.EnumType\"><String>地域名</String></Annotation></Property>");
            _fake.Rows["FileMaker_ValueLists"] = new()
            {
                new() { ["ValueListName"] = "地域", ["ValueListId"] = 1, ["Source"] = "Custom" },
                new() { ["ValueListName"] = "空", ["ValueListId"] = 2, ["Source"] = "Custom" },
            };
            _fake.Rows["FileMaker_ValueList_地域"] = new() { ValueRow("E", "東日本"), ValueRow("W", "西日本"), new() { ["FirstValues"] = 3 } };
            _fake.Rows["FileMaker_ValueList_空"] = new();
        }

        [Test]
        public async Task 値一覧と列の値一覧を保存する()
        {
            SetValueLists();
            await FileMakerMetadataFile.UpdateAsync(_connection, _directory);

            var json = JsonNode.Parse(ReadText())!;
            var lists = json["ValueLists"]!.AsArray();
            Assert.That(lists.Select(e => (string)e!["Name"]!), Is.EqualTo(new[] { "地域", "空" }));
            var values = lists[0]!["Values"]!.AsArray();
            Assert.That(values.Select(e => ((string)e!["Value"]!, (string?)e["DisplayText"])), Is.EqualTo(new (string, string?)[] { ("E", "東日本"), ("W", "西日本"), ("3", null) }));
            //2 つ目の値の無い要素は DisplayText を書かない
            Assert.That(values[2]!.AsObject().ContainsKey("DisplayText"), Is.False);
            Assert.That(lists[1]!["Values"]!.AsArray(), Is.Empty);

            //列の値一覧 (EnumType の値のまま)。値一覧の無い列には書かない
            var loaded = Load();
            Assert.That(loaded.Single(e => e.Name == "Customer").FindColumn("RegionCode")!.ValueList, Is.EqualTo("地域"));
            Assert.That(loaded.Single(e => e.Name == "Region").FindColumn("RegionName")!.ValueList, Is.EqualTo("地域名"));
            Assert.That(loaded.Single(e => e.Name == "Customer").FindColumn("Name")!.ValueList, Is.Null);
            Assert.That(System.Text.RegularExpressions.Regex.Matches(ReadText(), "\"ValueList\":").Count, Is.EqualTo(2));

            //値一覧の要求は 3 回 (一覧 + 2 つ)・連携用のアカウントで
            var requests = _fake.Requests.Where(e => e.Table.StartsWith("FileMaker_ValueList")).ToList();
            Assert.That(requests.Select(e => e.Table), Is.EqualTo(new[] { "FileMaker_ValueLists", "FileMaker_ValueList_地域", "FileMaker_ValueList_空" }));
            Assert.That(requests.All(e => e.Method == HttpMethod.Get), Is.True);
        }

        [TestCase(System.Net.HttpStatusCode.NotFound)]
        [TestCase(System.Net.HttpStatusCode.Unauthorized)]
        [TestCase(System.Net.HttpStatusCode.Forbidden)]
        [TestCase(System.Net.HttpStatusCode.BadRequest)]
        public async Task 値一覧のシステム表を読めなければ値一覧なしで保存する(System.Net.HttpStatusCode status)
        {
            SetValueLists();
            _fake.Override(e => e.Table == "FileMaker_ValueLists", _ => FakeFileMaker.Error(status, "106", "Table is missing"));
            await FileMakerMetadataFile.UpdateAsync(_connection, _directory);

            var text = ReadText();
            Assert.That(text, Does.Not.Contain("\"ValueLists\""));
            //列の値一覧 ($metadata の注釈) は残る
            Assert.That(Load().Single(e => e.Name == "Customer").FindColumn("RegionCode")!.ValueList, Is.EqualTo("地域"));
        }

        //ファイルを開けない (802。種類は NotFound) は「値一覧が無い」ではない。値一覧なしで成功させず、更新を失敗にして前のファイルを残す
        [TestCase("FileMaker_ValueLists")]
        [TestCase("FileMaker_ValueList_地域")]
        public async Task 値一覧の読み出し中にファイルを開けない802なら更新は失敗して前のファイルを残す(string table)
        {
            await FileMakerMetadataFile.UpdateAsync(_connection, _directory);
            var before = ReadText();

            SetValueLists();
            _fake.Override(e => e.Table == table, _ => FakeFileMaker.Error(System.Net.HttpStatusCode.NotImplemented, "802", "(802): Unable to open file"));
            var e = Assert.ThrowsAsync<FileMakerException>(() => FileMakerMetadataFile.UpdateAsync(_connection, _directory))!;
            Assert.That((e.Kind, e.ErrorCode), Is.EqualTo((FileMakerErrorKind.NotFound, "802")));
            Assert.That(ReadText(), Is.EqualTo(before));
        }

        [Test]
        public async Task 値一覧の1つが読めなければその値一覧だけ飛ばす()
        {
            SetValueLists();
            _fake.Override(e => e.Table == "FileMaker_ValueList_地域", _ => FakeFileMaker.Error(System.Net.HttpStatusCode.NotFound, "106", "Table is missing"));
            await FileMakerMetadataFile.UpdateAsync(_connection, _directory);

            var json = JsonNode.Parse(ReadText())!;
            Assert.That(json["ValueLists"]!.AsArray().Select(e => (string)e!["Name"]!), Is.EqualTo(new[] { "空" }));
        }

        [Test]
        public async Task 値一覧のシステム表がサーバーのエラーなら更新は失敗して前のファイルを残す()
        {
            await FileMakerMetadataFile.UpdateAsync(_connection, _directory);
            var before = ReadText();

            SetValueLists();
            _fake.Override(e => e.Table == "FileMaker_ValueLists", _ => FakeFileMaker.Error(System.Net.HttpStatusCode.InternalServerError, "-1", "error"));
            var e = Assert.ThrowsAsync<FileMakerException>(() => FileMakerMetadataFile.UpdateAsync(_connection, _directory))!;
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.ServiceUnavailable));
            Assert.That(ReadText(), Is.EqualTo(before));
        }

        [Test]
        public async Task 値一覧はページをたどって全部読む()
        {
            SetValueLists();
            _fake.PageSize = 1;
            await FileMakerMetadataFile.UpdateAsync(_connection, _directory);

            var json = JsonNode.Parse(ReadText())!;
            Assert.That(json["ValueLists"]!.AsArray().Select(e => (string)e!["Name"]!), Is.EqualTo(new[] { "地域", "空" }));
            Assert.That(json["ValueLists"]![0]!["Values"]!.AsArray(), Has.Count.EqualTo(3));
        }

        [Test]
        public void 書き換えられたファイルは読み直す()
        {
            WriteText("""{"Tables":[{"Name":"A","Keys":[],"Columns":[{"Name":"X","Kind":"String","ReadOnly":false}]}]}""");
            var first = Load();
            Assert.That(first.Single().KeyColumns, Is.EqualTo(new[] { "ROWID" }));

            WriteText("""{"Tables":[{"Name":"B","Keys":["X"],"Columns":[{"Name":"X","Kind":"Number","ReadOnly":true}]},{"Name":"bad.name","Keys":[],"Columns":[]}]}""");
            var second = Load();
            Assert.That(second.Select(e => e.Name), Is.EqualTo(new[] { "B" }));
            Assert.That(second[0].Columns[0].Kind, Is.EqualTo(FileMakerColumnKind.Number));
            Assert.That(second[0].Columns[0].IsReadOnly, Is.True);
        }

        [TestCase("""{"Tables":[null]}""")]
        [TestCase("""{"Tables":null}""")]
        [TestCase("""{}""")]
        [TestCase("""null""")]
        public void 表が無い形のファイルは表の無いものとして読む(string json)
        {
            WriteText(json);
            Assert.That(Load(), Is.Empty);
        }

        [Test]
        public void 手で直したファイルのnullは無いものとして読む()
        {
            //Columns・Keys が null・列の要素が null
            WriteText("""{"Tables":[null,{"Name":"A","Keys":null,"Columns":null},{"Name":"B","Keys":["X"],"Columns":[null,{"Name":"X","Kind":"String","ReadOnly":false}]}]}""");

            var tables = Load();

            Assert.That(tables.Select(e => e.Name), Is.EqualTo(new[] { "A", "B" }));
            Assert.That(tables[0].Columns, Is.Empty);
            Assert.That(tables[0].KeyColumns, Is.EqualTo(new[] { "ROWID" }));
            Assert.That(tables[1].Columns.Select(e => e.Name), Is.EqualTo(new[] { "X" }));
            Assert.That(tables[1].KeyColumns, Is.EqualTo(new[] { "X" }));
        }

        [Test]
        public void 空のフォルダの指定は今のフォルダで例外にならずファイルも作らない()
        {
            var current = Directory.GetCurrentDirectory();
            var before = Directory.GetFileSystemEntries(current, "*", SearchOption.AllDirectories).OrderBy(e => e, StringComparer.Ordinal).ToList();
            //ほかのテストのキャッシュと重ならないデータソース名
            var name = "Empty" + Guid.NewGuid().ToString("N");
            Assume.That(File.Exists(Path.Combine(current, "App.zip")), Is.False);
            Assume.That(DesignDataFileManager.ReadProjectServerFile(current, FileMakerMetadataFile.GetFileName(name)), Is.Null);

            var deployed = FileMakerMetadataFile.FromDeployedDesign("");
            var project = FileMakerMetadataFile.FromProject("");

            Assert.That(deployed.Load(name), Is.Empty);
            Assert.That(project.Load(name), Is.Empty);
            Assert.That(deployed.TableNotFound(name, "T").Message, Does.Contain("deploy the design again"));
            Assert.That(Directory.GetFileSystemEntries(current, "*", SearchOption.AllDirectories).OrderBy(e => e, StringComparer.Ordinal), Is.EqualTo(before));
        }

        // ---------------------------------------------------------------- 表の定義の出所

        //プロジェクトのフォルダを App.zip にして deploy に置く (デザイナのデプロイと同じく、サーバー専用ファイルは ServerFiles/ の下に入る)
        string Deploy(string project, DateTime lastWriteTime)
        {
            var deploy = Path.Combine(_directory, "deploy");
            Directory.CreateDirectory(deploy);
            var temporary = Path.Combine(_directory, "App.zip.tmp");
            if (File.Exists(temporary)) File.Delete(temporary);
            ZipFile.CreateFromDirectory(project, temporary);
            var zip = Path.Combine(deploy, "App.zip");
            File.Move(temporary, zip, true);
            File.SetLastWriteTime(zip, lastWriteTime);
            return deploy;
        }

        //本体のデザイナのデプロイと同じ作り方 (DesignDataFileManager.CreateZipAsync) で App.zip を作って deploy に置く
        string DeployByDesigner(string project)
        {
            var deploy = Path.Combine(_directory, "deploy");
            Directory.CreateDirectory(deploy);
            using var zip = DesignDataFileManager.CreateZipAsync(project);
            File.WriteAllBytes(Path.Combine(deploy, "App.zip"), zip.ToArray());
            return deploy;
        }

        async Task<string> WriteProjectAsync(string? metadata = null)
        {
            var project = Path.Combine(_directory, "project");
            if (Directory.Exists(project)) Directory.Delete(project, true);
            Directory.CreateDirectory(project);
            File.WriteAllText(Path.Combine(project, "app.clprj"), "{}");
            using var fake = new FakeFileMaker();
            if (metadata != null) fake.Metadata = metadata;
            await FileMakerMetadataFile.UpdateAsync(TestConnections.Create(fake), project);
            return project;
        }

        static string WithoutLog => TestMetadata.Edmx.Replace("<EntitySet Name=\"Log\" EntityType=\"Sales.Log\" />", string.Empty);

        [Test]
        public async Task プロジェクトのファイルを渡したアクセサはFileMakerに取りに行かない()
        {
            await FileMakerMetadataFile.UpdateAsync(_connection, _directory);

            using var h = new FileMakerHarness(metadataFile: FileMakerMetadataFile.FromProject(_directory));
            var tables = (await h.Connector.GetTableDefinitionsAsync())!;
            var customer = (await h.Connector.GetTableDefinitionAsync("Customer"))!;
            Assert.That(tables.Select(e => e.Name), Does.Contain("Customer").And.Contain("Log"));
            Assert.That(customer.Columns.Select(e => e.Name), Does.Contain("CreditLimit"));

            var e = Assert.ThrowsAsync<FileMakerException>(() => h.Connector.GetTableDefinitionAsync("Nothing"))!;
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.NotFound));
            Assert.That(e.Message, Does.Contain("Tools menu"));
            Assert.That(h.Fake.Requests, Is.Empty);
        }

        [Test]
        public async Task プロジェクトにファイルが無ければ表は無い()
        {
            using var h = new FileMakerHarness(metadataFile: FileMakerMetadataFile.FromProject(_directory));
            Assert.That(await h.Connector.GetTableDefinitionsAsync(), Is.Empty);
            Assert.That(h.Fake.Requests, Is.Empty);
        }

        [Test]
        public async Task プロジェクトのファイルを書き換えると次の読み出しから新しい内容()
        {
            var file = FileMakerMetadataFile.FromProject(_directory);
            Assert.That(file.Load(TestConnections.DataSourceName), Is.Empty);
            await FileMakerMetadataFile.UpdateAsync(_connection, _directory);
            Assert.That(file.Load(TestConnections.DataSourceName).Select(e => e.Name), Does.Contain("Customer"));
        }

        [Test]
        public async Task 配られたデザインのファイルで読み書きし実行時にmetadataを取りに行かない()
        {
            var deploy = DeployByDesigner(await WriteProjectAsync());
            //サーバー専用ファイルとして App.zip に入っている
            using (var archive = ZipFile.OpenRead(Path.Combine(deploy, "App.zip")))
                Assert.That(archive.Entries.Select(e => e.FullName.Replace('\\', '/')), Does.Contain("ServerFiles/" + FileName));

            using var h = new FileMakerHarness(metadataFile: FileMakerMetadataFile.FromDeployedDesign(deploy));
            h.Fake.Rows["Customer"] = new() { FileMakerHarness.CustomerRow("C1", "Acme", "R1") };
            h.Fake.Rows["Region"] = new() { new JsonObject { ["RegionCode"] = "R1", ["RegionName"] = "East" } };

            //一覧 (リンク先の表示名の結合も)・追加・更新
            var list = await h.IO.GetListAsync(new SearchCondition("Customer") { Condition = Value("Name.Value", MatchComparison.Like, "cm") }, 0);
            Assert.That(list.Items.Select(e => ((IdFieldData)e.Fields["Id"]).Value), Is.EqualTo(new[] { "C1" }));

            var add = new ModuleData { Name = "Customer" };
            var tempId = IdFieldData.NewId();
            add.Fields["Id"] = tempId;
            add.Fields["Name"] = new TextFieldData { Value = "New" };
            var added = await h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "Customer", Id = tempId.Value!, Add = new() { add } } });
            Assert.That(added.Single().ExceptionMessage, Is.Empty);

            var update = new ModuleData { Name = "Customer" };
            update.Fields["Id"] = new IdFieldData { Value = "C1" };
            update.Fields["Name"] = new TextFieldData { Value = "Acme 2" };
            var updated = await h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "Customer", Id = "C1", Update = new() { update } } });
            Assert.That(updated.Single().ExceptionMessage, Is.Empty);

            Assert.That(h.Fake.Requests.Where(e => e.IsMetadata), Is.Empty);
        }

        [Test]
        public async Task 配られたデザインに無い表はエラーで実行時にmetadataを取りに行かない()
        {
            var deploy = Deploy(await WriteProjectAsync(WithoutLog), new DateTime(2026, 1, 1, 10, 0, 0));

            using var h = new FileMakerHarness(metadataFile: FileMakerMetadataFile.FromDeployedDesign(deploy));
            var e = Assert.ThrowsAsync<FileMakerException>(() => h.IO.GetListAsync(new SearchCondition("Log"), 0))!;
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.NotFound));
            Assert.That(e.Message, Does.Contain("deploy the design again"));
            Assert.That(h.Fake.Requests, Is.Empty);
        }

        [Test]
        public async Task 配られたデザインにファイルが無ければ表は無い()
        {
            var project = Path.Combine(_directory, "project");
            Directory.CreateDirectory(project);
            File.WriteAllText(Path.Combine(project, "app.clprj"), "{}");
            var deploy = Deploy(project, new DateTime(2026, 1, 1, 10, 0, 0));

            using var h = new FileMakerHarness(metadataFile: FileMakerMetadataFile.FromDeployedDesign(deploy));
            Assert.That(await h.Connector.GetTableDefinitionsAsync(), Is.Empty);
            Assert.That(h.Fake.Requests, Is.Empty);
        }

        [Test]
        public async Task AppZipが無ければ表は無い()
        {
            using var h = new FileMakerHarness(metadataFile: FileMakerMetadataFile.FromDeployedDesign(_directory));
            Assert.That(await h.Connector.GetTableDefinitionsAsync(), Is.Empty);
            Assert.That(h.Fake.Requests, Is.Empty);
        }

        [Test]
        public async Task AppZipが差し替わると読み直す()
        {
            var deploy = Deploy(await WriteProjectAsync(WithoutLog), new DateTime(2026, 1, 1, 10, 0, 0));
            var file = FileMakerMetadataFile.FromDeployedDesign(deploy);
            Assert.That(file.Load(TestConnections.DataSourceName).Select(e => e.Name), Does.Not.Contain("Log"));

            //同じ App.zip のままなら読み直さない (開かずに同じものを返す)
            var first = file.Load(TestConnections.DataSourceName);
            Assert.That(FileMakerMetadataFile.FromDeployedDesign(deploy).Load(TestConnections.DataSourceName), Is.SameAs(first));

            Deploy(await WriteProjectAsync(), new DateTime(2026, 1, 1, 11, 0, 0));
            Assert.That(file.Load(TestConnections.DataSourceName).Select(e => e.Name), Does.Contain("Log"));
        }

        static FieldValueMatchCondition Value(string variable, MatchComparison comparison, object? value)
            => new() { SearchTargetVariable = variable, Comparison = comparison, Value = value == null ? new NullValue() : MultiTypeValue.Create(value) };
    }
}
