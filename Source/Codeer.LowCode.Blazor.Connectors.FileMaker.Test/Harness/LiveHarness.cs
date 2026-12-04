using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DesignLogic;
using System.Net.Security;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness
{
    /// <summary>
    /// 実物の FileMaker Server に対するテスト (Live*Test) の共通の道具。接続先は環境変数で渡す (値はコードに書かない):
    /// CLB_FILEMAKER_TEST_PASSWORD (必須。プロセスかユーザーの環境変数)、CLB_FILEMAKER_TEST_HOST (既定 https://localhost)、
    /// CLB_FILEMAKER_TEST_DATABASE / CLB_FILEMAKER_TEST_TABLE (既定 CLBFileMakerTest)、CLB_FILEMAKER_TEST_USER (既定 clb_test)、
    /// CLB_FILEMAKER_TEST_FIELD (既定 Name)、CLB_FILEMAKER_TEST_THUMBPRINT (自己署名の証明書をこの拇印に限って信頼する)。
    /// </summary>
    internal static class LiveEnv
    {
        public static string? Env(string name)
        {
            var value = Environment.GetEnvironmentVariable(name);
            if (string.IsNullOrEmpty(value) && OperatingSystem.IsWindows()) value = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User);
            return string.IsNullOrEmpty(value) ? null : value;
        }

        public static string Host => Env("CLB_FILEMAKER_TEST_HOST") ?? "https://localhost";
        public static string Database => Env("CLB_FILEMAKER_TEST_DATABASE") ?? "CLBFileMakerTest";
        public static string Table => Env("CLB_FILEMAKER_TEST_TABLE") ?? "CLBFileMakerTest";
        public static string User => Env("CLB_FILEMAKER_TEST_USER") ?? "clb_test";
        public static string Field => Env("CLB_FILEMAKER_TEST_FIELD") ?? "Name";

        /// <summary>パスワード。無ければテストを飛ばす (値は表示しない)。</summary>
        public static string RequirePassword()
        {
            var password = Env("CLB_FILEMAKER_TEST_PASSWORD");
            if (password == null) Assert.Ignore("CLB_FILEMAKER_TEST_PASSWORD がない");
            return password!;
        }

        public static void Log(string text) => TestContext.Out.WriteLine(text);

        public static string Short(string text, int max = 3000) => text.Length <= max ? text : text[..max] + " …(略)";

        /// <summary>CLB_FILEMAKER_TEST_THUMBPRINT があればその証明書だけを信頼する (OS の信頼ストアは変えない)。</summary>
        public static SocketsHttpHandler CreateHandler()
        {
            var handler = new SocketsHttpHandler { AllowAutoRedirect = false };
            var thumbprint = Env("CLB_FILEMAKER_TEST_THUMBPRINT");
            if (thumbprint != null)
            {
                handler.SslOptions.RemoteCertificateValidationCallback = (_, cert, _, errors) =>
                    errors == SslPolicyErrors.None
                    || (cert != null && string.Equals(new X509Certificate2(cert).Thumbprint, thumbprint, StringComparison.OrdinalIgnoreCase));
            }
            return handler;
        }

        public static FileMakerConnectionSettings CreateSettings(string password, Action<FileMakerConnectionSettings>? edit = null)
        {
            var settings = new FileMakerConnectionSettings
            {
                Name = TestConnections.DataSourceName,
                Host = Host,
                Database = Database,
                User = User,
                Password = password,
            };
            edit?.Invoke(settings);
            return settings;
        }

        //実行時のデザインの読み込み (DesignDataFileManager) と同じ正規化。リンク先の項目 (ドット名) のフィールドを合成する (MockHarness と同じ)
        public static void AdjustDesign(DesignData d)
        {
            var adjust = typeof(DesignData).Assembly.GetType("Codeer.LowCode.Blazor.DesignLogic.ModuleDesignConsistencyLogic")!
                .GetMethod("Adjust", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public, new[] { typeof(DesignData) })!;
            adjust.Invoke(null, new object[] { d });
        }
    }

    /// <summary>本体の ModuleDataIO に渡す利用者 (固定)。</summary>
    internal sealed class LiveAuth : IAuthenticationContext
    {
        public Task<string> GetCurrentUserIdAsync() => Task.FromResult("U1");
    }

    /// <summary>
    /// 送った要求と応答を記録する (失敗の切り分け用)。Authorization ヘッダーは記録しない。
    /// </summary>
    internal sealed class RecordingHandler : DelegatingHandler
    {
        readonly object _sync = new();
        readonly List<string> _entries = new();

        public RecordingHandler(HttpMessageHandler inner) : base(inner) { }

        public List<string> Entries
        {
            get { lock (_sync) return _entries.ToList(); }
        }

        public void Clear()
        {
            lock (_sync) _entries.Clear();
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var text = new StringBuilder();
            text.Append(request.Method).Append(' ').Append(Uri.UnescapeDataString(request.RequestUri!.AbsoluteUri));
            text.Append($" (URL {request.RequestUri.AbsoluteUri.Length} 文字)");
            foreach (var header in request.Headers.Where(e => e.Key != "Authorization")) text.Append($" [{header.Key}: {string.Join(",", header.Value)}]");
            if (request.Content != null)
            {
                foreach (var header in request.Content.Headers) text.Append($" [{header.Key}: {string.Join(",", header.Value)}]");
                text.Append(" 本文=").Append(LiveEnv.Short(await request.Content.ReadAsStringAsync(cancellationToken), 600));
            }
            try
            {
                var response = await base.SendAsync(request, cancellationToken);
                text.Append(" → ").Append((int)response.StatusCode);
                //条件つきの書き込みの件数 (fmodata.affected_rows)・版 (ETag) は応答のヘッダー
                foreach (var header in response.Headers.Where(e => e.Key.StartsWith("fmodata", StringComparison.OrdinalIgnoreCase) || e.Key.Equals("ETag", StringComparison.OrdinalIgnoreCase)))
                    text.Append($" [{header.Key}: {string.Join(",", header.Value)}]");
                if (response.Content != null)
                {
                    await response.Content.LoadIntoBufferAsync();
                    var body = await response.Content.ReadAsStringAsync(cancellationToken);
                    text.Append(' ').Append(LiveEnv.Short(body, (int)response.StatusCode >= 400 ? 1000 : 300));
                }
                Add(text.ToString());
                return response;
            }
            catch (Exception e)
            {
                text.Append(" → 例外 ").Append(e.GetType().Name).Append(": ").Append(e.Message);
                Add(text.ToString());
                throw;
            }
        }

        void Add(string text)
        {
            lock (_sync) _entries.Add(text);
        }
    }
}
