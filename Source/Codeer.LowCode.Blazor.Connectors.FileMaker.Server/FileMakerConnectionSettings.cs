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
            };
        }

        internal void Validate()
        {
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
        }

        //同じ接続先・同じアカウントなら同じ接続 (定義のキャッシュ) を使う。パスワードは変えたら別の接続になるように含める
        internal string GetIdentityKey()
            => string.Join("\n", Name, Host, Database, User, Password, MaxRows, TimeoutSeconds);
    }
}
