using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>
    /// モックを相手に、本体の ExecuteSqlField (ストアドプロシージャ・Standalone) から FileMaker のスクリプトを実行する。
    /// 画面のボタンで Submit したときと同じ経路 (ModuleDataIO.SubmitWithTransactionAsync)。
    /// </summary>
    public class MockScriptTest
    {
        MockHarness _h = null!;

        [TearDown]
        public async Task TearDown()
        {
            if (_h != null) await _h.DisposeAsync();
        }

        //表を持たないモジュール。customer / note が引数、result に結果を書き戻す
        static ModuleDesign ScriptModule(string script, params DbParameterSetting[] parameters)
        {
            var module = new ModuleDesign { Name = "ScriptRunner", DataSourceName = TestConnections.DataSourceName, CanUpdate = true };
            module.Fields.Add(new TextFieldDesign { Name = "Customer", DbColumn = "customer" });
            module.Fields.Add(new TextFieldDesign { Name = "Note", DbColumn = "note" });
            module.Fields.Add(new TextFieldDesign { Name = "Result", DbColumn = "result" });
            var exec = new ExecuteSqlFieldDesign { Name = "Run", Timing = ExecuteSqlTiming.Standalone };
            exec.ExecuteSqlSetting.CommandType = ExecuteSqlCommandType.StoredProcedure;
            exec.ExecuteSqlSetting.MethodType = ExecuteSqlMethodType.Scalar;
#pragma warning disable CS0612 //実行時にファイルから読む SQL の入れ物 (スクリプト名)。テストでは直接入れる
            exec.ExecuteSqlSetting.SqlText = script;
#pragma warning restore CS0612
            exec.ExecuteSqlSetting.Parameters.AddRange(parameters);
            module.Fields.Add(exec);
            return module;
        }

        static DbParameterSetting Parameter(string name, DbParameterDirection direction) => new() { Name = name, DbType = "text", DbParameterDirection = direction };

        async Task<(ModuleData Data, List<ModuleSubmitResult> Results)> RunAsync(ModuleDesign module, string? customer = null, string? note = null)
        {
            _h = await MockHarness.StartAsync(editDesign: d => ((IEditableModuleDesign)d.Modules).Add(module));
            _h.Mock.ClearRequests();
            var data = new ModuleData { Name = module.Name };
            data.Fields["Customer"] = new TextFieldData { Value = customer };
            data.Fields["Note"] = new TextFieldData { Value = note };
            data.Fields["Result"] = new TextFieldData();
            var results = await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = module.Name, CurrentEditingData = data } });
            return (data, results);
        }

        static string? Text(ModuleData data, string name) => ((TextFieldData)data.Fields[name]).Value;

        [Test]
        public async Task ボタンからスクリプトを実行して結果を項目に戻す()
        {
            var (data, results) = await RunAsync(ScriptModule("CountOrders",
                Parameter("customer", DbParameterDirection.Input), Parameter("result", DbParameterDirection.MethodReturn)), "C-001");

            Assert.That(results.Single().ExceptionMessage, Is.Null.Or.Empty);
            //C-001 の受注は 1001 と 1021
            Assert.That(Text(data, "Result"), Is.EqualTo("2"));
            var request = _h.Mock.Requests.Single(e => e.Method == "POST");
            Assert.That(request.Segments, Is.EqualTo(new[] { "Sales", "Script.CountOrders" }));
            Assert.That(request.Body, Is.EqualTo("""{"scriptParameterValue":"C-001"}"""));
            //データは変わらない
            Assert.That(_h.Rows("Orders"), Has.Count.EqualTo(25));
        }

        [Test]
        public async Task 引数なしは本文が空()
        {
            var (data, results) = await RunAsync(ScriptModule("Ping", Parameter("result", DbParameterDirection.Output)));
            Assert.That(results.Single().ExceptionMessage, Is.Null.Or.Empty);
            Assert.That(Text(data, "Result"), Is.EqualTo("pong"));
            Assert.That(_h.Mock.Requests.Single(e => e.Method == "POST").Body, Is.Null);
        }

        [Test]
        public async Task 引数が2つなら名前と値のJSON()
        {
            var (data, results) = await RunAsync(ScriptModule("Echo",
                Parameter("customer", DbParameterDirection.Input), Parameter("note", DbParameterDirection.Input), Parameter("result", DbParameterDirection.MethodReturn)), "C-002", "至急");
            Assert.That(results.Single().ExceptionMessage, Is.Null.Or.Empty);
            var echoed = JsonNode.Parse(Text(data, "Result")!)!.AsObject();
            Assert.That((string)echoed["customer"]!, Is.EqualTo("C-002"));
            Assert.That((string)echoed["note"]!, Is.EqualTo("至急"));
        }

        [Test]
        public async Task スクリプトのエラーは保存の失敗になる()
        {
            var (data, results) = await RunAsync(ScriptModule("FailScript", Parameter("result", DbParameterDirection.MethodReturn)));
            Assert.That(results.Single().ExceptionMessage, Does.Contain("FailScript").And.Contain("error 3").And.Contain("このスクリプトは失敗します"));
            Assert.That(_h.Mock.Requests.Count(e => e.Method == "POST"), Is.EqualTo(1));
        }

        [Test]
        public async Task 無いスクリプトは保存の失敗になる()
        {
            var (_, results) = await RunAsync(ScriptModule("NoSuchScript"));
            Assert.That(results.Single().ExceptionMessage, Does.Contain("-1029"));
        }

        [Test]
        public async Task 送ったあと切れたら再送しない()
        {
            var module = ScriptModule("Ping", Parameter("result", DbParameterDirection.MethodReturn));
            _h = await MockHarness.StartAsync(editDesign: d => ((IEditableModuleDesign)d.Modules).Add(module));
            _h.Mock.DisconnectAfterWrite(method: "POST");
            _h.Mock.ClearRequests();
            var data = new ModuleData { Name = module.Name };
            data.Fields["Result"] = new TextFieldData();
            var results = await _h.IO.SubmitWithTransactionAsync(new() { new ModuleSubmitData { ModuleName = module.Name, CurrentEditingData = data } });

            Assert.That(results.Single().ExceptionMessage, Does.Contain("unknown"));
            Assert.That(_h.Mock.Requests.Count(e => e.Method == "POST"), Is.EqualTo(1));
        }

        [Test]
        public async Task アカウントを返すスクリプトは連携用のアカウントを返す()
        {
            var (data, results) = await RunAsync(ScriptModule("CLBIdentity", Parameter("result", DbParameterDirection.MethodReturn)));
            Assert.That(results.Single().ExceptionMessage, Is.Null.Or.Empty);
            var identity = JsonNode.Parse(Text(data, "Result")!)!;
            Assert.That((string)identity["accountName"]!, Is.EqualTo("mock_user"));
            Assert.That((string)identity["privilegeSetName"]!, Is.EqualTo("[Full Access]"));
        }
    }
}
