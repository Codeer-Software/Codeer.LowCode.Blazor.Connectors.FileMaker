using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using FileMaker.Mock;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>
    /// 接続文字列の CertificateThumbprint (自己署名の証明書の FileMaker Server 向け) の TLS の動き。
    /// テストの中で自己署名の証明書を作り、モックを https の Kestrel (実ソケット。TestServer は TLS を通らない) で立てて、製品の既定の送信 (テスト用のハンドラを渡さない) でつなぐ。
    /// OS の信頼ストアは変えない (作った証明書は OS の検証に通らない)。
    /// </summary>
    [NonParallelizable]
    public class CertificateThumbprintTest
    {
        X509Certificate2 _certificate = null!;
        X509Certificate2 _other = null!;
        WebApplication _app = null!;
        MockFileMaker _mock = null!;
        string _host = string.Empty;
        int _requests;

        static X509Certificate2 CreateSelfSigned(string subject)
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest($"CN={subject}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var san = new SubjectAlternativeNameBuilder();
            san.AddDnsName("localhost");
            san.AddIpAddress(IPAddress.Loopback);
            request.CertificateExtensions.Add(san.Build());
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
            using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
            //Windows の SslStream は一時的な鍵の証明書を使えないので、PFX にして読み直す
            return new X509Certificate2(created.Export(X509ContentType.Pfx), (string?)null, X509KeyStorageFlags.Exportable);
        }

        [OneTimeSetUp]
        public async Task Start()
        {
            _certificate = CreateSelfSigned("CLB FileMaker Test Self Signed");
            _other = CreateSelfSigned("CLB FileMaker Test Other");
            _mock = MockFileMaker.FromFile(MockHarness.DataPath);

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(_certificate)));
            _app = builder.Build();
            //TLS を通った要求だけが数えられる (証明書で止まった接続は 1 つも届かない = パスワードは送られていない)
            _app.Use(async (context, next) =>
            {
                Interlocked.Increment(ref _requests);
                await next();
            });
            _app.MapMockFileMaker(_mock);
            await _app.StartAsync();
            var address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            _host = "https://127.0.0.1:" + new Uri(address).Port;
        }

        [OneTimeTearDown]
        public async Task Stop()
        {
            if (_app != null)
            {
                await _app.StopAsync();
                await _app.DisposeAsync();
            }
            _mock?.Dispose();
            _certificate?.Dispose();
            _other?.Dispose();
        }

        [SetUp]
        public void ResetCount() => Interlocked.Exchange(ref _requests, 0);

        //製品の既定の送信 (CertificateThumbprint を見るもの) の接続。読み出しのやり直しは待たない
        FileMakerConnection Connect(string thumbprint)
        {
            var settings = new FileMakerConnectionSettings
            {
                Name = TestConnections.DataSourceName,
                Host = _host,
                Database = _mock.Database,
                User = _mock.User,
                Password = _mock.Password,
                TimeoutSeconds = 30,
                CertificateThumbprint = thumbprint,
            };
            return new FileMakerConnection(settings) { Delay = _ => Task.CompletedTask };
        }

        string Sha256Of(X509Certificate2 certificate) => certificate.GetCertHashString(HashAlgorithmName.SHA256);
        string Sha1Of(X509Certificate2 certificate) => certificate.GetCertHashString(HashAlgorithmName.SHA1);

        static string WithColons(string hex) => string.Join(":", Enumerable.Range(0, hex.Length / 2).Select(i => hex.Substring(i * 2, 2))).ToLowerInvariant();

        static string ChangeOneDigit(string hex) => (hex[0] == '0' ? '1' : '0') + hex[1..];

        static void AssertCertificateRejected(FileMakerException e)
        {
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.ServiceUnavailable));
            Assert.That(e.Message, Is.EqualTo("Could not establish a TLS connection to FileMaker Server, so nothing was sent. Usually the server certificate is not trusted: install a certificate trusted by this machine on FileMaker Server, or set CertificateThumbprint in the connection string to the thumbprint of its certificate."));
            //原因は TLS の証明書の検証 (InnerException にだけ残る)
            Assert.That(e.InnerException, Is.InstanceOf<HttpRequestException>());
            Assert.That(e.InnerException!.InnerException, Is.InstanceOf<AuthenticationException>());
        }

        [Test]
        public void 拇印なしでは自己署名の証明書につながらない()
        {
            var e = Assert.ThrowsAsync<FileMakerException>(() => Connect(string.Empty).GetTableDefinitionsAsync())!;
            AssertCertificateRejected(e);
            Assert.That(_requests, Is.EqualTo(0));
        }

        [Test]
        public async Task 正しいSHA256の拇印ならつながる()
        {
            var tables = await Connect(Sha256Of(_certificate)).GetTableDefinitionsAsync();
            Assert.That(tables.Select(e => e.Name), Does.Contain("Customers"));
        }

        [Test]
        public async Task 正しいSHA1の拇印ならつながる()
        {
            var tables = await Connect(Sha1Of(_certificate)).GetTableDefinitionsAsync();
            Assert.That(tables.Select(e => e.Name), Does.Contain("Customers"));
        }

        [Test]
        public async Task コロン区切りの小文字の拇印でもつながる()
        {
            var tables = await Connect(WithColons(Sha256Of(_certificate))).GetTableDefinitionsAsync();
            Assert.That(tables.Select(e => e.Name), Does.Contain("Customers"));
        }

        [Test]
        public void 一文字違う拇印ではつながらない()
        {
            var sha256 = Assert.ThrowsAsync<FileMakerException>(() => Connect(ChangeOneDigit(Sha256Of(_certificate))).GetTableDefinitionsAsync())!;
            AssertCertificateRejected(sha256);
            var sha1 = Assert.ThrowsAsync<FileMakerException>(() => Connect(ChangeOneDigit(Sha1Of(_certificate))).GetTableDefinitionsAsync())!;
            AssertCertificateRejected(sha1);
            Assert.That(_requests, Is.EqualTo(0));
        }

        [Test]
        public void 別の証明書の拇印ではつながらない()
        {
            var e = Assert.ThrowsAsync<FileMakerException>(() => Connect(Sha256Of(_other)).GetTableDefinitionsAsync())!;
            AssertCertificateRejected(e);
            Assert.That(_requests, Is.EqualTo(0));
        }

        [Test]
        public void 本文のある書き込みは拇印が違えばTLSで止まり送られていないと伝える()
        {
            var e = Assert.ThrowsAsync<FileMakerException>(() => Connect(ChangeOneDigit(Sha256Of(_certificate))).CreateAsync("Customers", "{}"u8.ToArray()))!;
            AssertCertificateRejected(e);
            Assert.That(_requests, Is.EqualTo(0));
        }

        [Test]
        public void 本文の無い書き込みは拇印が違えばTLSで止まるが結果不明()
        {
            //本文の無い要求は送った後の切断を .NET が自動で送り直すことがあり、送られていないと言い切れない
            var e = Assert.ThrowsAsync<FileMakerException>(() => Connect(ChangeOneDigit(Sha256Of(_certificate))).DeleteAsync("Customers", "'C1'"))!;
            Assert.That(e.Kind, Is.EqualTo(FileMakerErrorKind.WriteResultUnknown));
            Assert.That(e.InnerException!.InnerException, Is.InstanceOf<AuthenticationException>());
            Assert.That(_requests, Is.EqualTo(0));
        }

        // ---------------------------------------------------------------- 利用者のアカウントの確認 (別の HttpClient) も同じ

        [Test]
        public async Task アカウントの確認_拇印なしでは失敗しパスワードは送られない()
        {
            var result = await Connect(string.Empty).VerifyAccountAsync("taro.yamada@example.com", "taro-password", "CLBIdentity");
            Assert.That(result.Status, Is.EqualTo(FileMakerAccountStatus.Failed));
            Assert.That(result.Message, Is.EqualTo("Could not check the account with FileMaker: Could not establish a TLS connection to FileMaker Server, so nothing was sent. Usually the server certificate is not trusted: install a certificate trusted by this machine on FileMaker Server, or set CertificateThumbprint in the connection string to the thumbprint of its certificate."));
            Assert.That(_requests, Is.EqualTo(0));
        }

        [TestCase("SHA256")]
        [TestCase("SHA1")]
        public async Task アカウントの確認_正しい拇印なら通る(string algorithm)
        {
            var thumbprint = algorithm == "SHA256" ? Sha256Of(_certificate) : Sha1Of(_certificate);
            var result = await Connect(thumbprint).VerifyAccountAsync("taro.yamada@example.com", "taro-password", "CLBIdentity");
            Assert.That(result.Status, Is.EqualTo(FileMakerAccountStatus.Succeeded), result.Message);
            Assert.That(result.AccountName, Is.EqualTo("taro.yamada@example.com"));
        }

        [Test]
        public async Task アカウントの確認_違う拇印では失敗しパスワードは送られない()
        {
            var result = await Connect(ChangeOneDigit(Sha256Of(_certificate))).VerifyAccountAsync("taro.yamada@example.com", "taro-password", "CLBIdentity");
            Assert.That(result.Status, Is.EqualTo(FileMakerAccountStatus.Failed));
            Assert.That(_requests, Is.EqualTo(0));
        }
    }
}
