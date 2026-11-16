using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.DataIO.Db;
using Codeer.LowCode.Blazor.Repository.Design;
using System.Data;
using System.Net;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>ストアドプロシージャ (ExecuteSqlField) を FileMaker のスクリプトとして実行する。</summary>
    public class FileMakerScriptTest
    {
        FakeFileMaker _fake = null!;
        FileMakerConnection _connection = null!;
        FileMakerDbAccessor _accessor = null!;
        RecordingDbAccessor _inner = null!;

        [SetUp]
        public void SetUp()
        {
            _fake = new FakeFileMaker();
            _connection = TestConnections.Create(_fake);
            _inner = new RecordingDbAccessor();
            _accessor = new FileMakerDbAccessor(_inner, new[] { _connection });
        }

        [TearDown]
        public async Task TearDown()
        {
            await _accessor.DisposeAsync();
            await _inner.DisposeAsync();
            _fake.Dispose();
        }

        static HttpResponseMessage ScriptResponse(int code, string? result)
        {
            var scriptResult = new JsonObject { ["code"] = code };
            if (result != null) scriptResult["resultParameter"] = result;
            return FakeFileMaker.Status(HttpStatusCode.OK, new JsonObject { ["scriptResult"] = scriptResult }.ToJsonString());
        }

        static bool IsScript(RecordedRequest e) => e.Resource.StartsWith("Script.");

        static DbSqlCommand Script(string name, ExecuteSqlMethodType method, params DbSqlCommandParameter[] parameters)
            => new() { CommandText = name, CommandType = ExecuteSqlCommandType.StoredProcedure, MethodType = method, Parameters = parameters.ToList() };

        static DbSqlCommandParameter Input(string name, object? value) => new() { Name = name, Direction = ParameterDirection.Input, Value = value };
        static DbSqlCommandParameter Output(string name, ParameterDirection direction = ParameterDirection.Output) => new() { Name = name, Direction = direction };

        [Test]
        public async Task 引数なしは本文を空にして送り結果を返す()
        {
            _fake.Override(IsScript, _ => ScriptResponse(0, "pong"));
            var result = await _accessor.ExecuteSqlCommandAsync(TestConnections.DataSourceName, Script("Ping", ExecuteSqlMethodType.Scalar, Output("result")));

            var request = _fake.Requests.Single();
            Assert.That(request.Method, Is.EqualTo(HttpMethod.Post));
            Assert.That(request.Path, Is.EqualTo(FakeFileMaker.DatabasePath + "/Script.Ping"));
            Assert.That(request.Body, Is.Empty);
            Assert.That(request.Header("Authorization"), Does.StartWith("Basic "));
            Assert.That(result.ReturnValue, Is.EqualTo("pong"));
            Assert.That(result.ParameterValues["result"], Is.EqualTo("pong"));
            //SQL の実行は包んだ IDbAccessor に渡さない
            Assert.That(_inner.Calls, Is.Empty);
        }

        [Test]
        public async Task 引数が1つならその値を送る()
        {
            _fake.Override(IsScript, _ => ScriptResponse(0, "3"), 4);
            await _accessor.ExecuteSqlCommandAsync(TestConnections.DataSourceName, Script("Count", ExecuteSqlMethodType.Scalar, Input("customer", "C-001")));
            await _accessor.ExecuteSqlCommandAsync(TestConnections.DataSourceName, Script("Count", ExecuteSqlMethodType.Scalar, Input("n", 12.50m)));
            await _accessor.ExecuteSqlCommandAsync(TestConnections.DataSourceName, Script("Count", ExecuteSqlMethodType.Scalar, Input("n", null)));
            await _accessor.ExecuteSqlCommandAsync(TestConnections.DataSourceName, Script("Count", ExecuteSqlMethodType.Scalar, Input("d", new DateOnly(2026, 1, 2))));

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
            await _accessor.ExecuteSqlCommandAsync(TestConnections.DataSourceName, Script("Update", ExecuteSqlMethodType.NonQuery,
                Input("customer", "C-001"), new DbSqlCommandParameter { Name = "amount", Direction = ParameterDirection.InputOutput, Value = 100 }, Input("note", null), Output("result")));

            var body = JsonNode.Parse(_fake.Requests.Single().Body)!["scriptParameterValue"]!.AsObject();
            Assert.That(body.Select(e => e.Key), Is.EqualTo(new[] { "customer", "amount", "note" }));
            Assert.That((string)body["customer"]!, Is.EqualTo("C-001"));
            Assert.That((decimal)body["amount"]!, Is.EqualTo(100m));
            Assert.That(body["note"], Is.Null);
        }

        [Test]
        public async Task 結果は出力のパラメータと戻り値に入る()
        {
            _fake.Override(IsScript, _ => ScriptResponse(0, "OK"), 2);
            var result = await _accessor.ExecuteSqlCommandAsync(TestConnections.DataSourceName, Script("Run", ExecuteSqlMethodType.NonQuery,
                Input("a", "x"), new DbSqlCommandParameter { Name = "b", Direction = ParameterDirection.InputOutput, Value = "y" }, Output("c"), Output("d", ParameterDirection.ReturnValue)));
            Assert.That(result.ReturnValue, Is.EqualTo("OK"));
            Assert.That(result.ParameterValues["a"], Is.EqualTo("x"));
            Assert.That(result.ParameterValues["b"], Is.EqualTo("OK"));
            Assert.That(result.ParameterValues["c"], Is.EqualTo("OK"));
            Assert.That(result.ParameterValues["d"], Is.EqualTo("OK"));

            //Reader は戻り値を持たない (本体の約束)
            var reader = await _accessor.ExecuteSqlCommandAsync(TestConnections.DataSourceName, Script("Run", ExecuteSqlMethodType.Reader));
            Assert.That(reader.ReturnValue, Is.Null);
        }

        [Test]
        public void スクリプトのエラーは例外()
        {
            _fake.Override(IsScript, _ => ScriptResponse(3, "在庫が足りません"));
            var e = Assert.ThrowsAsync<FileMakerException>(() => _accessor.ExecuteSqlCommandAsync(TestConnections.DataSourceName, Script("Ship", ExecuteSqlMethodType.Scalar)))!;
            Assert.That(e.Message, Does.Contain("Ship").And.Contain("error 3").And.Contain("在庫が足りません"));
            Assert.That(e.ErrorCode, Is.EqualTo("3"));
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.InvalidRequest));
        }

        [Test]
        public async Task codeは文字でも読む()
        {
            _fake.Override(IsScript, _ => FakeFileMaker.Status(HttpStatusCode.OK, """{"scriptResult":{"code":"0","resultParameter":"a"}}"""));
            var result = await _accessor.ExecuteSqlCommandAsync(TestConnections.DataSourceName, Script("A", ExecuteSqlMethodType.Scalar));
            Assert.That(result.ReturnValue, Is.EqualTo("a"));
        }

        [TestCase("""{"value":1}""")]
        [TestCase("""{"scriptResult":{"resultParameter":"a"}}""")]
        [TestCase("not json")]
        [TestCase("")]
        public void 結果を読めなければ結果不明(string body)
        {
            _fake.Override(IsScript, _ => FakeFileMaker.Status(HttpStatusCode.OK, body));
            var e = Assert.ThrowsAsync<FileMakerException>(() => _accessor.ExecuteSqlCommandAsync(TestConnections.DataSourceName, Script("A", ExecuteSqlMethodType.Scalar)))!;
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.WriteResultUnknown));
        }

        [Test]
        public void 送ったあとの失敗は再送せず結果不明()
        {
            _fake.Throw(IsScript, () => new HttpRequestException("reset"));
            var e = Assert.ThrowsAsync<FileMakerException>(() => _accessor.ExecuteSqlCommandAsync(TestConnections.DataSourceName, Script("A", ExecuteSqlMethodType.Scalar)))!;
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.WriteResultUnknown));
            Assert.That(_fake.Requests, Has.Count.EqualTo(1));

            _fake.Override(IsScript, _ => FakeFileMaker.Error(HttpStatusCode.ServiceUnavailable, "-1", "busy"));
            e = Assert.ThrowsAsync<FileMakerException>(() => _accessor.ExecuteSqlCommandAsync(TestConnections.DataSourceName, Script("A", ExecuteSqlMethodType.Scalar)))!;
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.WriteResultUnknown));
            Assert.That(_fake.Requests, Has.Count.EqualTo(2));
        }

        [Test]
        public void 無いスクリプトはNotFound()
        {
            _fake.Override(IsScript, _ => FakeFileMaker.Error(HttpStatusCode.NotFound, "104", "Script is missing"));
            var e = Assert.ThrowsAsync<FileMakerException>(() => _accessor.ExecuteSqlCommandAsync(TestConnections.DataSourceName, Script("None", ExecuteSqlMethodType.Scalar)))!;
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.NotFound));
            Assert.That(e.ErrorCode, Is.EqualTo("104"));
        }

        [Test]
        public async Task スクリプト名はURLに入るよう変換する()
        {
            _fake.Override(IsScript, _ => ScriptResponse(0, null));
            await _accessor.ExecuteSqlCommandAsync(TestConnections.DataSourceName, Script(" 注文 集計/月 ", ExecuteSqlMethodType.Scalar));
            var request = _fake.Requests.Single();
            Assert.That(request.Path, Is.EqualTo(FakeFileMaker.DatabasePath + "/Script.注文 集計/月"));
            Assert.That(request.Url, Does.Contain("Script.%E6%B3%A8%E6%96%87%20%E9%9B%86%E8%A8%88%2F%E6%9C%88"));
        }

        [Test]
        public void SQL文は実行しない()
        {
            var e = Assert.ThrowsAsync<FileMakerException>(() => _accessor.ExecuteSqlCommandAsync(TestConnections.DataSourceName,
                new DbSqlCommand { CommandText = "update x set y = 1", CommandType = ExecuteSqlCommandType.Sql }))!;
            Assert.That(e.Message, Does.Contain("StoredProcedure"));
            Assert.That(_fake.Requests, Is.Empty);
        }

        [Test]
        public async Task FileMaker以外のデータソースは包んだIDbAccessorに渡す()
        {
            await _accessor.ExecuteSqlCommandAsync("Main", new DbSqlCommand { CommandText = "select 1", CommandType = ExecuteSqlCommandType.Sql });
            Assert.That(_fake.Requests, Is.Empty);
            Assert.That(_inner.Calls, Has.Count.EqualTo(1));
        }
    }
}
