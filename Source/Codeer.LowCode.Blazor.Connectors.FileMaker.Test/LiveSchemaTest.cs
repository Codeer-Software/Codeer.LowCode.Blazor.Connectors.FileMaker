using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Codeer.LowCode.Blazor.Aggregation;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.DbAccess;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using static Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness.MockTestUtil;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test;

/// <summary>
/// 実物の FileMaker Server の検証用のファイル (モックと同じ 7 つの表・値一覧・スクリプト・アカウントを設定したもの) に対するテスト。
/// 接続先は <see cref="LiveEnv"/>。権限別のアカウントのパスワードは環境変数で渡す (無ければそのテストは飛ばす):
/// CLB_FILEMAKER_TEST_SALES_PASSWORD (営業)・CLB_FILEMAKER_TEST_READONLY_PASSWORD (閲覧のみ)・CLB_FILEMAKER_TEST_NODATA_PASSWORD (OData なし)。
/// 未検証の項目のテスト (LiveScriptAccountTest) は CLB_FILEMAKER_TEST_NOVALUELIST_PASSWORD (値一覧なし)・CLB_FILEMAKER_TEST_NOSCRIPT_PASSWORD (スクリプトなし)・
/// CLB_FILEMAKER_TEST_PARTIAL_PASSWORD (一部の表)・CLB_FILEMAKER_TEST_MIXEDCASE_PASSWORD (MixedCase@Example.com)・CLB_FILEMAKER_TEST_INACTIVE_PASSWORD (無効) も使う。
/// 実行ごとに一意なキーの行を作り、終わりに消す。
/// </summary>
[Explicit("専用の FileMaker Server が必要"), Category("Live"), NonParallelizable]
public class LiveSchemaTest
{
    readonly List<string> created = new();
    HttpClient raw = null!;
    FileMakerConnection connection = null!;
    FileMakerConnector connector = null!;
    ModuleDataIO io = null!;
    string customer = null!, product = null!, line = null!;
    int order;

    [OneTimeSetUp]
    public async Task Start()
    {
        var password = LiveEnv.RequirePassword();
        var settings = LiveEnv.CreateSettings(password);
        Assert.That(new Uri(settings.Host).IsLoopback && settings.Database=="CLBFileMakerTest",Is.True,"Dedicated local test database required");
        connection = new FileMakerConnection(settings, LiveEnv.CreateHandler());
        connector = new FileMakerConnector(connection);
        var design = MockHarness.CreateDesign();
        LiveEnv.AdjustDesign(design);
        io = new ModuleDataIO(design, new LiveAuth(), new DbAccessor(TestConnections.DataSources) { Connectors = new[] { connector } }, null!);
        raw = new HttpClient(LiveEnv.CreateHandler()) { BaseAddress = new Uri(settings.ODataUrl.TrimEnd('/') + "/") };
        raw.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",Convert.ToBase64String(Encoding.UTF8.GetBytes(settings.User+":"+password)));
        var run = Guid.NewGuid().ToString("N");
        customer = "CLB4-C-" + run;
        product = "CLB4-P-" + run;
        line = "CLB4-L-" + run;
        // Stay clear of normal auto-generated keys. POST never replaces a pre-existing row.
        order = RandomNumberGenerator.GetInt32(70000000,79000000);
        try
        {
            await Seed("Customers", "'"+customer+"'", new Dictionary<string,object> { ["CustomerID"]=customer, ["会社名"]="実機検証 "+run, ["Contact Name"]="O'Neil", ["CreditLimit"]=12.25m, ["UpdatedAt"]="2026-12-04T04:05:06", ["IsActive"]=1, ["Status"]="Active" });
            await Seed("Products","'"+product+"'",new Dictionary<string,object>{["ProductCode"]=product,["ProductName"]="万年筆",["発売日"]="2026-12-04",["Category"]="筆記具"});
            await Seed("Orders", order.ToString(), new { OrderID=order, CustomerID=customer, OrderDate="2026-12-04", Amount=123.45m, Version=1, Deleted=0 });
            await Seed("OrderLines","'"+line+"'",new Dictionary<string,object>{["LineID"]=line,["OrderID"]=order,["ProductCode"]=product,["Quantity"]=2,["受け取り時刻"]="12:34:56"});
        }
        catch { await RemoveTestRows(); throw; }
    }

    async Task Seed(string table,string literal,object body)
    {
        using var response = await raw.PostAsJsonAsync(table,body);
        Assert.That(response.IsSuccessStatusCode,Is.True,table+" "+await response.Content.ReadAsStringAsync());
        created.Add(table+"("+literal+")");
    }

