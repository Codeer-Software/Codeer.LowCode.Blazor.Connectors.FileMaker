using Codeer.LowCode.Blazor.Aggregation;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DbAccess;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness
{
    /// <summary>
    /// 実物の検証用のファイル (CLBFileMakerTest。モックと同じ 7 表 + Attachments / Validations) を相手にする実機テストの共通の道具。
    /// 連携用のアカウントの接続 (要求と応答を記録)・コネクター・本体の ModuleDataIO (<see cref="MockHarness.CreateDesign"/> のモジュール)・
    /// 生の HTTP (OData をそのまま送る)・作った行の後片付け (作った順の逆に消す) を持つ。
    /// </summary>
    internal sealed class LiveSchema : IAsyncDisposable
    {
        readonly List<string> _created = new();

        public string Password { get; private init; } = string.Empty;
        /// <summary>実行の印 (キーの接頭辞に使う)。</summary>
        public string Run { get; private init; } = string.Empty;
        public RecordingHandler Recorder { get; private init; } = null!;
        public FileMakerConnection Connection { get; private init; } = null!;
        public FileMakerConnector Connector { get; private init; } = null!;
        public ModuleDataIO IO { get; private init; } = null!;
        public DesignData Design { get; private init; } = null!;
        public HttpClient Raw { get; private init; } = null!;
        public string DatabaseUrl { get; private init; } = string.Empty;

        /// <param name="edit">接続の設定を変えるとき (MaxRows・TimeoutSeconds など)。</param>
        /// <param name="editDesign">モジュールを足すとき。</param>
        public static LiveSchema Start(Action<FileMakerConnectionSettings>? edit = null, Action<DesignData>? editDesign = null)
        {
            var password = LiveEnv.RequirePassword();
            var settings = LiveEnv.CreateSettings(password, edit);
            if (!new Uri(settings.Host).IsLoopback || settings.Database != "CLBFileMakerTest") Assert.Ignore("ローカルの検証用のファイル (CLBFileMakerTest) が要る");
            var recorder = new RecordingHandler(LiveEnv.CreateHandler());
            var connection = new FileMakerConnection(settings, recorder);
            var connector = new FileMakerConnector(connection);
            var design = MockHarness.CreateDesign();
            editDesign?.Invoke(design);
            LiveEnv.AdjustDesign(design);
            var io = new ModuleDataIO(design, new LiveAuth(), new DbAccessor(TestConnections.DataSources) { Connectors = new[] { connector } }, null!);
            var raw = new HttpClient(LiveEnv.CreateHandler()) { BaseAddress = new Uri(settings.ODataUrl.TrimEnd('/') + "/"), Timeout = TimeSpan.FromMinutes(5) };
            raw.DefaultRequestHeaders.Authorization = Basic(settings.User, password);
            return new LiveSchema
            {
                Password = password,
                Run = Guid.NewGuid().ToString("N")[..10],
                Recorder = recorder,
                Connection = connection,
                Connector = connector,
                IO = io,
                Design = design,
                Raw = raw,
                DatabaseUrl = settings.ODataUrl,
            };
        }

        public static AuthenticationHeaderValue Basic(string user, string password)
            => new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + password)));

        /// <summary>同じファイルへの別の接続 (別の HttpClient)。</summary>
        public FileMakerConnection NewConnection(Action<FileMakerConnectionSettings>? edit = null, RecordingHandler? recorder = null, string? user = null, string? password = null, string? database = null)
        {
            var settings = LiveEnv.CreateSettings(password ?? Password, edit);
            if (user != null) settings.User = user;
            if (database != null) settings.Database = database;
            return new FileMakerConnection(settings, recorder ?? new RecordingHandler(LiveEnv.CreateHandler()));
        }

        /// <summary>記録した要求と応答をテストの出力に書いて消す。</summary>
        public void DumpRequests(string title)
        {
            LiveEnv.Log("---- " + title);
            foreach (var entry in Recorder.Entries) LiveEnv.Log(LiveEnv.Short(entry, 1500));
            Recorder.Clear();
        }

        // ---------------------------------------------------------------- 生の HTTP

        /// <summary>OData をそのまま送る。path はデータベースの URL からの相対 (表名などは呼ぶ側で符号化する)。</summary>
        public async Task<RawResult> SendAsync(HttpMethod method, string path, string? json = null, (string User, string Password)? account = null, Action<HttpRequestMessage>? edit = null)
        {
            using var request = new HttpRequestMessage(method, path);
            if (json != null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            if (account is { } a) request.Headers.Authorization = Basic(a.User, a.Password);
            edit?.Invoke(request);
            using var response = await Raw.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            var headers = response.Headers.Concat(response.Content.Headers).ToDictionary(e => e.Key, e => string.Join(",", e.Value), StringComparer.OrdinalIgnoreCase);
            string? code = null, message = null;
            try
            {
                using var document = JsonDocument.Parse(body);
                if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("error", out var error))
                {
                    code = error.TryGetProperty("code", out var c) ? (c.ValueKind == JsonValueKind.String ? c.GetString() : c.GetRawText()) : null;
                    message = error.TryGetProperty("message", out var m) ? m.GetString() : null;
                }
            }
            catch (JsonException)
            {
            }
            var result = new RawResult((int)response.StatusCode, body, code, message, headers);
            LiveEnv.Log($"生の要求 {method} {Uri.UnescapeDataString(path)}{(json == null ? "" : " 本文=" + LiveEnv.Short(json, 300))} → {result}");
            return result;
        }

        /// <summary>行を作る (生の POST)。失敗はテストの失敗。消す対象に覚える。entity は "表(キーのリテラル)"。</summary>
        public async Task SeedAsync(string table, string keyLiteral, IReadOnlyDictionary<string, object?> values)
        {
            var result = await SendAsync(HttpMethod.Post, Uri.EscapeDataString(table), ToJson(values));
            Assert.That(result.Status, Is.EqualTo(201), $"{table} の行を作れない: {result}");
            Track(table, keyLiteral);
        }

        public void Track(string table, string keyLiteral)
        {
            lock (_created) _created.Add(Uri.EscapeDataString(table) + "(" + keyLiteral + ")");
        }

        /// <summary>後片付けで DELETE する URL (データベースの URL からの相対。条件つきの DELETE {表}?$filter=... など)。</summary>
        public void TrackPath(string path)
        {
            lock (_created) _created.Add(path);
        }

        public void Untrack(string table, string keyLiteral)
        {
            lock (_created) _created.Remove(Uri.EscapeDataString(table) + "(" + keyLiteral + ")");
        }

        public static string Text(string value) => "'" + value.Replace("'", "''") + "'";

        /// <summary>.NET の値 → OData の本文 (日付 yyyy-MM-dd・時刻 HH:mm:ss・タイムスタンプ yyyy-MM-ddTHH:mm:ssZ (壁時計)・数値は JSON の数値)。</summary>
        public static string ToJson(IReadOnlyDictionary<string, object?> values)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            {
                writer.WriteStartObject();
                foreach (var (name, value) in values)
                {
                    writer.WritePropertyName(name);
                    switch (value)
                    {
                        case null: writer.WriteNullValue(); break;
                        case string s: writer.WriteStringValue(s); break;
                        case bool b: writer.WriteNumberValue(b ? 1 : 0); break;
                        case decimal m: writer.WriteNumberValue(m); break;
                        case int i: writer.WriteNumberValue(i); break;
                        case long l: writer.WriteNumberValue(l); break;
                        case DateOnly d: writer.WriteStringValue(d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)); break;
                        case TimeOnly t: writer.WriteStringValue(t.ToString("HH:mm:ss", CultureInfo.InvariantCulture)); break;
                        case DateTime dt: writer.WriteStringValue(dt.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) + "Z"); break;
                        case JsonElement e: e.WriteTo(writer); break;
                        default: writer.WriteStringValue(Convert.ToString(value, CultureInfo.InvariantCulture)); break;
                    }
                }
                writer.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        /// <summary>作った行を作った順の逆に消す (消せなかったものは出力に書いて、最後にテストの失敗にする)。</summary>
        public async ValueTask DisposeAsync()
        {
            var failures = new List<string>();
            string[] targets;
            lock (_created) targets = _created.AsEnumerable().Reverse().ToArray();
            foreach (var target in targets)
            {
                try
                {
                    using var response = await Raw.DeleteAsync(target);
                    //消えていれば 404 / -1023 でもよい
                    if (!response.IsSuccessStatusCode && (int)response.StatusCode != 404)
                        failures.Add($"{Uri.UnescapeDataString(target)}: HTTP {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
                }
                catch (Exception e)
                {
                    failures.Add($"{Uri.UnescapeDataString(target)}: {e.GetType().Name} {e.Message}");
                }
            }
            lock (_created) _created.Clear();
            Raw.Dispose();
            if (failures.Count != 0)
            {
                foreach (var failure in failures) LiveEnv.Log("後片付けの失敗: " + failure);
                Assert.Fail("後片付けで消せない行がある: " + string.Join(" / ", failures));
            }
        }
    }

    /// <summary>生の要求の結果。</summary>
    internal sealed record RawResult(int Status, string Body, string? Code, string? Message, Dictionary<string, string> Headers)
    {
        public string? Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;

        public override string ToString()
            => $"HTTP {Status}" + (Code == null ? "" : $" / FileMaker {Code}") + (Header("fmodata.affected_rows") is { } n ? $" [affected_rows {n}]" : "") + " " + LiveEnv.Short(Body, 600);
    }

    /// <summary>実物とモックの結果を突き合わせるための、値の書き方をそろえた文字。</summary>
    internal static class LiveCompare
    {
        /// <summary>値の文字 (数値は末尾の 0 を落とし小数 6 桁で丸める・日時は ISO・null は ∅)。</summary>
        public static string Format(object? value) => value switch
        {
            null => "∅",
            decimal d => Math.Round(d, 6).Normalize(),
            double d => Math.Round((decimal)d, 6).Normalize(),
            int or long => Convert.ToString(value, CultureInfo.InvariantCulture)!,
            DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            TimeOnly t => t.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
            DateTime dt => dt.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
            bool b => b ? "true" : "false",
            MultiTypeValue m => Format(m.GetValue()),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "∅",
        };

        static string Normalize(this decimal d) => (d / 1.000000000000000000000000000000000m).ToString(CultureInfo.InvariantCulture);

        /// <summary>集計の結果 (行ごとに 軸の値 (表示名) と集計値・件数)。</summary>
        public static List<string> Rows(AggregateResult result)
        {
            var list = result.Rows.Select(r => string.Join(" | ", r.Keys.Select(k => Format(k.Value) + (string.IsNullOrEmpty(k.DisplayText) ? "" : "(" + k.DisplayText + ")")).Concat(r.Values.Select(Format)))).ToList();
            list.Add($"TotalCount={result.TotalCount} GroupCount={result.GroupCount} IsLimited={result.IsLimited}");
            return list;
        }

        /// <summary>一覧の行 (指定したフィールドの値)。</summary>
        public static List<string> Rows(IEnumerable<ModuleData> rows, params string[] fields)
            => rows.Select(r => string.Join(" | ", fields.Select(f => Format(FieldValue(r, f))))).ToList();

        public static object? FieldValue(ModuleData data, string field)
        {
            if (!data.Fields.TryGetValue(field, out var value) || value == null) return null;
            var property = value.GetType().GetProperty("Value");
            return property?.GetValue(value);
        }
    }
}
