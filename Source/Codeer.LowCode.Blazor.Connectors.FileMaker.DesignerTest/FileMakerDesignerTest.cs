using Codeer.LowCode.Blazor.Connectors.FileMaker.DesignerTest.Drivers;
using Codeer.LowCode.Blazor.Connectors.FileMaker.DesignerTest.Harness;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.DesignerTest
{
    /// <summary>
    /// デザイナ (Example/LowCodeApp.Designer) を起動して、FileMaker の設定を利用者と同じ流れで通す:
    /// サンプルのデザインを開く → Tools > FileMaker のメタ情報を更新 → 表がデザイナに出る → 表からモジュールを作る。
    /// 相手はモック (このプロセスの中で Kestrel に立てる)。デザインはテストごとに一時フォルダへ写したもの。
    /// </summary>
    [NonParallelizable]
    public class FileMakerDesignerTest
    {
        const string DataSource = DesignProject.DataSourceName;
        static readonly TimeSpan Timeout = DesignerDriver.DefaultTimeout;

        //Example/Design の FileMaker のモジュール
        static readonly string[] FileMakerModules = { "Customer", "Product", "Order", "OrderLine", "Staff", "AuditLog" };

        MockServer _mock = null!;
        DesignProject _project = null!;
        readonly List<DesignerDriver> _designers = new();

        [SetUp]
        public async Task SetUp()
        {
            _mock = await MockServer.StartAsync();
            _project = new DesignProject(_mock.ConnectionString());
        }

        [TearDown]
        public async Task TearDown()
        {
            //このテストが起動したデザイナだけを止める
            foreach (var designer in _designers) designer.Dispose();
            _designers.Clear();
            await _mock.DisposeAsync();
            _project.Dispose();
        }

        DesignerDriver Launch()
        {
            _project.CleanIdeState();
            var designer = DesignerDriver.Launch(_project.ProjectFile, DesignerSteps.LaunchLimit);
            _designers.Add(designer);
            return designer;
        }

        [Test]
        public void プロジェクトを開くとFileMakerのモジュールがエラーなしで開けてデザインチェックが0件()
        {
            var designer = Launch();
            //開いた直後の非同期の処理が落ち着くのを待つ
            Thread.Sleep(2000);

            //表の定義はメタ情報のファイルから読む (開くだけでは FileMaker に取りに行かない)
            var tables = designer.GetTables(DataSource);
            Assert.That(tables.Select(e => e.Name), Is.EquivalentTo(new[] { "AuditLog", "Customers", "OrderLines", "Orders", "Products", "Staff" }));

            foreach (var module in FileMakerModules)
            {
                designer.OpenModule(module);
                designer.WaitFor(() => designer.IsModuleEditorOpen(module), Timeout, $"module editor '{module}' opened");
            }
            Thread.Sleep(1000);

            Assert.That(designer.RunDesignCheck(), Is.Empty);
            Assert.That(designer.GetOtherVisibleWindows(), Is.Empty, "モーダル (エラー) が出ていない");
            Assert.That(designer.CurrentToast, Is.Null, "エラーのトーストが出ていない");
            Assert.That(_mock.RequestCount, Is.EqualTo(0), "開くだけでは FileMaker (モック) に要求を送らない");
            Assert.That(designer.GetExtensionMenuHeaders().Intersect(DesignerSteps.UpdateMenu), Is.Not.Empty, "Tools のメニューに更新がある");
        }

        [Test]
        public async Task メタ情報のファイルを消してから更新するとモックの定義と値一覧で書き直される()
        {
            File.Delete(_project.MetadataFile);
            var expected = await ExpectedMetadataAsync();

            var designer = Launch();
            DesignerSteps.UpdateMetadata(designer);

            Assert.That(_mock.RequestCount, Is.GreaterThan(0));
            Assert.That(File.Exists(_project.MetadataFile), Is.True);
            AssertMockMetadata(_project.MetadataFile, expected);
            Assert.That(designer.GetOtherVisibleWindows(), Is.Empty);
        }

        [Test]
        public async Task メタ情報のファイルの中身を変えてから更新するとモックの定義と値一覧で書き直される()
        {
            //別の表 1 つだけ・値一覧なしのファイルにしておく
            File.WriteAllText(_project.MetadataFile, """
                {
                  "Tables": [
                    { "Name": "Dummy", "Keys": [ "ID" ], "Columns": [ { "Name": "ID", "Kind": "String", "ReadOnly": false } ] }
                  ]
                }
                """);
            var expected = await ExpectedMetadataAsync();

            var designer = Launch();
            designer.SuspendFileWatcher();
            Assert.That(designer.GetTables(DataSource).Select(e => e.Name), Is.EquivalentTo(new[] { "Dummy" }), "更新の前はファイルの定義のまま");

            DesignerSteps.UpdateMetadata(designer);

            AssertMockMetadata(_project.MetadataFile, expected);
            Assert.That(designer.GetTables(DataSource).Select(e => e.Name), Is.EquivalentTo(_mock.Mock.Tables.Select(e => e.Name)), "更新の後はデザイナの表もモックの定義");
            Assert.That(designer.GetOtherVisibleWindows(), Is.Empty);
        }

        [Test]
        public void 更新の後に表の列がデザイナに出て表からモジュールを作れる()
        {
            File.Delete(_project.MetadataFile);
            var designer = Launch();
            designer.SuspendFileWatcher();
            Assert.That(designer.GetTables(DataSource), Is.Empty, "ファイルが無い間は表なし");

            DesignerSteps.UpdateMetadata(designer);

            var tables = designer.GetTables(DataSource);
            Assert.That(tables.Select(e => e.Name), Is.EquivalentTo(_mock.Mock.Tables.Select(e => e.Name)));
            var customers = DesignerSteps.Table(tables, "Customers");
            Assert.That(customers.Columns.Select(e => e.Name), Is.EquivalentTo(new[]
            {
                "CustomerID", "会社名", "Contact Name", "Prefecture", "Status", "CreditLimit", "IsActive", "UpdatedAt",
            }));
            Assert.That(DesignerSteps.Column(customers, "CustomerID").NetTypeFullName, Is.EqualTo(typeof(string).FullName));
            Assert.That(DesignerSteps.Column(customers, "会社名").NetTypeFullName, Is.EqualTo(typeof(string).FullName));
            Assert.That(DesignerSteps.Column(customers, "CreditLimit").NetTypeFullName, Is.EqualTo(typeof(decimal).FullName));
            Assert.That(DesignerSteps.Column(customers, "UpdatedAt").NetTypeFullName, Is.EqualTo(typeof(DateTime).FullName));
            var lines = DesignerSteps.Table(tables, "OrderLines");
            Assert.That(DesignerSteps.Column(lines, "受け取り時刻").NetTypeFullName, Is.EqualTo(typeof(TimeOnly).FullName));
            var products = DesignerSteps.Table(tables, "Products");
            Assert.That(DesignerSteps.Column(products, "発売日").NetTypeFullName, Is.EqualTo(typeof(DateOnly).FullName));
            //主キーの無い表は ROWID を列として見せる
            Assert.That(DesignerSteps.Table(tables, "AuditLog").Columns.Select(e => e.Name), Does.Contain("ROWID"));

            designer.CreateModuleFromTable("CustomerFromTable", DataSource, "Customers");
            Assert.That(File.Exists(Path.Combine(_project.Directory, "Modules", "CustomerFromTable.mod.json")), Is.True);
            using (var module = designer.GetModuleDesign("CustomerFromTable"))
            {
                var root = module.RootElement;
                Assert.That(root.GetProperty("DataSourceName").GetString(), Is.EqualTo(DataSource));
                Assert.That(root.GetProperty("DbTable").GetString(), Is.EqualTo("Customers"));
                var fields = DesignerSteps.Fields(root);
                Assert.That(fields.Keys, Is.EquivalentTo(customers.Columns.Select(e => e.Name)));
                //Id のフィールドになるのは列の名前が Id のときだけ (本体の取り込みの決まり。列の定義に主キーの印は無い)。
                //FileMaker の主キー CustomerID は文字のフィールドになり、モジュールの Id の列は利用者が選ぶ
                Assert.That(fields["CustomerID"].Type, Is.EqualTo("TextFieldDesign"));
                Assert.That(fields["会社名"].Type, Is.EqualTo("TextFieldDesign"));
                Assert.That(fields["Contact Name"].Type, Is.EqualTo("TextFieldDesign"));
                Assert.That(fields["CreditLimit"].Type, Is.EqualTo("NumberFieldDesign"));
                Assert.That(fields["UpdatedAt"].Type, Is.EqualTo("DateTimeFieldDesign"));
            }

            designer.OpenModule("CustomerFromTable");
            designer.WaitFor(() => designer.IsModuleEditorOpen("CustomerFromTable"), Timeout, "module editor opened");
            //指摘は主キー (Id のフィールド) が無いことだけ (上のとおり CustomerID は Id にならない。表と列の定義の指摘は無い)
            var check = designer.RunDesignCheck();
            Assert.That(check, Has.Count.EqualTo(1));
            Assert.That(check[0], Does.Contain("CustomerFromTable").And.Contain("主キー"));
            Assert.That(designer.GetOtherVisibleWindows(), Is.Empty);
        }

        [Test]
        public async Task モックが止まっているときの更新はエラーが出てメタ情報のファイルが変わらない()
        {
            var before = File.ReadAllBytes(_project.MetadataFile);
            var designer = Launch();

            await _mock.StopAsync();
            designer.ClickExtensionMenu(DesignerSteps.UpdateMenu);
            var message = designer.WaitForMessageWindowAndClose(TimeSpan.FromSeconds(60));
            TestContext.WriteLine("エラーの文言: " + message);
            Assert.That(message, Is.Not.Empty);

            Assert.That(designer.HasExited, Is.False);
            Assert.That(File.ReadAllBytes(_project.MetadataFile), Is.EqualTo(before), "既存のメタ情報のファイルが変わらない");
            Assert.That(designer.GetTables(DataSource).Select(e => e.Name), Does.Contain("Customers"), "デザイナの表も前の定義のまま");
            Assert.That(designer.GetOtherVisibleWindows(), Is.Empty);
        }

        [Test]
        public void 誤ったパスワードでの更新はエラーが出てメタ情報のファイルが変わらない()
        {
            //モックのアカウントに誤ったパスワード (モック相手だけ。実物には送らない)
            _project.WriteDevelopmentSettings(_mock.ConnectionString("wrong-mock-password"));
            var before = File.ReadAllBytes(_project.MetadataFile);
            var designer = Launch();

            designer.ClickExtensionMenu(DesignerSteps.UpdateMenu);
            var message = designer.WaitForMessageWindowAndClose(TimeSpan.FromSeconds(60));
            TestContext.WriteLine("エラーの文言: " + message);
            Assert.That(message, Is.Not.Empty);
            Assert.That(message, Does.Not.Contain("wrong-mock-password"), "パスワードを表示しない");
            Assert.That(_mock.RequestCount, Is.GreaterThan(0), "モックには届いている");

            Assert.That(designer.HasExited, Is.False);
            Assert.That(File.ReadAllBytes(_project.MetadataFile), Is.EqualTo(before), "既存のメタ情報のファイルが変わらない");
            Assert.That(designer.GetOtherVisibleWindows(), Is.Empty);
        }

        [Test]
        public void メタ情報のファイルが無い状態で開くと表が無くデザインチェックに表が無いという指摘が出る()
        {
            File.Delete(_project.MetadataFile);
            var designer = Launch();
            Thread.Sleep(2000);

            Assert.That(designer.GetTables(DataSource), Is.Empty);
            Assert.That(designer.GetOtherVisibleWindows(), Is.Empty, "開いたときにモーダルは出ない");
            Assert.That(designer.CurrentToast, Is.Null, "開いたときにトーストは出ない");

            designer.OpenModule("Customer");
            designer.WaitFor(() => designer.IsModuleEditorOpen("Customer"), Timeout, "module editor opened");
            Thread.Sleep(1000);
            TestContext.WriteLine("モジュールを開いた後のウィンドウ: " + string.Join(", ", designer.GetOtherVisibleWindows()));
            TestContext.WriteLine("モジュールを開いた後のトースト: " + (designer.CurrentToast == null ? "(なし)" : designer.ReadCurrentToast().Message));

            var check = designer.RunDesignCheck();
            foreach (var e in check) TestContext.WriteLine("デザインチェック: " + e);
            //開いたときの表示は無く (モーダル・トーストなし)、デザインチェックで FileMaker のモジュールごとに「表が無い」の指摘になる
            //(メタ情報の更新を案内する文言ではない)
            Assert.That(check, Has.Count.EqualTo(FileMakerModules.Length));
            foreach (var (module, table) in new[] { ("Customer", "Customers"), ("Product", "Products"), ("Order", "Orders"), ("OrderLine", "OrderLines"), ("Staff", "Staff"), ("AuditLog", "AuditLog") })
            {
                Assert.That(check, Has.One.Contains($" {module}: ").And.Contains($"'{table}'").And.Contains($"'{DataSource}'"));
            }
            Assert.That(designer.GetOtherVisibleWindows(), Is.Empty);
            Assert.That(_mock.RequestCount, Is.EqualTo(0), "ファイルが無くても FileMaker には取りに行かない");
        }

        //同じモックから、同じ処理 (FileMakerMetadataFile.UpdateAsync) で作ったファイル
        async Task<JsonNode> ExpectedMetadataAsync()
        {
            var directory = Path.Combine(_project.Root, "Expected");
            System.IO.Directory.CreateDirectory(directory);
            var path = await DesignerSteps.WriteMetadataDirectlyAsync(_mock.ConnectionString(), directory);
            return JsonNode.Parse(File.ReadAllText(path))!;
        }

        void AssertMockMetadata(string path, JsonNode expected)
        {
            var actual = JsonNode.Parse(File.ReadAllText(path))!;
            Assert.That(JsonNode.DeepEquals(actual, expected), Is.True, "同じモックから直接作ったファイルと同じ内容");

            var tables = actual["Tables"]!.AsArray().Select(e => (string)e!["Name"]!).ToList();
            Assert.That(tables, Is.EquivalentTo(_mock.Mock.Tables.Select(e => e.Name)));
            var customers = actual["Tables"]!.AsArray().Single(e => (string)e!["Name"]! == "Customers")!;
            var status = customers["Columns"]!.AsArray().Single(e => (string)e!["Name"]! == "Status")!;
            Assert.That((string?)status["ValueList"], Is.EqualTo("顧客ステータス"));

            //値一覧も入る (値と表示)
            var valueLists = actual["ValueLists"]!.AsArray();
            TestContext.WriteLine("値一覧: " + string.Join(", ", valueLists.Select(e => (string)e!["Name"]!)));
            Assert.That(valueLists.Select(e => (string)e!["Name"]!), Does.Contain("顧客ステータス").And.Contain("商品分類"));
            var customerStatus = valueLists.Single(e => (string)e!["Name"]! == "顧客ステータス")!["Values"]!.AsArray();
            Assert.That(customerStatus.Select(e => $"{(string)e!["Value"]!}={(string?)e["DisplayText"]}"),
                Is.EqualTo(new[] { "Active=取引中", "Prospect=見込み", "Suspended=取引停止" }));
        }
    }
}
