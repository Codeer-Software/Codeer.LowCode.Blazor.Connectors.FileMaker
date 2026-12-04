using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.DesignLogic;
using System.Text;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>モックを相手に、値一覧をメタ情報のファイルに取り込む。</summary>
    [NonParallelizable]
    public class MockValueListTest
    {
        MockHarness _h = null!;
        string _directory = null!;

        [SetUp]
        public async Task SetUp()
        {
            _h = await MockHarness.StartAsync();
            _directory = Path.Combine(Path.GetTempPath(), "fm-valuelist-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
        }

        [TearDown]
        public async Task TearDown()
        {
            await _h.DisposeAsync();
            Directory.Delete(_directory, true);
        }

        JsonNode ReadFile() => JsonNode.Parse(Encoding.UTF8.GetString(DesignDataFileManager.ReadProjectServerFile(_directory, FileMakerMetadataFile.GetFileName(TestConnections.DataSourceName))!))!;

        List<FileMakerTableDefinition> Load() => FileMakerMetadataFile.FromProject(_directory).Load(TestConnections.DataSourceName);

        [Test]
        public async Task 値一覧と列の値一覧を取り込む()
        {
            await FileMakerMetadataFile.UpdateAsync(_h.Connection, _directory);

            var lists = ReadFile()["ValueLists"]!.AsArray();
            Assert.That(lists.Select(e => (string)e!["Name"]!), Is.EqualTo(new[] { "区分 A/B (テスト)", "商品分類", "顧客ステータス" }));
            //名前に / ( ) のある値一覧はシステムの表を名前で読めない (-1002) ので、$metadata の EnumType の値だけを取り込む (表示名は無い)
            var symbol = lists.Single(e => (string)e!["Name"]! == "区分 A/B (テスト)")!["Values"]!.AsArray();
            Assert.That(symbol.Select(e => (string)e!["Value"]!), Is.EqualTo(new[] { "A", "B", "C & D", "E/F" }));
            Assert.That(symbol.All(e => !e!.AsObject().ContainsKey("DisplayText")), Is.True);
            var status = lists.Single(e => (string)e!["Name"]! == "顧客ステータス")!["Values"]!.AsArray();
            Assert.That(status.Select(e => ((string)e!["Value"]!, (string?)e["DisplayText"])),
                Is.EqualTo(new (string, string?)[] { ("Active", "取引中"), ("Prospect", "見込み"), ("Suspended", "取引停止") }));
            var category = lists.Single(e => (string)e!["Name"]! == "商品分類")!["Values"]!.AsArray();
            Assert.That(category.Select(e => (string)e!["Value"]!), Is.EqualTo(new[] { "紙", "筆記具", "ファイル", "事務用品", "事務機器" }));
            Assert.That(category.All(e => !e!.AsObject().ContainsKey("DisplayText")), Is.True);

            var tables = Load();
            Assert.That(tables.Single(e => e.Name == "Customers").FindColumn("Status")!.ValueList, Is.EqualTo("顧客ステータス"));
            Assert.That(tables.Single(e => e.Name == "Products").FindColumn("Category")!.ValueList, Is.EqualTo("商品分類"));
            Assert.That(tables.SelectMany(e => e.Columns).Count(e => e.ValueList != null), Is.EqualTo(2));
            //システム表は表の定義に入らない
            Assert.That(tables.Select(e => e.Name), Has.None.StartsWith("FileMaker_"));
        }

        [Test]
        public async Task 値一覧を公開しない版では値一覧なしで取り込む()
        {
            _h.Mock.PublishValueLists = false;
            await FileMakerMetadataFile.UpdateAsync(_h.Connection, _directory);

            Assert.That(ReadFile().AsObject().ContainsKey("ValueLists"), Is.False);
            var tables = Load();
            Assert.That(tables.Select(e => e.Name), Does.Contain("Customers"));
            Assert.That(tables.Single(e => e.Name == "Customers").FindColumn("Status")!.ValueList, Is.EqualTo("顧客ステータス"));
        }

        [Test]
        public async Task 値一覧の要求は連携用のアカウントで読むだけ()
        {
            _h.Mock.ClearRequests();
            await FileMakerMetadataFile.UpdateAsync(_h.Connection, _directory);
            var requests = _h.Mock.Requests.Where(e => e.Segments.Count == 2 && e.Segments[1].StartsWith("FileMaker_")).ToList();
            Assert.That(requests.Select(e => e.Segments[1]), Is.EquivalentTo(new[] { "FileMaker_ValueLists", "FileMaker_ValueList_商品分類", "FileMaker_ValueList_顧客ステータス", "FileMaker_ValueList_区分 A/B (テスト)" }));
            Assert.That(requests.All(e => e.Method == "GET"), Is.True);
        }
    }
}
