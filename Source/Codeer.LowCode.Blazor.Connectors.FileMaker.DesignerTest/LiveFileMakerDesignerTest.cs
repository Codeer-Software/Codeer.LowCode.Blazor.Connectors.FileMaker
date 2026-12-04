using Codeer.LowCode.Blazor.Connectors.FileMaker.DesignerTest.Drivers;
using Codeer.LowCode.Blazor.Connectors.FileMaker.DesignerTest.Harness;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.DesignerTest
{
    /// <summary>
    /// 実物の FileMaker Server を相手に、デザイナの画面から Tools > FileMaker のメタ情報を更新 を行う (読むだけ。実物のデータは変えない)。
    /// 接続先は環境変数で渡す (値はコードに書かない・表示しない): CLB_FILEMAKER_TEST_PASSWORD (必須。プロセスかユーザーの環境変数)、
    /// CLB_FILEMAKER_TEST_THUMBPRINT (自己署名の証明書の拇印。接続文字列の CertificateThumbprint に入れる)、
    /// CLB_FILEMAKER_TEST_HOST (既定 https://localhost)・CLB_FILEMAKER_TEST_DATABASE (既定 CLBFileMakerTest)・CLB_FILEMAKER_TEST_USER (既定 clb_test)。
    /// デザイナは接続文字列を設定のファイルからしか読まないので、一時フォルダの写しの designer.settings.Development.json にだけ書き、テストの終わりに (失敗しても) 消す。
    /// 誤ったパスワードは送らない (連携用のアカウントがロックされる)。
    /// </summary>
    [Explicit]
    [Category("Live")]
    [NonParallelizable]
    public class LiveFileMakerDesignerTest
    {
        const string DataSource = DesignProject.DataSourceName;

        DesignProject? _project;
        readonly List<DesignerDriver> _designers = new();

        static string? Env(string name)
        {
            var value = Environment.GetEnvironmentVariable(name);
            if (string.IsNullOrEmpty(value) && OperatingSystem.IsWindows()) value = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User);
            return string.IsNullOrEmpty(value) ? null : value;
        }

        static string ConnectionString()
        {
            var password = Env("CLB_FILEMAKER_TEST_PASSWORD");
            if (password == null) Assert.Ignore("CLB_FILEMAKER_TEST_PASSWORD がない");
            var host = Env("CLB_FILEMAKER_TEST_HOST") ?? "https://localhost";
            var database = Env("CLB_FILEMAKER_TEST_DATABASE") ?? "CLBFileMakerTest";
            var user = Env("CLB_FILEMAKER_TEST_USER") ?? "clb_test";
            var thumbprint = Env("CLB_FILEMAKER_TEST_THUMBPRINT");
            var text = $"Provider=FileMaker;Host={host};Database={database};User={user};Password={password}";
            return thumbprint == null ? text : text + $";CertificateThumbprint={thumbprint}";
        }

        [SetUp]
        public void SetUp()
        {
            _project = new DesignProject(ConnectionString());
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var designer in _designers) designer.Dispose();
            _designers.Clear();
            //パスワードの入った設定は必ず消す (Dispose でフォルダごと消す前に、先に消しておく)
            _project?.DeleteDevelopmentSettings();
            _project?.Dispose();
            _project = null;
        }

        DesignerDriver Launch()
        {
            _project!.CleanIdeState();
            var designer = DesignerDriver.Launch(_project.ProjectFile, DesignerSteps.LaunchLimit);
            _designers.Add(designer);
            return designer;
        }

        [Test]
        public void 実物から更新すると実物の定義と値一覧がファイルに入り表の列がデザイナに出る()
        {
            //リポジトリの (モックの) ファイルは消しておき、実物の内容で作られることを見る
            File.Delete(_project!.MetadataFile);
            var designer = Launch();
            designer.SuspendFileWatcher();
            Assert.That(designer.GetTables(DataSource), Is.Empty);

            DesignerSteps.UpdateMetadata(designer, TimeSpan.FromSeconds(60));

            //ファイル: 表・キー・値一覧
            var file = JsonNode.Parse(File.ReadAllText(_project.MetadataFile))!;
            var tables = file["Tables"]!.AsArray();
            var names = tables.Select(e => (string)e!["Name"]!).ToList();
            TestContext.WriteLine("表: " + string.Join(", ", names));
            Assert.That(names, Is.SupersetOf(new[] { "AuditLog", "Customers", "OrderLines", "Orders", "Products", "Staff" }));
            JsonArray Keys(string table) => tables.Single(e => (string)e!["Name"]! == table)!["Keys"]!.AsArray();
            //一意の列が 2 つの Staff は複合キー・主キーの無い AuditLog は ROWID
            Assert.That(Keys("Staff").Count, Is.EqualTo(2), "Staff は複合キー");
            Assert.That(Keys("AuditLog").Select(e => (string)e!), Is.EqualTo(new[] { "ROWID" }));

            var valueLists = file["ValueLists"]!.AsArray();
            var listNames = valueLists.Select(e => (string)e!["Name"]!).ToList();
            TestContext.WriteLine("値一覧: " + string.Join(", ", listNames));
            Assert.That(listNames, Does.Contain("顧客ステータス").And.Contain("商品分類"));
            //名前に記号のある値一覧は $metadata の値で入る
            Assert.That(listNames, Does.Contain("区分 A/B (テスト)"));
            var symbolList = valueLists.Single(e => (string)e!["Name"]! == "区分 A/B (テスト)")!["Values"]!.AsArray();
            TestContext.WriteLine("区分 A/B (テスト): " + string.Join(", ", symbolList.Select(e => (string)e!["Value"]!)));
            Assert.That(symbolList, Is.Not.Empty);

            //デザイナの表 (DB 列の候補)
            var designerTables = designer.GetTables(DataSource);
            Assert.That(designerTables.Select(e => e.Name), Is.EquivalentTo(names));
            var customers = DesignerSteps.Table(designerTables, "Customers");
            TestContext.WriteLine("Customers の列: " + string.Join(", ", customers.Columns.Select(e => $"{e.Name}:{e.NetTypeFullName}")));
            Assert.That(customers.Columns.Select(e => e.Name), Does.Contain("CustomerID").And.Contain("会社名").And.Contain("Contact Name").And.Contain("Status"));
            Assert.That(DesignerSteps.Table(designerTables, "AuditLog").Columns.Select(e => e.Name), Does.Contain("ROWID"));

            //表からモジュールを作る (書くのは写しのプロジェクトだけ。FileMaker には書かない)
            designer.CreateModuleFromTable("CustomerFromTable", DataSource, "Customers");
            using (var module = designer.GetModuleDesign("CustomerFromTable"))
            {
                var fields = DesignerSteps.Fields(module.RootElement);
                Assert.That(fields.Keys, Is.EquivalentTo(customers.Columns.Select(e => e.Name)));
                //Id のフィールドになるのは列の名前が Id のときだけ (本体の取り込みの決まり)。主キー CustomerID は文字のフィールド
                Assert.That(fields["CustomerID"].Type, Is.EqualTo("TextFieldDesign"));
                Assert.That(fields["CreditLimit"].Type, Is.EqualTo("NumberFieldDesign"));
                Assert.That(fields["UpdatedAt"].Type, Is.EqualTo("DateTimeFieldDesign"));
                Assert.That(fields["会社名"].Type, Is.EqualTo("TextFieldDesign"));
            }
            Assert.That(designer.GetOtherVisibleWindows(), Is.Empty);
        }
    }
}
