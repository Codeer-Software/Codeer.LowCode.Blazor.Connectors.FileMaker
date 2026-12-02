using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using System.Net;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>
    /// ストアドプロシージャ (ExecuteSqlField) を FileMaker のスクリプトとして実行する。
    /// FileMakerConnector.CallProcedureAsync (名前で呼ぶ処理) を直接呼ぶ。本体の ExecuteSqlField から呼ばれる経路は MockScriptTest。
    /// </summary>
    public class FileMakerScriptTest
    {
        FakeFileMaker _fake = null!;
        FileMakerConnection _connection = null!;
        FileMakerConnector _connector = null!;

        [SetUp]
        public void SetUp()
        {
            _fake = new FakeFileMaker();
            _connection = TestConnections.Create(_fake);
            _connector = new FileMakerConnector(_connection);
        }

        [TearDown]
        public void TearDown() => _fake.Dispose();

        static HttpResponseMessage ScriptResponse(int code, string? result)
        {
            var scriptResult = new JsonObject { ["code"] = code };
            if (result != null) scriptResult["resultParameter"] = result;
            return FakeFileMaker.Status(HttpStatusCode.OK, new JsonObject { ["scriptResult"] = scriptResult }.ToJsonString());
        }

        static bool IsScript(RecordedRequest e) => e.Resource.StartsWith("Script.");

        static ConnectorProcedureCall Script(string name, IEnumerable<ConnectorProcedureArgument>? arguments = null, params string[] outputNames)
            => new() { Name = name, Arguments = arguments?.ToList() ?? new(), OutputNames = outputNames.ToList() };

        static ConnectorProcedureArgument[] Args(params (string Name, object? Value)[] values)
            => values.Select(e => new ConnectorProcedureArgument { Name = e.Name, Value = e.Value }).ToArray();

        Task<ConnectorProcedureResult> CallAsync(ConnectorProcedureCall call) => _connector.CallProcedureAsync(call);

        [Test]
        public async Task 引数なしは本文を空にして送り結果を返す()
        {
            _fake.Override(IsScript, _ => ScriptResponse(0, "pong"));
            var result = await CallAsync(Script("Ping", null, "result"));

            var request = _fake.Requests.Single();
            Assert.That(request.Method, Is.EqualTo(HttpMethod.Post));
            Assert.That(request.Path, Is.EqualTo(FakeFileMaker.DatabasePath + "/Script.Ping"));
            Assert.That(request.Body, Is.Empty);
            Assert.That(request.Header("Authorization"), Does.StartWith("Basic "));
            Assert.That(result.ReturnValue, Is.EqualTo("pong"));
            Assert.That(result.Outputs["result"], Is.EqualTo("pong"));
        }

        [Test]
        public async Task 引数が1つならその値を送る()
        {
            _fake.Override(IsScript, _ => ScriptResponse(0, "3"), 4);
            await CallAsync(Script("Count", Args(("customer", "C-001"))));
            await CallAsync(Script("Count", Args(("n", 12.50m))));
            await CallAsync(Script("Count", Args(("n", null))));
            await CallAsync(Script("Count", Args(("d", new DateOnly(2026, 1, 2)))));

            Assert.That(_fake.Requests.Select(e => e.Body), Is.EqualTo(new[]
            {
                """{"scriptParameterValue":"C-001"}""",
                """{"scriptParameterValue":12.5}""",
                """{"scriptParameterValue":""}""",
                """{"scriptParameterValue":"2026-01-02"}""",
            }));
            Assert.That(_fake.Requests.All(e => e.Header("Content-Type")!.StartsWith("application/json")), Is.True);
        }

        [Test]
        public async Task 引数が2つ以上なら名前と値のJSONを送る()
        {
            _fake.Override(IsScript, _ => ScriptResponse(0, null));
            //入出力の引数 (amount) は引数と出力の両方に入る (本体が組む形)
            await CallAsync(Script("Update", Args(("customer", "C-001"), ("amount", 100), ("note", null)), "amount", "result"));

            var body = JsonNode.Parse(_fake.Requests.Single().Body)!["scriptParameterValue"]!.AsObject();
            Assert.That(body.Select(e => e.Key), Is.EqualTo(new[] { "customer", "amount", "note" }));
            Assert.That((string)body["customer"]!, Is.EqualTo("C-001"));
            Assert.That((decimal)body["amount"]!, Is.EqualTo(100m));
            Assert.That(body["note"], Is.Null);
        }

        [Test]
        public async Task 結果は出力の全部と戻り値に入る()
        {
            _fake.Override(IsScript, _ => ScriptResponse(0, "OK"));
            var result = await CallAsync(Script("Run", Args(("a", "x"), ("b", "y")), "b", "c"));

            Assert.That(_fake.Requests.Single().Body, Is.EqualTo("""{"scriptParameterValue":{"a":"x","b":"y"}}"""));
            Assert.That(result.ReturnValue, Is.EqualTo("OK"));
            Assert.That(result.Outputs, Is.EqualTo(new Dictionary<string, object?> { ["b"] = "OK", ["c"] = "OK" }));
        }

        [Test]
        public void スクリプトのエラーは例外()
        {
            _fake.Override(IsScript, _ => ScriptResponse(3, "在庫が足りません"));
            var e = Assert.ThrowsAsync<FileMakerException>(() => CallAsync(Script("Ship")))!;
            Assert.That(e.Message, Does.Contain("Ship").And.Contain("error 3").And.Contain("在庫が足りません"));
            Assert.That(e.ErrorCode, Is.EqualTo("3"));
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.InvalidRequest));
        }

        [Test]
        public async Task codeは文字でも読む()
        {
            _fake.Override(IsScript, _ => FakeFileMaker.Status(HttpStatusCode.OK, """{"scriptResult":{"code":"0","resultParameter":"a"}}"""));
            var result = await CallAsync(Script("A"));
            Assert.That(result.ReturnValue, Is.EqualTo("a"));
        }

        [TestCase("""{"value":1}""")]
        [TestCase("""{"scriptResult":{"resultParameter":"a"}}""")]
        [TestCase("not json")]
        [TestCase("")]
        public void 結果を読めなければ結果不明(string body)
        {
            _fake.Override(IsScript, _ => FakeFileMaker.Status(HttpStatusCode.OK, body));
            var e = Assert.ThrowsAsync<FileMakerException>(() => CallAsync(Script("A")))!;
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.WriteResultUnknown));
        }

        [Test]
        public void 送ったあとの失敗は再送せず結果不明()
        {
            _fake.Throw(IsScript, () => new HttpRequestException("reset"));
            var e = Assert.ThrowsAsync<FileMakerException>(() => CallAsync(Script("A")))!;
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.WriteResultUnknown));
            Assert.That(_fake.Requests, Has.Count.EqualTo(1));

            _fake.Override(IsScript, _ => FakeFileMaker.Error(HttpStatusCode.ServiceUnavailable, "-1", "busy"));
            e = Assert.ThrowsAsync<FileMakerException>(() => CallAsync(Script("A")))!;
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.WriteResultUnknown));
            Assert.That(_fake.Requests, Has.Count.EqualTo(2));
        }

        [Test]
        public void 無いスクリプトはNotFound()
        {
            _fake.Override(IsScript, _ => FakeFileMaker.Error(HttpStatusCode.NotFound, "104", "Script is missing"));
            var e = Assert.ThrowsAsync<FileMakerException>(() => CallAsync(Script("None")))!;
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.NotFound));
            Assert.That(e.ErrorCode, Is.EqualTo("104"));
        }

        [Test]
        public async Task スクリプト名はURLに入るよう変換する()
        {
            _fake.Override(IsScript, _ => ScriptResponse(0, null));
            //前後の空白は本体が除いて渡す
            await CallAsync(Script("注文 集計/月"));
            var request = _fake.Requests.Single();
            Assert.That(request.Path, Is.EqualTo(FakeFileMaker.DatabasePath + "/Script.注文 集計/月"));
            Assert.That(request.Url, Does.Contain("Script.%E6%B3%A8%E6%96%87%20%E9%9B%86%E8%A8%88%2F%E6%9C%88"));
        }

        [Test]
        public async Task 引数の値はフィールドの値の型のまま書く()
        {
            _fake.Override(IsScript, _ => ScriptResponse(0, null));
            await CallAsync(Script("Types", Args(("flag", true), ("date", new DateOnly(2026, 1, 2)), ("time", new TimeOnly(3, 4, 5)), ("at", new DateTime(2026, 1, 2, 3, 4, 5)), ("n", 1.50m))));

            Assert.That(_fake.Requests.Single().Body, Is.EqualTo(
                """{"scriptParameterValue":{"flag":1,"date":"2026-01-02","time":"03:04:05","at":"2026-01-02T03:04:05Z","n":1.5}}"""));
        }
    }
}
