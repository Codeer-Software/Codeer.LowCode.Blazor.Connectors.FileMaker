using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DbAccess;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using Codeer.LowCode.Blazor.SystemSettings;
using System.Reflection;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness
{
    /// <summary>テスト用の設定・接続を作る。値は架空のもの。</summary>
    public static class TestConnections
    {
        public const string DataSourceName = "FM";

        /// <summary>本体に渡す設定のデータソース (コネクターのデータソース 1 つ)。</summary>
        public static DataSource[] DataSources => new[] { new DataSource { Name = DataSourceName, DataSourceType = DataSourceType.Connector, ConnectionString = "Provider=FileMaker" } };

        internal static FileMakerConnectionSettings CreateSettings(Action<FileMakerConnectionSettings>? edit = null)
        {
            var settings = new FileMakerConnectionSettings
            {
                Name = DataSourceName,
                Host = FakeFileMaker.Host,
                Database = FakeFileMaker.Database,
                User = "clb_api",
                Password = "test-password",
            };
            edit?.Invoke(settings);
            return settings;
        }

        /// <summary>待ち時間を記録だけして待たない接続。</summary>
        internal static FileMakerConnection Create(FakeFileMaker fake, List<TimeSpan>? delays = null, Action<FileMakerConnectionSettings>? edit = null)
        {
            var connection = new FileMakerConnection(CreateSettings(edit), fake);
            connection.Delay = e =>
            {
                delays?.Add(e);
                return Task.CompletedTask;
            };
            return connection;
        }
    }

    /// <summary>
    /// 本体の ModuleDataIO を FileMakerConnector (中身は FakeFileMaker。DbAccessor のコネクターにする) で動かす。データソース名は "FM"。
    /// モジュール: Country / Region (Country へのリンク) / Customer (Region へのリンク・Region.Country の 2 段) /
    /// CustomerLocked (LastModified で楽観ロック) / CustomerSoft (Deleted で論理削除) / CustomerCalc (計算フィールド Total) / Log (主キーなし = ROWID) / OrderLine (複合キー)
    /// </summary>
    public sealed class FileMakerHarness : IDisposable
    {
        public FakeFileMaker Fake { get; } = new();
        public List<TimeSpan> Delays { get; } = new();
        internal FileMakerConnection Connection { get; }
        public FileMakerConnector Connector { get; }
        public DbAccessor Accessor { get; }
        public DesignData Design { get; }
        public ModuleDataIO IO { get; }

        class Auth : IAuthenticationContext
        {
            public Task<string> GetCurrentUserIdAsync() => Task.FromResult("U1");
        }

        /// <param name="metadataFile">表の定義の出所 (null なら $metadata を読む)。</param>
        public FileMakerHarness(Action<FileMakerConnectionSettings>? edit = null, FileMakerMetadataFile? metadataFile = null)
        {
            Connection = TestConnections.Create(Fake, Delays, edit);
            Connector = new FileMakerConnector(Connection, metadataFile);
            Accessor = new DbAccessor(TestConnections.DataSources) { Connectors = new[] { Connector } };
            Design = CreateDesign();
            IO = new ModuleDataIO(Design, new Auth(), Accessor, null!);
        }

        public void Dispose() => Fake.Dispose();

        static ModuleDesign Module(string name, string table)
            => new() { Name = name, DataSourceName = TestConnections.DataSourceName, DbTable = table, CanCreate = true, CanUpdate = true, CanDelete = true };

        static DesignData CreateDesign()
        {
            var d = new DesignData();
            var modules = (IEditableModuleDesign)d.Modules;

            var country = Module("Country", "Country");
            country.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "CountryID" });
            country.Fields.Add(new TextFieldDesign { Name = "Name", DbColumn = "CountryName" });
            modules.Add(country);

            var region = Module("Region", "Region");
            region.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "RegionCode" });
            region.Fields.Add(new TextFieldDesign { Name = "Name", DbColumn = "RegionName" });
            region.Fields.Add(new LinkFieldDesign
            {
                Name = "Country",
                DbColumn = "CountryID",
                SearchCondition = new SearchCondition("Country"),
                ValueVariable = "Id.Value",
                DisplayTextVariable = "Name.Value",
            });
            modules.Add(region);

            var customer = Module("Customer", "Customer");
            customer.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "CustomerID" });
            customer.Fields.Add(new TextFieldDesign { Name = "Name", DbColumn = "Name" });
            customer.Fields.Add(new NumberFieldDesign { Name = "CreditLimit", DbColumn = "CreditLimit" });
            customer.Fields.Add(new BooleanFieldDesign { Name = "IsActive", DbColumn = "IsActive" });
            customer.Fields.Add(new DateFieldDesign { Name = "StartDate", DbColumn = "StartDate" });
            customer.Fields.Add(new TimeFieldDesign { Name = "OpenTime", DbColumn = "OpenTime" });
            customer.Fields.Add(new DateTimeFieldDesign { Name = "LastModified", DbColumn = "LastModified" });
            customer.Fields.Add(new LinkFieldDesign
            {
                Name = "Region",
                DbColumn = "RegionCode",
                SearchCondition = new SearchCondition("Region"),
                ValueVariable = "Id.Value",
                DisplayTextVariable = "Name.Value",
            });
            modules.Add(customer);

            var multi = Module("CustomerWithCountry", "Customer");
            multi.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "CustomerID" });
            multi.Fields.Add(new TextFieldDesign { Name = "Name", DbColumn = "Name" });
            multi.Fields.Add(new LinkFieldDesign
            {
                Name = "Region",
                DbColumn = "RegionCode",
                SearchCondition = new SearchCondition("Region"),
                ValueVariable = "Id.Value",
                DisplayTextVariable = "Name.Value",
            });
            //リンク先のリンク (Customer → Region → Country の 2 段の結合になる)
            multi.LinkFieldNames.Add("Region.Country");
            modules.Add(multi);

            var locked = Module("CustomerLocked", "Customer");
            locked.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "CustomerID" });
            locked.Fields.Add(new TextFieldDesign { Name = "Name", DbColumn = "Name" });
            locked.Fields.Add(new OptimisticLockingFieldDesign { Name = SystemFieldNames.OptimisticLocking, DbColumn = "LastModified" });
            modules.Add(locked);

            var soft = Module("CustomerSoft", "Customer");
            soft.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "CustomerID" });
            soft.Fields.Add(new TextFieldDesign { Name = "Name", DbColumn = "Name" });
            soft.Fields.Add(new BooleanFieldDesign { Name = SystemFieldNames.LogicalDelete, DbColumn = "Deleted" });
            modules.Add(soft);

            var calc = Module("CustomerCalc", "Customer");
            calc.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "CustomerID" });
            calc.Fields.Add(new TextFieldDesign { Name = "Name", DbColumn = "Name" });
            calc.Fields.Add(new NumberFieldDesign { Name = "Total", DbColumn = "Total" });
            modules.Add(calc);

            var log = Module("Log", "Log");
            log.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "ROWID" });
            log.Fields.Add(new TextFieldDesign { Name = "Message", DbColumn = "Message" });
            modules.Add(log);

            var line = Module("OrderLine", "OrderLine");
            line.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "OrderID" });
            line.Fields.Add(new TextFieldDesign { Name = "Product", DbColumn = "Product" });
            modules.Add(line);

            //実行時のデザインの読み込み (DesignDataFileManager) と同じ正規化。リンク先のリンク (ドット名) のフィールドを合成する。
            //本体の internal なので、テストだけリフレクションで呼ぶ
            var adjust = typeof(DesignData).Assembly.GetType("Codeer.LowCode.Blazor.DesignLogic.ModuleDesignConsistencyLogic")!
                .GetMethod("Adjust", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public, new[] { typeof(DesignData) })!;
            adjust.Invoke(null, new object[] { d });
            return d;
        }

        public static JsonObject CustomerRow(string id, string name, string? regionCode = null)
        {
            var row = new JsonObject { ["CustomerID"] = id, ["Name"] = name };
            if (regionCode != null) row["RegionCode"] = regionCode;
            return row;
        }

        /// <summary>主表の一覧の要求 (件数の要求を除く)。</summary>
        public List<RecordedRequest> ListRequests(string table)
            => Fake.ReadRequests.Where(e => e.Table == table && !e.IsCount).ToList();
    }
}
