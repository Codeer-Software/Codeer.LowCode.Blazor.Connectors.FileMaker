using Codeer.LowCode.Blazor.SystemSettings;
using System.Data.Common;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Server
{
    /// <summary>
    /// FileMaker への接続 1 つ分の設定。データソース (DataSources) の ConnectionString に "Provider=FileMaker;..." の形で書く。
    /// </summary>
    public class FileMakerConnectionSettings
    {
        /// <summary>ConnectionString の Provider の値。これがあるデータソースを FileMaker として扱う。</summary>
        public const string ProviderName = "FileMaker";

        /// <summary>データソース名 (モジュールの DataSourceName)。</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>FileMaker Server の URL (例: https://fms.example.com)。</summary>
        public string Host { get; set; } = string.Empty;

        /// <summary>ファイル名 (拡張子なし)。</summary>
        public string Database { get; set; } = string.Empty;

        /// <summary>fmodata の拡張アクセス権を持つファイルアカウント。</summary>
        public string User { get; set; } = string.Empty;

        public string Password { get; set; } = string.Empty;

        /// <summary>ページングなしの読み出しで受け取る行の上限。超えたらエラーにする (黙って切り捨てない)。</summary>
        public int MaxRows { get; set; } = 10000;

        /// <summary>1 回の要求のタイムアウト (秒)。</summary>
        public int TimeoutSeconds { get; set; } = 100;

        /// <summary>
        /// 信頼するサーバー証明書の拇印 (16 進。SHA-256 = 64 桁、または SHA-1 = 40 桁。区切りの : と空白は無視)。空なら OS の検証だけ。
        /// FileMaker Server に正式な証明書を入れられない環境 (既定の自己署名の証明書のまま) で、OS の検証に通らなくても、この拇印の証明書だけは信頼する。
        /// 証明書の検証を無効にする設定ではない (拇印の違う証明書は拒否する)。証明書を入れ替えたら拇印も書き換える。
        /// </summary>
        public string CertificateThumbprint { get; set; } = string.Empty;

        /// <summary>OData API のファイルの URL ({Host}/fmi/odata/v4/{Database})。</summary>
        public string ODataUrl => $"{Host.TrimEnd('/')}/fmi/odata/v4/{Uri.EscapeDataString(Database)}";

        /// <summary>
        /// データソースが FileMaker 用 (ConnectionString が Provider=FileMaker) なら設定を読む。違えば null。
        /// </summary>
        public static FileMakerConnectionSettings? FromDataSource(DataSource dataSource)
        {
            DbConnectionStringBuilder builder;
            try
            {
                builder = new DbConnectionStringBuilder { ConnectionString = dataSource.ConnectionString };
            }
            catch (ArgumentException)
            {
                return null;
            }
            if (!builder.TryGetValue("Provider", out var provider) ||
                !string.Equals(provider?.ToString(), ProviderName, StringComparison.OrdinalIgnoreCase)) return null;

            string Get(string key) => builder.TryGetValue(key, out var v) ? v?.ToString() ?? string.Empty : string.Empty;
            int GetInt(string key, int defaultValue) => int.TryParse(Get(key), out var v) && 0 < v ? v : defaultValue;

            var defaults = new FileMakerConnectionSettings();
            return new FileMakerConnectionSettings
            {
                Name = dataSource.Name,
                Host = Get(nameof(Host)).TrimEnd('/'),
                Database = Get(nameof(Database)),
                User = Get(nameof(User)),
                Password = Get(nameof(Password)),
                MaxRows = GetInt(nameof(MaxRows), defaults.MaxRows),
                TimeoutSeconds = GetInt(nameof(TimeoutSeconds), defaults.TimeoutSeconds),
                CertificateThumbprint = Get(nameof(CertificateThumbprint)),
            };
        }

        //HttpClient のタイムアウトの上限 (int.MaxValue ミリ秒) に収まる秒数
        const int MaxTimeoutSeconds = int.MaxValue / 1000;

        internal void Validate()
        {
            if (MaxTimeoutSeconds < TimeoutSeconds) throw new FileMakerException($"FileMaker data source '{Name}': {nameof(TimeoutSeconds)} must be {MaxTimeoutSeconds} or less.");
            void Require(string value, string name)
            {
                if (string.IsNullOrWhiteSpace(value)) throw new FileMakerException($"FileMaker data source '{Name}': {name} is required.");
            }
            Require(Host, nameof(Host));
            Require(Database, nameof(Database));
            Require(User, nameof(User));
            Require(Password, nameof(Password));
            //https だけ。このマシン自身 (localhost / 127.0.0.1) で動かすモックに限り http を許す (Basic 認証のパスワードを平文で流さない)
            if (!Uri.TryCreate(Host, UriKind.Absolute, out var uri) ||
                !(uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && (uri.Host == "localhost" || uri.Host == "127.0.0.1"))))
                throw new FileMakerException($"FileMaker data source '{Name}': {nameof(Host)} must be an https URL.");
            if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
                throw new FileMakerException($"FileMaker data source '{Name}': {nameof(Host)} must not have a query or a fragment.");
            if (!string.IsNullOrWhiteSpace(CertificateThumbprint) && NormalizedThumbprint().Length is not (40 or 64))
                throw new FileMakerException($"FileMaker data source '{Name}': {nameof(CertificateThumbprint)} must be the SHA-256 (64 hex digits) or SHA-1 (40 hex digits) thumbprint of the server certificate.");
        }

        //拇印を 16 進の大文字だけにする (: と空白を除く)。16 進でない文字があれば空
        string NormalizedThumbprint()
        {
            var text = new string(CertificateThumbprint.Where(c => c != ':' && !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant();
            return text.All(Uri.IsHexDigit) ? text : string.Empty;
        }

        /// <summary>
        /// HTTP の送信の口。<see cref="CertificateThumbprint"/> があれば、OS の検証に通らない証明書でも拇印が一致するものだけ信頼する。
        /// リダイレクトには従わない (書き込みが GET に化ける・本文が別のホストへ送られるため)。接続は数分で張り直す (DNS の変更に追従する)。
        /// </summary>
        internal System.Net.Http.SocketsHttpHandler CreateHandler(bool useCookies)
        {
            var handler = new System.Net.Http.SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = useCookies, PooledConnectionLifetime = TimeSpan.FromMinutes(5) };
            if (string.IsNullOrWhiteSpace(CertificateThumbprint)) return handler;
            var expected = NormalizedThumbprint();
            handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
            {
                if (errors == System.Net.Security.SslPolicyErrors.None) return true;
                if (certificate == null) return false;
                using var x509 = new System.Security.Cryptography.X509Certificates.X509Certificate2(certificate);
                var actual = expected.Length == 64
                    ? x509.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256)
                    : x509.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA1);
                return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                    System.Text.Encoding.ASCII.GetBytes(actual.ToUpperInvariant()), System.Text.Encoding.ASCII.GetBytes(expected));
            };
            return handler;
        }

        //同じ接続先・同じアカウントなら同じ接続 (定義のキャッシュ) を使う。パスワードは変えたら別の接続になるように含める
        internal string GetIdentityKey()
            => string.Join("\n", Name, Host, Database, User, Password, MaxRows, TimeoutSeconds, NormalizedThumbprint());
    }
}