    [OneTimeTearDown]
    public async Task Clean()
    {
        try { await RemoveTestRows(); }
        finally { raw?.Dispose(); }
    }

    async Task RemoveTestRows()
    {
        foreach (var target in created.AsEnumerable().Reverse().ToArray())
        {
            using var response = await raw.DeleteAsync(target);
            Assert.That(response.IsSuccessStatusCode,Is.True,"cleanup "+target+" "+await response.Content.ReadAsStringAsync());
            created.Remove(target);
        }
    }

    async Task<ModuleData> Row(string module,string id) => (await io.GetListAsync(new SearchCondition(module) {
        Condition = Match("Id.Value",MatchComparison.Equal,MultiTypeValue.Create(id)) },0)).Items.Single();

    [Test]
    public async Task PublishedValueLists()
    {
        var lists=await connection.ReadValueListsAsync();
        Assert.That(lists,Is.Not.Null);
        var category=lists!.Single(v=>v.Name=="商品分類");
        Assert.That(category.Values.Select(p=>p.Value),Is.EqualTo(new[]{"紙","筆記具","ファイル","事務用品","事務機器"}));
        var statuses=lists.Single(v=>v.Name=="顧客ステータス");
        Assert.That(statuses.Values,Is.EquivalentTo(new[]{("Active","取引中"),("Prospect","見込み"),("Suspended","取引停止")}));
    }

    [Test]
    public async Task PublishedScripts()
    {
        var ping=await connector.CallProcedureAsync(new(){Name="Ping",OutputNames=new(){"result"}});
        Assert.That(ping.ReturnValue,Is.EqualTo("pong"));
        Assert.That(ping.OutputValues,Is.EqualTo(new[]{"pong"}));
        const string message="FileMaker 引数 'テスト'";
        var echo=await connection.RunScriptAsync("Echo",JsonSerializer.Serialize(message));
        Assert.That((echo.Code,echo.ResultParameter),Is.EqualTo((0,message)));
        var count=await connection.RunScriptAsync("CountOrders",JsonSerializer.Serialize(customer));
        Assert.That(count.Code,Is.Zero);
        Assert.That(int.Parse(count.ResultParameter!),Is.GreaterThanOrEqualTo(1));
        var fail=await connection.RunScriptAsync("FailScript",null);
        Assert.That((fail.Code,fail.ResultParameter),Is.EqualTo((105,"このスクリプトは失敗します")));
    }

    static string RequireAccountPassword(string variable)
    {
        var password = LiveEnv.Env(variable);
        if (password == null) Assert.Ignore(variable + " がない");
        return password!;
    }

    [TestCase("taro.yamada@example.com","CLB_FILEMAKER_TEST_SALES_PASSWORD","営業",true)]
    [TestCase("hanako.sato@example.com","CLB_FILEMAKER_TEST_READONLY_PASSWORD","閲覧のみ",false)]
    public async Task LocalAccountPermissions(string user,string variable,string role,bool canWrite)
    {
        string pw=RequireAccountPassword(variable);
        var identity=await connection.VerifyAccountAsync(user,pw,"CLBIdentity");
        Assert.That(identity.Succeeded,Is.True,identity.Message);
        Assert.That((identity.AccountName,identity.PrivilegeSetName),Is.EqualTo((user,role)));
        using var req=new HttpRequestMessage(HttpMethod.Patch,"Customers('"+customer+"')"){Content=JsonContent.Create(new{Prefecture="京都"})};
        req.Headers.Authorization=new AuthenticationHeaderValue("Basic",Convert.ToBase64String(Encoding.UTF8.GetBytes(user+":"+pw)));
        using var result=await raw.SendAsync(req);
        TestContext.Out.WriteLine($"Permission probe HTTP {(int)result.StatusCode}: "+await result.Content.ReadAsStringAsync());
        Assert.That(result.IsSuccessStatusCode,Is.EqualTo(canWrite));
        if(!canWrite) Assert.That((int)result.StatusCode,Is.InRange(400,499));
    }

