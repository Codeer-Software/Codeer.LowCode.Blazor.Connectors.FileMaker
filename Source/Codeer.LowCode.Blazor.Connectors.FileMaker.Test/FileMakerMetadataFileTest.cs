using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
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
            FileMakerMetadataFile.AfterTemporaryFileWritten = null;
            _fake.Dispose();
            Directory.Delete(_directory, true);
        }

        string FilePath => FileMakerMetadataFile.GetPath(_directory, TestConnections.DataSourceName);

        [Test]
        public void ファイル名()
        {
            Assert.That(Path.GetFileName(FilePath), Is.EqualTo("filemaker.FM.metadata.json"));
            Assert.That(Path.GetFileName(FileMakerMetadataFile.GetPath(_directory, "a/b:c")), Is.EqualTo("filemaker.a_b_c.metadata.json"));
        }

        [Test]
        public async Task 保存して読み直すと同じ定義()
        {
            await FileMakerMetadataFile.UpdateAsync(_connection, _directory);

            var text = File.ReadAllText(FilePath);
            Assert.That(text, Does.Contain("\"Kind\": \"Number\"").And.Contain("顧客 名"));
            Assert.That(text, Does.Not.Contain("test-password").And.Not.Contain("fms.example.com").And.Not.Contain("clb_api"));
            //一時ファイルは残らない
            Assert.That(Directory.GetFiles(_directory), Has.Length.EqualTo(1));

            var expected = await _connection.GetTableDefinitionsAsync();
            var loaded = FileMakerMetadataFile.Load(_directory, TestConnections.DataSourceName)!;
            Assert.That(loaded.Select(e => e.Name), Is.EquivalentTo(expected.Select(e => e.Name)));
            foreach (var table in expected)
            {
                var other = loaded.Single(e => e.Name == table.Name);
                Assert.That(other.KeyColumns, Is.EqualTo(table.KeyColumns));
                Assert.That(other.Columns.Select(e => (e.Name, e.Kind, e.IsReadOnly)), Is.EqualTo(table.Columns.Select(e => (e.Name, e.Kind, e.IsReadOnly))));
            }
        }

        [Test]
        public async Task 更新はmetadataを読み直す()
        {
            await FileMakerMetadataFile.UpdateAsync(_connection, _directory);
            _fake.Metadata = TestMetadata.Edmx.Replace("<EntitySet Name=\"Log\" EntityType=\"Sales.Log\" />", string.Empty);
            await FileMakerMetadataFile.UpdateAsync(_connection, _directory);

            Assert.That(_fake.Requests.Count(e => e.IsMetadata), Is.EqualTo(2));
            Assert.That(FileMakerMetadataFile.Load(_directory, TestConnections.DataSourceName)!.Select(e => e.Name), Does.Not.Contain("Log"));
        }

        [Test]
        public void ファイルが無ければnull()
            => Assert.That(FileMakerMetadataFile.Load(_directory, "None"), Is.Null);

        [Test]
        public async Task 一時ファイルが壊れたら前のファイルを残す()
        {
            await FileMakerMetadataFile.UpdateAsync(_connection, _directory);
            var before = File.ReadAllText(FilePath);

            _fake.Metadata = TestMetadata.Edmx.Replace("<EntitySet Name=\"Log\" EntityType=\"Sales.Log\" />", string.Empty);
            FileMakerMetadataFile.AfterTemporaryFileWritten = path => File.WriteAllText(path, "{ broken");
            Assert.ThrowsAsync<FileMakerException>(() => FileMakerMetadataFile.UpdateAsync(_connection, _directory));

            Assert.That(File.ReadAllText(FilePath), Is.EqualTo(before));
            Assert.That(Directory.GetFiles(_directory), Has.Length.EqualTo(1));
        }

        [Test]
        public async Task 一時ファイルの中身が足りなければ前のファイルを残す()
        {
            await FileMakerMetadataFile.UpdateAsync(_connection, _directory);
            var before = File.ReadAllText(FilePath);

            FileMakerMetadataFile.AfterTemporaryFileWritten = path => File.WriteAllText(path, """{"Tables":[]}""");
            var e = Assert.ThrowsAsync<FileMakerException>(() => FileMakerMetadataFile.UpdateAsync(_connection, _directory))!;
            Assert.That(e.Message, Does.Contain("could not be written correctly"));
            Assert.That(File.ReadAllText(FilePath), Is.EqualTo(before));
        }

        [Test]
        public void FileMakerに届かなければファイルを作らない()
        {
            _fake.Override(e => e.IsMetadata, _ => FakeFileMaker.Status(System.Net.HttpStatusCode.Unauthorized));
            Assert.ThrowsAsync<FileMakerException>(() => FileMakerMetadataFile.UpdateAsync(_connection, _directory));
            Assert.That(Directory.GetFiles(_directory), Is.Empty);
        }

        [Test]
        public void 壊れたファイルは読めないとエラー()
        {
            File.WriteAllText(FilePath, "not json");
            var e = Assert.Throws<FileMakerException>(() => FileMakerMetadataFile.Load(_directory, TestConnections.DataSourceName))!;
            Assert.That(e.Message, Does.Contain("cannot be read").And.Contain("Update the FileMaker metadata again"));
        }

        // ---------------------------------------------------------------- 値一覧

        static System.Text.Json.Nodes.JsonObject ValueRow(string first, string? second)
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

            var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath))!;
            var lists = json["ValueLists"]!.AsArray();
            Assert.That(lists.Select(e => (string)e!["Name"]!), Is.EqualTo(new[] { "地域", "空" }));
            var values = lists[0]!["Values"]!.AsArray();
            Assert.That(values.Select(e => ((string)e!["Value"]!, (string?)e["DisplayText"])), Is.EqualTo(new (string, string?)[] { ("E", "東日本"), ("W", "西日本"), ("3", null) }));
            //2 つ目の値の無い要素は DisplayText を書かない
            Assert.That(values[2]!.AsObject().ContainsKey("DisplayText"), Is.False);
            Assert.That(lists[1]!["Values"]!.AsArray(), Is.Empty);

            //列の値一覧 (EnumType の値のまま)。値一覧の無い列には書かない
            var loaded = FileMakerMetadataFile.Load(_directory, TestConnections.DataSourceName)!;
            Assert.That(loaded.Single(e => e.Name == "Customer").FindColumn("RegionCode")!.ValueList, Is.EqualTo("地域"));
            Assert.That(loaded.Single(e => e.Name == "Region").FindColumn("RegionName")!.ValueList, Is.EqualTo("地域名"));
            Assert.That(loaded.Single(e => e.Name == "Customer").FindColumn("Name")!.ValueList, Is.Null);
            Assert.That(System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(FilePath), "\"ValueList\":").Count, Is.EqualTo(2));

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

            var text = File.ReadAllText(FilePath);
            Assert.That(text, Does.Not.Contain("\"ValueLists\""));
            //列の値一覧 ($metadata の注釈) は残る
            Assert.That(FileMakerMetadataFile.Load(_directory, TestConnections.DataSourceName)!.Single(e => e.Name == "Customer").FindColumn("RegionCode")!.ValueList, Is.EqualTo("地域"));
        }

        [Test]
        public async Task 値一覧の1つが読めなければその値一覧だけ飛ばす()
        {
            SetValueLists();
            _fake.Override(e => e.Table == "FileMaker_ValueList_地域", _ => FakeFileMaker.Error(System.Net.HttpStatusCode.NotFound, "106", "Table is missing"));
            await FileMakerMetadataFile.UpdateAsync(_connection, _directory);

            var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath))!;
            Assert.That(json["ValueLists"]!.AsArray().Select(e => (string)e!["Name"]!), Is.EqualTo(new[] { "空" }));
        }

        [Test]
        public async Task 値一覧のシステム表がサーバーのエラーなら更新は失敗して前のファイルを残す()
        {
            await FileMakerMetadataFile.UpdateAsync(_connection, _directory);
            var before = File.ReadAllText(FilePath);

            SetValueLists();
            _fake.Override(e => e.Table == "FileMaker_ValueLists", _ => FakeFileMaker.Error(System.Net.HttpStatusCode.InternalServerError, "-1", "error"));
            var e = Assert.ThrowsAsync<FileMakerException>(() => FileMakerMetadataFile.UpdateAsync(_connection, _directory))!;
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.ServiceUnavailable));
            Assert.That(File.ReadAllText(FilePath), Is.EqualTo(before));
        }

        [Test]
        public async Task 値一覧はページをたどって全部読む()
        {
            SetValueLists();
            _fake.PageSize = 1;
            await FileMakerMetadataFile.UpdateAsync(_connection, _directory);

            var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(FilePath))!;
            Assert.That(json["ValueLists"]!.AsArray().Select(e => (string)e!["Name"]!), Is.EqualTo(new[] { "地域", "空" }));
            Assert.That(json["ValueLists"]![0]!["Values"]!.AsArray(), Has.Count.EqualTo(3));
        }

        [Test]
        public void 書き換えられたファイルは読み直す()
        {
            File.WriteAllText(FilePath, """{"Tables":[{"Name":"A","Keys":[],"Columns":[{"Name":"X","Kind":"String","ReadOnly":false}]}]}""");
            var first = FileMakerMetadataFile.Load(_directory, TestConnections.DataSourceName)!;
            Assert.That(first.Single().KeyColumns, Is.EqualTo(new[] { "ROWID" }));

            File.WriteAllText(FilePath, """{"Tables":[{"Name":"B","Keys":["X"],"Columns":[{"Name":"X","Kind":"Number","ReadOnly":true}]},{"Name":"bad.name","Keys":[],"Columns":[]}]}""");
            File.SetLastWriteTimeUtc(FilePath, DateTime.UtcNow.AddMinutes(1));
            var second = FileMakerMetadataFile.Load(_directory, TestConnections.DataSourceName)!;
            Assert.That(second.Select(e => e.Name), Is.EqualTo(new[] { "B" }));
            Assert.That(second[0].Columns[0].Kind, Is.EqualTo(FileMakerColumnKind.Number));
            Assert.That(second[0].Columns[0].IsReadOnly, Is.True);
        }
    }
}
