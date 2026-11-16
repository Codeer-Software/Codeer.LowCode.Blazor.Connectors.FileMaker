using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.SystemSettings;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    public class FileMakerConnectionSettingsTest
    {
        static DataSource Source(string connectionString) => new() { Name = "FM", ConnectionString = connectionString };

        [Test]
        public void 接続文字列を読む()
        {
            var settings = FileMakerConnectionSettings.FromDataSource(Source(
                "Provider=filemaker;Host=https://fms.example.com/;Database=Sales Data;User=clb_api;Password='p;w=d';MaxRows=500;TimeoutSeconds=30"))!;
            Assert.That(settings.Name, Is.EqualTo("FM"));
            Assert.That(settings.Host, Is.EqualTo("https://fms.example.com"));
            Assert.That(settings.Database, Is.EqualTo("Sales Data"));
            Assert.That(settings.User, Is.EqualTo("clb_api"));
            Assert.That(settings.Password, Is.EqualTo("p;w=d"));
            Assert.That(settings.MaxRows, Is.EqualTo(500));
            Assert.That(settings.TimeoutSeconds, Is.EqualTo(30));
            Assert.That(settings.ODataUrl, Is.EqualTo("https://fms.example.com/fmi/odata/v4/Sales%20Data"));
        }

        [Test]
        public void 省略と不正な数値は既定値()
        {
            var settings = FileMakerConnectionSettings.FromDataSource(Source(
                "Provider=FileMaker;Host=https://fms.example.com;Database=Sales;User=u;Password=p;MaxRows=abc;TimeoutSeconds=-1"))!;
            Assert.That(settings.MaxRows, Is.EqualTo(10000));
            Assert.That(settings.TimeoutSeconds, Is.EqualTo(100));
        }

        [TestCase("Data Source=a.db")]
        [TestCase("Provider=NetSuite;Host=https://fms.example.com")]
        [TestCase("")]
        [TestCase("Provider=FileMaker;Host='unterminated")]
        public void FileMaker用でなければnull(string connectionString)
            => Assert.That(FileMakerConnectionSettings.FromDataSource(Source(connectionString)), Is.Null);

        [Test]
        public void 正しい設定は通る()
        {
            Assert.DoesNotThrow(() => TestConnections.CreateSettings().Validate());
            Assert.DoesNotThrow(() => TestConnections.CreateSettings(e => e.Host = "http://localhost:5100").Validate());
            Assert.DoesNotThrow(() => TestConnections.CreateSettings(e => e.Host = "http://127.0.0.1:5100").Validate());
        }

        [TestCase("Host", "")]
        [TestCase("Database", " ")]
        [TestCase("User", "")]
        [TestCase("Password", "")]
        public void 必須の項目(string property, string value)
        {
            var settings = TestConnections.CreateSettings(e => typeof(FileMakerConnectionSettings).GetProperty(property)!.SetValue(e, value));
            var e = Assert.Throws<FileMakerException>(() => settings.Validate())!;
            Assert.That(e.Message, Does.Contain(property + " is required"));
        }

        [TestCase("http://fms.example.com")]
        [TestCase("ftp://fms.example.com")]
        [TestCase("fms.example.com")]
        [TestCase("https://fms.example.com?x=1")]
        [TestCase("https://fms.example.com#a")]
        public void Hostはhttpsだけ(string host)
        {
            var settings = TestConnections.CreateSettings(e => e.Host = host);
            Assert.Throws<FileMakerException>(() => settings.Validate());
        }

        [Test]
        public void 接続は設定を確かめる()
            => Assert.Throws<FileMakerException>(() => new FileMakerConnection(TestConnections.CreateSettings(e => e.Host = "http://fms.example.com")));
    }
}