    [Test]
    public async Task NoODataAccountIsRejected()
    {
        var pw=RequireAccountPassword("CLB_FILEMAKER_TEST_NODATA_PASSWORD");
        var rejected=await connection.VerifyAccountAsync("nodata@example.com",pw,"CLBIdentity");
        Assert.That(rejected.Succeeded,Is.False);
        using var req=new HttpRequestMessage(HttpMethod.Get,"StatusMaster");
        req.Headers.Authorization=new AuthenticationHeaderValue("Basic",Convert.ToBase64String(Encoding.UTF8.GetBytes("nodata@example.com:"+pw)));
        using var res=await raw.SendAsync(req);
        var body=await res.Content.ReadAsStringAsync();
        TestContext.Out.WriteLine($"No OData HTTP {(int)res.StatusCode}: "+body);
        using var failure=JsonDocument.Parse(body);
        Assert.That((int)res.StatusCode,Is.EqualTo(501));
        Assert.That(failure.RootElement.GetProperty("error").GetProperty("code").GetString(),Is.EqualTo("9"));
    }

    async Task<string> AddGenerated(string module,Action<ModuleData> fill)
    {
        var temp=IdFieldData.NewId();
        var data=new ModuleData{Name=module};
        data.Fields["Id"]=temp;
        fill(data);
        var result=(await io.SubmitWithTransactionAsync(new(){new ModuleSubmitData{ModuleName=module,Id=temp.Value!,Add=new(){data}}})).Single();
        Assert.That(result.ExceptionMessage,Is.Null.Or.Empty,result.ExceptionMessage);
        Assert.That(result.DestinationId,Is.Not.Null.And.Not.Empty);
        return result.DestinationId!;
    }

    [Test]
    public async Task GeneratedKeysTaxAndLogicalDelete()
    {
        var id=await AddGenerated("Order",d=>{
            d.Fields["Customer"]=new LinkFieldData{Value=customer};
            d.Fields["OrderDate"]=new DateFieldData{Value=new DateOnly(2026,12,4)};
            d.Fields["Amount"]=new NumberFieldData{Value=123.45m};
            d.Fields["Deleted"]=new BooleanFieldData{Value=false};
        });
        int serial=int.Parse(id);
        created.Add("Orders("+serial+")");
        TestContext.Out.WriteLine("Generated OrderID "+id);
        Assert.That(serial,Is.GreaterThanOrEqualTo(1001));
        Assert.That(Field<NumberFieldData>(await Row("OrderCalc",id),"AmountWithTax")!.Value,Is.EqualTo(136m));
        var lineId=await AddGenerated("OrderLine",d=>{
            d.Fields["Order"]=new LinkFieldData{Value=id};
            d.Fields["Product"]=new LinkFieldData{Value=product};
            d.Fields["Quantity"]=new NumberFieldData{Value=1m};
        });
        created.Add("OrderLines('"+lineId.Replace("'","''")+"')");
        Assert.That(Guid.TryParse(lineId,out _),Is.True);
        Assert.That(Field<LinkFieldData>(await Row("OrderLine",lineId),"Order")!.Value,Is.EqualTo(id));
        var result=(await io.SubmitWithTransactionAsync(new(){new ModuleSubmitData{ModuleName="OrderSoft",Id=id,Delete=new(){new ModuleDeleteInfo{ModuleName="OrderSoft",Id=id}}}})).Single();
        Assert.That(result.ExceptionMessage,Is.Null.Or.Empty);
        var matches=await io.GetListAsync(new SearchCondition("OrderSoft"){Condition=Match("Id.Value",MatchComparison.Equal,MultiTypeValue.Create(id))},0);
        Assert.That(matches.Items,Is.Empty);
        using var dbRow=JsonDocument.Parse(await raw.GetStringAsync("Orders("+serial+")"));
        var row=dbRow.RootElement.TryGetProperty("value",out var arr)?arr[0]:dbRow.RootElement;
        Assert.That(row.GetProperty("Deleted").GetDecimal(),Is.EqualTo(1m));
    }

    [Test]
    public async Task JapaneseNamesTypesAndTimestamps()
    {
        var row = await Row("Customer",customer);
        Assert.That(Field<TextFieldData>(row,"ContactName")!.Value,Is.EqualTo("O'Neil"));
        Assert.That(Field<NumberFieldData>(row,"CreditLimit")!.Value,Is.EqualTo(12.25m));
        Assert.That(Field<BooleanFieldData>(row,"IsActive")!.Value,Is.True);
        Assert.That(Field<DateTimeFieldData>(row,"LastUpdated")!.Value,Is.EqualTo(new DateTime(2026,12,4,4,5,6)));
        Assert.That(Field<DateFieldData>(await Row("Product",product),"ReleaseDate")!.Value,Is.EqualTo(new DateOnly(2026,12,4)));
        Assert.That(Field<TimeFieldData>(await Row("OrderLine",line),"ReceivedTime")!.Value,Is.EqualTo(new TimeOnly(12,34,56)));
    }

