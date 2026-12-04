using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.SystemSettings;
using System.Data.Common;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>
    /// 接続文字列の CertificateThumbprint を、既定の自己署名の証明書のままの実物 (https://localhost) で確かめる。
    /// 製品の公開の入口 <see cref="FileMakerConnection.FromDataSources"/> で接続を作る (テスト用のハンドラを渡さない = アプリと同じ送信)。
    /// 拇印は環境変数 CLB_FILEMAKER_TEST_THUMBPRINT (SHA-1)。SHA-256 はテストの中で証明書を受け取って計算する。
    /// 拇印が合わない接続は TLS で止まり、HTTP の要求 (Basic 認証のパスワード) は送られない (連携用のアカウントのロックにも数えられない)。
    /// </summary>
    [Explicit("専用の FileMaker Server が必要"), Category("Live"), NonParallelizable]
    public class LiveCertificateTest
    {
        string _password = string.Empty;
        string _sha1 = string.Empty;
        string _sha256 = string.Empty;

        [OneTimeSetUp]
        public async Task Start()
        {
            _password = LiveEnv.RequirePassword();
            if (!new Uri(LiveEnv.Host).IsLoopback || LiveEnv.Database != "CLBFileMakerTest") Assert.Ignore("ローカルの検証用のファイル (CLBFileMakerTest) が要る");
            var thumbprint = LiveEnv.Env("CLB_FILEMAKER_TEST_THUMBPRINT");
            if (thumbprint == null) Assert.Ignore("CLB_FILEMAKER_TEST_THUMBPRINT がない");
            _sha1 = thumbprint!;
            _sha256 = await ReadServerSha256Async(_sha1);
        }

        //サーバーの証明書を TLS の握手で受け取って SHA-256 を計算する。要求は送らない (検証で false を返して握手を止める)。
        //受け取った証明書の SHA-1 が環境変数の拇印と同じことも確かめる (別の証明書の SHA-256 を使わない)
        static async Task<string> ReadServerSha256Async(string expectedSha1)
        {
            string? sha1 = null, sha256 = null;
            var handler = new SocketsHttpHandler { AllowAutoRedirect = false };
            handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
            {
                if (certificate != null)
                {
                    using var x509 = new X509Certificate2(certificate);
                    sha1 = x509.GetCertHashString(HashAlgorithmName.SHA1);
                    sha256 = x509.GetCertHashString(HashAlgorithmName.SHA256);
                }
                return false;
            };
            using var http = new HttpClient(handler);
            try
            {
                using var response = await http.GetAsync(LiveEnv.Host.TrimEnd('/') + "/fmi/odata/v4");
                Assert.Fail("証明書を拒否したのに要求が通った");
            }
            catch (HttpRequestException)
            {
            }
            Assert.That(sha1, Is.EqualTo(expectedSha1.Replace(":", "").Replace(" ", "")).IgnoreCase, "サーバーの証明書の SHA-1 が CLB_FILEMAKER_TEST_THUMBPRINT と違う");
            return sha256!;
        }

        //アプリと同じ形のデータソース (接続文字列) から、公開の入口で接続を作る
        FileMakerConnection Connect(string? thumbprint)
        {
            var builder = new DbConnectionStringBuilder
            {
                ["Provider"] = "FileMaker",
                ["Host"] = LiveEnv.Host,
                ["Database"] = LiveEnv.Database,
                ["User"] = LiveEnv.User,
                ["Password"] = _password,
                ["TimeoutSeconds"] = "60",
            };
            if (thumbprint != null) builder["CertificateThumbprint"] = thumbprint;
            return FileMakerConnection.FromDataSources(new[] { new DataSource { Name = "LiveCertificate", DataSourceType = DataSourceType.Connector, ConnectionString = builder.ConnectionString } }).Single();
        }

        static void AssertStoppedByTls(FileMakerException e)
        {
            LiveEnv.Log($"{e.Kind}: {e.Message} / {e.InnerException?.GetType().Name}: {e.InnerException?.Message} / {e.InnerException?.InnerException?.GetType().Name}: {e.InnerException?.InnerException?.Message}");
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.ServiceUnavailable));
            Assert.That(e.InnerException?.InnerException, Is.InstanceOf<AuthenticationException>(), "TLS の証明書の検証で止まっていない");
        }

        //StatusMaster の行 (検証用のファイルに 3 件ある) を読む
        static async Task<int> ReadStatusMasterAsync(FileMakerConnection connection)
        {
            var tables = await connection.GetTableDefinitionsAsync();
            Assert.That(tables.Select(e => e.Name), Does.Contain("StatusMaster"));
            var page = await connection.ReadPageAsync(connection.Settings.ODataUrl + "/StatusMaster");
            LiveEnv.Log($"StatusMaster: {page.Rows.Count} 行");
            return page.Rows.Count;
        }

        static string ChangeOneDigit(string hex) => (hex[0] == '0' ? '1' : '0') + hex[1..];

        [Test]
        public void 拇印なしではつながらない()
        {
            var connection = Connect(null);
            connection.Delay = _ => Task.CompletedTask;
            var e = Assert.ThrowsAsync<FileMakerException>(() => connection.GetTableDefinitionsAsync())!;
            AssertStoppedByTls(e);
        }

        [Test]
        public async Task SHA1の拇印で一覧が読める()
            => Assert.That(await ReadStatusMasterAsync(Connect(_sha1)), Is.EqualTo(3));

        [Test]
        public async Task SHA256の拇印で一覧が読める()
            => Assert.That(await ReadStatusMasterAsync(Connect(_sha256)), Is.EqualTo(3));

        [Test]
        public async Task コロン区切りの小文字の拇印で一覧が読める()
        {
            var hex = _sha256.ToLowerInvariant();
            var colons = string.Join(":", Enumerable.Range(0, hex.Length / 2).Select(i => hex.Substring(i * 2, 2)));
            Assert.That(await ReadStatusMasterAsync(Connect(colons)), Is.EqualTo(3));
        }

        [TestCase("SHA1")]
        [TestCase("SHA256")]
        public void 一文字違う拇印ではTLSで止まりパスワードは送られない(string algorithm)
        {
            var connection = Connect(ChangeOneDigit(algorithm == "SHA1" ? _sha1 : _sha256));
            connection.Delay = _ => Task.CompletedTask;
            var e = Assert.ThrowsAsync<FileMakerException>(() => connection.GetTableDefinitionsAsync())!;
            AssertStoppedByTls(e);
        }

        // ---------------------------------------------------------------- 利用者のアカウントの確認 (サンプルの AccountController.LoginFileMaker と同じ呼び方)

        [TestCase("SHA1")]
        [TestCase("SHA256")]
        public async Task アカウントの確認が拇印つきで通る(string algorithm)
        {
            var password = LiveEnv.Env("CLB_FILEMAKER_TEST_SALES_PASSWORD");
            if (password == null) Assert.Ignore("CLB_FILEMAKER_TEST_SALES_PASSWORD がない");
            var result = await Connect(algorithm == "SHA1" ? _sha1 : _sha256).VerifyAccountAsync("taro.yamada@example.com", password!, "CLBIdentity");
            LiveEnv.Log($"{result.Status} / {result.AccountName} / {result.PrivilegeSetName} / {result.Message}");
            Assert.That(result.Status, Is.EqualTo(FileMakerAccountStatus.Succeeded), result.Message);
            Assert.That(result.AccountName, Is.EqualTo("taro.yamada@example.com"));
        }

        [Test]
        public async Task アカウントの確認も違う拇印ではTLSで止まる()
        {
            var password = LiveEnv.Env("CLB_FILEMAKER_TEST_SALES_PASSWORD");
            if (password == null) Assert.Ignore("CLB_FILEMAKER_TEST_SALES_PASSWORD がない");
            var result = await Connect(ChangeOneDigit(_sha256)).VerifyAccountAsync("taro.yamada@example.com", password!, "CLBIdentity");
            LiveEnv.Log($"{result.Status} / {result.Message}");
            Assert.That(result.Status, Is.EqualTo(FileMakerAccountStatus.Failed));
            Assert.That(result.Message, Does.Contain("TLS connection to FileMaker Server"));
        }
    }
}
