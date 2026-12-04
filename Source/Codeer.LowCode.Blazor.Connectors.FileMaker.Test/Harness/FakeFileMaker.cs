using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness
{
    /// <summary>記録した 1 つの要求。</summary>
    public class RecordedRequest
    {
        public HttpMethod Method { get; init; } = HttpMethod.Get;
        public string Url { get; init; } = string.Empty;
        /// <summary>デコードしたパス (/fmi/odata/v4/{db}/...)。</summary>
        public string Path { get; init; } = string.Empty;
        public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);
        public string Body { get; init; } = string.Empty;

        public bool IsMetadata => Path.EndsWith("/$metadata");
        /// <summary>件数の要求 ({表}/$count)。</summary>
        public bool IsCount => Path.EndsWith("/$count");
        public bool IsWrite => Method != HttpMethod.Get;
        /// <summary>条件つきの書き込み ({表}?$filter=... への PATCH / DELETE。キーの括弧なし)。</summary>
        public bool IsFilteredWrite => IsWrite && !Resource.Contains('(') && Query("$filter") != null;

        /// <summary>{db}/ の後ろ (表名、表名(キー))。</summary>
        public string Resource => Path.StartsWith(FakeFileMaker.DatabasePath + "/") ? Path[(FakeFileMaker.DatabasePath.Length + 1)..] : Path;

        /// <summary>表名 (キーの括弧・/$count を除く)。</summary>
        public string Table
        {
            get
            {
                var resource = IsCount ? Resource[..^"/$count".Length] : Resource;
                return resource.Contains('(') ? resource[..resource.IndexOf('(')] : resource;
            }
        }

        public string? Header(string name) => Headers.TryGetValue(name, out var v) ? v : null;
        public JsonNode? Json => string.IsNullOrEmpty(Body) ? null : JsonNode.Parse(Body);

        /// <summary>クエリの値 (デコード済み)。無ければ null。</summary>
        public string? Query(string name)
        {
            var query = new Uri(Url).Query.TrimStart('?');
            foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = pair.Split('=', 2);
                if (Uri.UnescapeDataString(kv[0]) == name) return Uri.UnescapeDataString(kv.Length == 2 ? kv[1] : string.Empty);
            }
            return null;
        }

        /// <summary>クエリのキーの並び。</summary>
        public List<string> QueryKeys()
            => new Uri(Url).Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(e => Uri.UnescapeDataString(e.Split('=', 2)[0])).ToList();
    }

    /// <summary>
    /// FileMaker の OData API の偽物 (HttpMessageHandler)。要求を記録し、$metadata・表の読み出し・書き込みに応答する。
    /// 表の読み出しは条件で絞らない ($filter は記録するだけ。$top / $skip / $count だけ効かせる)。{表}/$count は行の数を text/plain で返す。
    /// </summary>
    public class FakeFileMaker : HttpMessageHandler
    {
        public const string Host = "https://fms.example.com";
        public const string Database = "Sales";
        public const string DatabasePath = "/fmi/odata/v4/" + Database;
        public const string DatabaseUrl = Host + DatabasePath;

        readonly object _lock = new();
        readonly List<(Func<RecordedRequest, bool> Match, Func<RecordedRequest, HttpResponseMessage> Respond, int Remaining)> _overrides = new();
        int _created;

        public List<RecordedRequest> Requests { get; } = new();

        /// <summary>$metadata 以外の要求。</summary>
        public List<RecordedRequest> DataRequests => Requests.Where(e => !e.IsMetadata).ToList();
        public List<RecordedRequest> WriteRequests => Requests.Where(e => e.IsWrite).ToList();
        public List<RecordedRequest> ReadRequests => Requests.Where(e => !e.IsWrite && !e.IsMetadata).ToList();

        public string Metadata { get; set; } = TestMetadata.Edmx;

        /// <summary>表 → 行 (GET で返す。$top / $skip で切り出す)。</summary>
        public Dictionary<string, List<JsonObject>> Rows { get; } = new();

        /// <summary>条件つきの PATCH が返す変わった行の数 (fmodata.affected_rows。既定 1)。</summary>
        public int AffectedRows { get; set; } = 1;

        /// <summary>1 ページの行数 (超えたら @odata.nextLink を付ける)。</summary>
        public int PageSize { get; set; } = 10000;

        /// <summary>件数を @count で返す (既定は @odata.count)。</summary>
        public bool UseShortAnnotations { get; set; }

        /// <summary>POST で作った行のキーの列 (表 → 列)。キーの値は "K1", "K2", ...。</summary>
        public Dictionary<string, string> KeyColumns { get; } = new() { ["Customer"] = "CustomerID", ["Region"] = "RegionCode" };

        /// <summary>条件に合う要求に、times 回だけ別の応答を返す。</summary>
        public void Override(Func<RecordedRequest, bool> match, Func<RecordedRequest, HttpResponseMessage> respond, int times = 1)
        {
            lock (_lock) _overrides.Add((match, respond, times));
        }

        /// <summary>条件に合う要求で、times 回だけ例外を投げる (通信の失敗)。</summary>
        public void Throw(Func<RecordedRequest, bool> match, Func<Exception> exception, int times = 1)
            => Override(match, _ => throw exception(), times);

        public static HttpResponseMessage Status(HttpStatusCode code, string? body = null)
        {
            var response = new HttpResponseMessage(code);
            if (body != null) response.Content = new StringContent(body, Encoding.UTF8, "application/json");
            return response;
        }

        /// <summary>件数の応答 (text/plain)。</summary>
        public static HttpResponseMessage Count(long count)
            => new(HttpStatusCode.OK) { Content = new StringContent(count.ToString(System.Globalization.CultureInfo.InvariantCulture), Encoding.UTF8, "text/plain") };

        /// <summary>条件つきの PATCH の応答 (実物 26.0.3 と同じ 200 + fmodata.affected_rows。本文なし)。</summary>
        public static HttpResponseMessage Affected(int count)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            response.Headers.TryAddWithoutValidation("fmodata.affected_rows", count.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return response;
        }

        public static HttpResponseMessage Error(HttpStatusCode code, string errorCode, string message)
            => Status(code, new JsonObject { ["error"] = new JsonObject { ["code"] = errorCode, ["message"] = message } }.ToJsonString());

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content == null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            var recorded = new RecordedRequest
            {
                Method = request.Method,
                Url = request.RequestUri!.AbsoluteUri,
                Path = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath),
                Body = body,
            };
            foreach (var h in request.Headers) recorded.Headers[h.Key] = string.Join(",", h.Value);
            if (request.Content != null) foreach (var h in request.Content.Headers) recorded.Headers[h.Key] = string.Join(",", h.Value);

            Func<RecordedRequest, HttpResponseMessage>? respond = null;
            lock (_lock)
            {
                Requests.Add(recorded);
                for (var i = 0; i < _overrides.Count; i++)
                {
                    var o = _overrides[i];
                    if (!o.Match(recorded)) continue;
                    respond = o.Respond;
                    if (o.Remaining <= 1) _overrides.RemoveAt(i);
                    else _overrides[i] = (o.Match, o.Respond, o.Remaining - 1);
                    break;
                }
            }
            if (respond != null) return respond(recorded);
            return Default(recorded);
        }

        HttpResponseMessage Default(RecordedRequest request)
        {
            if (request.IsMetadata)
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Metadata, Encoding.UTF8) };
                response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/xml");
                return response;
            }
            if (request.Method == HttpMethod.Get && request.IsCount)
            {
                var count = Rows.TryGetValue(request.Table, out var counted) ? counted.Count : 0;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(count.ToString(System.Globalization.CultureInfo.InvariantCulture), Encoding.UTF8, "text/plain") };
            }
            if (request.Method == HttpMethod.Get)
            {
                var rows = Rows.TryGetValue(request.Table, out var list) ? list : new();
                var skip = int.TryParse(request.Query("$skip"), out var s) ? s : 0;
                var top = int.TryParse(request.Query("$top"), out var t) ? t : int.MaxValue;
                var take = Math.Min(top, PageSize);
                var page = rows.Skip(skip).Take(take).ToList();
                var value = new JsonArray();
                foreach (var row in page) value.Add(row.DeepClone());
                var json = new JsonObject { ["@odata.context"] = $"{DatabaseUrl}/$metadata#{request.Table}", ["value"] = value };
                if (request.Query("$count") == "true") json[UseShortAnnotations ? "@count" : "@odata.count"] = rows.Count;
                if (page.Count == take && skip + take < rows.Count && take < top)
                {
                    //続き (実物の形は未確認。ここでは $skip を進めた絶対 URL)
                    var next = new Uri(request.Url);
                    var query = string.Join("&", next.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
                        .Where(e => !e.StartsWith("$skip=") && !e.StartsWith("$top=") && !e.StartsWith("%24skip=") && !e.StartsWith("%24top="))
                        .Append("$skip=" + (skip + take)).Append(top == int.MaxValue ? string.Empty : "$top=" + (top - take)).Where(e => e.Length != 0));
                    json[UseShortAnnotations ? "@nextLink" : "@odata.nextLink"] = next.GetLeftPart(UriPartial.Path) + "?" + query;
                }
                return Status(HttpStatusCode.OK, json.ToJsonString());
            }
            //条件つきの PATCH ({表}?$filter=...)。条件で絞らないので、変わった行の数は AffectedRows
            if (request.Method == HttpMethod.Patch && request.IsFilteredWrite) return Affected(AffectedRows);
            if (request.Method == HttpMethod.Post)
            {
                var row = request.Json?.AsObject() ?? new JsonObject();
                if (KeyColumns.TryGetValue(request.Table, out var key) && !row.ContainsKey(key)) row[key] = "K" + Interlocked.Increment(ref _created);
                return Status(HttpStatusCode.Created, row.ToJsonString());
            }
            return Status(HttpStatusCode.NoContent);
        }
    }
}
