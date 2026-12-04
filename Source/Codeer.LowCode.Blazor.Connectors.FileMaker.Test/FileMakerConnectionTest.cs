using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using System.Net;
using System.Text;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    public class FileMakerConnectionTest
    {
        FakeFileMaker _fake = null!;
        List<TimeSpan> _delays = null!;
        FileMakerConnection _connection = null!;

        [SetUp]
        public void SetUp()
        {
            _fake = new FakeFileMaker();
            _delays = new List<TimeSpan>();
            _connection = TestConnections.Create(_fake, _delays);
        }

        [TearDown]
        public void TearDown() => _fake.Dispose();

        string CustomerUrl => _connection.TableUrl("Customer") + "?$top=1";

        static byte[] Body(string json) => Encoding.UTF8.GetBytes(json);

        [Test]
        public async Task Basic認証のヘッダーを付ける()
        {
            await _connection.ReadPageAsync(CustomerUrl);
            var expected = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("clb_api:test-password"));
            Assert.That(_fake.Requests.Single().Header("Authorization"), Is.EqualTo(expected));
            Assert.That(_fake.Requests.Single().Header("Accept"), Does.Contain("application/json"));
        }

        [Test]
        public async Task 書き込みにもBasic認証のヘッダーを付ける()
        {
            await _connection.CreateAsync("Customer", Body("""{"Name":"a"}"""));
            Assert.That(_fake.Requests.Single().Header("Authorization"), Does.StartWith("Basic "));
        }

        [TestCase(HttpStatusCode.TooManyRequests)]
        [TestCase(HttpStatusCode.BadGateway)]
        [TestCase(HttpStatusCode.ServiceUnavailable)]
        [TestCase(HttpStatusCode.GatewayTimeout)]
        public async Task 読み出しは一時的な失敗をやり直す(HttpStatusCode status)
        {
            _fake.Override(_ => true, _ => FakeFileMaker.Status(status), 2);
            var page = await _connection.ReadPageAsync(CustomerUrl);
            Assert.That(page.Rows, Is.Empty);
            Assert.That(_fake.Requests, Has.Count.EqualTo(3));
            Assert.That(_delays, Has.Count.EqualTo(2));
        }

        [Test]
        public async Task RetryAfterがあればその分待つ()
        {
            _fake.Override(_ => true, _ =>
            {
                var response = FakeFileMaker.Status(HttpStatusCode.TooManyRequests);
                response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
                return response;
            });
            await _connection.ReadPageAsync(CustomerUrl);
            Assert.That(_delays, Is.EqualTo(new[] { TimeSpan.FromSeconds(7) }));
        }

        [Test]
        public void 読み出しのやり直しは4回まで()
        {
            _fake.Override(_ => true, _ => FakeFileMaker.Error(HttpStatusCode.ServiceUnavailable, "", "busy"), 10);
            var e = Assert.ThrowsAsync<FileMakerException>(() => _connection.ReadPageAsync(CustomerUrl))!;
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.ServiceUnavailable));
            Assert.That(e.Message, Is.EqualTo("FileMaker: busy"));
            Assert.That(_fake.Requests, Has.Count.EqualTo(4));
            Assert.That(_delays, Has.Count.EqualTo(3));
        }

        [Test]
        public async Task 読み出しは通信の失敗もやり直す()
        {
            _fake.Throw(_ => true, () => new HttpRequestException("connection reset"), 3);
            await _connection.ReadPageAsync(CustomerUrl);
            Assert.That(_fake.Requests, Has.Count.EqualTo(4));
        }

        [Test]
        public void 読み出しの通信の失敗が続けばServiceUnavailable()
        {
            _fake.Throw(_ => true, () => new TaskCanceledException("timeout"), 4);
            var e = Assert.ThrowsAsync<FileMakerException>(() => _connection.ReadPageAsync(CustomerUrl))!;
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.ServiceUnavailable));
        }

        [TestCase(HttpStatusCode.BadRequest, FileMakerErrorKind.InvalidRequest)]
        [TestCase(HttpStatusCode.Unauthorized, FileMakerErrorKind.Authentication)]
        [TestCase(HttpStatusCode.Forbidden, FileMakerErrorKind.Authentication)]
        [TestCase(HttpStatusCode.NotFound, FileMakerErrorKind.NotFound)]
        [TestCase(HttpStatusCode.Conflict, FileMakerErrorKind.InvalidRequest)]
        [TestCase(HttpStatusCode.InternalServerError, FileMakerErrorKind.ServiceUnavailable)]
        public void エラーの分類(HttpStatusCode status, FileMakerErrorKind kind)
        {
            _fake.Override(_ => true, _ => FakeFileMaker.Error(status, "212", "Invalid user account and/or password"));
            var e = Assert.ThrowsAsync<FileMakerException>(() => _connection.ReadPageAsync(CustomerUrl))!;
            Assert.That(e.Kind, Is.EqualTo(kind));
            Assert.That(e.StatusCode, Is.EqualTo(status));
            Assert.That(e.ErrorCode, Is.EqualTo("212"));
            Assert.That(e.Message, Is.EqualTo("FileMaker: Invalid user account and/or password (error 212)"));
            //やり直さない
            Assert.That(_fake.Requests, Has.Count.EqualTo(1));
        }

        [Test]
        public void JSONでないエラー本文はステータスだけで分類する()
        {
            _fake.Override(_ => true, _ => FakeFileMaker.Status(HttpStatusCode.Unauthorized, "<html>denied</html>"));
            var e = Assert.ThrowsAsync<FileMakerException>(() => _connection.ReadPageAsync(CustomerUrl))!;
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.Authentication));
            Assert.That(e.Message, Is.EqualTo("FileMaker: HTTP 401"));
        }

        [Test]
        public void エラーにパスワードとURLを入れない()
        {
            _fake.Override(_ => true, _ => FakeFileMaker.Status(HttpStatusCode.Unauthorized));
            var e = Assert.ThrowsAsync<FileMakerException>(() => _connection.ReadPageAsync(CustomerUrl))!;
            Assert.That(e.Message, Does.Not.Contain("test-password").And.Not.Contain("fms.example.com"));
        }

        [Test]
        public void 書き込みは通信の失敗をやり直さず結果不明()
        {
            _fake.Throw(_ => true, () => new HttpRequestException("connection reset"));
            var e = Assert.ThrowsAsync<FileMakerException>(() => _connection.CreateAsync("Customer", Body("{}")))!;
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.WriteResultUnknown));
            Assert.That(_fake.Requests, Has.Count.EqualTo(1));
            Assert.That(_delays, Is.Empty);
        }

        [TestCase(HttpStatusCode.InternalServerError)]
        [TestCase(HttpStatusCode.ServiceUnavailable)]
        [TestCase(HttpStatusCode.GatewayTimeout)]
        public void 書き込みで5xxなら結果不明(HttpStatusCode status)
        {
            _fake.Override(_ => true, _ => FakeFileMaker.Error(status, "8003", "Record is locked"));
            var e = Assert.ThrowsAsync<FileMakerException>(() => _connection.UpdateAsync("Customer", "'C1'", Body("{}")))!;
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.WriteResultUnknown));
            Assert.That(e.Message, Does.StartWith("FileMaker: Record is locked (error 8003)").And.Contain("unknown"));
            Assert.That(_fake.Requests, Has.Count.EqualTo(1));
        }

        [Test]
        public void 書き込みは429をやり直さない()
        {
            _fake.Override(_ => true, _ => FakeFileMaker.Status(HttpStatusCode.TooManyRequests));
            var e = Assert.ThrowsAsync<FileMakerException>(() => _connection.DeleteAsync("Customer", "'C1'"))!;
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.ServiceUnavailable));
            Assert.That(_fake.Requests, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task 作成の204は本文なしで返す()
        {
            //キーが読めるかは呼ぶ側が Location も使って決める (読めなければそこで結果不明)
            _fake.Override(_ => true, _ => FakeFileMaker.Status(HttpStatusCode.NoContent));
            var result = await _connection.CreateAsync("Customer", Body("{}"));
            Assert.That(result.Row, Is.Null);
            Assert.That(_fake.Requests, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task 更新と削除は対象が無ければfalse()
        {
            _fake.Override(_ => true, _ => FakeFileMaker.Status(HttpStatusCode.NotFound), 2);
            Assert.That(await _connection.UpdateAsync("Customer", "'C1'", Body("{}")), Is.False);
            Assert.That(await _connection.DeleteAsync("Customer", "'C1'"), Is.False);
            Assert.That(await _connection.DeleteAsync("Customer", "'C1'"), Is.True);
        }

        [Test]
        public void 行のURLはキーの引用符と括弧を読めるまま残す()
        {
            Assert.That(_connection.RecordUrl("Customer", "'a b/c''d'"), Is.EqualTo(FakeFileMaker.DatabaseUrl + "/Customer('a%20b%2Fc''d')"));
            Assert.That(_connection.RecordUrl("顧客", "5"), Is.EqualTo(FakeFileMaker.DatabaseUrl + "/%E9%A1%A7%E5%AE%A2(5)"));
        }

        [Test]
        public async Task 件数とnextLinkを読む()
        {
            _fake.Override(_ => true, _ => FakeFileMaker.Status(HttpStatusCode.OK,
                $$"""{"@odata.count":"12","value":[{"A":1},2],"@odata.nextLink":"Customer?$skip=1"}"""));
            var page = await _connection.ReadPageAsync(CustomerUrl);
            Assert.That(page.Count, Is.EqualTo(12));
            Assert.That(page.Rows, Has.Count.EqualTo(1));
            //相対の nextLink は要求の URL を基準にする
            Assert.That(page.NextLink, Is.EqualTo(FakeFileMaker.DatabaseUrl + "/Customer?$skip=1"));
        }

        [Test]
        public async Task 短い名前の件数とnextLink()
        {
            _fake.Override(_ => true, _ => FakeFileMaker.Status(HttpStatusCode.OK,
                $$"""{"@count":3,"value":[],"@nextLink":"{{FakeFileMaker.DatabaseUrl}}/Customer?$skip=2"}"""));
            var page = await _connection.ReadPageAsync(CustomerUrl);
            Assert.That(page.Count, Is.EqualTo(3));
            Assert.That(page.NextLink, Is.EqualTo(FakeFileMaker.DatabaseUrl + "/Customer?$skip=2"));
        }

        [TestCase("https://evil.example.net/fmi/odata/v4/Sales/Customer")]
        [TestCase("https://fms.example.com/fmi/odata/v4/Other/Customer")]
        [TestCase("http://fms.example.com/fmi/odata/v4/Sales/Customer")]
        public void 別の場所のURLは読まない(string url)
        {
            var e = Assert.ThrowsAsync<FileMakerException>(() => _connection.ReadPageAsync(url))!;
            Assert.That(e.Message, Does.Contain("outside of the database URL"));
            Assert.That(_fake.Requests, Is.Empty);
        }

        [Test]
        public void JSONのオブジェクトでない応答はエラー()
        {
            _fake.Override(_ => true, _ => FakeFileMaker.Status(HttpStatusCode.OK, "[]"));
            Assert.ThrowsAsync<FileMakerException>(() => _connection.ReadPageAsync(CustomerUrl));
        }

        [Test]
        public async Task 定義は1回だけ読み読み直しもできる()
        {
            await _connection.GetTableDefinitionsAsync();
            await _connection.GetTableDefinitionsAsync();
            Assert.That(_fake.Requests.Count(e => e.IsMetadata), Is.EqualTo(1));
            await _connection.ReloadTableDefinitionsAsync();
            Assert.That(_fake.Requests.Count(e => e.IsMetadata), Is.EqualTo(2));
            Assert.That(_fake.Requests.First().Url, Is.EqualTo(FakeFileMaker.DatabaseUrl + "/$metadata"));
        }

        [Test]
        public void 無い表はNotFound()
        {
            var e = Assert.ThrowsAsync<FileMakerException>(() => _connection.GetTableDefinitionAsync("Nothing"))!;
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.NotFound));
        }

        [Test]
        public void FromDataSourcesはFileMakerのデータソースだけを接続にし同じ設定には同じ接続()
        {
            var dataSources = new[]
            {
                new Codeer.LowCode.Blazor.SystemSettings.DataSource { Name = "Main", DataSourceType = Codeer.LowCode.Blazor.SystemSettings.DataSourceType.SQLite, ConnectionString = "Data Source=a.db" },
                new Codeer.LowCode.Blazor.SystemSettings.DataSource { Name = "FM", ConnectionString = "Provider=FileMaker;Host=https://fms.example.com;Database=Sales;User=clb_api;Password=test-password" },
            };
            var first = FileMakerConnection.FromDataSources(dataSources);
            var second = FileMakerConnection.FromDataSources(dataSources);
            Assert.That(first.Select(e => e.Settings.Name), Is.EqualTo(new[] { "FM" }));
            Assert.That(second[0], Is.SameAs(first[0]));
        }

        // ---------------------------------------------------------------- リダイレクト・想定外の応答

        static HttpResponseMessage Redirect(HttpStatusCode status)
        {
            var response = FakeFileMaker.Status(status, """{"CustomerID":"K1","value":[]}""");
            response.Headers.Location = new Uri("https://other.example.net/fmi/odata/v4/Sales/Customer");
            return response;
        }

        static IEnumerable<HttpStatusCode> RedirectStatuses => new[]
        {
            HttpStatusCode.MovedPermanently, HttpStatusCode.Found, HttpStatusCode.SeeOther, HttpStatusCode.TemporaryRedirect, HttpStatusCode.PermanentRedirect,
        };

        static void AssertRedirectError(FileMakerException e, HttpStatusCode status)
        {
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.InvalidRequest));
            Assert.That(e.StatusCode, Is.EqualTo(status));
            Assert.That(e.Message, Does.Contain("redirect").And.Contain("Host"));
            Assert.That(e.Message, Does.Not.Contain("other.example.net"));
        }

        [TestCaseSource(nameof(RedirectStatuses))]
        public void 読み出しのリダイレクトには従わずやり直さない(HttpStatusCode status)
        {
            _fake.Override(_ => true, _ => Redirect(status), 10);
            var e = Assert.ThrowsAsync<FileMakerException>(() => _connection.ReadPageAsync(CustomerUrl))!;
            AssertRedirectError(e, status);
            Assert.That(_fake.Requests, Has.Count.EqualTo(1));
            Assert.That(_delays, Is.Empty);
        }

        [TestCaseSource(nameof(RedirectStatuses))]
        public void 書き込みのリダイレクトは成功にも結果不明にもしない(HttpStatusCode status)
        {
            _fake.Override(_ => true, _ => Redirect(status), 10);
            AssertRedirectError(Assert.ThrowsAsync<FileMakerException>(() => _connection.CreateAsync("Customer", Body("{}")))!, status);
            AssertRedirectError(Assert.ThrowsAsync<FileMakerException>(() => _connection.UpdateAsync("Customer", "'C1'", Body("{}")))!, status);
            AssertRedirectError(Assert.ThrowsAsync<FileMakerException>(() => _connection.DeleteAsync("Customer", "'C1'"))!, status);
            Assert.That(_fake.Requests, Has.Count.EqualTo(3));
        }

        [Test]
        public void 既定のHTTPはリダイレクトに従わない()
        {
            //実際の通信 (既定の HttpClient) で、リダイレクトを返すサーバーと転送先のサーバーを立てる
            using var origin = new LoopbackServer();
            using var other = new LoopbackServer();
            origin.Respond = c =>
            {
                c.Response.StatusCode = 307;
                c.Response.RedirectLocation = other.Url + c.Request.RawUrl!.TrimStart('/');
            };
            other.Respond = c => c.Response.StatusCode = 200;
            var settings = new FileMakerConnectionSettings { Name = "FM", Host = origin.Url.TrimEnd('/'), Database = "Sales", User = "u", Password = "p" };
            var connection = new FileMakerConnection(settings);

            var e = Assert.ThrowsAsync<FileMakerException>(() => connection.CreateAsync("Customer", Body("""{"Name":"secret"}""")))!;

            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.InvalidRequest));
            Assert.That(origin.Requests, Is.EqualTo(new[] { "POST /fmi/odata/v4/Sales/Customer" }));
            Assert.That(other.Requests, Is.Empty);
        }

        [TestCase("POST", HttpStatusCode.Accepted)]
        [TestCase("PATCH", HttpStatusCode.Accepted)]
        [TestCase("DELETE", HttpStatusCode.Accepted)]
        [TestCase("DELETE", HttpStatusCode.ResetContent)]
        public void 書き込みで想定外の2xxは結果不明(string method, HttpStatusCode status)
        {
            _fake.Override(_ => true, _ => FakeFileMaker.Status(status, "{}"));
            Func<Task> write = method switch
            {
                "POST" => () => _connection.CreateAsync("Customer", Body("{}")),
                "PATCH" => () => _connection.UpdateAsync("Customer", "'C1'", Body("{}")),
                _ => () => _connection.DeleteAsync("Customer", "'C1'"),
            };
            var e = Assert.ThrowsAsync<FileMakerException>(async () => await write())!;
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.WriteResultUnknown));
            Assert.That(e.StatusCode, Is.EqualTo(status));
        }

        [Test]
        public async Task 書き込みの成功のステータス()
        {
            _fake.Override(e => e.Method == HttpMethod.Post, _ => FakeFileMaker.Status(HttpStatusCode.OK, """{"CustomerID":"C9"}"""));
            Assert.That((await _connection.CreateAsync("Customer", Body("{}"))).Row!.Value.GetProperty("CustomerID").GetString(), Is.EqualTo("C9"));
            _fake.Override(_ => true, _ => FakeFileMaker.Status(HttpStatusCode.OK, "{}"), 2);
            Assert.That(await _connection.UpdateAsync("Customer", "'C1'", Body("{}")), Is.True);
            Assert.That(await _connection.DeleteAsync("Customer", "'C1'"), Is.True);
            //既定の偽物は更新・削除に 204
            Assert.That(await _connection.UpdateAsync("Customer", "'C1'", Body("{}")), Is.True);
            Assert.That(await _connection.DeleteAsync("Customer", "'C1'"), Is.True);
        }

        //本文から行を読めなくても作成は済んでいる (キーが読めるかは呼ぶ側が Location も使って決める)
        [TestCase("[]")]
        [TestCase("\"C1\"")]
        [TestCase("<html>ok</html>")]
        [TestCase("")]
        public async Task 作成の応答がJSONのオブジェクトでなければ行はnull(string body)
        {
            _fake.Override(_ => true, _ => FakeFileMaker.Status(HttpStatusCode.Created, body));
            var result = await _connection.CreateAsync("Customer", Body("{}"));
            Assert.That(result.Row, Is.Null);
            Assert.That(result.Location, Is.Null);
            Assert.That(_fake.Requests, Has.Count.EqualTo(1));
        }

        // ---------------------------------------------------------------- 作成のキー (Location)

        [Test]
        public async Task 作成の204はLocationを返しOData_EntityIdは代わり()
        {
            _fake.Override(_ => true, _ =>
            {
                var response = new HttpResponseMessage(HttpStatusCode.NoContent);
                response.Headers.TryAddWithoutValidation("Location", FakeFileMaker.DatabaseUrl + "/Customer(ROWID=11)");
                response.Headers.TryAddWithoutValidation("OData-EntityId", FakeFileMaker.DatabaseUrl + "/Customer(ROWID=99)");
                return response;
            });
            var result = await _connection.CreateAsync("Customer", Body("{}"));
            Assert.That(result.Row, Is.Null);
            Assert.That(result.Location, Is.EqualTo(FakeFileMaker.DatabaseUrl + "/Customer(ROWID=11)"));

            _fake.Override(_ => true, _ =>
            {
                var response = new HttpResponseMessage(HttpStatusCode.NoContent);
                response.Headers.TryAddWithoutValidation("OData-EntityId", FakeFileMaker.DatabaseUrl + "/Customer(ROWID=12)");
                return response;
            });
            Assert.That((await _connection.CreateAsync("Customer", Body("{}"))).Location, Is.EqualTo(FakeFileMaker.DatabaseUrl + "/Customer(ROWID=12)"));
        }

        [Test]
        public async Task 作った行はLocationのURLのままselectを付けて読む()
        {
            _fake.Override(e => e.Method == HttpMethod.Get, _ => FakeFileMaker.Status(HttpStatusCode.OK, """{"ROWID":11}"""), 3);

            var row = await _connection.ReadCreatedAsync("Customer", FakeFileMaker.DatabaseUrl + "/Customer(ROWID=11)", "ROWID");
            Assert.That(row!.Value.GetProperty("ROWID").GetInt32(), Is.EqualTo(11));
            Assert.That(_fake.Requests.Last().Url, Is.EqualTo(FakeFileMaker.DatabaseUrl + "/Customer(ROWID=11)?$select=%22ROWID%22"));

            //エンコード済みのキーを二重にエンコードしない・名前は引用符で囲む
            await _connection.ReadCreatedAsync("Customer", FakeFileMaker.DatabaseUrl + "/Customer('A%2FB')", "顧客 ID");
            Assert.That(_fake.Requests.Last().Url, Is.EqualTo(FakeFileMaker.DatabaseUrl + "/Customer('A%2FB')?$select=" + Uri.EscapeDataString("\"顧客 ID\"")));

            //相対の Location は表の URL を基準にする
            await _connection.ReadCreatedAsync("Customer", "Customer(5)", "CustomerID");
            Assert.That(_fake.Requests.Last().Url, Is.EqualTo(FakeFileMaker.DatabaseUrl + "/Customer(5)?$select=%22CustomerID%22"));
        }

        [TestCase("https://evil.example.net/fmi/odata/v4/Sales/Customer(1)")]
        [TestCase("https://fms.example.com:8443/fmi/odata/v4/Sales/Customer(1)")]
        [TestCase("http://fms.example.com/fmi/odata/v4/Sales/Customer(1)")]
        [TestCase("https://fms.example.com/fmi/odata/v4/Other/Customer(1)")]
        [TestCase("https://user@fms.example.com/fmi/odata/v4/Sales/Customer(1)")]
        [TestCase("/fmi/odata/v4/Other/Customer(1)")]
        public async Task 別の場所のLocationは読まない(string location)
        {
            Assert.That(await _connection.ReadCreatedAsync("Customer", location, "CustomerID"), Is.Null);
            Assert.That(_fake.Requests, Is.Empty);
        }

        // ---------------------------------------------------------------- 更新の If-Match

        [Test]
        public async Task 更新はIf_Matchを付け削除には付けない()
        {
            await _connection.UpdateAsync("Customer", "'C1'", Body("{}"));
            await _connection.DeleteAsync("Customer", "'C1'");
            Assert.That(_fake.Requests[0].Header("If-Match"), Is.EqualTo("*"));
            Assert.That(_fake.Requests[1].Header("If-Match"), Is.Null);
        }

        [Test]
        public async Task 更新で404と_1023が返れば対象なし()
        {
            _fake.Override(_ => true, _ => FakeFileMaker.Error(HttpStatusCode.NotFound, "-1023", "Record is missing"));
            Assert.That(await _connection.UpdateAsync("Customer", "'C9'", Body("{}")), Is.False);
        }

        [Test]
        public void 更新で201が返れば行が作られたと分かるエラー()
        {
            _fake.Override(_ => true, _ => FakeFileMaker.Status(HttpStatusCode.Created, """{"CustomerID":"C9"}"""));
            var e = Assert.ThrowsAsync<FileMakerException>(() => _connection.UpdateAsync("Customer", "'C9'", Body("{}")))!;
            Assert.That(e.Message, Does.Contain("created a new record"));
            Assert.That(e.Kind, Is.Not.EqualTo(FileMakerErrorKind.WriteResultUnknown));
            Assert.That(e.StatusCode, Is.EqualTo(HttpStatusCode.Created));
            Assert.That(_fake.Requests, Has.Count.EqualTo(1));
        }

        // ---------------------------------------------------------------- 件数 ($count)

        [Test]
        public async Task 件数はtext_plainの数字を読む()
        {
            _fake.Override(_ => true, _ =>
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("42\r\n", Encoding.UTF8, "text/plain") };
                return response;
            });
            var count = await _connection.ReadCountAsync(_connection.TableUrl("Customer") + "/$count?$filter=Name%20eq%20%27A%27");
            Assert.That(count, Is.EqualTo(42));
            Assert.That(_fake.Requests.Single().Header("Accept"), Does.Not.Contain("text/plain"));
        }

        [TestCase("abc")]
        [TestCase("")]
        [TestCase("-1")]
        [TestCase("{\"value\":1}")]
        public void 件数が数字でなければFileMakerException(string body)
        {
            _fake.Override(_ => true, _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/plain") });
            var e = Assert.ThrowsAsync<FileMakerException>(() => _connection.ReadCountAsync(_connection.TableUrl("Customer") + "/$count"))!;
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.Unknown));
        }

        // ---------------------------------------------------------------- nextLink の宛先

        [TestCase("https://evil.example.net/fmi/odata/v4/Sales/Customer?$skip=1")]
        [TestCase("https://fms.example.com:8443/fmi/odata/v4/Sales/Customer?$skip=1")]
        [TestCase("http://fms.example.com/fmi/odata/v4/Sales/Customer?$skip=1")]
        [TestCase("/fmi/odata/v4/Other/Customer?$skip=1")]
        [TestCase("../Other/Customer?$skip=1")]
        public void 別の場所のnextLinkはたどらない(string link)
        {
            _fake.Override(_ => true, _ => FakeFileMaker.Status(HttpStatusCode.OK,
                new System.Text.Json.Nodes.JsonObject { ["value"] = new System.Text.Json.Nodes.JsonArray(), ["@nextLink"] = link }.ToJsonString()));
            var e = Assert.ThrowsAsync<FileMakerException>(() => _connection.ReadPageAsync(CustomerUrl))!;
            Assert.That(e.Message, Does.Contain("outside of the database URL"));
            Assert.That(_fake.Requests, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task 同じ宛先の既定のポートを書いたnextLinkはたどる()
        {
            _fake.Override(_ => true, _ => FakeFileMaker.Status(HttpStatusCode.OK, """{"value":[],"@odata.nextLink":"https://FMS.example.com:443/fmi/odata/v4/Sales/Customer?$skip=1"}"""));
            var page = await _connection.ReadPageAsync(CustomerUrl);
            Assert.That(page.NextLink, Is.EqualTo(FakeFileMaker.DatabaseUrl + "/Customer?$skip=1"));
        }

        [Test]
        public async Task 一覧の封筒は短い名前でも読む()
        {
            _fake.Override(_ => true, _ => FakeFileMaker.Status(HttpStatusCode.OK,
                """{"@context":"https://fms.example.com/fmi/odata/v4/Sales/$metadata#Customer","value":[{"@id":"Customer('C1')","@editLink":"Customer('C1')","CustomerID":"C1"}]}"""));
            var page = await _connection.ReadPageAsync(CustomerUrl);
            Assert.That(page.Rows.Single().GetProperty("CustomerID").GetString(), Is.EqualTo("C1"));
            Assert.That(page.Count, Is.Null);
            Assert.That(page.NextLink, Is.Null);
        }

        // ---------------------------------------------------------------- エラーの本文

        [TestCase("\"-1002\"", "-1002")]
        [TestCase("\"8309\"", "8309")]
        [TestCase("-1023", "-1023")]
        public void エラーコードは文字のまま持つ(string json, string expected)
        {
            _fake.Override(_ => true, _ => FakeFileMaker.Status(HttpStatusCode.BadRequest, "{\"error\":{\"code\":" + json + ",\"message\":\"Bad\"}}"));
            var e = Assert.ThrowsAsync<FileMakerException>(() => _connection.ReadPageAsync(CustomerUrl))!;
            Assert.That(e.ErrorCode, Is.EqualTo(expected));
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.InvalidRequest));
            Assert.That(e.Message, Does.Contain("(error " + expected + ")"));
        }

        [Test]
        public void ファイルを開けない802はNotFound()
        {
            //実物 26.0.3: 無いデータベースは HTTP 501 + 802
            _fake.Override(_ => true, _ => FakeFileMaker.Error(HttpStatusCode.NotImplemented, "802", "(802): Unable to open file"));
            var e = Assert.ThrowsAsync<FileMakerException>(() => _connection.ReadPageAsync(CustomerUrl))!;
            Assert.That((e.Kind, e.ErrorCode, e.StatusCode), Is.EqualTo((FileMakerErrorKind.NotFound, "802", (HttpStatusCode?)HttpStatusCode.NotImplemented)));
            Assert.That(e.Message, Does.Contain("Unable to open file"));
            //5xx でも ServiceUnavailable としてやり直さない
            Assert.That(_fake.Requests, Has.Count.EqualTo(1));
        }

        [Test]
        public void metadataのXMLのエラーからもコードとメッセージを読む()
        {
            //実物 26.0.3: 無いデータベースの $metadata は XML のエラー
            const string xml = """<?xml version="1.0" encoding="utf-8"?><m:error xmlns:m="http://docs.oasis-open.org/odata/ns/metadata"><m:code>802</m:code><m:message>(802): Unable to open file</m:message></m:error>""";
            _fake.Override(e => e.IsMetadata, _ => new HttpResponseMessage(HttpStatusCode.NotImplemented) { Content = new StringContent(xml, Encoding.UTF8, "application/xml") });
            var e = Assert.ThrowsAsync<FileMakerException>(() => _connection.GetTableDefinitionsAsync())!;
            Assert.That((e.Kind, e.ErrorCode), Is.EqualTo((FileMakerErrorKind.NotFound, "802")));
            Assert.That(e.Message, Does.Contain("(802): Unable to open file"));
        }

        [Test]
        public void 長すぎるURLの414はInvalidRequestでURLが長すぎる旨を伝える()
        {
            //実物 26.0.3 (Linux) は 8,176 バイトを超える URL に 414 (本文は HTML)
            _fake.Override(_ => true, _ => new HttpResponseMessage(HttpStatusCode.RequestUriTooLong)
            {
                Content = new StringContent("<html><head><title>414 Request-URI Too Large</title></head></html>", Encoding.UTF8, "text/html"),
            });
            var e = Assert.ThrowsAsync<FileMakerException>(() => _connection.ReadPageAsync(CustomerUrl))!;
            Assert.That((e.Kind, e.StatusCode, e.ErrorCode), Is.EqualTo((FileMakerErrorKind.InvalidRequest, (HttpStatusCode?)HttpStatusCode.RequestUriTooLong, string.Empty)));
            Assert.That(e.Message, Does.Contain("URL is too long").And.Contain("414"));
            //利用者が直せることを伝える (長すぎる値・多すぎる項目)
            Assert.That(e.Message, Does.Contain("The condition has a value that is too long, or the request has too many fields."));
            Assert.That(_fake.Requests, Has.Count.EqualTo(1));
        }

        [Test]
        public void 送れない長さのURLは送らずにInvalidRequest()
        {
            var url = _connection.TableUrl("Customer") + "?$filter=" + new string('a', 60001);
            var e = Assert.ThrowsAsync<FileMakerException>(() => _connection.ReadPageAsync(url))!;
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.InvalidRequest));
            Assert.That(e.Message, Does.Contain("URL is too long").And.Contain("The condition has a value that is too long, or the request has too many fields."));
            Assert.That(_fake.Requests, Is.Empty);
        }

        [Test]
        public void 条件つきの更新も送れない長さのURLは送らずにInvalidRequest()
        {
            var e = Assert.ThrowsAsync<FileMakerException>(() => _connection.UpdateWhereAsync("Customer", "Name eq '" + new string('a', 60001) + "'", Encoding.UTF8.GetBytes("""{"Name":"X"}""")))!;
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.InvalidRequest));
            Assert.That(e.Message, Does.Contain("URL is too long"));
            Assert.That(_fake.Requests, Is.Empty);
        }

        [TestCase(HttpStatusCode.BadRequest, FileMakerErrorKind.InvalidRequest)]
        [TestCase(HttpStatusCode.Unauthorized, FileMakerErrorKind.Authentication)]
        [TestCase(HttpStatusCode.NotFound, FileMakerErrorKind.NotFound)]
        public void JSONでないエラーの応答もFileMakerException(HttpStatusCode status, FileMakerErrorKind kind)
        {
            _fake.Override(_ => true, _ => new HttpResponseMessage(status) { Content = new StringContent("<html><body>Proxy error</body></html>", Encoding.UTF8, "text/html") });
            var e = Assert.ThrowsAsync<FileMakerException>(() => _connection.ReadPageAsync(CustomerUrl))!;
            Assert.That(e.Kind, Is.EqualTo(kind));
            Assert.That(e.ErrorCode, Is.Empty);
            Assert.That(e.StatusCode, Is.EqualTo(status));
        }

        [Test]
        public void 読み出しの応答がJSONでなければFileMakerException()
        {
            _fake.Override(_ => true, _ => FakeFileMaker.Status(HttpStatusCode.OK, "<html>Please sign in</html>"));
            var e = Assert.ThrowsAsync<FileMakerException>(() => _connection.ReadPageAsync(CustomerUrl))!;
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.Unknown));
            Assert.That(e.InnerException, Is.InstanceOf<System.Text.Json.JsonException>());
        }

        [TestCase("https://fms.example.com:99999/fmi/odata/v4/Sales/Customer")]
        [TestCase("http://[::1")]
        public void 壊れたnextLinkはFileMakerException(string link)
        {
            _fake.Override(_ => true, _ => FakeFileMaker.Status(HttpStatusCode.OK,
                new System.Text.Json.Nodes.JsonObject { ["value"] = new System.Text.Json.Nodes.JsonArray(), ["@odata.nextLink"] = link }.ToJsonString()));
            var e = Assert.ThrowsAsync<FileMakerException>(() => _connection.ReadPageAsync(CustomerUrl))!;
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.Unknown));
        }

        // ---------------------------------------------------------------- 通信の失敗のメッセージ

        [Test]
        public void 通信の失敗のメッセージにホスト名を入れない()
        {
            var inner = new HttpRequestException("No such host is known. (fms.example.com:443)");
            _fake.Throw(_ => true, () => inner, 4);
            var e = Assert.ThrowsAsync<FileMakerException>(() => _connection.ReadPageAsync(CustomerUrl))!;
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.ServiceUnavailable));
            Assert.That(e.Message, Is.EqualTo("Could not reach FileMaker Server (network error or timeout)."));
            Assert.That(e.InnerException, Is.SameAs(inner));
        }

        [Test]
        public void タイムアウトのメッセージにもホスト名を入れない()
        {
            _fake.Throw(_ => true, () => new TaskCanceledException("The request to https://fms.example.com/ was canceled due to the configured HttpClient.Timeout of 100 seconds elapsing."), 4);
            var e = Assert.ThrowsAsync<FileMakerException>(() => _connection.ReadPageAsync(CustomerUrl))!;
            Assert.That(e.Message, Does.Not.Contain("fms.example.com"));
            Assert.That(e.InnerException, Is.InstanceOf<TaskCanceledException>());

            _fake.Throw(_ => true, () => new TaskCanceledException("timeout at fms.example.com"));
            var write = Assert.ThrowsAsync<FileMakerException>(() => _connection.DeleteAsync("Customer", "'C1'"))!;
            Assert.That(write.Kind, Is.EqualTo(FileMakerErrorKind.WriteResultUnknown));
            Assert.That(write.Message, Does.Not.Contain("fms.example.com"));
        }

        /// <summary>localhost の空いているポートで待つ HTTP サーバー (受けた要求を "メソッド パス" で記録する)。</summary>
        sealed class LoopbackServer : IDisposable
        {
            readonly HttpListener _listener = new();
            readonly Task _loop;

            public string Url { get; }
            public List<string> Requests { get; } = new();
            public Action<HttpListenerContext> Respond { get; set; } = c => c.Response.StatusCode = 404;

            public LoopbackServer()
            {
                var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
                probe.Start();
                var port = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
                Url = $"http://localhost:{port}/";
                _listener.Prefixes.Add(Url);
                _listener.Start();
                _loop = Task.Run(async () =>
                {
                    while (_listener.IsListening)
                    {
                        HttpListenerContext context;
                        try { context = await _listener.GetContextAsync(); }
                        catch { return; }
                        lock (Requests) Requests.Add(context.Request.HttpMethod + " " + context.Request.RawUrl);
                        Respond(context);
                        context.Response.Close();
                    }
                });
            }

            public void Dispose()
            {
                _listener.Stop();
                _listener.Close();
            }
        }
    }
}
