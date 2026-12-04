using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DbAccess;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using FileMaker.Mock;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;
using System.Reflection;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness
{
    /// <summary>
    /// モック (FileMaker.Mock) をプロセスの中で立て (実ポートは開かない)、本物のコネクターと本体の ModuleDataIO をつなぐ。
    /// データは mock-data.json (既定の架空のサンプル。テストごとに作り直すので互いに影響しない)。データソース名は "FM"。
    /// モジュール: Customer / Product / Order (Customer へのリンク・明細の一覧 Lines) / OrderLocked (Version で楽観ロック) /
    /// OrderSoft (Deleted で論理削除) / OrderCalc (計算フィールド AmountWithTax) / OrderLine (Order・Product へのリンク・Order.Customer の 2 段) / Staff / AuditLog (主キーなし = ROWID)
    /// </summary>
    public sealed class MockHarness : IAsyncDisposable
    {
        public const string Host = "http://localhost";

        WebApplication _app = null!;
        public MockFileMaker Mock { get; private set; } = null!;
        /// <summary>モックへの HTTP。</summary>
        public HttpMessageHandler Handler { get; private set; } = null!;
        internal FileMakerConnection Connection { get; private set; } = null!;
        /// <summary>読み出しのやり直しで待とうとした時間 (実際には待たない)。</summary>
        public List<TimeSpan> Delays { get; } = new();
        public FileMakerConnector Connector { get; private set; } = null!;
        public DbAccessor Accessor { get; private set; } = null!;
        public DesignData Design { get; private set; } = null!;
        public ModuleDataIO IO { get; private set; } = null!;

        MockHarness() { }

        class Auth : IAuthenticationContext
        {
            public Task<string> GetCurrentUserIdAsync() => Task.FromResult("U1");
        }

        public static string DataPath => Path.Combine(AppContext.BaseDirectory, "mock-data.json");

        /// <param name="mock">既定は mock-data.json。</param>
        /// <param name="edit">接続の設定を変えるとき。</param>
        /// <param name="editDesign">モジュールを足す・変えるとき (ModuleDataIO を作る前に呼ぶ)。</param>
        public static async Task<MockHarness> StartAsync(MockFileMaker? mock = null, Action<FileMakerConnectionSettings>? edit = null, Action<DesignData>? editDesign = null)
        {
            var h = new MockHarness { Mock = mock ?? MockFileMaker.FromFile(DataPath) };

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            h._app = builder.Build();
            h._app.MapMockFileMaker(h.Mock);
            await h._app.StartAsync();
            h.Handler = new AbortAsHttpRequestExceptionHandler(h._app.GetTestServer().CreateHandler());

            var settings = new FileMakerConnectionSettings
            {
                Name = TestConnections.DataSourceName,
                Host = Host,
                Database = h.Mock.Database,
                User = h.Mock.User,
                Password = h.Mock.Password,
            };
            edit?.Invoke(settings);
            h.Connection = h.CreateConnection(settings);
            h.Connector = new FileMakerConnector(h.Connection);
            h.Accessor = new DbAccessor(TestConnections.DataSources) { Connectors = new[] { h.Connector } };
            h.Design = CreateDesign();
            editDesign?.Invoke(h.Design);
            AdjustDesign(h.Design);
            h.IO = new ModuleDataIO(h.Design, new Auth(), h.Accessor, null!);
            return h;
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
            Mock.Dispose();
        }

        /// <summary>このモックへの新しい接続 (定義のキャッシュを持たない)。やり直しは待たずに <see cref="Delays"/> に記録する。</summary>
        internal FileMakerConnection CreateConnection(FileMakerConnectionSettings settings)
            => new(settings, Handler)
            {
                Delay = e =>
                {
                    Delays.Add(e);
                    return Task.CompletedTask;
                },
            };

        static ModuleDesign Module(string name, string table)
            => new() { Name = name, DataSourceName = TestConnections.DataSourceName, DbTable = table, CanCreate = true, CanUpdate = true, CanDelete = true };

        static LinkFieldDesign Link(string name, string column, string module, string display)
            => new() { Name = name, DbColumn = column, SearchCondition = new SearchCondition(module), ValueVariable = "Id.Value", DisplayTextVariable = display };

        internal static DesignData CreateDesign()
        {
            var d = new DesignData();
            var modules = (IEditableModuleDesign)d.Modules;

            var customer = Module("Customer", "Customers");
            customer.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "CustomerID", IsManualInput = true });
            customer.Fields.Add(new TextFieldDesign { Name = "CompanyName", DbColumn = "会社名" });
            customer.Fields.Add(new TextFieldDesign { Name = "ContactName", DbColumn = "Contact Name" });
            customer.Fields.Add(new TextFieldDesign { Name = "Prefecture", DbColumn = "Prefecture" });
            customer.Fields.Add(new TextFieldDesign { Name = "Status", DbColumn = "Status" });
            customer.Fields.Add(new NumberFieldDesign { Name = "CreditLimit", DbColumn = "CreditLimit" });
            customer.Fields.Add(new BooleanFieldDesign { Name = "IsActive", DbColumn = "IsActive" });
            //フィールド名を UpdatedAt にすると本体のシステムフィールド (更新日時) になり、保存のたびに今の時刻が書かれる
            customer.Fields.Add(new DateTimeFieldDesign { Name = "LastUpdated", DbColumn = "UpdatedAt" });
            modules.Add(customer);

            var product = Module("Product", "Products");
            product.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "ProductCode", IsManualInput = true });
            product.Fields.Add(new TextFieldDesign { Name = "ProductName", DbColumn = "ProductName" });
            product.Fields.Add(new TextFieldDesign { Name = "Category", DbColumn = "Category" });
            product.Fields.Add(new NumberFieldDesign { Name = "UnitPrice", DbColumn = "UnitPrice" });
            product.Fields.Add(new BooleanFieldDesign { Name = "Discontinued", DbColumn = "Discontinued" });
            product.Fields.Add(new DateFieldDesign { Name = "ReleaseDate", DbColumn = "発売日" });
            modules.Add(product);

            var order = Module("Order", "Orders");
            order.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "OrderID" });
            order.Fields.Add(Link("Customer", "CustomerID", "Customer", "CompanyName.Value"));
            order.Fields.Add(new DateFieldDesign { Name = "OrderDate", DbColumn = "OrderDate" });
            order.Fields.Add(new NumberFieldDesign { Name = "Amount", DbColumn = "Amount" });
            order.Fields.Add(new TextFieldDesign { Name = "Note", DbColumn = "Note" });
            order.Fields.Add(new NumberFieldDesign { Name = "Version", DbColumn = "Version" });
            order.Fields.Add(new BooleanFieldDesign { Name = "Deleted", DbColumn = "Deleted" });
            //リンク越しの項目 (結合先の列)
            order.Fields.Add(new TextFieldDesign { Name = "Customer.CompanyName", DbColumn = "会社名" });
            //明細 (子の一覧)
            order.Fields.Add(new ListFieldDesign
            {
                Name = "Lines",
                SearchCondition = new SearchCondition("OrderLine")
                {
                    Condition = MultiMatchCondition.And(new FieldVariableMatchCondition { SearchTargetVariable = "Order.Value", Comparison = MatchComparison.Equal, Variable = "Id.Value" }),
                },
            });
            modules.Add(order);

            var locked = Module("OrderLocked", "Orders");
            locked.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "OrderID" });
            locked.Fields.Add(new TextFieldDesign { Name = "Note", DbColumn = "Note" });
            locked.Fields.Add(new OptimisticLockingFieldDesign { Name = SystemFieldNames.OptimisticLocking, DbColumn = "Version", IncrementVersion = true });
            modules.Add(locked);

            var soft = Module("OrderSoft", "Orders");
            soft.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "OrderID" });
            soft.Fields.Add(new TextFieldDesign { Name = "Note", DbColumn = "Note" });
            soft.Fields.Add(new BooleanFieldDesign { Name = SystemFieldNames.LogicalDelete, DbColumn = "Deleted" });
            modules.Add(soft);

            var calc = Module("OrderCalc", "Orders");
            calc.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "OrderID" });
            calc.Fields.Add(new TextFieldDesign { Name = "CustomerID", DbColumn = "CustomerID" });
            calc.Fields.Add(new DateFieldDesign { Name = "OrderDate", DbColumn = "OrderDate" });
            calc.Fields.Add(new NumberFieldDesign { Name = "Amount", DbColumn = "Amount" });
            calc.Fields.Add(new NumberFieldDesign { Name = "AmountWithTax", DbColumn = "AmountWithTax" });
            modules.Add(calc);

            var line = Module("OrderLine", "OrderLines");
            line.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "LineID" });
            line.Fields.Add(Link("Order", "OrderID", "Order", "Note.Value"));
            line.Fields.Add(Link("Product", "ProductCode", "Product", "ProductName.Value"));
            line.Fields.Add(new NumberFieldDesign { Name = "Quantity", DbColumn = "Quantity" });
            line.Fields.Add(new NumberFieldDesign { Name = "UnitPrice", DbColumn = "UnitPrice" });
            line.Fields.Add(new TimeFieldDesign { Name = "ReceivedTime", DbColumn = "受け取り時刻" });
            //リンク先のリンク (OrderLines → Orders → Customers の 2 段の結合になる)
            line.LinkFieldNames.Add("Order.Customer");
            modules.Add(line);

            var staff = Module("Staff", "Staff");
            staff.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "StaffID", IsManualInput = true });
            staff.Fields.Add(new TextFieldDesign { Name = "Email", DbColumn = "Email" });
            staff.Fields.Add(new TextFieldDesign { Name = "Name", DbColumn = "氏名" });
            staff.Fields.Add(new TextFieldDesign { Name = "Role", DbColumn = "Role" });
            staff.Fields.Add(new BooleanFieldDesign { Name = "IsActive", DbColumn = "IsActive" });
            modules.Add(staff);

            var log = Module("AuditLog", "AuditLog");
            log.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "ROWID" });
            log.Fields.Add(new DateTimeFieldDesign { Name = "EventTime", DbColumn = "EventTime" });
            log.Fields.Add(new TextFieldDesign { Name = "Action", DbColumn = "Action" });
            log.Fields.Add(new TextFieldDesign { Name = "TableName", DbColumn = "TableName" });
            log.Fields.Add(new TextFieldDesign { Name = "RecordKey", DbColumn = "RecordKey" });
            log.Fields.Add(new TextFieldDesign { Name = "StaffID", DbColumn = "StaffID" });
            modules.Add(log);

            //テキストの列 (RecordKey) から数字のキー (Orders.OrderID) へのリンク (本体は結合の片側に CAST を付ける)
            var logLinks = Module("AuditLogLinks", "AuditLog");
            logLinks.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "ROWID" });
            logLinks.Fields.Add(Link("Order", "RecordKey", "Order", "Note.Value"));
            logLinks.Fields.Add(Link("Staff", "StaffID", "Staff", "Name.Value"));
            modules.Add(logLinks);
            return d;
        }

        //実行時のデザインの読み込み (DesignDataFileManager) と同じ正規化。リンク先のリンク (ドット名) のフィールドを合成する。
        //本体の internal なので、テストだけリフレクションで呼ぶ (FileMakerHarness と同じ)
        static void AdjustDesign(DesignData d)
        {
            var adjust = typeof(DesignData).Assembly.GetType("Codeer.LowCode.Blazor.DesignLogic.ModuleDesignConsistencyLogic")!
                .GetMethod("Adjust", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public, new[] { typeof(DesignData) })!;
            adjust.Invoke(null, new object[] { d });
        }

        // ---------------------------------------------------------------- 確かめる道具

        /// <summary>モックの表の行 (作った順)。</summary>
        public IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows(string table) => Mock.GetRows(table);

        /// <summary>表への一覧の要求 (件数の要求・1 行の要求を除く)。</summary>
        public List<MockRecordedRequest> ListRequests(string table)
            => Mock.Requests.Where(e => e.Method == "GET" && e.Segments.Count == 2 && e.Segments[1] == table && !e.Query.ContainsKey("$count")).ToList();

        /// <summary>$metadata 以外の要求。</summary>
        public List<MockRecordedRequest> DataRequests => Mock.Requests.Where(e => !(e.Segments.Count == 2 && e.Segments[1] == "$metadata")).ToList();

        /// <summary>書き込みの要求 (POST / PATCH / DELETE)。</summary>
        public List<MockRecordedRequest> WriteRequests => Mock.Requests.Where(e => e.Method is "POST" or "PATCH" or "DELETE").ToList();
    }

    /// <summary>
    /// TestServer はサーバーが接続を切ると (モックの DisconnectNext / DisconnectAfterWrite) OperationCanceledException を投げる。
    /// 実際の通信 (SocketsHttpHandler) で接続が切れたときと同じ HttpRequestException にする (呼び出し側の取り消し・タイムアウトはそのまま)。
    /// </summary>
    sealed class AbortAsHttpRequestExceptionHandler : DelegatingHandler
    {
        public AbortAsHttpRequestExceptionHandler(HttpMessageHandler inner) : base(inner) { }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            try
            {
                return await base.SendAsync(request, cancellationToken);
            }
            catch (Exception e) when (e is not HttpRequestException && !cancellationToken.IsCancellationRequested)
            {
                throw new HttpRequestException("The connection was closed by the server: " + e.Message, e);
            }
        }
    }

    /// <summary>モックを相手にしたテストの共通の道具。</summary>
    public static class MockTestUtil
    {
        public static FieldValueMatchCondition Match(string variable, MatchComparison comparison, MultiTypeValue value)
            => new() { SearchTargetVariable = variable, Comparison = comparison, Value = value };

        public static string Id(ModuleData data) => ((IdFieldData)data.Fields["Id"]).Value!;

        public static T? Field<T>(ModuleData data, string name) where T : FieldDataBase
            => data.Fields.TryGetValue(name, out var value) ? (T)value : null;

        public static object? Value(this IReadOnlyDictionary<string, object?> row, string name) => row[name];
        public static string? Text(this IReadOnlyDictionary<string, object?> row, string name) => (string?)row[name];
        public static decimal? Number(this IReadOnlyDictionary<string, object?> row, string name) => (decimal?)row[name];

        /// <summary>Id の文字 (数値は末尾の 0 を落とす)。</summary>
        public static string KeyText(object? value) => value switch
        {
            decimal d => (d / 1.000000000000000000000000000000000m).ToString(System.Globalization.CultureInfo.InvariantCulture),
            long l => l.ToString(System.Globalization.CultureInfo.InvariantCulture),
            _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
        };
    }
}
