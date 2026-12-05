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

        // ---------------------------------------------------------------- タイムアウトの上限

        [Test]
        public void TimeoutSecondsは2147483まで()
        {
            var settings = TestConnections.CreateSettings(e => e.TimeoutSeconds = 2147483);
            Assert.DoesNotThrow(() => settings.Validate());
            Assert.DoesNotThrow(() => new FileMakerConnection(settings));
        }

        [TestCase(2147484)]
        [TestCase(int.MaxValue)]
        public void TimeoutSecondsが大きすぎればエラー(int seconds)
        {
            var settings = TestConnections.CreateSettings(e => e.TimeoutSeconds = seconds);
            var e = Assert.Throws<FileMakerException>(() => settings.Validate())!;
            Assert.That(e.Message, Does.Contain("TimeoutSeconds must be 2147483 or less."));
            //接続も作らない (HttpClient の ArgumentOutOfRangeException にしない)
            Assert.Throws<FileMakerException>(() => new FileMakerConnection(settings));
        }

        [Test]
        public void FromDataSourcesでもTimeoutSecondsが大きすぎればコネクターの例外()
        {
            var source = new DataSource
            {
                Name = "FM",
                DataSourceType = DataSourceType.Connector,
                ConnectionString = $"Provider=FileMaker;Host=https://fms.example.com;Database=Timeout{Guid.NewGuid():N};User=u;Password=p;TimeoutSeconds=2147484",
            };
            var e = Assert.Throws<FileMakerException>(() => FileMakerConnection.FromDataSources(new[] { source }))!;
            Assert.That(e.Message, Is.EqualTo("FileMaker data source 'FM': TimeoutSeconds must be 2147483 or less."));
        }

        // ---------------------------------------------------------------- 証明書の拇印 (CertificateThumbprint)

        const string Sha1 = "A1B2C3D4E5F60718293A4B5C6D7E8F9012345678";
        const string Sha256 = "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";

        [Test]
        public void 拇印を接続文字列から読む()
        {
            var settings = FileMakerConnectionSettings.FromDataSource(Source(
                $"Provider=FileMaker;Host=https://fms.example.com;Database=Sales;User=u;Password=p;CertificateThumbprint={Sha1}"))!;
            Assert.That(settings.CertificateThumbprint, Is.EqualTo(Sha1));
            Assert.DoesNotThrow(() => settings.Validate());
        }

        [Test]
        public void 拇印を省略すると空()
        {
            var settings = FileMakerConnectionSettings.FromDataSource(Source("Provider=FileMaker;Host=https://fms.example.com;Database=Sales;User=u;Password=p"))!;
            Assert.That(settings.CertificateThumbprint, Is.Empty);
            Assert.DoesNotThrow(() => settings.Validate());
        }

        [Test]
        public void コロン区切りと空白を含む拇印も接続文字列から読める()
        {
            //: と空白を含む値は ' で囲まなくても読める (; と = が無いので)
            var settings = FileMakerConnectionSettings.FromDataSource(Source(
                "Provider=FileMaker;Host=https://fms.example.com;Database=Sales;User=u;Password=p;CertificateThumbprint=a1:b2:c3:d4 e5:f6:07:18:29:3a:4b:5c:6d:7e:8f:90:12:34:56:78"))!;
            Assert.That(settings.CertificateThumbprint, Is.EqualTo("a1:b2:c3:d4 e5:f6:07:18:29:3a:4b:5c:6d:7e:8f:90:12:34:56:78"));
            Assert.DoesNotThrow(() => settings.Validate());
        }

        [TestCase(Sha1)]
        [TestCase(Sha256)]
        [TestCase("a1b2c3d4e5f60718293a4b5c6d7e8f9012345678")]
        [TestCase("A1:B2:C3:D4:E5:F6:07:18:29:3A:4B:5C:6D:7E:8F:90:12:34:56:78")]
        [TestCase("A1 B2 C3 D4 E5 F6 07 18 29 3A 4B 5C 6D 7E 8F 90 12 34 56 78")]
        [TestCase(" A1B2C3D4E5F60718293A4B5C6D7E8F9012345678 ")]
        [TestCase("")]
        [TestCase("   ")]
        public void 正しい拇印と空は通る(string thumbprint)
            => Assert.DoesNotThrow(() => TestConnections.CreateSettings(e => e.CertificateThumbprint = thumbprint).Validate());

        [TestCase("A1B2C3D4E5F60718293A4B5C6D7E8F901234567")]           //39 桁
        [TestCase("A1B2C3D4E5F60718293A4B5C6D7E8F90123456780")]         //41 桁
        [TestCase("0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDE")] //63 桁
        [TestCase("A1B2C3D4E5F60718293A4B5C6D7E8F901234567G")]           //16 進でない文字 (40 桁)
        [TestCase("A1B2C3D4-E5F60718293A4B5C6D7E8F9012345678")]          //: と空白のほかの区切り
        [TestCase(":::")]
        public void 拇印の桁数と文字が正しくなければエラー(string thumbprint)
        {
            var settings = TestConnections.CreateSettings(e => e.CertificateThumbprint = thumbprint);
            var e = Assert.Throws<FileMakerException>(() => settings.Validate())!;
            Assert.That(e.Message, Does.Contain("CertificateThumbprint"));
            Assert.That(e.Message, Does.Contain("SHA-256 (64 hex digits) or SHA-1 (40 hex digits)"));
            //接続も作らない
            Assert.Throws<FileMakerException>(() => new FileMakerConnection(settings));
        }

        [Test]
        public void 拇印が違えば別の接続()
        {
            var a = TestConnections.CreateSettings(e => e.CertificateThumbprint = Sha1);
            var b = TestConnections.CreateSettings(e => e.CertificateThumbprint = "A1B2C3D4E5F60718293A4B5C6D7E8F9012345679");
            var none = TestConnections.CreateSettings();
            Assert.That(a.GetIdentityKey(), Is.Not.EqualTo(b.GetIdentityKey()));
            Assert.That(a.GetIdentityKey(), Is.Not.EqualTo(none.GetIdentityKey()));
        }

        [TestCase("a1b2c3d4e5f60718293a4b5c6d7e8f9012345678")]
        [TestCase("A1:B2:C3:D4:E5:F6:07:18:29:3A:4B:5C:6D:7E:8F:90:12:34:56:78")]
        [TestCase("a1 b2 c3 d4 e5 f6 07 18 29 3a 4b 5c 6d 7e 8f 90 12 34 56 78")]
        public void 書き方が違っても同じ拇印なら同じ接続(string thumbprint)
        {
            var a = TestConnections.CreateSettings(e => e.CertificateThumbprint = Sha1);
            var b = TestConnections.CreateSettings(e => e.CertificateThumbprint = thumbprint);
            Assert.That(b.GetIdentityKey(), Is.EqualTo(a.GetIdentityKey()));
        }

        [Test]
        public void FromDataSourcesは拇印が違えば別の接続を返し同じ拇印なら同じ接続を返す()
        {
            static DataSource Fm(string name, string thumbprint) => new()
            {
                Name = name,
                DataSourceType = DataSourceType.Connector,
                ConnectionString = $"Provider=FileMaker;Host=https://fms.example.com;Database=CertTest{Guid.NewGuid():N};User=u;Password=p;CertificateThumbprint='{thumbprint}'",
            };
            var first = Fm("FM", Sha1);
            var sameWritten = new DataSource { Name = "FM", DataSourceType = DataSourceType.Connector, ConnectionString = first.ConnectionString.Replace(Sha1, "a1:b2:c3:d4:e5:f6:07:18:29:3a:4b:5c:6d:7e:8f:90:12:34:56:78") };
            var other = new DataSource { Name = "FM", DataSourceType = DataSourceType.Connector, ConnectionString = first.ConnectionString.Replace(Sha1, Sha256) };
            var connections = FileMakerConnection.FromDataSources(new[] { first, sameWritten, other });
            Assert.That(connections, Has.Count.EqualTo(3));
            Assert.That(connections[1], Is.SameAs(connections[0]));
            Assert.That(connections[2], Is.Not.SameAs(connections[0]));
        }
    }
}