    [Test]
    public async Task CrossTableLinkAndGroup()
    {
        var orderRow=await Row("Order",order.ToString());
        Assert.That(Field<LinkFieldData>(orderRow,"Customer")!.Value,Is.EqualTo(customer));
        Assert.That(Field<TextFieldData>(orderRow,"Customer.CompanyName")!.Value,Does.StartWith("実機検証 "));
        var cond=new AggregateCondition("Order") { Condition=Match("Customer.Value",MatchComparison.Equal,MultiTypeValue.Create(customer)) };
        cond.Groups.Add(new ValueGroup {Variable="Customer.Value"});
        cond.Measures.Add(new AggregateMeasure {Function=AggregateFunction.Sum,Variable="Amount.Value"});
        var result=await io.AggregateAsync(cond);
        Assert.That(result.Rows.Single().Number(0),Is.EqualTo(123.45m));
    }

    [Test]
    public async Task NumericOptimisticLock()
    {
        async Task<ModuleSubmitResult> Update(string note)
        {
            var id=order.ToString();
            var d = new ModuleData {Name="OrderLocked"};
            d.Fields["Id"]=new IdFieldData{Value=id};
            d.Fields["Note"]=new TextFieldData{Value=note};
            d.Fields[SystemFieldNames.OptimisticLocking]=new OptimisticLockingFieldData{Value=MultiTypeValue.Create(1m)};
            return (await io.SubmitWithTransactionAsync(new(){new ModuleSubmitData{ModuleName=d.Name,Id=id,Update=new(){d}}})).Single();
        }
        Assert.That((await Update("committed")).ExceptionMessage,Is.Null.Or.Empty);
        Assert.That((await Update("stale")).ExceptionMessage,Is.Not.Null.And.Not.Empty);
        using var after=JsonDocument.Parse(await raw.GetStringAsync("Orders("+order+")"));
        var row=after.RootElement.TryGetProperty("value",out var array)?array[0]:after.RootElement;
        Assert.That(row.GetProperty("Note").GetString(),Is.EqualTo("committed"));
        Assert.That(row.GetProperty("Version").GetDecimal(),Is.EqualTo(2));
    }

    [TestCase(null)]
    [TestCase("text/plain")]
    [TestCase("application/octet-stream")]
    public async Task BinaryContainerRoundTrip(string? mime)
    {
        var payload=Encoding.UTF8.GetBytes("CLB FileMaker 添付");
        ConnectorColumnValue Column(string name,object? value)=>new(){ColumnName=name,Value=value};
        async Task Write(string value) => Assert.That((await connector.UpdateAsync(new ConnectorUpdateCommand{
            TableName="Products",Key=new(){Column("ProductCode",product)},Values=new(){Column("カタログ",value)}})).IsUpdated,Is.True);
        var change=new Dictionary<string,string>{{"Name","probe.txt"},{"Base64",Convert.ToBase64String(payload)}};
        if(mime!=null) change["ContentType"]=mime;
        await Write(JsonSerializer.Serialize(change));
        var endpoint = "Products('" + product + "')/" + Uri.EscapeDataString("カタログ");
        foreach (var accept in new[]{"*/*","application/octet-stream","text/plain","application/json"})
        {
            using var req=new HttpRequestMessage(HttpMethod.Get,endpoint+"/$value");
            req.Headers.Accept.ParseAdd(accept);
            using var res=await raw.SendAsync(req);
            var data=await res.Content.ReadAsByteArrayAsync();
            TestContext.Out.WriteLine($"Accept={accept}, HTTP {(int)res.StatusCode}, type={res.Content.Headers.ContentType}, length={data.Length}, matches={payload.SequenceEqual(data)}, base64={Convert.ToBase64String(payload)==Encoding.ASCII.GetString(data)}, disposition={res.Content.Headers.ContentDisposition}");
        }
        var received=await connection.ReadContainerAsync("Products","'"+product+"'","カタログ");
        Assert.That(received?.Content,Is.EqualTo(payload));
        TestContext.Out.WriteLine("File name from FileMaker: "+received?.FileName);
    }

