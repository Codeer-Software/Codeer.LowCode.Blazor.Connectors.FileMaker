using FileMaker.Mock;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;

//FileMaker Server の OData API のモック。
//  dotnet run --project Source/FileMaker.Mock [-- --urls http://localhost:5082] [--data <mock-data.json>] [--database Sales] [--user ...] [--password ...] [--max-page-size 10000]
var builder = WebApplication.CreateBuilder(args);
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
if (string.IsNullOrEmpty(builder.Configuration["urls"])) builder.WebHost.UseUrls("http://localhost:5082");
//オブジェクトフィールドの $value の Content-Disposition に、実物と同じく UTF-8 のバイトをそのまま書く (MockFileMaker.RawUtf8Header の文字を 1 文字 1 バイトで)
builder.WebHost.ConfigureKestrel(o => o.ResponseHeaderEncodingSelector = _ => System.Text.Encoding.Latin1);

var config = builder.Configuration;
var dataPath = config["data"];
dataPath = string.IsNullOrEmpty(dataPath) ? Path.Combine(AppContext.BaseDirectory, "mock-data.json") : Path.GetFullPath(dataPath);
MockFileMaker mock;
try
{
    mock = MockFileMaker.FromFile(dataPath);
}
catch (Exception e) when (e is InvalidDataException || e is JsonException || e is IOException)
{
    Console.Error.WriteLine($"データのファイルを読めません ({dataPath}): {e.Message}");
    return 1;
}
using var _ = mock;
if (!string.IsNullOrEmpty(config["database"])) mock.Database = config["database"]!;
if (!string.IsNullOrEmpty(config["user"])) mock.User = config["user"]!;
if (!string.IsNullOrEmpty(config["password"])) mock.Password = config["password"]!;
if (!string.IsNullOrEmpty(config["max-page-size"]))
{
    if (!int.TryParse(config["max-page-size"], NumberStyles.None, CultureInfo.InvariantCulture, out var max) || max < 1)
    {
        Console.Error.WriteLine("--max-page-size は 1 以上の整数にしてください。");
        return 1;
    }
    mock.MaxPageSize = max;
}

var app = builder.Build();
app.MapMockFileMaker(mock);

app.Lifetime.ApplicationStarted.Register(() =>
{
    var url = app.Urls.FirstOrDefault(e => e.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) ?? app.Urls.FirstOrDefault() ?? "http://localhost:5082";
    var uri = new UriBuilder(url);
    if (uri.Host is "0.0.0.0" or "[::]" or "::" or "+" or "*") uri.Host = "localhost";
    var host = uri.Uri.GetLeftPart(UriPartial.Authority);

    var dataSource = new Dictionary<string, string>
    {
        ["Name"] = "FileMaker",
        ["DataSourceType"] = "Connector",
        ["ConnectionString"] = $"Provider=FileMaker;Host={host};Database={mock.Database};User={mock.User};Password={mock.Password}",
    };
    var json = JsonSerializer.Serialize(dataSource, new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    Console.WriteLine();
    Console.WriteLine($"FileMaker (OData API) のモックを起動しました: {host}{MockFileMaker.BasePath}/{mock.Database}");
    Console.WriteLine("データ: " + dataPath);
    Console.WriteLine("表: " + string.Join(", ", mock.Tables.Select(e => e.Name)));
    Console.WriteLine("アプリ (appsettings.json) とデザイナの DataSources に、次のデータソースを足してください:");
    Console.WriteLine();
    Console.WriteLine(json);
    Console.WriteLine();
    Console.WriteLine("データはこのプロセスの中だけにあります。止めると初期データに戻ります。終了は Ctrl+C。");
    Console.WriteLine();
});

app.Run();
return 0;

/// <summary>テストから WebApplicationFactory などで立てるための宣言。</summary>
public partial class Program { }
