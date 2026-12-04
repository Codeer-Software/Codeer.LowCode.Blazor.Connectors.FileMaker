using FileMaker.Mock;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Net.Sockets;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.DesignerTest.Harness
{
    /// <summary>
    /// FileMaker のモックを Kestrel で 127.0.0.1 の空きポート (http) に立てる。デザイナは別プロセスなので実ポートで待ち受ける。
    /// 受けた HTTP 要求を数える。同じポートで止めて立て直せる (デザイナの設定の Host を変えずに済む)。
    /// </summary>
    public sealed class MockServer : IAsyncDisposable
    {
        WebApplication? _app;
        MockFileMaker? _mock;
        int _requestCount;

        public int Port { get; }
        public string Host => $"http://127.0.0.1:{Port}";
        public int RequestCount => Volatile.Read(ref _requestCount);
        public bool IsRunning => _app != null;

        /// <summary>モックのデータベース・アカウント (付いている mock-data.json の値。架空のもの)。</summary>
        public string Database => _mock?.Database ?? "Sales";
        public string User => _mock?.User ?? "mock_user";
        public string Password => _mock?.Password ?? "mock-password";

        /// <summary>動いているモック (表の名前などを期待値に使う)。</summary>
        public MockFileMaker Mock => _mock ?? throw new InvalidOperationException("The mock is not running.");

        MockServer(int port) => Port = port;

        /// <summary>付いている mock-data.json。</summary>
        public static string DefaultDataPath => Path.Combine(AppContext.BaseDirectory, "mock-data.json");

        public static async Task<MockServer> StartAsync()
        {
            var server = new MockServer(GetFreePort());
            await server.RestartAsync();
            return server;
        }

        /// <summary>このモックへの接続文字列。<paramref name="password"/> を渡すとそのパスワードにする (誤ったパスワードの確認)。</summary>
        public string ConnectionString(string? password = null)
            => $"Provider=FileMaker;Host={Host};Database={Database};User={User};Password={password ?? Password}";

        /// <summary>止めてから、同じポートで立て直す (データは初期に戻る)。要求の数は 0 に戻す。</summary>
        public async Task RestartAsync()
        {
            await StopAsync();
            _mock = MockFileMaker.FromFile(DefaultDataPath);
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseUrls(Host);
            //モックの Program.cs と同じ (オブジェクトフィールドの Content-Disposition を UTF-8 のバイトのまま書く)
            builder.WebHost.ConfigureKestrel(o => o.ResponseHeaderEncodingSelector = _ => System.Text.Encoding.Latin1);
            builder.Logging.ClearProviders();
            var app = builder.Build();
            app.Use(async (context, next) =>
            {
                Interlocked.Increment(ref _requestCount);
                await next();
            });
            app.MapMockFileMaker(_mock);
            Interlocked.Exchange(ref _requestCount, 0);
            await app.StartAsync();
            _app = app;
        }

        /// <summary>止める (同じポートには何も待ち受けない = 接続が拒否される)。</summary>
        public async Task StopAsync()
        {
            if (_app != null)
            {
                await _app.StopAsync();
                await _app.DisposeAsync();
                _app = null;
            }
            _mock?.Dispose();
            _mock = null;
        }

        public async ValueTask DisposeAsync() => await StopAsync();

        static int GetFreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                return ((IPEndPoint)listener.LocalEndpoint).Port;
            }
            finally
            {
                listener.Stop();
            }
        }
    }
}