    [Test]
    public async Task StaffAndAuditKeyMetadata()
    {
        var staff=await connector.GetDefinitionAsync("Staff");
        Assert.That(staff.KeyColumns,Is.EquivalentTo(new[]{"StaffID","Email"}));
        Assert.That(staff.IsWritable,Is.False);
        var log=await connector.GetDefinitionAsync("AuditLog");
        Assert.That(log.KeyColumns,Is.EqualTo(new[]{"ROWID"}));
        Assert.That(log.IsWritable,Is.True);
        var calc=await connector.GetDefinitionAsync("Orders");
        Assert.That(calc.FindColumn("AmountWithTax")!.IsReadOnly,Is.True);
    }

    [Test]
    public async Task AuditLogRowIdRoundTrip()
    {
        //主キーの無い表: キーは ROWID。登録 → 返ったキーで再取得 → 更新 → 削除
        var action="CLB4-A-"+Guid.NewGuid().ToString("N");
        ConnectorColumnValue Column(string name,object? value)=>new(){ColumnName=name,Value=value};
        var inserted=await connector.InsertAsync(new ConnectorInsertCommand{TableName="AuditLog",KeyColumnNames=new(){"ROWID"},
            Values=new(){Column("EventTime",new DateTime(2026,12,4,1,2,3)),Column("Action",action),Column("TableName","Customers")}});
        var rowId=inserted.KeyValues.Single();
        TestContext.Out.WriteLine("AuditLog ROWID "+rowId);
        var keyLiteral=Convert.ToString(rowId,System.Globalization.CultureInfo.InvariantCulture)!;
        created.Add("AuditLog("+keyLiteral+")");
        async Task<List<object?[]>> Read()=>(await connector.SelectAsync(new ConnectorSelectQuery{
            Source=new(){TableName="AuditLog",Where=new ConnectorCompareCondition{Column=new(){Name="ROWID"},Comparison=ConnectorComparison.Equal,Value=rowId}},
            Columns=new(){new(){Name="ROWID"},new(){Name="Action"},new(){Name="RecordKey"},new(){Name="EventTime"}}})).Rows;
        var row=(await Read()).Single();
        Assert.That((row[1],row[2],row[3]),Is.EqualTo(((object?)action,(object?)null,(object?)new DateTime(2026,12,4,1,2,3))));
        var updated=await connector.UpdateAsync(new ConnectorUpdateCommand{TableName="AuditLog",Key=new(){Column("ROWID",rowId)},Values=new(){Column("RecordKey","K-1")}});
        Assert.That(updated.IsUpdated,Is.True);
        Assert.That((await Read()).Single()[2],Is.EqualTo("K-1"));
        await connector.DeleteAsync(new ConnectorDeleteCommand{TableName="AuditLog",Key=new(){Column("ROWID",rowId)}});
        created.Remove("AuditLog("+keyLiteral+")");
        Assert.That(await Read(),Is.Empty);
    }

    [TestCase("image/gif")]
    [TestCase(null)]
    public async Task ImageContainerAndClear(string? mime)
    {
        var payload=Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7");
        async Task Write(object item)
        {
            var change=await connector.UpdateAsync(new ConnectorUpdateCommand{
                TableName="Products",Key=new(){new(){ColumnName="ProductCode",Value=product}},
                Values=new(){new(){ColumnName="カタログ",Value=JsonSerializer.Serialize(item)}}});
            Assert.That(change.IsUpdated,Is.True);
        }
        await Write(new{Name="clb-pixel.gif",ContentType=mime,Base64=Convert.ToBase64String(payload)});
        var received=await connection.ReadContainerAsync("Products","'"+product+"'","カタログ");
        TestContext.Out.WriteLine($"GIF type={received?.ContentType} name={received?.FileName} bytes={received?.Content.Length}");
        await Write(new{Deleted=true});
        var empty=await connection.ReadContainerAsync("Products","'"+product+"'","カタログ");
        Assert.Multiple(()=>{
            Assert.That(received?.Content,Is.EqualTo(payload));
            Assert.That(received?.FileName,Is.EqualTo("clb-pixel.gif"));
            Assert.That(received?.ContentType,Is.EqualTo("image/gif"));
            Assert.That(empty,Is.Null);
        });
    }

    [TestCase("Customers","Status")]
    [TestCase("Products","Category")]
    public async Task RejectsValueOutsideList(string table,string column)
    {
        string key=table=="Products"?product:customer;
        using var res=await raw.PatchAsJsonAsync(table+"('"+key+"')",new Dictionary<string,string>{{column,"CLB-invalid"}});
        TestContext.Out.WriteLine($"Validation HTTP {(int)res.StatusCode} "+await res.Content.ReadAsStringAsync());
        Assert.That(res.IsSuccessStatusCode,Is.False);
    }
}
