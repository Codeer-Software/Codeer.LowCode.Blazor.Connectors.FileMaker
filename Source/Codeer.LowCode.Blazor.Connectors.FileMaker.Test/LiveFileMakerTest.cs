using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DbAccess;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using System.Net.Http.Headers;
using System.Text;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>
    /// 実物の FileMaker Server に対する確認 (手動で流す)。接続先の環境変数は <see cref="LiveEnv"/>。
    /// 行を 1 行作って更新する (消さない)。
    /// </summary>
    [Explicit("実物の FileMaker Server が要る")]
    [Category("Live")]
    public class LiveFileMakerTest
    {
        static string Host => LiveEnv.Host;
        static string Database => LiveEnv.Database;
        static string Table => LiveEnv.Table;
        static string User => LiveEnv.User;
        static string Field => LiveEnv.Field;

        string _password = null!;

        [SetUp]
        public void SetUp() => _password = LiveEnv.RequirePassword();

        static void Log(string text) => LiveEnv.Log(text);

        static string Short(string text, int max = 3000) => LiveEnv.Short(text, max);

        static SocketsHttpHandler CreateHandler() => LiveEnv.CreateHandler();

        FileMakerConnectionSettings CreateSettings() => LiveEnv.CreateSettings(_password);

        // ---------------------------------------------------------------- 1. 認証付きの OData を直接

        [Test, Order(1)]
        public async Task 認証付きのODataを直接読む()
        {
            using var http = new HttpClient(CreateHandler(), true);
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(User + ":" + _password)));
            var root = Host.TrimEnd('/') + "/fmi/odata/v4/" + Uri.EscapeDataString(Database);

            using (var res = await http.GetAsync(root + "/$metadata"))
            {
                var body = await res.Content.ReadAsStringAsync();
                Log($"GET $metadata → {(int)res.StatusCode}");
                Log(Short(body, 6000));
                Assert.That(res.IsSuccessStatusCode, Is.True);
            }
            using (var res = await http.GetAsync(root + "/" + Uri.EscapeDataString(Table) + "?$top=5"))
            {
                var body = await res.Content.ReadAsStringAsync();
                Log($"GET {Table}?$top=5 → {(int)res.StatusCode}");
                Log(Short(body));
                Assert.That(res.IsSuccessStatusCode, Is.True);
            }
            using (var res = await http.GetAsync(root + "/" + Uri.EscapeDataString(Table) + "/$count"))
            {
                Log($"GET {Table}/$count → {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
            }
        }

        // ---------------------------------------------------------------- 2. 既定の TLS (OS の信頼ストア) のまま

        [Test, Order(2)]
        public async Task 既定のTLSのままコネクターで定義を読む()
        {
            var connector = new FileMakerConnector(new FileMakerConnection(CreateSettings()));
            try
            {
                var def = await connector.GetTableDefinitionAsync(Table);
                Log($"成功: 列 {def?.Columns.Count}");
            }
            catch (Exception e)
            {
                for (var x = e; x != null; x = x.InnerException) Log($"{x.GetType().Name}: {x.Message}");
                Assert.Inconclusive("既定の TLS では失敗 (記録のため)");
            }
        }

        // ---------------------------------------------------------------- 3. コネクター + 本体の ModuleDataIO

        static FieldValueMatchCondition Match(string variable, MatchComparison comparison, string value)
            => new() { SearchTargetVariable = variable, Comparison = comparison, Value = new StringValue { Value = value } };

        static string Dump(ModuleData data) => string.Join(", ", data.Fields.Select(e => e.Key + "=" + (e.Value switch
        {
            IdFieldData id => id.Value,
            TextFieldData t => t.Value,
            _ => e.Value?.GetType().Name,
        })));

        [Test, Order(3)]
        public async Task コネクターで一覧と検索と登録と更新()
        {
            var connection = new FileMakerConnection(CreateSettings(), CreateHandler());
            var connector = new FileMakerConnector(connection);

            //定義
            var fmDef = await connection.GetTableDefinitionAsync(Table);
            Log($"表 {fmDef.Name}: キー [{string.Join(",", fmDef.KeyColumns)}] RowIdByName={fmDef.RowIdByName} 書き込み可={fmDef.IsWritable}");
            foreach (var c in fmDef.Columns) Log($"  列 {c.Name}: {c.Kind} 読み取り専用={c.IsReadOnly} 値一覧={c.ValueList}");
            var def = (await connector.GetTableDefinitionAsync(Table))!;
            foreach (var c in def.Columns) Log($"  定義 {c.Name}: {c.NetTypeFullName} raw={c.RawDbTypeName} nullable={c.IsNullable}");
            Assert.That(def.Columns.Any(e => e.Name == Field), Is.True, $"{Field} 列がない");

            var key = fmDef.KeyColumns.Single();
            var keyColumn = fmDef.FindColumn(key);
            var manualKey = keyColumn != null && !keyColumn.IsReadOnly;
            Log($"Id の列 = {key} (手入力 = {manualKey})");

            //デザイン
            var design = new DesignData();
            var module = new ModuleDesign { Name = "Live", DataSourceName = TestConnections.DataSourceName, DbTable = Table, CanCreate = true, CanUpdate = true, CanDelete = true };
            module.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = key, IsManualInput = manualKey });
            module.Fields.Add(new TextFieldDesign { Name = "Target", DbColumn = Field });
            ((IEditableModuleDesign)design.Modules).Add(module);
            var io = new ModuleDataIO(design, new LiveAuth(), new DbAccessor(TestConnections.DataSources) { Connectors = new[] { connector } }, null!);

            //一覧
            var all = await io.GetListAsync(new SearchCondition("Live") { LimitCount = 50 }, 0);
            Log($"一覧: {all.Items.Count} 行 (全件数 {all.TotalCount})");
            foreach (var row in all.Items.Take(10)) Log("  " + Dump(row));

            //検索 (既存の行の値の一部で部分一致・完全一致)
            var sample = all.Items.Select(e => (e.Fields.GetValueOrDefault("Target") as TextFieldData)?.Value).FirstOrDefault(e => !string.IsNullOrEmpty(e));
            if (sample != null)
            {
                var eq = await io.GetListAsync(new SearchCondition("Live") { Condition = MultiMatchCondition.And(Match("Target.Value", MatchComparison.Equal, sample)) }, 0);
                Log($"検索 {Field} = '{sample}': {eq.Items.Count} 行");
                Assert.That(eq.Items, Is.Not.Empty);
                var part = sample.Length > 1 ? sample[..(sample.Length / 2 + 1)] : sample;
                var like = await io.GetListAsync(new SearchCondition("Live") { Condition = MultiMatchCondition.And(Match("Target.Value", MatchComparison.Like, part)) }, 0);
                Log($"検索 {Field} 部分一致 '{part}': {like.Items.Count} 行");
                Assert.That(like.Items, Is.Not.Empty);
            }
            else Log("検索: 既存の行に値がないので飛ばす");

            //登録
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var created = "CLB 実機テスト " + stamp;
            var tempId = IdFieldData.NewId();
            var add = new ModuleData { Name = "Live" };
            add.Fields["Id"] = manualKey ? new IdFieldData { Value = "CLB-" + stamp } : tempId;
            add.Fields["Target"] = new TextFieldData { Value = created };
            var addId = ((IdFieldData)add.Fields["Id"]).Value!;
            var addResult = (await io.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "Live", Id = addId, Add = new() { add } } })).Single();
            Log($"登録: 例外='{addResult.ExceptionMessage}' Id={addResult.DestinationId}");
            Assert.That(addResult.ExceptionMessage, Is.Empty);
            var id = addResult.DestinationId;
            Assert.That(id, Is.Not.Empty);

            //再取得
            var read = await io.GetListAsync(new SearchCondition("Live") { Condition = MultiMatchCondition.And(Match("Id.Value", MatchComparison.Equal, id)) }, 0);
            Log("登録後の再取得: " + string.Join(" / ", read.Items.Select(Dump)));
            Assert.That((read.Items.Single().Fields["Target"] as TextFieldData)?.Value, Is.EqualTo(created));

            //更新
            var updated = created + " 更新";
            var upd = new ModuleData { Name = "Live" };
            upd.Fields["Id"] = new IdFieldData { Value = id };
            upd.Fields["Target"] = new TextFieldData { Value = updated };
            var updResult = (await io.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = "Live", Id = id, Update = new() { upd } } })).Single();
            Log($"更新: 例外='{updResult.ExceptionMessage}'");
            Assert.That(updResult.ExceptionMessage, Is.Empty);

            read = await io.GetListAsync(new SearchCondition("Live") { Condition = MultiMatchCondition.And(Match("Id.Value", MatchComparison.Equal, id)) }, 0);
            Log("更新後の再取得: " + string.Join(" / ", read.Items.Select(Dump)));
            Assert.That((read.Items.Single().Fields["Target"] as TextFieldData)?.Value, Is.EqualTo(updated));

            //更新後の値で検索
            var found = await io.GetListAsync(new SearchCondition("Live") { Condition = MultiMatchCondition.And(Match("Target.Value", MatchComparison.Like, stamp)) }, 0);
            Log($"更新後の値で部分一致 '{stamp}': {found.Items.Count} 行");
            Assert.That(found.Items.Select(e => ((IdFieldData)e.Fields["Id"]).Value), Does.Contain(id));
            var exact = await io.GetListAsync(new SearchCondition("Live") { Condition = MultiMatchCondition.And(Match("Target.Value", MatchComparison.Equal, updated)) }, 0);
            Log($"更新後の値で完全一致: {exact.Items.Count} 行");
            Assert.That(exact.Items.Select(e => ((IdFieldData)e.Fields["Id"]).Value), Is.EqualTo(new[] { id }));
            //並びと複数の列 ($orderby / $select のカンマ区切り)・ページ
            var sorted = await io.GetListAsync(new SearchCondition("Live") { LimitCount = 1, SortConditions = { new SortCondition { Variable = "Target.Value", IsDescending = true } } }, 0);
            Log($"Name 降順の 1 ページ目: {string.Join(" / ", sorted.Items.Select(Dump))} (全件数 {sorted.TotalCount})");
            Assert.That(sorted.Items, Has.Count.EqualTo(1));
        }
    }
}
