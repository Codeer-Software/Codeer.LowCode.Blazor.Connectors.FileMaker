using Codeer.LowCode.Blazor.SystemSettings;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Server
{
    /// <summary>
    /// FileMaker のファイル 1 つへの接続 (OData API)。HttpClient と表の定義を持つので、アプリの中で使い回す
    /// (<see cref="FromDataSources"/> は同じ設定に同じ接続を返す)。
    /// </summary>
    public sealed class FileMakerConnection
    {
        static readonly ConcurrentDictionary<string, FileMakerConnection> _shared = new();

        readonly HttpClient _http;
        readonly SemaphoreSlim _definitionLock = new(1, 1);
        List<FileMakerTableDefinition>? _tables;

        public FileMakerConnectionSettings Settings { get; }

        //テストで待ち時間を無くすための差し替え口
        internal Func<TimeSpan, Task> Delay { get; set; } = Task.Delay;

        public FileMakerConnection(FileMakerConnectionSettings settings)
            : this(settings, null)
        {
        }

        /// <param name="handler">HTTP の送信を差し替えるとき (テスト)。null なら既定。</param>
        internal FileMakerConnection(FileMakerConnectionSettings settings, HttpMessageHandler? handler)
        {
            settings.Validate();
            Settings = settings;
            _handler = handler;
            _http = handler == null
                ? new HttpClient(settings.CreateHandler(true))
                : new HttpClient(handler, false);
            _http.Timeout = TimeSpan.FromSeconds(settings.TimeoutSeconds);
        }

        /// <summary>
        /// データソースの中から FileMaker 用 (ConnectionString が Provider=FileMaker) のものを接続にする。同じ設定には同じ接続を返す。
        /// </summary>
        public static List<FileMakerConnection> FromDataSources(IEnumerable<DataSource> dataSources)
        {
            var list = new List<FileMakerConnection>();
            foreach (var dataSource in dataSources)
            {
                var settings = FileMakerConnectionSettings.FromDataSource(dataSource);
                if (settings == null) continue;
                //正しくない設定が、同じキーになる既存の接続に相乗りしないよう、先に確かめる
                settings.Validate();
                list.Add(_shared.GetOrAdd(settings.GetIdentityKey(), _ => new FileMakerConnection(settings)));
            }
            return list;
        }

        // ---------------------------------------------------------------- 表の定義

        /// <summary>ファイルが OData で公開する表の全部。$metadata は 1 回だけ読んで接続が生きている間持つ (FileMaker のフィールドを変えたらアプリを再起動する)。</summary>
        internal async Task<List<FileMakerTableDefinition>> GetTableDefinitionsAsync()
        {
            if (_tables is { } cached) return cached;
            await _definitionLock.WaitAsync();
            try
            {
                if (_tables is { } loaded) return loaded;
                _tables = await ReadMetadataAsync();
                return _tables;
            }
            finally
            {
                _definitionLock.Release();
            }
        }

        internal async Task<FileMakerTableDefinition> GetTableDefinitionAsync(string table)
        {
            var definition = (await GetTableDefinitionsAsync()).FirstOrDefault(e => e.Name == table);
            if (definition == null)
                throw new FileMakerException($"FileMaker data source '{Settings.Name}': table '{table}' is not published through OData (or the account cannot access it).", FileMakerErrorKind.NotFound);
            return definition;
        }

        /// <summary>持っている定義を捨てて、$metadata を読み直す。</summary>
        internal async Task<List<FileMakerTableDefinition>> ReloadTableDefinitionsAsync()
        {
            await _definitionLock.WaitAsync();
            try
            {
                _tables = await ReadMetadataAsync();
                return _tables;
            }
            finally
            {
                _definitionLock.Release();
            }
        }

        async Task<List<FileMakerTableDefinition>> ReadMetadataAsync()
            => FileMakerTableDefinition.ParseEdmx(await ReadMetadataXmlAsync());

        async Task<string> ReadMetadataXmlAsync()
        {
            using var response = await SendAsync(() =>
            {
                var request = new HttpRequestMessage(HttpMethod.Get, Settings.ODataUrl + "/$metadata");
                request.Headers.Accept.ParseAdd("application/xml");
                return request;
            }, true);
            return await response.Content.ReadAsStringAsync();
        }

        /// <summary>URL を読めないときの FileMaker のコード (名前に ( ) / などがあるスクリプト・値一覧を名前で指したとき)。</summary>
        const string UrlParseErrorCode = "-1002";

        Dictionary<string, string>? _scriptIds;

        //スクリプトの ID ($metadata の Action の注釈 com.filemaker.odata.ScriptID = "FMSID:n")。最初に要るときに 1 回読む (連携用のアカウントで)
        async Task<string?> FindScriptIdAsync(string name)
        {
            _scriptIds ??= FileMakerTableDefinition.ParseScriptIds(await ReadMetadataXmlAsync());
            return _scriptIds.GetValueOrDefault(name);
        }

        // ---------------------------------------------------------------- 利用者のアカウントの確認 (ログイン)

        /// <summary>
        /// 利用者の FileMaker のアカウントとパスワードが、このファイルに OData で入れるかを確かめる (アプリのログインに使う)。失敗しても例外を投げずに結果で返す。
        /// このファイルの URL ({db}) へ利用者のアカウントで GET を 1 回送る (やり直さない)。identityScript を渡すと、続けて同じアカウントでそのスクリプトを実行し、
        /// 結果 (Exit Script の値) の JSON {"accountName": ..., "privilegeSetName": ...} をアカウント名と権限セットにする。渡さなければ、入力されたアカウント名をそのまま返す。
        /// パスワードはどこにも保存しない (結果・メッセージ・例外に入らない)。連携用のアカウント・接続 (HttpClient・表の定義) には触らない (identityScript の名前に記号があって ID で呼び直すときだけ、連携用のアカウントで $metadata を読む)。
        /// </summary>
        /// <param name="accountName">FileMaker のアカウント名。空・: を含むものは送らずに InvalidCredentials。</param>
        /// <param name="password">パスワード。空なら送らずに InvalidCredentials。</param>
        /// <param name="identityScript">アカウント名と権限セットを返すスクリプトの名前。null・空なら呼ばない。</param>
        public async Task<FileMakerAccountResult> VerifyAccountAsync(string accountName, string password, string? identityScript = null)
        {
            if (string.IsNullOrEmpty(accountName) || accountName.Contains(':') || string.IsNullOrEmpty(password))
                return FileMakerAccountResult.Invalid("The account name or password is empty or invalid.");
            var account = new AccountCredentials(accountName, password);

            try
            {
                using var response = await SendAsync(() =>
                {
                    var request = new HttpRequestMessage(HttpMethod.Get, Settings.ODataUrl);
                    request.Headers.Accept.ParseAdd("application/json");
                    return request;
                }, true, null, account);
            }
            catch (FileMakerException e) when (e.Kind == FileMakerErrorKind.Authentication)
            {
                return FileMakerAccountResult.Invalid("FileMaker rejected the account or password.");
            }
            catch (Exception e)
            {
                return FileMakerAccountResult.Fail("Could not check the account with FileMaker: " + MessageOf(e));
            }

            if (string.IsNullOrWhiteSpace(identityScript)) return FileMakerAccountResult.Success(accountName, null);

            ScriptResult result;
            try
            {
                result = await RunScriptAsync(identityScript, null, account);
            }
            catch (Exception e)
            {
                return FileMakerAccountResult.Fail($"The FileMaker script '{identityScript}' that returns the account could not be run: " + MessageOf(e));
            }
            if (result.Code != 0)
                return FileMakerAccountResult.Fail($"The FileMaker script '{identityScript}' that returns the account failed (error {result.Code.ToString(CultureInfo.InvariantCulture)}).");
            if (!TryReadIdentity(result.ResultParameter, out var name, out var privilegeSet))
                return FileMakerAccountResult.Fail($"The FileMaker script '{identityScript}' must return JSON {{\"accountName\": ..., \"privilegeSetName\": ...}} with Exit Script.");
            return FileMakerAccountResult.Success(name, privilegeSet);
        }

        //例外のメッセージ (FileMakerException 以外は型名だけ。ホスト名などを出さない)
        static string MessageOf(Exception e) => e is FileMakerException ? e.Message : e.GetType().Name;

        static bool TryReadIdentity(string? text, out string accountName, out string? privilegeSetName)
        {
            accountName = string.Empty;
            privilegeSetName = null;
            if (string.IsNullOrWhiteSpace(text)) return false;
            try
            {
                using var json = JsonDocument.Parse(text);
                var root = json.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("accountName", out var name) || name.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(name.GetString()))
                    return false;
                accountName = name.GetString()!;
                if (root.TryGetProperty("privilegeSetName", out var privilege) && privilege.ValueKind == JsonValueKind.String) privilegeSetName = privilege.GetString();
                return true;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        // ---------------------------------------------------------------- 値一覧

        internal const string ValueListsTable = "FileMaker_ValueLists";
        internal const string ValueListTablePrefix = "FileMaker_ValueList_";

        /// <summary>値一覧 1 つ (FileMaker_ValueList_&lt;名前&gt; の FirstValues と SecondValues)。</summary>
        internal sealed class ValueList
        {
            public string Name { get; init; } = string.Empty;
            public List<(string Value, string? DisplayText)> Values { get; } = new();
        }

        /// <summary>
        /// 値一覧をシステム表 (FileMaker_ValueLists → FileMaker_ValueList_&lt;名前&gt;) から読む。
        /// システム表を読めない (無い・権限が無い・要求を受け付けない) ときは null。一覧の中の 1 つが読めなければその値一覧だけ飛ばす。
        /// 通信の失敗・サーバーのエラーはそのまま投げる (値一覧が無いのか読めなかったのか分からなくなるので)。
        /// </summary>
        internal async Task<List<ValueList>?> ReadValueListsAsync()
        {
            List<JsonElement> rows;
            try
            {
                rows = await ReadAllRowsAsync(TableUrl(ValueListsTable));
            }
            catch (FileMakerException e) when (IsUnreadableSystemTable(e))
            {
                return null;
            }

            var lists = new List<ValueList>();
            Dictionary<string, List<string>>? enumTypes = null;
            foreach (var name in rows.Select(e => GetText(e, "ValueListName")).Where(e => !string.IsNullOrEmpty(e)).Distinct(StringComparer.Ordinal))
            {
                List<JsonElement> values;
                try
                {
                    values = await ReadAllRowsAsync(TableUrl(ValueListTablePrefix + name));
                }
                catch (FileMakerException e) when (e.Kind == FileMakerErrorKind.InvalidRequest && e.ErrorCode == UrlParseErrorCode)
                {
                    //名前に / ( ) などがある値一覧は、システムの表を名前で指せない (実物 26.0.3: 400 / -1002)。
                    //$metadata の EnumType にある値で代える (値だけ。表示名は無い)
                    enumTypes ??= FileMakerTableDefinition.ParseEnumTypes(await ReadMetadataXmlAsync());
                    if (enumTypes.TryGetValue(name!, out var members))
                    {
                        var fallback = new ValueList { Name = name! };
                        foreach (var member in members) fallback.Values.Add((member, null));
                        lists.Add(fallback);
                    }
                    continue;
                }
                catch (FileMakerException e) when (IsUnreadableSystemTable(e))
                {
                    continue;
                }
                var list = new ValueList { Name = name! };
                foreach (var row in values)
                {
                    var value = GetText(row, "FirstValues");
                    if (value == null) continue;
                    var display = GetText(row, "SecondValues");
                    list.Values.Add((value, string.IsNullOrEmpty(display) ? null : display));
                }
                lists.Add(list);
            }
            return lists;
        }

        static bool IsUnreadableSystemTable(FileMakerException e)
            => !IsFileUnavailable(e) && e.Kind is FileMakerErrorKind.NotFound or FileMakerErrorKind.Authentication or FileMakerErrorKind.InvalidRequest;

        //ファイルを開けない (802)。種類は NotFound だが、「その表・行・ファイルが無い」として読み飛ばしてはいけない
        static bool IsFileUnavailable(FileMakerException e) => e.ErrorCode == "802";

        async Task<List<JsonElement>> ReadAllRowsAsync(string url)
        {
            var rows = new List<JsonElement>();
            for (string? next = url; next != null;)
            {
                var page = await ReadPageAsync(next);
                rows.AddRange(page.Rows);
                next = page.NextLink;
            }
            return rows;
        }

        //文字・数値の値を文字にする (値一覧の値は数値で返ることもありうる)。無い・null なら null
        static string? GetText(JsonElement row, string name)
        {
            if (!row.TryGetProperty(name, out var value)) return null;
            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null,
            };
        }

        // ---------------------------------------------------------------- 読み出し

        internal class ODataPage
        {
            /// <summary>行 (value の要素)。行の中の @ で始まるキー (@id・@editLink など) は列として読まない (列は定義にある名前だけを読む)。</summary>
            public List<JsonElement> Rows { get; } = new();
            /// <summary>@odata.count (@count)。要求していなければ null。</summary>
            public long? Count { get; set; }
            /// <summary>@odata.nextLink (@nextLink) を絶対 URL にしたもの。無ければ null。</summary>
            public string? NextLink { get; set; }
        }

        /// <summary>
        /// 件数を読む。url は <see cref="TableUrl"/> に /$count?$filter=... を付けたもの。応答は text/plain の数字。
        /// Accept は */* (実物 26.0.3 は Accept: text/plain を含むと HTTP 400・エラー 406 を返す。*/* と application/json は通る)。
        /// </summary>
        internal async Task<long> ReadCountAsync(string url)
        {
            CheckOwnUrl(url);
            using var response = await SendAsync(() =>
            {
                var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Accept.ParseAdd("*/*");
                return request;
            }, true);
            var body = (await response.Content.ReadAsStringAsync()).Trim();
            if (!long.TryParse(body, NumberStyles.None, CultureInfo.InvariantCulture, out var count))
                throw new FileMakerException("FileMaker: the count response ($count) is not a number.", FileMakerErrorKind.Unknown, response.StatusCode, string.Empty);
            return count;
        }

        /// <summary>表の URL ({db}/{表})。</summary>
        internal string TableUrl(string table) => Settings.ODataUrl + "/" + Uri.EscapeDataString(table);

        /// <summary>1 ページ読む。url は <see cref="TableUrl"/> にクエリを付けたものか、前のページの NextLink。</summary>
        internal async Task<ODataPage> ReadPageAsync(string url)
        {
            CheckOwnUrl(url);
            using var response = await SendAsync(() =>
            {
                var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Accept.ParseAdd("application/json");
                return request;
            }, true);
            using var json = ParseJson(await response.Content.ReadAsStringAsync(), response.StatusCode);
            var page = new ODataPage();
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new FileMakerException("FileMaker: the response is not a JSON object.", FileMakerErrorKind.Unknown);
            if (root.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.Array)
            {
                foreach (var row in value.EnumerateArray()) if (row.ValueKind == JsonValueKind.Object) page.Rows.Add(row.Clone());
            }
            if ((root.TryGetProperty("@odata.count", out var count) || root.TryGetProperty("@count", out count)) && TryGetLong(count, out var n)) page.Count = n;
            if ((root.TryGetProperty("@odata.nextLink", out var next) || root.TryGetProperty("@nextLink", out next)) && next.ValueKind == JsonValueKind.String &&
                !string.IsNullOrEmpty(next.GetString()))
            {
                //相対なら要求した URL を基準にする。たどるのはこのファイルの OData の URL の下だけ (認証ヘッダーを別の宛先に送らない)
                if (!Uri.TryCreate(new Uri(url), next.GetString(), out var nextUri))
                    throw new FileMakerException("FileMaker returned an invalid next link (@odata.nextLink).", FileMakerErrorKind.Unknown);
                CheckOwnUrl(nextUri.AbsoluteUri);
                page.NextLink = nextUri.AbsoluteUri;
            }
            return page;
        }

        static JsonDocument ParseJson(string body, HttpStatusCode status)
        {
            try
            {
                return JsonDocument.Parse(body);
            }
            catch (JsonException e)
            {
                throw new FileMakerException("FileMaker: the response is not valid JSON.", FileMakerErrorKind.Unknown, status, string.Empty, e);
            }
        }

        static bool TryGetLong(JsonElement element, out long value)
        {
            if (element.ValueKind == JsonValueKind.Number) return element.TryGetInt64(out value);
            value = 0;
            return element.ValueKind == JsonValueKind.String && long.TryParse(element.GetString(), out value);
        }

        //認証ヘッダーを付けて送るので、このファイルの OData の URL の下だけ (nextLink・Location で別の宛先へ行かない)
        void CheckOwnUrl(string url)
        {
            //System.Uri に入らない長さ (URL として送れない)
            if (60000 < url.Length)
                throw new FileMakerException("The request URL is too long to send to FileMaker Server. The condition has a value that is too long, or the request has too many fields.", FileMakerErrorKind.InvalidRequest);
            if (!IsOwnUrl(url)) throw new FileMakerException("FileMaker returned a link outside of the database URL. It was not followed.", FileMakerErrorKind.Unknown);
        }

        /// <summary>接続先と同じ scheme / host / port で、{db} のパスの下の URL か。</summary>
        internal bool IsOwnUrl(string url)
        {
            var root = new Uri(Settings.ODataUrl + "/");
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
            return string.Equals(uri.Scheme, root.Scheme, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(uri.Host, root.Host, StringComparison.OrdinalIgnoreCase) &&
                   uri.Port == root.Port &&
                   string.IsNullOrEmpty(uri.UserInfo) &&
                   uri.AbsolutePath.StartsWith(root.AbsolutePath, StringComparison.OrdinalIgnoreCase);
        }

        // ---------------------------------------------------------------- 書き込み

        /// <summary>作成の応答。</summary>
        internal class CreateResult
        {
            /// <summary>応答の本文の行 (Prefer: return=representation)。本文が無い (204)・JSON のオブジェクトでなければ null。</summary>
            public JsonElement? Row { get; init; }
            /// <summary>Location ヘッダー (無ければ OData-EntityId)。無ければ null。</summary>
            public string? Location { get; init; }
        }

        /// <summary>行を作る (Prefer: return=representation)。POST は再送しない。</summary>
        internal async Task<CreateResult> CreateAsync(string table, byte[] json)
        {
            using var response = await SendAsync(() =>
            {
                var request = CreateWriteRequest(HttpMethod.Post, TableUrl(table), json);
                request.Headers.TryAddWithoutValidation("Prefer", "return=representation");
                return request;
            }, false, CreateSuccess);
            JsonElement? row = null;
            var body = await response.Content.ReadAsStringAsync();
            if (!string.IsNullOrWhiteSpace(body))
            {
                try
                {
                    using var document = JsonDocument.Parse(body);
                    if (document.RootElement.ValueKind == JsonValueKind.Object) row = document.RootElement.Clone();
                }
                catch (JsonException)
                {
                }
            }
            return new CreateResult { Row = row, Location = GetHeader(response, "Location") ?? GetHeader(response, "OData-EntityId") };
        }

        static string? GetHeader(HttpResponseMessage response, string name)
            => response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault(e => !string.IsNullOrWhiteSpace(e))?.Trim() : null;

        /// <summary>
        /// 作った行を Location (OData-EntityId) の URL で読み直す ($select=列)。相対なら表の URL を基準にする。
        /// URL は組み直さない (FileMaker が返した形のまま。contacts(ROWID=11167) の形もある)。このファイルの OData の URL の下でなければ null (読まない)。
        /// </summary>
        internal async Task<JsonElement?> ReadCreatedAsync(string table, string location, string column)
        {
            string url;
            if (Uri.IsWellFormedUriString(location, UriKind.Absolute)) url = location;
            else if (Uri.TryCreate(new Uri(TableUrl(table)), location, out var resolved)) url = resolved.AbsoluteUri;
            else return null;
            if (!IsOwnUrl(url)) return null;
            url += (url.Contains('?') ? "&" : "?") + "$select=" + Uri.EscapeDataString(OData.Name(column));
            using var response = await SendAsync(() =>
            {
                var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Accept.ParseAdd("application/json");
                return request;
            }, true);
            try
            {
                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>
        /// 行を更新する。対象が無ければ false。
        /// If-Match: * を付ける (FileMaker は無いキーへの PATCH で新しい行を作る。付ければ 404)。それでも 201 (作成) が返ったら FileMakerException。
        /// </summary>
        internal async Task<bool> UpdateAsync(string table, string keyLiteral, byte[] json)
        {
            try
            {
                using var response = await SendAsync(() =>
                {
                    var request = CreateWriteRequest(HttpMethod.Patch, RecordUrl(table, keyLiteral), json);
                    request.Headers.TryAddWithoutValidation("If-Match", "*");
                    return request;
                }, false, UpdateSuccess);
                if (response.StatusCode == HttpStatusCode.Created)
                    throw new FileMakerException($"FileMaker created a new record in '{table}' instead of updating the record {keyLiteral} (HTTP 201). No existing record was updated. Check the records in FileMaker.",
                        FileMakerErrorKind.Unknown, response.StatusCode, string.Empty);
                return true;
            }
            catch (FileMakerException e) when (e.Kind == FileMakerErrorKind.NotFound)
            {
                return false;
            }
        }

        /// <summary>
        /// 条件に合う行を更新する (PATCH {表}?$filter=...)。変わった行の数を返す。条件の判定と書き込みは FileMaker の 1 回の要求の中。
        /// 行の数は応答のヘッダー fmodata.affected_rows で読む (実物 26.0.3: 合う行が無ければ 200 + 0 で、行は作られない)。
        /// ヘッダーが無い・数字でない応答は、書けたか分からない (結果不明)。
        /// </summary>
        internal async Task<int> UpdateWhereAsync(string table, string filter, byte[] json)
        {
            var url = TableUrl(table) + OData.ToQueryString(new() { ("$filter", filter) });
            CheckOwnUrl(url);
            using var response = await SendAsync(() => CreateWriteRequest(HttpMethod.Patch, url, json), false, UpdateDeleteSuccess);
            if (response.Headers.TryGetValues("fmodata.affected_rows", out var values) &&
                int.TryParse(values.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out var affected))
                return affected;
            throw new FileMakerException($"FileMaker did not report how many records of '{table}' were updated (fmodata.affected_rows). Whether the record was updated is unknown. Check the record in FileMaker before retrying.",
                FileMakerErrorKind.WriteResultUnknown, response.StatusCode, string.Empty);
        }

        /// <summary>行を削除する。対象が無ければ false。</summary>
        internal async Task<bool> DeleteAsync(string table, string keyLiteral)
        {
            try
            {
                using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Delete, RecordUrl(table, keyLiteral)), false, UpdateDeleteSuccess);
                return true;
            }
            catch (FileMakerException e) when (e.Kind == FileMakerErrorKind.NotFound)
            {
                return false;
            }
        }

        // ---------------------------------------------------------------- オブジェクトフィールド

        /// <summary>オブジェクトフィールドの中身 (<see cref="ReadContainerAsync"/> の結果)。</summary>
        internal sealed record ContainerContent(byte[] Content, string? ContentType, string? FileName);

        /// <summary>
        /// オブジェクトフィールド 1 つの中身を読む (GET {db}/{表}(キー)/{フィールド}/$value。Claris の OData のガイド「Request the binary value for an individual field」)。
        /// Accept は */* (application/octet-stream を送ると中身でなくファイル名が返るという第三者の報告があるため)。読み出しなのでやり直す。
        /// 空のフィールドは null: 204 (OData の $value で値が null のとき)・404・本文が 0 バイトの 200。どの形が返るかは実物で未確認。
        /// ファイル名は応答の Content-Disposition にあれば読む (返るかは実物で未確認)。
        /// </summary>
        internal async Task<ContainerContent?> ReadContainerAsync(string table, string keyLiteral, string field)
        {
            var url = RecordUrl(table, keyLiteral) + "/" + Uri.EscapeDataString(field) + "/$value";
            HttpResponseMessage response;
            try
            {
                response = await SendAsync(() =>
                {
                    var request = new HttpRequestMessage(HttpMethod.Get, url);
                    request.Headers.Accept.ParseAdd("*/*");
                    return request;
                }, true);
            }
            catch (FileMakerException e) when (e.Kind == FileMakerErrorKind.NotFound && !IsFileUnavailable(e))
            {
                return null;
            }
            using (response)
            {
                if (response.StatusCode == HttpStatusCode.NoContent) return null;
                var content = await response.Content.ReadAsByteArrayAsync();
                if (content.Length == 0) return null;
                var disposition = response.Content.Headers.ContentDisposition;
                var fileName = disposition?.FileNameStar ?? FromRawUtf8(disposition?.FileName);
                if (fileName != null) fileName = fileName.Trim().Trim('"');
                return new ContainerContent(content, response.Content.Headers.ContentType?.MediaType, string.IsNullOrWhiteSpace(fileName) ? null : fileName);
            }
        }

        //実物 26.0.3 は Content-Disposition の filename="..." に UTF-8 のバイトをそのまま入れる。.NET はヘッダーを Latin-1 で読むので、
        //Latin-1 の範囲だけの文字で UTF-8 として正しく読めるなら読み直す (読めなければそのまま)
        static string? FromRawUtf8(string? text)
        {
            if (string.IsNullOrEmpty(text) || text.All(c => c < 0x80) || text.Any(c => 0xFF < c)) return text;
            try
            {
                return new UTF8Encoding(false, true).GetString(Encoding.Latin1.GetBytes(text));
            }
            catch (ArgumentException)
            {
                return text;
            }
        }

        // ---------------------------------------------------------------- スクリプト

        /// <summary>スクリプトの結果 (scriptResult)。Code が 0 以外ならスクリプトのエラー。</summary>
        internal readonly record struct ScriptResult(int Code, string? ResultParameter);

        //スクリプトの成功とみなすステータス (結果は本文の scriptResult で返る)
        static readonly HttpStatusCode[] ScriptSuccess = { HttpStatusCode.OK };

        /// <summary>
        /// スクリプトを実行する (POST {db}/Script.{名前})。parameterJson が null なら本文を空にし、あれば {"scriptParameterValue": parameterJson}。
        /// 再送しない (送ったあとの失敗は結果不明)。HTTP の成否とスクリプトの結果 (scriptResult.code) は別: HTTP が失敗なら FileMakerException、
        /// スクリプトのエラーは Code で返す。scriptResult を読めなければ結果不明。
        /// account を渡すと利用者のアカウントで実行する (ログインの確認)。
        /// </summary>
        internal async Task<ScriptResult> RunScriptAsync(string name, string? parameterJson, AccountCredentials? account = null)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new FileMakerException("The FileMaker script name is empty.");
            var body = parameterJson == null ? null : Encoding.UTF8.GetBytes("{\"scriptParameterValue\":" + parameterJson + "}");
            Task<HttpResponseMessage> Send(string script) => SendAsync(() =>
            {
                var request = new HttpRequestMessage(HttpMethod.Post, Settings.ODataUrl + "/Script." + script);
                request.Headers.Accept.ParseAdd("application/json");
                if (body != null)
                {
                    request.Content = new ByteArrayContent(body);
                    request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                }
                return request;
            }, false, ScriptSuccess, account);

            HttpResponseMessage response;
            try
            {
                response = await Send(Uri.EscapeDataString(name));
            }
            catch (FileMakerException e) when (e.Kind == FileMakerErrorKind.InvalidRequest && e.ErrorCode == UrlParseErrorCode)
            {
                //名前に ( ) / & などがあるスクリプトは、名前では URL を読めないと断られる (実物 26.0.3: 400 / -1002。実行されていない)。
                //$metadata にある ID (FMSID:n) で呼び直す。ID が分からなければ元のエラー
                var id = await FindScriptIdAsync(name);
                if (id == null) throw;
                response = await Send(id);
            }
            using var _ = response;

            var text = await response.Content.ReadAsStringAsync();
            try
            {
                using var json = JsonDocument.Parse(text);
                if (json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("scriptResult", out var result) && result.ValueKind == JsonValueKind.Object &&
                    result.TryGetProperty("code", out var codeElement) && TryGetLong(codeElement, out var code) && int.MinValue <= code && code <= int.MaxValue)
                {
                    string? parameter = null;
                    if (result.TryGetProperty("resultParameter", out var p))
                        parameter = p.ValueKind switch { JsonValueKind.String => p.GetString(), JsonValueKind.Null => null, _ => p.GetRawText() };
                    return new ScriptResult((int)code, parameter);
                }
            }
            catch (JsonException)
            {
            }
            throw new FileMakerException($"FileMaker: the result of script '{name}' (scriptResult) could not be read. Whether the script finished is unknown.",
                FileMakerErrorKind.WriteResultUnknown, response.StatusCode, string.Empty);
        }

        /// <summary>行の URL ({db}/{表}(キー))。キーは OData のリテラル ('C-100' / 100)。' と ( ) は読めるまま残す。</summary>
        internal string RecordUrl(string table, string keyLiteral)
            => TableUrl(table) + "(" + Uri.EscapeDataString(keyLiteral).Replace("%27", "'").Replace("%28", "(").Replace("%29", ")") + ")";

        static HttpRequestMessage CreateWriteRequest(HttpMethod method, string url, byte[] json)
        {
            var request = new HttpRequestMessage(method, url);
            request.Content = new ByteArrayContent(json);
            //数字を文字 ("1234567.5") で送る。実物 26.0.3 は JSON の数で送った整数でない値を有効数字 6 桁に丸めて保存する (1234567.5 → 1234570)。
            //IEEE754Compatible=true を付けると数字の列に文字の数を受け付け、桁を落とさずに保存する (付けないと文字の数は 8309)
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            request.Content.Headers.ContentType.Parameters.Add(new NameValueHeaderValue("IEEE754Compatible", "true"));
            return request;
        }

        // ---------------------------------------------------------------- 送信

        const int MaxAttempts = 4;

        //書き込みの成功とみなすステータス (作成は 201、return=minimal なら 204。削除は 200 か 204)
        static readonly HttpStatusCode[] CreateSuccess = { HttpStatusCode.Created, HttpStatusCode.OK, HttpStatusCode.NoContent };
        static readonly HttpStatusCode[] UpdateDeleteSuccess = { HttpStatusCode.OK, HttpStatusCode.NoContent };
        //更新は 201 (行が作られた) も受け取ってから UpdateAsync でエラーにする (想定外の応答 = 結果不明 ではなく、行が作られたと分かるので)
        static readonly HttpStatusCode[] UpdateSuccess = { HttpStatusCode.OK, HttpStatusCode.NoContent, HttpStatusCode.Created };

        //接続が出来る前の失敗 (名前の解決・接続・TLS・プロキシ)。要求は送られていない。HTTP の送信を差し替えたとき (テスト・プロキシ) など、分類の無い例外は「送られたかもしれない」として扱う
        static bool IsNotSent(Exception e)
            => e is HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError or HttpRequestError.ProxyTunnelError };

        /// <summary>
        /// Basic 認証を付けて送る。読み出し (isRead) は一時的な失敗 (429・502・503・504・通信の失敗) を 3 回までやり直す。
        /// 書き込みはやり直さず、送ったあと応答を受け取れなかった・5xx・想定外の 2xx が返ったら「結果不明」にする (同じ作成をもう一度送らない)。
        /// リダイレクト (3xx) には従わずエラーにする (転送先では処理されていない)。
        /// </summary>
        /// <param name="success">書き込みの成功とみなすステータス。読み出しは null (2xx)。</param>
        /// <param name="account">連携用のアカウントでなく、利用者のアカウントで送るとき (ログインの確認)。null なら接続のアカウント。</param>
        async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> createRequest, bool isRead, HttpStatusCode[]? success = null, AccountCredentials? account = null)
        {
            //利用者のアカウントの要求は別の HttpClient で送る (Cookie などで連携用の接続と混ざらないように)。やり直さない (1 回のログインで 1 回だけ送る)
            var http = account == null ? _http : GetAccountHttp();
            var retry = isRead && account == null;
            for (var attempt = 1; ; attempt++)
            {
                HttpResponseMessage response;
                using (var request = createRequest())
                {
                    //本文の無い POST には空の本文を付ける (送る内容は同じ = Content-Length: 0)。本文の無い要求は、送った後に応答なしで切られると .NET が自動で送り直すので、
                    //スクリプトの実行などが 2 回以上動くことがある。本文があれば送り直されない
                    if (request.Method == HttpMethod.Post && request.Content == null) request.Content = new ByteArrayContent([]);
                    request.Headers.Authorization = account == null ? CreateAuthorization() : CreateAuthorization(account.Value.Name, account.Value.Password);
                    try
                    {
                        response = await http.SendAsync(request);
                    }
                    catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException || e is IOException)
                    {
                        //TLS の握手が成り立たなかった (多くはサーバー証明書を信頼できないとき。バージョンの不一致・TLS でない相手も同じ形の例外)。要求もパスワードも送られていない。送り直しても直らないので、やり直さず、書き込みも結果不明にしない
                        //本文の無い書き込み (削除。POST には上で空の本文を付けている) は、送った後の切断を .NET が自動で送り直すことがあり、その送り直しの接続の失敗がここに来る。「送られていない」と言い切れないので結果不明のままにする
                        var isSentUncertain = !isRead && request.Content == null;
                        if (!isSentUncertain && e is HttpRequestException && e.InnerException is System.Security.Authentication.AuthenticationException)
                            throw new FileMakerException("Could not establish a TLS connection to FileMaker Server, so nothing was sent. Usually the server certificate is not trusted: install a certificate trusted by this machine on FileMaker Server, or set CertificateThumbprint in the connection string to the thumbprint of its certificate.", FileMakerErrorKind.ServiceUnavailable, e);
                        //書き込みでも、つながる前の失敗なら「結果不明」にしない (送られていない)
                        if (!isRead && !isSentUncertain && IsNotSent(e))
                            throw new FileMakerException("Could not connect to FileMaker Server, so nothing was sent.", FileMakerErrorKind.ServiceUnavailable, e);
                        if (!isRead)
                            throw new FileMakerException("The request was sent to FileMaker but no response was received. Whether it was processed is unknown. Check the record in FileMaker before retrying.", FileMakerErrorKind.WriteResultUnknown, e);
                        if (retry && attempt < MaxAttempts)
                        {
                            await Delay(GetBackoff(attempt, null));
                            continue;
                        }
                        //例外のメッセージにはホスト名が入ることがあるので、詳細は InnerException だけに残す
                        throw new FileMakerException("Could not reach FileMaker Server (network error or timeout).", FileMakerErrorKind.ServiceUnavailable, e);
                    }
                }

                var status = (int)response.StatusCode;
                if (300 <= status && status < 400)
                {
                    response.Dispose();
                    throw new FileMakerException($"FileMaker: the server returned a redirect (HTTP {status}). Redirects are not followed and the request was not processed. Check that Host is the final URL of FileMaker Server.",
                        FileMakerErrorKind.InvalidRequest, response.StatusCode, string.Empty);
                }

                if (response.IsSuccessStatusCode)
                {
                    if (success == null || success.Contains(response.StatusCode)) return response;
                    response.Dispose();
                    throw new FileMakerException($"FileMaker returned an unexpected status (HTTP {status}) for the write. Whether it was processed is unknown. Check the record in FileMaker before retrying.",
                        FileMakerErrorKind.WriteResultUnknown, response.StatusCode, string.Empty);
                }

                using (response)
                {
                    var isTemporary = response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;
                    if (retry && isTemporary && attempt < MaxAttempts)
                    {
                        await Delay(GetBackoff(attempt, response.Headers.RetryAfter?.Delta));
                        continue;
                    }
                    var exception = await CreateExceptionAsync(response);
                    if (!isRead && 500 <= (int)response.StatusCode)
                        throw new FileMakerException(exception.Message + " Whether the write was processed is unknown. Check the record in FileMaker before retrying.",
                            FileMakerErrorKind.WriteResultUnknown, response.StatusCode, exception.ErrorCode);
                    throw exception;
                }
            }
        }

        AuthenticationHeaderValue CreateAuthorization() => CreateAuthorization(Settings.User, Settings.Password);

        static AuthenticationHeaderValue CreateAuthorization(string user, string password)
            => new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(user + ":" + password)));

        /// <summary>利用者のアカウント (ログインの確認で 1 回だけ使う。どこにも保存しない)。</summary>
        internal readonly record struct AccountCredentials(string Name, string Password)
        {
            //パスワードを文字にしない (ログ・例外に出さない)
            public override string ToString() => Name;
        }

        HttpClient? _accountHttp;
        readonly HttpMessageHandler? _handler;

        //利用者のアカウントで送る HttpClient (Cookie を持たない・リダイレクトに従わない)。連携用の _http とは別
        HttpClient GetAccountHttp()
        {
            if (_accountHttp != null) return _accountHttp;
            var http = _handler == null
                ? new HttpClient(Settings.CreateHandler(false))
                : new HttpClient(_handler, false);
            http.Timeout = TimeSpan.FromSeconds(Settings.TimeoutSeconds);
            return Interlocked.CompareExchange(ref _accountHttp, http, null) ?? http;
        }

        static TimeSpan GetBackoff(int attempt, TimeSpan? retryAfter)
        {
            if (retryAfter != null && TimeSpan.Zero < retryAfter && retryAfter < TimeSpan.FromSeconds(60)) return retryAfter.Value;
            return TimeSpan.FromSeconds(Math.Pow(2, attempt - 1)) + TimeSpan.FromMilliseconds(Random.Shared.Next(0, 250));
        }

        //応答の error.code / error.message を入れる。要求の URL・認証の情報は入れない
        static async Task<FileMakerException> CreateExceptionAsync(HttpResponseMessage response)
        {
            var body = string.Empty;
            try { body = await response.Content.ReadAsStringAsync(); } catch { }

            string message = string.Empty, code = string.Empty;
            try
            {
                using var json = JsonDocument.Parse(body);
                //ゲートウェイなどが返す、オブジェクトでない本文は読まない (ステータスだけで分類する)
                if (json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
                {
                    if (error.TryGetProperty("code", out var c)) code = c.ValueKind == JsonValueKind.String ? c.GetString() ?? string.Empty : c.GetRawText();
                    if (error.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String) message = m.GetString() ?? string.Empty;
                }
            }
            catch (JsonException) { }
            //$metadata のエラーは XML (<m:error><m:code>802</m:code><m:message>...</m:message></m:error>)
            if (string.IsNullOrEmpty(code) && body.TrimStart().StartsWith('<'))
            {
                var c = Regex.Match(body, @"<(?:\w+:)?code>\s*([^<]{1,20}?)\s*</(?:\w+:)?code>");
                if (c.Success) code = WebUtility.HtmlDecode(c.Groups[1].Value);
                var m = Regex.Match(body, @"<(?:\w+:)?message>\s*([^<]{1,500}?)\s*</(?:\w+:)?message>");
                if (c.Success && m.Success) message = WebUtility.HtmlDecode(m.Groups[1].Value);
            }

            var status = (int)response.StatusCode;
            //長すぎる URL (実物 26.0.3 の nginx は 8,176 バイトを超えると 414・本文は HTML)
            if (response.StatusCode == HttpStatusCode.RequestUriTooLong)
                return new FileMakerException("FileMaker Server rejected the request because its URL is too long (HTTP 414). The condition has a value that is too long, or the request has too many fields.", FileMakerErrorKind.InvalidRequest, response.StatusCode, string.Empty);
            var kind = response.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => FileMakerErrorKind.Authentication,
                HttpStatusCode.NotFound => FileMakerErrorKind.NotFound,
                //ファイルを開けない (無い・閉じている)。実物 26.0.3 は 501 + 802
                _ when code == "802" => FileMakerErrorKind.NotFound,
                HttpStatusCode.TooManyRequests => FileMakerErrorKind.ServiceUnavailable,
                _ when 500 <= status => FileMakerErrorKind.ServiceUnavailable,
                _ when 400 <= status => FileMakerErrorKind.InvalidRequest,
                _ => FileMakerErrorKind.Unknown,
            };
            if (string.IsNullOrEmpty(message)) message = $"HTTP {status}";
            var text = string.IsNullOrEmpty(code) ? $"FileMaker: {message}" : $"FileMaker: {message} (error {code})";
            return new FileMakerException(text, kind, response.StatusCode, code);
        }
    }
}
