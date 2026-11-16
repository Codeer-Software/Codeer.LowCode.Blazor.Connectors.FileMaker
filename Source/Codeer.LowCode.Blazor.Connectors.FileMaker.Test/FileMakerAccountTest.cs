using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using System.Net;
using System.Text;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>利用者の FileMaker のアカウントでのログインの確認 (VerifyAccountAsync)。</summary>
    public class FileMakerAccountTest
    {
        const string UserPassword = "user-secret-pw";

        FakeFileMaker _fake = null!;
        FileMakerConnection _connection = null!;
        List<TimeSpan> _delays = null!;

        [SetUp]
        public void SetUp()
        {
            _fake = new FakeFileMaker();
            _delays = new();
            _connection = TestConnections.Create(_fake, _delays);
        }

        [TearDown]
        public void TearDown() => _fake.Dispose();

        static string Basic(string user, string password) => "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + password));

        static bool IsRoot(RecordedRequest e) => e.Path == FakeFileMaker.DatabasePath;
        static bool IsScript(RecordedRequest e) => e.Resource.StartsWith("Script.");

        static HttpResponseMessage Ok() => FakeFileMaker.Status(HttpStatusCode.OK, """{"value":[{"name":"Customer","kind":"EntitySet","url":"Customer"}]}""");

        static HttpResponseMessage Identity(string result)
            => FakeFileMaker.Status(HttpStatusCode.OK, new System.Text.Json.Nodes.JsonObject { ["scriptResult"] = new System.Text.Json.Nodes.JsonObject { ["code"] = 0, ["resultParameter"] = result } }.ToJsonString());

        [Test]
        public async Task 利用者のアカウントでファイルのURLへGETを1回送る()
        {
            _fake.Override(IsRoot, _ => Ok());
            var result = await _connection.VerifyAccountAsync("taro.yamada@example.com", UserPassword);

            Assert.That(result.Status, Is.EqualTo(FileMakerAccountStatus.Succeeded));
            Assert.That(result.Succeeded, Is.True);
            Assert.That(result.AccountName, Is.EqualTo("taro.yamada@example.com"));
            Assert.That(result.PrivilegeSetName, Is.Null);
            Assert.That(result.Message, Is.Empty);

            var request = _fake.Requests.Single();
            Assert.That(request.Method, Is.EqualTo(HttpMethod.Get));
            Assert.That(request.Url, Is.EqualTo(FakeFileMaker.DatabaseUrl));
            Assert.That(request.Header("Authorization"), Is.EqualTo(Basic("taro.yamada@example.com", UserPassword)));
            Assert.That(request.Header("Cookie"), Is.Null);
        }

        [TestCase(HttpStatusCode.Unauthorized)]
        [TestCase(HttpStatusCode.Forbidden)]
        public async Task 拒否されたらInvalidCredentials(HttpStatusCode status)
        {
            _fake.Override(IsRoot, _ => FakeFileMaker.Error(status, "212", "Invalid user account and/or password"));
            var result = await _connection.VerifyAccountAsync("taro", UserPassword);

            Assert.That(result.Status, Is.EqualTo(FileMakerAccountStatus.InvalidCredentials));
            Assert.That(result.Succeeded, Is.False);
            Assert.That(result.AccountName, Is.Empty);
            Assert.That(result.Message, Does.Not.Contain(UserPassword));
        }

        [TestCase("", UserPassword)]
        [TestCase("taro", "")]
        [TestCase("ta:ro", UserPassword)]
        public async Task 空やコロンを含むアカウントは送らない(string account, string password)
        {
            var result = await _connection.VerifyAccountAsync(account, password);
            Assert.That(result.Status, Is.EqualTo(FileMakerAccountStatus.InvalidCredentials));
            Assert.That(_fake.Requests, Is.Empty);
        }

        [Test]
        public async Task 一時的な失敗でもやり直さずFailed()
        {
            _fake.Override(IsRoot, _ => FakeFileMaker.Error(HttpStatusCode.ServiceUnavailable, "-1", "busy"));
            var result = await _connection.VerifyAccountAsync("taro", UserPassword);
            Assert.That(result.Status, Is.EqualTo(FileMakerAccountStatus.Failed));
            Assert.That(_fake.Requests, Has.Count.EqualTo(1));
            Assert.That(_delays, Is.Empty);

            _fake.Throw(IsRoot, () => new HttpRequestException("connection refused (fms.internal.example)"));
            result = await _connection.VerifyAccountAsync("taro", UserPassword);
            Assert.That(result.Status, Is.EqualTo(FileMakerAccountStatus.Failed));
            Assert.That(result.Message, Does.Not.Contain("fms.internal.example").And.Not.Contain(UserPassword));
            Assert.That(_fake.Requests, Has.Count.EqualTo(2));
        }

        [Test]
        public async Task ファイルが無ければFailed()
        {
            _fake.Override(IsRoot, _ => FakeFileMaker.Error(HttpStatusCode.NotFound, "802", "Unable to open file"));
            var result = await _connection.VerifyAccountAsync("taro", UserPassword);
            Assert.That(result.Status, Is.EqualTo(FileMakerAccountStatus.Failed));
        }

        [Test]
        public async Task アカウントを返すスクリプトを利用者のアカウントで呼ぶ()
        {
            _fake.Override(IsRoot, _ => Ok());
            _fake.Override(IsScript, _ => Identity("""{"accountName":"Taro Yamada","privilegeSetName":"営業"}"""));
            var result = await _connection.VerifyAccountAsync("taro", UserPassword, "CLBIdentity");

            Assert.That(result.Status, Is.EqualTo(FileMakerAccountStatus.Succeeded));
            Assert.That(result.AccountName, Is.EqualTo("Taro Yamada"));
            Assert.That(result.PrivilegeSetName, Is.EqualTo("営業"));

            Assert.That(_fake.Requests, Has.Count.EqualTo(2));
            var script = _fake.Requests[1];
            Assert.That(script.Method, Is.EqualTo(HttpMethod.Post));
            Assert.That(script.Path, Is.EqualTo(FakeFileMaker.DatabasePath + "/Script.CLBIdentity"));
            Assert.That(script.Body, Is.Empty);
            Assert.That(script.Header("Authorization"), Is.EqualTo(Basic("taro", UserPassword)));
        }

        [TestCase("not json")]
        [TestCase("""{"privilegeSetName":"営業"}""")]
        [TestCase("""{"accountName":""}""")]
        [TestCase("")]
        public async Task スクリプトの結果がアカウントの形でなければFailed(string body)
        {
            _fake.Override(IsRoot, _ => Ok());
            _fake.Override(IsScript, _ => Identity(body));
            var result = await _connection.VerifyAccountAsync("taro", UserPassword, "CLBIdentity");
            Assert.That(result.Status, Is.EqualTo(FileMakerAccountStatus.Failed));
            Assert.That(result.Message, Does.Contain("CLBIdentity"));
        }

        [Test]
        public async Task スクリプトのエラーや拒否はFailed()
        {
            _fake.Override(IsRoot, _ => Ok(), 2);
            _fake.Override(IsScript, _ => FakeFileMaker.Status(HttpStatusCode.OK, """{"scriptResult":{"code":5}}"""));
            var result = await _connection.VerifyAccountAsync("taro", UserPassword, "CLBIdentity");
            Assert.That(result.Status, Is.EqualTo(FileMakerAccountStatus.Failed));
            Assert.That(result.Message, Does.Contain("error 5"));

            _fake.Override(IsScript, _ => FakeFileMaker.Error(HttpStatusCode.Forbidden, "9", "Insufficient privileges"));
            result = await _connection.VerifyAccountAsync("taro", UserPassword, "CLBIdentity");
            Assert.That(result.Status, Is.EqualTo(FileMakerAccountStatus.Failed));
        }

        [Test]
        public async Task 連携用の接続を汚さない()
        {
            _fake.Override(IsRoot, _ => Ok());
            await _connection.VerifyAccountAsync("taro", UserPassword);
            //続く読み出しは連携用のアカウント
            await _connection.GetTableDefinitionsAsync();
            Assert.That(_fake.Requests.Last().IsMetadata, Is.True);
            Assert.That(_fake.Requests.Last().Header("Authorization"), Is.EqualTo(Basic("clb_api", "test-password")));
            Assert.That(_connection.Settings.User, Is.EqualTo("clb_api"));
            Assert.That(_connection.Settings.Password, Is.EqualTo("test-password"));
        }

        [Test]
        public async Task 結果の文字にパスワードが入らない()
        {
            _fake.Override(IsRoot, _ => Ok());
            _fake.Override(IsScript, _ => FakeFileMaker.Status(HttpStatusCode.OK, "{}"));
            var result = await _connection.VerifyAccountAsync("taro", UserPassword, "CLBIdentity");
            Assert.That(result.Status, Is.EqualTo(FileMakerAccountStatus.Failed));
            Assert.That(result.Message + result.AccountName + result.ToString(), Does.Not.Contain(UserPassword));
        }
    }
}
