using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Xml;

namespace FileMaker.Mock
{
    /// <summary>
    /// FileMaker Server の OData API のモック。表の定義・データ (SQLite のインメモリ接続 1 つ)・設定・受けた要求の記録・仕込んだ障害を持つ。
    /// HTTP への結び付けは <see cref="MockFileMakerEndpoints.MapMockFileMaker"/>。インスタンスごとに独立している (テストごとに作る)。
    /// </summary>
    public sealed partial class MockFileMaker : IDisposable
    {
        /// <summary>OData API のパス。</summary>
        public const string BasePath = "/fmi/odata/v4";

        readonly object _lock = new();
        readonly SqliteConnection _db;
        readonly List<MockTable> _tables;
        readonly Dictionary<MockTable, long> _lastSerial = new();
        readonly List<MockRecordedRequest> _requests = new();
        readonly List<Fault> _faults = new();
        readonly HashSet<(MockTable Table, long RowId)> _locked = new();

        static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        /// <summary>ファイル名 (URL の {db})。大文字・小文字は区別しない。</summary>
        public string Database { get; set; }

        /// <summary>Basic 認証のアカウント名 (大文字・小文字は区別しない)。</summary>
        public string User { get; set; }

        /// <summary>Basic 認証のパスワード (大文字・小文字を区別する)。</summary>
        public string Password { get; set; }

        /// <summary>連携用のアカウントの権限セットの名前 (アカウントを返すスクリプトが返す。既定 [Full Access])。</summary>
        public string PrivilegeSet { get; set; }

        /// <summary>連携用のアカウントのほかに認証を通すアカウント (ログインの確かめ用)。どのアカウントでも同じことができる (権限による違いは作っていない)。</summary>
        public List<MockAccount> Accounts { get; }

        /// <summary>値一覧 (システム表 FileMaker_ValueLists / FileMaker_ValueList_&lt;名前&gt; で返す)。</summary>
        public List<MockValueList> ValueLists { get; }

        /// <summary>値一覧のシステム表を返すか (false なら 404。値一覧を公開しない版の確かめ用)。既定 true。</summary>
        public bool PublishValueLists { get; set; } = true;

        /// <summary>スクリプト (POST {db}/Script.{名前})。</summary>
        public List<MockScript> Scripts { get; }

        /// <summary>1 回の応答の行数の上限。超える分は @odata.nextLink で返す (既定 10000)。</summary>
        public int MaxPageSize { get; set; }

        /// <summary>表の定義 (mock-data.json の順)。</summary>
        public IReadOnlyList<MockTable> Tables => _tables;

        MockFileMaker(MockDefinition definition)
        {
            Database = definition.Database;
            User = definition.User;
            Password = definition.Password;
            PrivilegeSet = definition.PrivilegeSet;
            Accounts = definition.Accounts;
            ValueLists = definition.ValueLists;
            Scripts = definition.Scripts;
            MaxPageSize = definition.MaxPageSize;
            _tables = definition.Tables;
            _db = new SqliteConnection("Data Source=:memory:");
            _db.Open();
            try
            {
                MockODataQuery.RegisterFunctions(_db);
                CreateTables();
                LoadRows(definition.Rows);
            }
            catch
            {
                _db.Dispose();
                throw;
            }
        }

        /// <summary>mock-data.json の形の JSON から作る。誤りがあれば InvalidDataException。</summary>
        public static MockFileMaker FromJson(string json)
        {
            using var document = JsonDocument.Parse(json, MockValues.JsonOptions);
            return new MockFileMaker(MockDefinition.Read(document.RootElement));
        }

        /// <summary>mock-data.json の形のファイルから作る。</summary>
        public static MockFileMaker FromFile(string path) => FromJson(File.ReadAllText(path));

        /// <summary>mock-data.json の形のオブジェクト (匿名型・Dictionary など。JSON にシリアライズして読む) から作る。</summary>
        public static MockFileMaker FromObject(object data) => FromJson(JsonSerializer.Serialize(data));

        public void Dispose() => _db.Dispose();

        MockTable? FindTable(string name) => _tables.FirstOrDefault(e => e.Name == name);

        /// <summary>名前で表を探す (大文字・小文字を区別する)。無ければ ArgumentException。</summary>
        public MockTable GetTable(string name) => FindTable(name) ?? throw new ArgumentException($"The table '{name}' does not exist.", nameof(name));

        // ---------------------------------------------------------------- 表とデータ

        void CreateTables()
        {
            foreach (var table in _tables)
            {
                var columns = new List<string> { $"{MockField.RowIdColumn} INTEGER PRIMARY KEY AUTOINCREMENT", $"{MockField.RowModIdColumn} INTEGER NOT NULL DEFAULT 0" };
                foreach (var field in table.Fields)
                {
                    var affinity = field.Type == MockFieldType.Number ? "NUMERIC" : "TEXT";
                    columns.Add(field.Calculation != null
                        ? $"{MockODataQuery.Quote(field.Name)} {affinity} GENERATED ALWAYS AS ({field.Calculation}) VIRTUAL"
                        : $"{MockODataQuery.Quote(field.Name)} {affinity}{(field.Unique ? " UNIQUE" : string.Empty)}");
                }
                try
                {
                    Execute($"create table {MockODataQuery.Quote(table.Name)} ({string.Join(", ", columns)})");
                }
                catch (SqliteException e)
                {
                    throw new InvalidDataException($"mock data: 表 '{table.Name}' を作れません (計算式の誤りなど): {e.Message}");
                }
            }
        }

        void LoadRows(List<(MockTable Table, JsonElement Row)> rows)
        {
            //シリアルは書いてある値のいちばん大きいものの次から振る
            foreach (var (table, row) in rows)
            {
                if (table.AutoKey == MockAutoKey.Serial && row.ValueKind == JsonValueKind.Object && row.TryGetProperty(table.Key.Name, out var v) &&
                    v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d))
                    _lastSerial[table] = Math.Max(_lastSerial.GetValueOrDefault(table), (long)decimal.Floor(d));
            }
            var index = new Dictionary<MockTable, int>();
            foreach (var (table, row) in rows)
            {
                var n = index[table] = index.GetValueOrDefault(table) + 1;
                string Where() => $"表 '{table.Name}' の {n} 行目";
                if (row.ValueKind != JsonValueKind.Object) throw new InvalidDataException($"mock data: {Where()} はオブジェクトにしてください。");
                var values = new List<(MockField, object?)>();
                foreach (var property in row.EnumerateObject())
                {
                    var field = table.FindField(property.Name);
                    if (field == null || field.IsComputed) throw new InvalidDataException($"mock data: {Where()}: '{property.Name}' は書けるフィールドではありません。");
                    var value = MockValues.FromJson(field, property.Value, out var error);
                    if (error != null) throw new InvalidDataException($"mock data: {Where()}: {error}");
                    values.Add((field, value));
                }
                try
                {
                    InsertCore(table, values);
                }
                catch (MockWriteException e)
                {
                    throw new InvalidDataException($"mock data: {Where()} を入れられません: {e.Message}");
                }
            }
        }

        void Execute(string sql)
        {
            using var command = _db.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }

        /// <summary>書き込みの失敗 (400)。</summary>
        sealed class MockWriteException : Exception
        {
            public MockWriteException(string code, string message) : base(message) => Code = code;
            public string Code { get; }
        }

        static MockWriteException UniqueError(MockTable table, SqliteException e)
        {
            //SQLite の文言 "UNIQUE constraint failed: 表.フィールド" からフィールドを探す
            var field = table.Fields.FirstOrDefault(f => e.Message.Contains($"{table.Name}.{f.Name}'", StringComparison.Ordinal) ||
                e.Message.EndsWith($"{table.Name}.{f.Name}", StringComparison.Ordinal));
            return new MockWriteException("504", $"The value of field '{field?.Name ?? "?"}' is not unique.");
        }

        static MockWriteException RequiredError(MockField field) => new("509", $"Field '{field.Name}' requires a valid value.");

        /// <summary>型の合わない値・必須の列を更新で空にしたとき (実物 26.0.3 は 400 / 8309。作成で必須の列が無いときは 509)。</summary>
        static MockWriteException IncompatibleTypes() => new("8309", "Incompatible types in assignment.");

        /// <summary>ほかの利用者が編集中 (ロック中) の行への書き込み (実物 26.0.3 は 400 / 301)。</summary>
        static MockWriteException LockedError() => new("301", "(301): Record is locked by another user");

        /// <summary>入力値の制限: 最大文字数 (実物 26.0.3 は 400 / 511)・値一覧のメンバー (400 / 506。値は大文字小文字も区別して比べる)。</summary>
        void CheckValidations(MockTable table, IEnumerable<(MockField Field, object? Value)> values)
        {
            foreach (var (field, value) in values)
            {
                if (value == null) continue;
                var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
                if (field.MaxLength is { } max && text.Length > max) throw new MockWriteException("511", $"Value in field '{field.Name}' exceeds the maximum number of allowed characters.");
                if (!field.MemberOfValueList) continue;
                var list = ValueLists.FirstOrDefault(e => e.Name == field.ValueList);
                if (list == null) continue;
                if (!list.Values.Any(e => e.Value == text)) throw new MockWriteException("506", $"Value in field '{field.Name}' is not from the value list '{list.Name}'.");
            }
        }

        /// <summary>行を足す。主キーの自動入力・必須・一意を確かめる。戻り値は ROWID。</summary>
        long InsertCore(MockTable table, List<(MockField Field, object? Value)> values)
        {
            var map = new Dictionary<MockField, object?>();
            foreach (var (field, value) in values) map[field] = value;
            if (table.AutoKey != MockAutoKey.None && map.GetValueOrDefault(table.Key) == null)
            {
                if (table.AutoKey == MockAutoKey.Serial)
                {
                    var next = _lastSerial.GetValueOrDefault(table) + 1;
                    _lastSerial[table] = next;
                    map[table.Key] = next;
                }
                else
                {
                    map[table.Key] = Guid.NewGuid().ToString("D").ToUpperInvariant();
                }
            }
            else if (table.AutoKey == MockAutoKey.Serial)
            {
                BumpSerial(table, map.GetValueOrDefault(table.Key));
            }
            var missing = table.Fields.FirstOrDefault(f => f.Required && map.GetValueOrDefault(f) == null);
            if (missing != null) throw RequiredError(missing);
            CheckValidations(table, map.Select(e => (e.Key, e.Value)));

            using var command = _db.CreateCommand();
            var given = map.Where(e => e.Value != null).ToList();
            for (var i = 0; i < given.Count; i++) command.Parameters.AddWithValue("@v" + i, given[i].Value);
            command.CommandText = given.Count == 0
                ? $"insert into {MockODataQuery.Quote(table.Name)} default values; select last_insert_rowid();"
                : $"insert into {MockODataQuery.Quote(table.Name)} ({string.Join(", ", given.Select(e => MockODataQuery.Quote(e.Key.Column)))}) " +
                  $"values ({string.Join(", ", given.Select((_, i) => "@v" + i))}); select last_insert_rowid();";
            try
            {
                return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            catch (SqliteException e) when (e.SqliteErrorCode == 19)
            {
                throw UniqueError(table, e);
            }
        }

        void BumpSerial(MockTable table, object? value)
        {
            var n = value switch { long l => l, double d => (long)Math.Floor(d), _ => (long?)null };
            if (n != null) _lastSerial[table] = Math.Max(_lastSerial.GetValueOrDefault(table), n.Value);
        }

        /// <summary>行を更新する (送られたフィールドだけ)。</summary>
        void UpdateCore(MockTable table, long rowId, List<(MockField Field, object? Value)> values)
        {
            if (IsLocked(table, rowId)) throw LockedError();
            //必須の列を更新で空 (null・"") にすると、実物 26.0.3 は 509 でなく 8309 (型の合わない値と同じ文言)
            if (values.Any(e => e.Field.Required && e.Value == null)) throw IncompatibleTypes();
            CheckValidations(table, values);
            if (values.Count == 0) return;
            using var command = _db.CreateCommand();
            command.CommandText = $"update {MockODataQuery.Quote(table.Name)} set {string.Join(", ", values.Select((e, i) => $"{MockODataQuery.Quote(e.Field.Column)} = @v{i}"))}, " +
                $"{MockField.RowModIdColumn} = {MockField.RowModIdColumn} + 1 where {MockField.RowIdColumn} = @rowid";
            for (var i = 0; i < values.Count; i++) command.Parameters.AddWithValue("@v" + i, values[i].Value ?? DBNull.Value);
            command.Parameters.AddWithValue("@rowid", rowId);
            try
            {
                command.ExecuteNonQuery();
            }
            catch (SqliteException e) when (e.SqliteErrorCode == 19)
            {
                throw UniqueError(table, e);
            }
            if (table.AutoKey == MockAutoKey.Serial)
            {
                var key = values.FirstOrDefault(e => e.Field == table.Key);
                if (key.Field != null) BumpSerial(table, key.Value);
            }
        }

        static string SelectList(IEnumerable<MockField> fields) => string.Join(", ", fields.Select(e => MockODataQuery.Quote(e.Column)));

        static List<object?[]> ReadRows(SqliteCommand command, int count)
        {
            var rows = new List<object?[]>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var row = new object?[count];
                for (var i = 0; i < count; i++) row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                rows.Add(row);
            }
            return rows;
        }

        object?[]? ReadRow(MockTable table, long rowId, List<MockField> fields)
        {
            using var command = _db.CreateCommand();
            command.CommandText = $"select {SelectList(fields)} from {MockODataQuery.Quote(table.Name)} where {MockField.RowIdColumn} = @rowid";
            command.Parameters.AddWithValue("@rowid", rowId);
            return ReadRows(command, fields.Count).FirstOrDefault();
        }

        long? FindRowId(MockTable table, object key) => FindRowId(table, table.Key, key);

        long? FindRowId(MockTable table, MockField keyField, object key)
        {
            using var command = _db.CreateCommand();
            command.CommandText = $"select {MockField.RowIdColumn} from {MockODataQuery.Quote(table.Name)} where {MockODataQuery.Quote(keyField.Column)} = @key";
            command.Parameters.AddWithValue("@key", key);
            var result = command.ExecuteScalar();
            return result == null ? null : Convert.ToInt64(result, CultureInfo.InvariantCulture);
        }

        // ---------------------------------------------------------------- テストから直接使う口

        static List<MockField> AllFields(MockTable table)
        {
            var fields = new List<MockField> { table.RowId, table.RowModId };
            fields.AddRange(table.Fields);
            return fields;
        }

        static IReadOnlyDictionary<string, object?> ToDictionary(List<MockField> fields, object?[] row)
        {
            var dictionary = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (var i = 0; i < fields.Count; i++) dictionary[fields[i].Name] = MockValues.ToClr(fields[i], row[i]);
            return dictionary;
        }

        /// <summary>
        /// 表の全部の行 (作った順)。値は string / decimal / DateOnly / TimeOnly / DateTime (壁時計) / null。どの表も "ROWID" と "ROWMODID" (long) を含む。
        /// </summary>
        public IReadOnlyList<IReadOnlyDictionary<string, object?>> GetRows(string table)
        {
            var t = GetTable(table);
            var fields = AllFields(t);
            lock (_lock)
            {
                using var command = _db.CreateCommand();
                command.CommandText = $"select {SelectList(fields)} from {MockODataQuery.Quote(t.Name)} order by {MockField.RowIdColumn}";
                return ReadRows(command, fields.Count).Select(row => ToDictionary(fields, row)).ToList();
            }
        }

        /// <summary>主キー (主キーの無い表は ROWID) で 1 行。無ければ null。</summary>
        public IReadOnlyDictionary<string, object?>? GetRow(string table, object key)
        {
            var t = GetTable(table);
            var value = MockValues.FromClr(t.Key, key, out var error);
            if (error != null || value == null) throw new ArgumentException(error ?? "The key must not be null.", nameof(key));
            var fields = AllFields(t);
            lock (_lock)
            {
                var rowId = FindRowId(t, value);
                var row = rowId == null ? null : ReadRow(t, rowId.Value, fields);
                return row == null ? null : ToDictionary(fields, row);
            }
        }

        /// <summary>
        /// 行を 1 つ足す (POST と同じ検証・自動入力)。値は .NET の値 (string / 数値 / bool (1/0) / DateOnly / TimeOnly / DateTime / DateTimeOffset / null) か、
        /// 要求と同じ書き方の文字列。戻り値は主キーの値 (主キーの無い表は ROWID)。足せなければ InvalidOperationException。
        /// </summary>
        public object AddRow(string table, IReadOnlyDictionary<string, object?> values)
        {
            var t = GetTable(table);
            var list = new List<(MockField, object?)>();
            foreach (var (name, value) in values)
            {
                var field = t.FindField(name);
                if (field == null || field.IsComputed) throw new InvalidOperationException($"'{name}' is not a writable field of table '{t.Name}'.");
                var v = MockValues.FromClr(field, value, out var error);
                if (error != null) throw new InvalidOperationException(error);
                list.Add((field, v));
            }
            lock (_lock)
            {
                try
                {
                    var rowId = InsertCore(t, list);
                    var key = ReadRow(t, rowId, new List<MockField> { t.Key })![0];
                    return MockValues.ToClr(t.Key, key)!;
                }
                catch (MockWriteException e)
                {
                    throw new InvalidOperationException(e.Message);
                }
            }
        }

        /// <summary>
        /// 主キー (主キーの無い表は ROWID) の行を、ほかの利用者が編集中 (ロック中) にする。ロック中の行への更新 (条件なし・条件つき)・削除は 400 / 301、
        /// 読み出しは通る (実物 26.0.3 で FileMaker のスクリプトが行を開いたまま待つ間に確かめた形)。無い行なら ArgumentException。
        /// </summary>
        public void LockRow(string table, object key)
        {
            var (t, rowId) = FindRowForTest(table, key);
            lock (_lock) _locked.Add((t, rowId));
        }

        /// <summary><see cref="LockRow"/> を解く。</summary>
        public void UnlockRow(string table, object key)
        {
            var (t, rowId) = FindRowForTest(table, key);
            lock (_lock) _locked.Remove((t, rowId));
        }

        (MockTable Table, long RowId) FindRowForTest(string table, object key)
        {
            var t = GetTable(table);
            var value = MockValues.FromClr(t.Key, key, out var error);
            if (error != null || value == null) throw new ArgumentException(error ?? "The key must not be null.", nameof(key));
            lock (_lock) return (t, FindRowId(t, value) ?? throw new ArgumentException($"The row {table}({key}) does not exist.", nameof(key)));
        }

        bool IsLocked(MockTable table, long rowId) => _locked.Contains((table, rowId));

        /// <summary>表の行を全部消す。</summary>
        public void ClearRows(string table)
        {
            var t = GetTable(table);
            lock (_lock) Execute($"delete from {MockODataQuery.Quote(t.Name)}");
        }

        // ---------------------------------------------------------------- 要求の記録

        /// <summary>受けた要求 (古い順。認証に失敗した要求・障害を仕込んだ要求も含む)。</summary>
        public IReadOnlyList<MockRecordedRequest> Requests
        {
            get
            {
                lock (_lock) return _requests.ToList();
            }
        }

        /// <summary>要求の記録を消す。</summary>
        public void ClearRequests()
        {
            lock (_lock) _requests.Clear();
        }

        void Record(MockRequest request)
        {
            var query = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (key, value) in request.Query) query[key] = value;
            lock (_lock)
            {
                _requests.Add(new MockRecordedRequest
                {
                    Method = request.Method,
                    PathAndQuery = request.PathAndQuery,
                    Segments = request.Segments,
                    Query = query,
                    Body = string.IsNullOrEmpty(request.Body) ? null : request.Body,
                    Prefer = request.Prefer,
                    IfMatch = request.IfMatch,
                    Accept = request.Accept,
                    ContentType = request.ContentType,
                });
            }
        }

        // ---------------------------------------------------------------- 障害を仕込む口

        enum FaultTiming { Delay, Before, AfterWrite }

        sealed class Fault
        {
            public FaultTiming Timing { get; init; }
            public string? Method { get; init; }
            public int Remaining { get; set; }
            public int Status { get; init; }
            public bool Disconnect { get; init; }
            public TimeSpan Delay { get; init; }
            public string? Code { get; init; }
            public string? Message { get; init; }
        }

        void AddFault(Fault fault)
        {
            if (fault.Remaining < 1) throw new ArgumentOutOfRangeException("count", "count must be 1 or more.");
            lock (_lock) _faults.Add(fault);
        }

        Fault? TakeFault(FaultTiming timing, string method)
        {
            lock (_lock)
            {
                var fault = _faults.FirstOrDefault(e => e.Timing == timing && e.Remaining > 0 &&
                    (e.Method == null || string.Equals(e.Method, method, StringComparison.OrdinalIgnoreCase)));
                if (fault == null) return null;
                if (--fault.Remaining == 0) _faults.Remove(fault);
                return fault;
            }
        }

        /// <summary>次の count 回の要求 (method を指定すればそのメソッドだけ) に、何も実行せずに status のエラーを返す。</summary>
        public void FailNext(int status, int count = 1, string? method = null, string? code = null, string? message = null)
            => AddFault(new Fault { Timing = FaultTiming.Before, Status = status, Remaining = count, Method = method, Code = code, Message = message });

        /// <summary>次の count 回の要求に、何も実行せずに接続を切る。</summary>
        public void DisconnectNext(int count = 1, string? method = null)
            => AddFault(new Fault { Timing = FaultTiming.Before, Disconnect = true, Remaining = count, Method = method });

        /// <summary>次の count 回の要求を、delay だけ待ってから処理する (タイムアウトの確かめ用)。</summary>
        public void DelayNext(TimeSpan delay, int count = 1, string? method = null)
            => AddFault(new Fault { Timing = FaultTiming.Delay, Delay = delay, Remaining = count, Method = method });

        /// <summary>次の count 回の書き込み (POST / PATCH / DELETE のうち成功したもの) を、実行したうえで status のエラーにする。</summary>
        public void FailAfterWrite(int status = 500, int count = 1, string? method = null)
            => AddFault(new Fault { Timing = FaultTiming.AfterWrite, Status = status, Remaining = count, Method = method });

        /// <summary>次の count 回の書き込み (成功したもの) を、実行したうえで接続を切る。</summary>
        public void DisconnectAfterWrite(int count = 1, string? method = null)
            => AddFault(new Fault { Timing = FaultTiming.AfterWrite, Disconnect = true, Remaining = count, Method = method });

        /// <summary>仕込んだ障害を全部取り消す。</summary>
        public void ClearFaults()
        {
            lock (_lock) _faults.Clear();
        }

        static MockResponse FaultResponse(Fault fault)
            => fault.Disconnect ? new MockResponse { Abort = true }
                : Error(fault.Status, fault.Code ?? "-1", fault.Message ?? $"Injected fault (HTTP {fault.Status.ToString(CultureInfo.InvariantCulture)}).");

        // ---------------------------------------------------------------- 応答

        /// <summary>FileMaker の形のエラー {"error":{"code","message"}}。</summary>
        public static MockResponse Error(int status, string code, string message)
            => Json(status, w =>
            {
                w.WriteStartObject();
                w.WriteStartObject("error");
                w.WriteString("code", code);
                w.WriteString("message", message);
                w.WriteEndObject();
                w.WriteEndObject();
            });

        static MockResponse Json(int status, Action<Utf8JsonWriter> write)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, WriterOptions)) write(writer);
            var response = new MockResponse { Status = status, Body = Encoding.UTF8.GetString(stream.ToArray()) };
            response.Headers["OData-Version"] = "4.0";
            return response;
        }

        static MockResponse NoContent()
        {
            var response = new MockResponse { Status = 204 };
            response.Headers["OData-Version"] = "4.0";
            return response;
        }

        static void WriteRow(Utf8JsonWriter w, List<MockField> fields, object?[] row)
        {
            for (var i = 0; i < fields.Count; i++)
            {
                w.WritePropertyName(fields[i].Name);
                MockValues.WriteJson(w, fields[i], row[i]);
            }
        }

        // ---------------------------------------------------------------- 要求の処理

        /// <summary>要求を 1 つ処理する (記録 → 障害 → 認証 → 処理)。</summary>
        public async Task<MockResponse> HandleAsync(MockRequest request, CancellationToken cancellationToken = default)
        {
            Record(request);
            var delay = TakeFault(FaultTiming.Delay, request.Method);
            if (delay != null) await Task.Delay(delay.Delay, cancellationToken);
            var before = TakeFault(FaultTiming.Before, request.Method);
            if (before != null) return FaultResponse(before);
            //URL の長さ (実物 26.0.3 (Linux) は パス + 問い合わせ が 8,176 バイトを超えると 414・本文は HTML。FileMaker に届く前に断られる)
            if (MaxUrlBytes < Encoding.UTF8.GetByteCount(request.PathAndQuery)) return UriTooLong();

            var account = Authenticate(request.Authorization);
            if (account == null || account.Inactive)
            {
                //無効にしたアカウントは正しいパスワードでも 401 / 210 (実物 26.0.3)
                var unauthorized = account == null ? Error(401, "212", "(212): Invalid account/password") : Error(401, "210", "(210): User account is inactive");
                unauthorized.Headers["WWW-Authenticate"] = "Basic realm=\"FileMaker\"";
                return unauthorized;
            }
            try
            {
                //受けたままの問い合わせで、区切りのカンマ・日時のコロンが符号化されていれば 400 (実物 26.0.3)
                MockODataQuery.CheckRawQuery(request.PathAndQuery);
                return Route(request, account);
            }
            catch (MockODataException e)
            {
                return Error(400, e.Code, e.Message);
            }
            catch (MockWriteException e)
            {
                return Error(400, e.Code, e.Message);
            }
        }

        /// <summary>受け付ける URL (パス + 問い合わせ) の長さ (バイト)。実物 26.0.3 (Linux) で 8,176 バイトまで 200・8,177 バイトから 414。</summary>
        public const int MaxUrlBytes = 8176;

        /// <summary>長すぎる URL (実物 26.0.3 の Web サーバーが返す 414。本文は HTML)。</summary>
        static MockResponse UriTooLong()
            => new()
            {
                Status = 414,
                Body = "<html>\r\n<head><title>414 Request-URI Too Large</title></head>\r\n<body>\r\n<center><h1>414 Request-URI Too Large</h1></center>\r\n</body>\r\n</html>\r\n",
                ContentType = "text/html",
            };

        //認証を通ったアカウント。通らなければ null
        MockAccount? Authenticate(string? authorization)
        {
            const string prefix = "Basic ";
            if (authorization == null || !authorization.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
            string text;
            try
            {
                text = Encoding.UTF8.GetString(Convert.FromBase64String(authorization[prefix.Length..].Trim()));
            }
            catch (FormatException)
            {
                return null;
            }
            var colon = text.IndexOf(':');
            if (colon < 0) return null;
            var (user, password) = (text[..colon], text[(colon + 1)..]);
            List<MockAccount> accounts;
            lock (_lock) accounts = Accounts.ToList();
            accounts.Insert(0, new MockAccount { User = User, Password = Password, PrivilegeSet = PrivilegeSet });
            return accounts.FirstOrDefault(e => string.Equals(e.User, user, StringComparison.OrdinalIgnoreCase) && e.Password == password);
        }

        /// <summary>
        /// 開けないファイル (URL の {db} が無い)。実物 26.0.3 は 501 + 802。$metadata は XML のエラー
        /// (&lt;m:error&gt;&lt;m:code&gt;802&lt;/m:code&gt;&lt;m:message&gt;...&lt;/m:message&gt;&lt;/m:error&gt;)。
        /// </summary>
        static MockResponse FileNotOpened(bool metadata)
        {
            const string message = "(802): Unable to open file";
            if (!metadata) return Error(501, "802", message);
            var response = new MockResponse
            {
                Status = 501,
                Body = "<?xml version=\"1.0\" encoding=\"utf-8\"?><m:error xmlns:m=\"http://docs.oasis-open.org/odata/ns/metadata\"><m:code>802</m:code><m:message>" +
                    message + "</m:message></m:error>",
                ContentType = "application/xml",
            };
            response.Headers["OData-Version"] = "4.0";
            return response;
        }

        /// <summary>無い表 (実物 26.0.3 は 404 + -1020)。</summary>
        internal static MockResponse TableNotFound(string table) => Error(404, "-1020", $"Table '{table}' not defined in database");

        static MockResponse MethodNotAllowed(MockRequest request) => Error(405, "960", $"The method {request.Method} is not allowed for this resource.");

        static MockResponse Unsupported(MockRequest request) => Error(400, "960", $"This mock does not support {request.Method} {request.PathAndQuery}.");

        MockResponse Route(MockRequest request, MockAccount account)
        {
            var segments = request.Segments;
            var method = request.Method.ToUpperInvariant();
            if (segments.Count == 0) return method == "GET" ? DatabaseList(request) : MethodNotAllowed(request);
            if (!string.Equals(segments[0], Database, StringComparison.OrdinalIgnoreCase))
                return FileNotOpened(segments.Count == 2 && segments[1] == "$metadata");
            if (segments.Count == 1) return method == "GET" ? ServiceDocument(request) : MethodNotAllowed(request);
            if (segments[1] == "$metadata")
            {
                if (segments.Count != 2) return Unsupported(request);
                return method == "GET" ? Metadata() : MethodNotAllowed(request);
            }
            if (segments[1].StartsWith('$')) return Unsupported(request);
            if (segments[1].StartsWith(ScriptPrefix, StringComparison.Ordinal))
            {
                if (segments.Count != 2) return Unsupported(request);
                return method == "POST" ? RunScript(segments[1][ScriptPrefix.Length..], request, account) : MethodNotAllowed(request);
            }
            if (FindTable(segments[1]) == null && (segments[1] == ValueListsTable || segments[1].StartsWith(ValueListTablePrefix, StringComparison.Ordinal)))
            {
                if (segments.Count != 2) return Unsupported(request);
                return method == "GET" ? ReadValueListTable(segments[1], request) : MethodNotAllowed(request);
            }

            var resource = segments[1];
            string? keyText = null;
            var paren = resource.IndexOf('(');
            if (0 <= paren)
            {
                if (!resource.EndsWith(')')) return Error(400, "960", $"Invalid resource path '{resource}'.");
                keyText = resource[(paren + 1)..^1];
                resource = resource[..paren];
            }
            var table = FindTable(resource);
            if (table == null) return TableNotFound(resource);

            //{表}/$count (件数だけ。text/plain)
            if (segments.Count == 3 && segments[2] == "$count" && keyText == null)
                return method == "GET" ? CountRows(table, request) : MethodNotAllowed(request);
            //{表}(キー)/{フィールド}/$value (オブジェクトフィールドの中身)
            if (segments.Count == 4 && segments[3] == "$value" && keyText != null)
            {
                if (method != "GET") return MethodNotAllowed(request);
                var (valueKeyField, valueKeyText) = ParseNamedKey(table, keyText);
                if (valueKeyField == null) return Error(400, "960", $"This mock supports only ROWID=n as a named key ('{keyText}').");
                return ReadContainerValue(table, valueKeyField, MockODataQuery.ParseKey(valueKeyText), segments[2], request);
            }
            if (segments.Count != 2) return Unsupported(request);

            if (keyText == null)
            {
                var hasFilter = request.Query.Any(e => e.Key == "$filter");
                return method switch
                {
                    "GET" => QueryRows(table, request),
                    "POST" => Create(table, request),
                    //条件つきの書き込み ({表}?$filter=...)
                    "PATCH" when hasFilter => UpdateWhere(table, request),
                    "DELETE" when hasFilter => DeleteWhere(table, request),
                    _ => MethodNotAllowed(request),
                };
            }
            //キーは 'C-100' / 100 か、ROWID=11 (主キーのある表でも ROWID で指せる。作成の Location はこの形)
            var (keyField, keyLiteral) = ParseNamedKey(table, keyText);
            if (keyField == null) return Error(400, "960", $"This mock supports only ROWID=n as a named key ('{keyText}').");
            var key = MockODataQuery.ParseKey(keyLiteral);
            return method switch
            {
                "GET" => ReadOne(table, keyField, key, request),
                "PATCH" => Update(table, keyField, key, request),
                "DELETE" => Delete(table, keyField, key, request),
                _ => MethodNotAllowed(request),
            };
        }

        //キーの書式: 'C-100' / 100 は主キー、ROWID=11 は ROWID。ほかの名前付きのキーは (null, ...)
        static (MockField? Field, string Literal) ParseNamedKey(MockTable table, string keyText)
        {
            if (keyText.StartsWith('\'') || !keyText.Contains('=')) return (table.Key, keyText);
            var name = keyText[..keyText.IndexOf('=')].Trim();
            if (name != MockField.RowIdName) return (null, keyText);
            return (table.RowId, keyText[(keyText.IndexOf('=') + 1)..]);
        }

        /// <summary>
        /// GET {表}(キー)/{フィールド}/$value。オブジェクトフィールドの中身を、保存した種類の Content-Type で返す。
        /// Content-Disposition は実物 26.0.3 と同じ attachment; filename="名前" で、名前は UTF-8 のバイトをそのまま入れる (RFC 5987 の filename* は付けない)。
        /// 空のフィールドは 204 (OData v4 の $value で値が null のとき)。Accept が application/octet-stream だけなら、中身でなくファイル名を text/plain で返す (第三者の資料の報告)。
        /// オブジェクトでないフィールドは 400。
        /// </summary>
        MockResponse ReadContainerValue(MockTable table, MockField keyField, MockLiteral key, string fieldName, MockRequest request)
        {
            GetOptions(request);
            var field = table.FindField(fieldName);
            if (field == null) return Error(404, "102", $"The field '{fieldName}' does not exist in table '{table.Name}'.");
            if (field.Type != MockFieldType.Container) return Error(400, "960", $"This mock supports $value only for container fields ('{fieldName}' is {field.EdmType}).");
            var value = KeyValue(keyField, key);
            object?[]? row;
            lock (_lock)
            {
                var rowId = FindRowId(table, keyField, value);
                row = rowId == null ? null : ReadRow(table, rowId.Value, new List<MockField> { field });
            }
            if (row == null) return RecordNotFound(table, keyField, key);
            var container = MockValues.ReadContainer(row[0]);
            if (container == null) return NoContent();
            var accept = (request.Accept ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(e => e.Split(';')[0].Trim()).ToList();
            if (accept.Count != 0 && accept.All(e => string.Equals(e, "application/octet-stream", StringComparison.OrdinalIgnoreCase)))
                return new MockResponse { Status = 200, Body = container.Name, ContentType = "text/plain" };
            var response = new MockResponse { Status = 200, BodyBytes = container.Content, ContentType = container.ContentType };
            response.Headers["Content-Disposition"] = $"attachment; filename=\"{RawUtf8Header(container.Name)}\"";
            return response;
        }

        /// <summary>
        /// ヘッダーの値に UTF-8 のバイトをそのまま入れるための文字 (UTF-8 の 1 バイトを 1 文字 (Latin-1) に写す)。
        /// TestServer はこの文字をそのまま HttpClient に渡し、Kestrel は Program.cs の ResponseHeaderEncodingSelector (Latin-1) で 1 文字 1 バイトに書く。
        /// どちらもクライアントから見て実物と同じバイト列 (= .NET の HttpClient が Latin-1 で読んだ文字) になる。
        /// </summary>
        internal static string RawUtf8Header(string value) => Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(value));

        /// <summary>$ で始まるクエリを取り出す。allowed 以外・2 回目は 400。$ で始まらないものは無視する。</summary>
        static Dictionary<string, string> GetOptions(MockRequest request, params string[] allowed)
        {
            var options = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (key, value) in request.Query)
            {
                if (!key.StartsWith('$')) continue;
                if (!allowed.Contains(key, StringComparer.Ordinal)) throw MockODataException.Syntax($"The query option '{key}' is not supported here.");
                if (!options.TryAdd(key, value)) throw MockODataException.Syntax($"The query option '{key}' is given twice.");
            }
            return options;
        }

        static int? ReadCount(Dictionary<string, string> options, string name)
        {
            if (!options.TryGetValue(name, out var text)) return null;
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n)) throw MockODataException.Syntax($"The value of {name} must be a non-negative integer.");
            return n;
        }

        string DatabaseUrl(MockRequest request) => $"{request.BaseUrl}{BasePath}/{Uri.EscapeDataString(Database)}";

        MockResponse DatabaseList(MockRequest request)
            => Json(200, w =>
            {
                w.WriteStartObject();
                w.WriteString("@odata.context", $"{request.BaseUrl}{BasePath}/$metadata");
                w.WriteStartArray("value");
                w.WriteStartObject();
                w.WriteString("name", Database);
                w.WriteString("kind", "EntityContainer");
                w.WriteString("url", Uri.EscapeDataString(Database));
                w.WriteEndObject();
                w.WriteEndArray();
                w.WriteEndObject();
            });

        MockResponse ServiceDocument(MockRequest request)
            => Json(200, w =>
            {
                w.WriteStartObject();
                w.WriteString("@odata.context", $"{DatabaseUrl(request)}/$metadata");
                w.WriteStartArray("value");
                foreach (var table in _tables)
                {
                    w.WriteStartObject();
                    w.WriteString("name", table.Name);
                    w.WriteString("kind", "EntitySet");
                    w.WriteString("url", table.Name);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            });

        /// <summary>$metadata の型の名前空間 (実物の形: com.filemaker.odata.&lt;ファイル&gt;.fmp12)。</summary>
        string MetadataNamespace => $"com.filemaker.odata.{Database}.fmp12";

        /// <summary>
        /// 実物 (OData Engine 22.x の公開された $metadata) の形: 型名は表名に _ を付けたもの (表名と一致しない)・主キーの無い表は Key を書かない・
        /// ROWID / ROWMODID は Property に並べない・計算フィールドは Calculation と Permissions (Read)・主キーの自動入力は AutoGenerated・
        /// 型に BestRowID (ROWID) と RowVersion (ROWMODID)。
        /// </summary>
        MockResponse Metadata()
        {
            const string edmx = "http://docs.oasis-open.org/odata/ns/edmx";
            const string edm = "http://docs.oasis-open.org/odata/ns/edm";
            using var stream = new MemoryStream();
            using (var w = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true }))
            {
                w.WriteStartDocument();
                w.WriteStartElement("edmx", "Edmx", edmx);
                w.WriteAttributeString("Version", "4.01");
                w.WriteStartElement("edmx", "DataServices", edmx);
                w.WriteStartElement("Schema", edm);
                w.WriteAttributeString("Namespace", MetadataNamespace);
                WriteAnnotation(w, edm, "ServerVersion", "String", "FileMaker.Mock");
                for (var t = 0; t < _tables.Count; t++)
                {
                    var table = _tables[t];
                    w.WriteStartElement("EntityType", edm);
                    w.WriteAttributeString("Name", table.Name + "_");
                    WriteAnnotation(w, edm, "com.filemaker.odata.TableID", "String", $"FMTID:{1065088 + t + 1}");
                    if (table.HasPrimaryKey)
                    {
                        w.WriteStartElement("Key", edm);
                        w.WriteStartElement("PropertyRef", edm);
                        w.WriteAttributeString("Name", table.Key.Name);
                        w.WriteEndElement();
                        w.WriteEndElement();
                    }
                    for (var f = 0; f < table.Fields.Count; f++)
                    {
                        var field = table.Fields[f];
                        w.WriteStartElement("Property", edm);
                        w.WriteAttributeString("Name", field.Name);
                        w.WriteAttributeString("Type", field.EdmType);
                        if (field.Required) w.WriteAttributeString("Nullable", "false");
                        WriteAnnotation(w, edm, "com.filemaker.odata.FieldID", "String", $"FMFID:{(t + 1) * 1000 + f + 1}");
                        if (field == table.Key && table.AutoKey != MockAutoKey.None) WriteAnnotation(w, edm, "com.filemaker.odata.AutoGenerated", "Bool", "true");
                        if (field.ValueList != null) WriteAnnotation(w, edm, "com.filemaker.odata.EnumType", "String", field.ValueList);
                        if (field.Calculation != null)
                        {
                            WriteAnnotation(w, edm, "com.filemaker.odata.Calculation", "Bool", "true");
                            w.WriteStartElement("Annotation", edm);
                            w.WriteAttributeString("Term", "Org.OData.Core.V1.Permissions");
                            w.WriteElementString("EnumMember", edm, "Org.OData.Core.V1.Permission/Read");
                            w.WriteEndElement();
                        }
                        w.WriteEndElement();
                    }
                    WriteAnnotation(w, edm, "com.filemaker.odata.BestRowID", "String", MockField.RowIdName);
                    WriteAnnotation(w, edm, "com.filemaker.odata.RowVersion", "String", MockField.RowModIdName);
                    w.WriteEndElement();
                }
                //値一覧 (実物 26.0.3 の形: <EnumType Name="値一覧の名前"><Member Name="値"/>...</EnumType>。表示名は出ない)
                foreach (var list in ValueLists)
                {
                    w.WriteStartElement("EnumType", edm);
                    w.WriteAttributeString("Name", list.Name);
                    foreach (var value in list.Values.Select(e => e.Value))
                    {
                        w.WriteStartElement("Member", edm);
                        w.WriteAttributeString("Name", value);
                        w.WriteEndElement();
                    }
                    w.WriteEndElement();
                }
                //スクリプト (実物 26.0.3 の形: <Action Name="Script.名前"> + 注釈 com.filemaker.odata.ScriptID = "FMSID:n"。EntityContainer に ActionImport)
                for (var s = 0; s < Scripts.Count; s++)
                {
                    w.WriteStartElement("Action", edm);
                    w.WriteAttributeString("Name", ScriptPrefix + Scripts[s].Name);
                    w.WriteStartElement("Parameter", edm);
                    w.WriteAttributeString("Name", "scriptParameterValue");
                    w.WriteAttributeString("Type", "Edm.String");
                    w.WriteEndElement();
                    w.WriteStartElement("ReturnType", edm);
                    w.WriteAttributeString("Type", "Edm.String");
                    w.WriteEndElement();
                    WriteAnnotation(w, edm, "com.filemaker.odata.ScriptID", "String", ScriptId(s));
                    w.WriteEndElement();
                }
                w.WriteStartElement("EntityContainer", edm);
                w.WriteAttributeString("Name", Database + ".fmp12");
                foreach (var table in _tables)
                {
                    w.WriteStartElement("EntitySet", edm);
                    w.WriteAttributeString("Name", table.Name);
                    w.WriteAttributeString("EntityType", $"{MetadataNamespace}.{table.Name}_");
                    WriteAnnotation(w, edm, "Org.OData.Core.V1.ResourcePath", "String", table.Name);
                    w.WriteEndElement();
                }
                foreach (var script in Scripts)
                {
                    w.WriteStartElement("ActionImport", edm);
                    w.WriteAttributeString("Name", ScriptPrefix + script.Name);
                    w.WriteAttributeString("Action", $"{MetadataNamespace}.{ScriptPrefix}{script.Name} ");
                    w.WriteEndElement();
                }
                w.WriteEndElement();
                w.WriteEndElement();
                w.WriteEndElement();
                w.WriteEndElement();
                w.WriteEndDocument();
            }
            var response = new MockResponse { Status = 200, Body = Encoding.UTF8.GetString(stream.ToArray()), ContentType = "application/xml" };
            response.Headers["OData-Version"] = "4.0";
            return response;
        }

        static void WriteAnnotation(XmlWriter w, string ns, string term, string kind, string value)
        {
            w.WriteStartElement("Annotation", ns);
            w.WriteAttributeString("Term", term);
            w.WriteAttributeString(kind, value);
            w.WriteEndElement();
        }

        static List<MockField> ResolveSelect(MockTable table, Dictionary<string, string> options)
        {
            if (!options.TryGetValue("$select", out var text)) return table.DefaultOutputFields();
            var fields = new List<MockField>();
            foreach (var name in MockODataQuery.ParseSelect(text))
            {
                var field = MockODataQuery.ResolveField(table, name);
                if (!fields.Contains(field)) fields.Add(field);
            }
            return fields;
        }

        string ContextUrl(MockRequest request, MockTable table, Dictionary<string, string> options, bool entity)
        {
            var select = options.TryGetValue("$select", out var s) ? $"({s})" : string.Empty;
            return $"{DatabaseUrl(request)}/$metadata#{table.Name}{select}{(entity ? "/$entity" : string.Empty)}";
        }

        MockResponse QueryRows(MockTable table, MockRequest request)
        {
            if (request.Query.Any(e => e.Key == "$apply")) return ApplyRows(table, request);
            var options = GetOptions(request, "$filter", "$select", "$orderby", "$top", "$skip", "$count", "$skiptoken");
            var fields = ResolveSelect(table, options);
            MockFilterNode? filter = null;
            if (options.TryGetValue("$filter", out var filterText)) filter = MockODataQuery.ParseFilter(filterText);
            var orderBy = new List<(MockField Field, bool Descending)>();
            if (options.TryGetValue("$orderby", out var orderText))
            {
                foreach (var (name, descending) in MockODataQuery.ParseOrderBy(orderText)) orderBy.Add((MockODataQuery.ResolveField(table, name), descending));
            }
            var top = ReadCount(options, "$top");
            //続きのリンクの $skiptoken は読み飛ばす行の数 (このモックの形。実物の $skiptoken の中身は確かめていない)
            var skip = (ReadCount(options, "$skip") ?? 0) + (ReadCount(options, "$skiptoken") ?? 0);
            var withCount = false;
            if (options.TryGetValue("$count", out var countText))
            {
                withCount = countText switch
                {
                    "true" => true,
                    "false" => false,
                    _ => throw MockODataException.Syntax("The value of $count must be true or false."),
                };
            }

            var pageSize = Math.Max(1, MaxPageSize);
            var limit = top == null ? pageSize : Math.Min(top.Value, pageSize);
            List<object?[]> rows;
            long? count = null;
            lock (_lock)
            {
                using var command = _db.CreateCommand();
                var where = filter == null ? string.Empty : " where " + MockODataQuery.ToSql(filter, table, command);
                //並びが同じ行は作った順 (毎回同じ順になるように)
                var order = string.Join(", ", orderBy.Select(e => MockODataQuery.Quote(e.Field.Column) + (e.Descending ? " desc" : string.Empty)).Append(MockField.RowIdColumn));
                command.CommandText = $"select {SelectList(fields)} from {MockODataQuery.Quote(table.Name)}{where} order by {order} " +
                    $"limit {(limit + 1).ToString(CultureInfo.InvariantCulture)} offset {skip.ToString(CultureInfo.InvariantCulture)}";
                rows = ReadRows(command, fields.Count);
                if (withCount)
                {
                    command.CommandText = $"select count(*) from {MockODataQuery.Quote(table.Name)}{where}";
                    count = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
                }
            }
            var hasMore = rows.Count > limit && (top == null || top.Value > limit);
            if (rows.Count > limit) rows.RemoveRange(limit, rows.Count - limit);

            //続き (実物 26.0.3: 1 回の応答は 10,000 行まで・続きは短い名前の @nextLink で、$skiptoken を付けた URL)
            string? nextLink = null;
            if (hasMore)
            {
                var query = request.Query.Where(e => e.Key is not ("$skip" or "$top" or "$skiptoken")).ToList();
                if (top != null) query.Add(new("$top", (top.Value - limit).ToString(CultureInfo.InvariantCulture)));
                query.Add(new("$skiptoken", (skip + limit).ToString(CultureInfo.InvariantCulture)));
                nextLink = $"{DatabaseUrl(request)}/{Uri.EscapeDataString(table.Name)}?" +
                    string.Join("&", query.Select(e => EscapeQueryName(e.Key) + "=" + EscapeQueryValue(e.Value)));
            }

            return Json(200, w =>
            {
                w.WriteStartObject();
                w.WriteString("@odata.context", ContextUrl(request, table, options, false));
                //実物 26.0.3 は短い名前 (@count)
                if (count != null) w.WriteNumber("@count", count.Value);
                w.WriteStartArray("value");
                foreach (var row in rows)
                {
                    w.WriteStartObject();
                    WriteRow(w, fields, row);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                if (nextLink != null) w.WriteString("@nextLink", nextLink);
                w.WriteEndObject();
            });
        }

        /// <summary>
        /// GET {表}?[$filter=...&amp;]$apply=groupby((...),aggregate(...)) / aggregate(...)[&amp;$orderby=...&amp;$top=N&amp;$skip=M]。コネクターが送る形だけ (ほかの $ オプションと一緒は 400)。
        /// 実物 26.0.3 と同じく、$filter は集計の前に当て、$apply の filter(...) の変換は 400 / -1002。$orderby (軸の名前か別名) / $top / $skip は集計の結果に当てる。
        /// 応答は {"value":[{軸のフィールド..., "別名@type": 型, 別名: 値}]}。集計値は数値 (型の注釈は Edm.Decimal)、最小・最大はフィールドの型 (注釈もフィールドの型)。
        /// 行が無いとき、軸なしは 1 行 (重なりなしの件数 0・ほかは null)、軸ありは 0 行 (実物 26.0.3 と同じ)。
        /// 1 回の応答は <see cref="ApplyMaxRows"/> 組まで。超える分は黙って切り、続きのリンクを付けない (実物 26.0.3 と同じ)。
        /// </summary>
        MockResponse ApplyRows(MockTable table, MockRequest request)
        {
            var options = GetOptions(request, "$apply", "$filter", "$orderby", "$top", "$skip");
            var apply = MockODataQuery.ParseApply(options["$apply"]);
            MockFilterNode? filter = null;
            if (options.TryGetValue("$filter", out var filterText)) filter = MockODataQuery.ParseFilter(filterText);
            var groups = apply.GroupBy.Select(e => MockODataQuery.ResolveField(table, e)).Distinct().ToList();
            var items = apply.Aggregates.Select(e => (Field: MockODataQuery.ResolveField(table, e.Field), e.Function, e.Alias)).ToList();
            var names = new HashSet<string>(groups.Select(e => e.Name), StringComparer.Ordinal);
            foreach (var item in items)
            {
                if (!names.Add(item.Alias)) throw MockODataException.Syntax($"The alias '{item.Alias}' is used twice.");
                if (item.Function is "sum" or "average" && !(item.Field.IsSystem || item.Field.Type == MockFieldType.Number))
                    throw MockODataException.Syntax($"{item.Function} is supported only for number fields ('{item.Field.Name}' is {item.Field.EdmType}).");
            }
            //並び: 軸の名前か別名。同じ組は軸の並びで (毎回同じ順になるように)
            var order = new List<string>();
            if (options.TryGetValue("$orderby", out var orderText))
            {
                foreach (var (name, descending) in MockODataQuery.ParseOrderBy(orderText))
                {
                    var g = groups.FindIndex(e => e.Name == name);
                    var a = items.FindIndex(e => e.Alias == name);
                    if (g < 0 && a < 0) throw MockODataException.FieldNotFound(name);
                    order.Add("c" + (g >= 0 ? g : groups.Count + a).ToString(CultureInfo.InvariantCulture) + (descending ? " desc" : string.Empty));
                }
            }
            order.AddRange(groups.Select((_, i) => "c" + i.ToString(CultureInfo.InvariantCulture)));
            var top = ReadCount(options, "$top");
            var skip = ReadCount(options, "$skip") ?? 0;
            var limit = Math.Min(top ?? int.MaxValue, ApplyMaxRows);
            List<object?[]> rows;
            lock (_lock)
            {
                using var command = _db.CreateCommand();
                var where = filter == null ? string.Empty : " where " + MockODataQuery.ToSql(filter, table, command);
                var select = groups.Select(e => MockODataQuery.Quote(e.Column)).Concat(items.Select(e =>
                {
                    var column = MockODataQuery.Quote(e.Field.Column);
                    return e.Function switch
                    {
                        "sum" => $"sum({column})",
                        "min" => $"min({column})",
                        "max" => $"max({column})",
                        "average" => $"avg({column})",
                        _ => $"count(distinct {column})",
                    };
                }));
                var groupBy = groups.Count == 0 ? string.Empty : " group by " + string.Join(", ", groups.Select(e => MockODataQuery.Quote(e.Column)));
                var orderBy = order.Count == 0 ? string.Empty : " order by " + string.Join(", ", order);
                command.CommandText = $"select {string.Join(", ", select.Select((e, i) => e + " as c" + i.ToString(CultureInfo.InvariantCulture)))} " +
                    $"from {MockODataQuery.Quote(table.Name)}{where}{groupBy}{orderBy} limit {limit.ToString(CultureInfo.InvariantCulture)} offset {skip.ToString(CultureInfo.InvariantCulture)}";
                rows = ReadRows(command, groups.Count + items.Count);
            }
            return Json(200, w =>
            {
                w.WriteStartObject();
                w.WriteString("@odata.context", $"{DatabaseUrl(request)}/$metadata#{table.Name}({string.Join(",", groups.Select(e => e.Name).Concat(items.Select(e => e.Alias)))})");
                w.WriteStartArray("value");
                foreach (var row in rows)
                {
                    w.WriteStartObject();
                    for (var i = 0; i < groups.Count; i++)
                    {
                        w.WritePropertyName(groups[i].Name);
                        MockValues.WriteJson(w, groups[i], row[i]);
                    }
                    for (var i = 0; i < items.Count; i++)
                    {
                        var value = row[groups.Count + i];
                        w.WriteString(items[i].Alias + "@type", items[i].Function is "min" or "max" ? items[i].Field.EdmType : "Edm.Decimal");
                        w.WritePropertyName(items[i].Alias);
                        if (value == null) w.WriteNullValue();
                        else if (items[i].Function is "min" or "max") MockValues.WriteJson(w, items[i].Field, value);
                        else if (value is long l) w.WriteNumberValue(l);
                        else w.WriteNumberValue(Convert.ToDecimal(value, CultureInfo.InvariantCulture));
                    }
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            });
        }

        /// <summary>$apply の 1 回の応答の組の数の上限 (実物 26.0.3 は 10,000 組で黙って切り、続きのリンクを付けない)。</summary>
        public const int ApplyMaxRows = 10000;

        /// <summary>GET {表}/$count?$filter=... 応答は text/plain の数字。</summary>
        MockResponse CountRows(MockTable table, MockRequest request)
        {
            //実物 (26.0.3) は Accept に text/plain があると 400 + エラー 406 を返す (応答自体は text/plain なのに)
            if ((request.Accept ?? string.Empty).Split(',').Any(e => e.Split(';')[0].Trim().Equals("text/plain", StringComparison.OrdinalIgnoreCase)))
                return Error(400, "406", "Unexpected internal OData Provider error");
            var options = GetOptions(request, "$filter");
            MockFilterNode? filter = null;
            if (options.TryGetValue("$filter", out var filterText)) filter = MockODataQuery.ParseFilter(filterText);
            long count;
            lock (_lock)
            {
                using var command = _db.CreateCommand();
                var where = filter == null ? string.Empty : " where " + MockODataQuery.ToSql(filter, table, command);
                command.CommandText = $"select count(*) from {MockODataQuery.Quote(table.Name)}{where}";
                count = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            var response = new MockResponse { Status = 200, Body = count.ToString(CultureInfo.InvariantCulture), ContentType = "text/plain" };
            response.Headers["OData-Version"] = "4.0";
            return response;
        }

        static string EscapeQueryName(string name) => name.StartsWith('$') ? "$" + Uri.EscapeDataString(name[1..]) : Uri.EscapeDataString(name);

        //nextLink の値。カンマ・コロンは符号化しない (このモックも実物 26.0.3 と同じく、区切りのカンマ・日時のコロンの %2C / %3A を断るため。実物の nextLink の綴りは未確認)
        static string EscapeQueryValue(string value) => Uri.EscapeDataString(value).Replace("%2C", ",").Replace("%3A", ":");

        static object KeyValue(MockField keyField, MockLiteral key)
        {
            var value = MockValues.FromLiteral(keyField, key, out var error);
            if (error != null) throw MockODataException.Syntax(error);
            return value ?? throw MockODataException.Syntax("The key must not be null.");
        }

        static MockResponse RecordNotFound(MockTable table, MockField keyField, MockLiteral key)
            => Error(404, "101", $"The record {table.Name}({(keyField.IsRowId && table.HasPrimaryKey ? "ROWID=" : string.Empty)}{key.Source}) is missing.");

        /// <summary>行の URL を ROWID で ({db}/{表}(ROWID=n))。作成の Location (return=minimal) はこの形。</summary>
        string RowIdUrl(MockRequest request, MockTable table, long rowId)
            => $"{DatabaseUrl(request)}/{Uri.EscapeDataString(table.Name)}({MockField.RowIdName}={rowId.ToString(CultureInfo.InvariantCulture)})";

        /// <summary>行の URL ({db}/{表}(キー))。</summary>
        string EntityUrl(MockRequest request, MockTable table, object? key)
        {
            var literal = key is string s && !table.Key.IsRowId && table.Key.Type == MockFieldType.Text
                ? "'" + Uri.EscapeDataString(s.Replace("'", "''")).Replace("%27", "'") + "'"
                : key switch
                {
                    long l => l.ToString(CultureInfo.InvariantCulture),
                    double d => ((decimal)d).ToString(CultureInfo.InvariantCulture),
                    _ => Uri.EscapeDataString(Convert.ToString(key, CultureInfo.InvariantCulture) ?? string.Empty),
                };
            return $"{DatabaseUrl(request)}/{Uri.EscapeDataString(table.Name)}({literal})";
        }

        MockResponse ReadOne(MockTable table, MockField keyField, MockLiteral key, MockRequest request)
        {
            var options = GetOptions(request, "$select");
            var fields = ResolveSelect(table, options);
            var value = KeyValue(keyField, key);
            object?[]? row;
            lock (_lock)
            {
                var rowId = FindRowId(table, keyField, value);
                row = rowId == null ? null : ReadRow(table, rowId.Value, fields);
            }
            if (row == null) return RecordNotFound(table, keyField, key);
            return Json(200, w =>
            {
                w.WriteStartObject();
                w.WriteString("@odata.context", ContextUrl(request, table, options, true));
                WriteRow(w, fields, row);
                w.WriteEndObject();
            });
        }

        const string FilenameAnnotation = "@com.filemaker.odata.Filename";
        const string ContentTypeAnnotation = "@com.filemaker.odata.ContentType";

        /// <summary>
        /// 本文 (JSON のオブジェクト) → 書くフィールドと値。@ で始まるキー (注釈) は無視する。
        /// オブジェクトフィールドは Base64 の文字と、注釈 "フィールド@com.filemaker.odata.Filename" / "...ContentType" (Claris の OData のガイド「Create a record with a file in a container field」)。
        /// 実物 26.0.3 で確かめた形: ファイル名の %XX は戻す (%20 → 空白・%25 → %・%27 → '・UTF-8 のバイト列は文字。正しくない % はそのまま)・
        /// 生の / は最後の / より後ろだけを名前にする (a/b.txt → b.txt)・戻した後の " は _・/ (%2F) は -・\ は _ にする・生の ' があると 400 / 8310。ファイル名が無ければ "Untitled.txt" (テキスト) / "Untitled.png" (ほか)。
        /// 種類の注釈が無ければ中身の先頭から推し量り、画像 (PNG・JPEG・GIF・TIFF)・PDF でなければ、Base64 の文字そのものを text/plain の中身として保存する (名前も Base64 の文字)。
        /// null は空にする。"" と読めない Base64 は 400。フィールド@ のほかの注釈・オブジェクトフィールドでないフィールドの注釈・値の無い注釈は 400。
        /// </summary>
        static List<(MockField Field, object? Value)> ReadBody(MockTable table, MockRequest request)
        {
            var (values, annotations) = ReadBodyCore(table, request.Body, IsIeee754Compatible(request.ContentType));
            foreach (var (fieldName, annotation) in annotations.Keys)
            {
                var field = table.FindField(fieldName) ?? throw new MockWriteException("102", $"The field '{fieldName}' does not exist in table '{table.Name}'.");
                if (field.Type != MockFieldType.Container || annotation is not (FilenameAnnotation or ContentTypeAnnotation))
                    throw new MockWriteException("960", $"The annotation '{fieldName}{annotation}' is not supported.");
                if (!values.Any(e => e.Field == field)) throw new MockWriteException("960", $"The annotation '{fieldName}{annotation}' has no value of field '{fieldName}'.");
            }
            for (var i = 0; i < values.Count; i++)
            {
                var (field, value) = values[i];
                if (field.Type != MockFieldType.Container || value == null) continue;
                byte[] content;
                try
                {
                    content = Convert.FromBase64String((string)value);
                }
                catch (FormatException)
                {
                    throw new MockWriteException("960", $"The value of container field '{field.Name}' is not valid Base64.");
                }
                if (content.Length == 0) throw new MockWriteException("960", $"The value of container field '{field.Name}' is empty.");
                var name = annotations.GetValueOrDefault((field.Name, FilenameAnnotation));
                if (name != null)
                {
                    //生の ' は断る (%27 なら ' として保存される)。生の / はパスの区切りとして最後の / より後ろだけを名前にする。
                    //%XX は 1 回だけ戻し (正しくない % (%ZZ・末尾の %) はそのまま)、戻した後の " / \ は _、/ (%2F) は - にする
                    if (name.Contains('\'')) throw new MockWriteException("8310", "An internal data formatting error occurred (1)");
                    name = Uri.UnescapeDataString(name[(name.LastIndexOf('/') + 1)..]).Replace('"', '_').Replace('/', '-').Replace('\\', '_');
                }
                var contentType = annotations.GetValueOrDefault((field.Name, ContentTypeAnnotation));
                if (contentType == null)
                {
                    contentType = MockValues.SniffContentType(content);
                    if (contentType == "application/octet-stream")
                    {
                        //実物 26.0.3: 種類を推し量れない中身は、Base64 の文字をそのまま text/plain のテキストとして保存し、名前も Base64 の文字になる
                        var text = (string)value;
                        values[i] = (field, MockValues.StoreContainer(text, "text/plain; charset=utf-8", Encoding.ASCII.GetBytes(text)));
                        continue;
                    }
                }
                //実物 26.0.3: 種類を application/octet-stream と指定しても、名前が .txt なら text/plain で保存する (.bin などは指定のまま)
                if (contentType == "application/octet-stream" && name != null && name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) contentType = "text/plain; charset=utf-8";
                name ??= contentType.StartsWith("text/", StringComparison.OrdinalIgnoreCase) ? "Untitled.txt" : "Untitled.png";
                values[i] = (field, MockValues.StoreContainer(name, contentType, content));
            }
            return values;
        }

        /// <summary>本文の Content-Type に IEEE754Compatible=true があるか (あれば数字の列に文字の数を受け付ける)。</summary>
        static bool IsIeee754Compatible(string? contentType)
            => contentType != null && contentType.Split(';').Skip(1).Select(e => e.Split('=', 2)).Any(e =>
                e.Length == 2 && e[0].Trim().Equals("IEEE754Compatible", StringComparison.OrdinalIgnoreCase) && e[1].Trim().Trim('"').Equals("true", StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// 数字の列の値 (実物 26.0.3 で確かめた形): JSON の数は、整数ならそのまま・整数でなければ有効数字 6 桁に丸めて保存する (C の %g。1234567.5 → 1234570)。
        /// 文字の数は IEEE754Compatible=true のときだけ受け付けて桁を落とさない。それ以外の文字 (数に読めても・読めなくても)・真偽などは 400 / 8309。
        /// </summary>
        static object? ReadNumber(JsonElement value, bool ieee754)
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.Null:
                    return null;
                case JsonValueKind.Number when value.TryGetDecimal(out var number):
                    return MockValues.NormalizeNumber(number == decimal.Truncate(number) ? number : MockValues.RoundToSignificantDigits(number, 6));
                case JsonValueKind.String when ieee754:
                    if (decimal.TryParse(value.GetString(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var text))
                        return MockValues.NormalizeNumber(text);
                    break;
            }
            throw IncompatibleTypes();
        }

        static (List<(MockField Field, object? Value)> Values, Dictionary<(string Field, string Annotation), string> Annotations) ReadBodyCore(MockTable table, string? body, bool ieee754)
        {
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "null" : body);
            }
            catch (JsonException)
            {
                throw new MockWriteException("960", "The request body is not valid JSON.");
            }
            using (document)
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object) throw new MockWriteException("960", "The request body must be a JSON object.");
                var values = new List<(MockField, object?)>();
                var annotations = new Dictionary<(string, string), string>();
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    if (property.Name.StartsWith('@')) continue;
                    var at = property.Name.IndexOf('@');
                    if (0 < at)
                    {
                        //フィールドの注釈 (フィールド@名前)。値は文字
                        if (property.Value.ValueKind != JsonValueKind.String || !annotations.TryAdd((property.Name[..at], property.Name[at..]), property.Value.GetString()!))
                            throw new MockWriteException("960", $"The annotation '{property.Name}' must be a string given once.");
                        continue;
                    }
                    var field = table.FindField(property.Name) ?? throw new MockWriteException("102", $"The field '{property.Name}' does not exist in table '{table.Name}'.");
                    if (field.IsComputed) throw new MockWriteException("201", $"The field '{field.Name}' cannot be modified.");
                    if (values.Any(e => e.Item1 == field)) throw new MockWriteException("960", $"The field '{field.Name}' is given twice.");
                    if (field.Type == MockFieldType.Container)
                    {
                        //Base64 の文字か null (読み解きは ReadBody)
                        if (property.Value.ValueKind == JsonValueKind.Null) values.Add((field, null));
                        else if (property.Value.ValueKind == JsonValueKind.String) values.Add((field, property.Value.GetString()!));
                        else throw new MockWriteException("960", $"The value of container field '{field.Name}' must be a Base64 string or null.");
                        continue;
                    }
                    if (field.Type == MockFieldType.Number)
                    {
                        values.Add((field, ReadNumber(property.Value, ieee754)));
                        continue;
                    }
                    var value = MockValues.FromJson(field, property.Value, out var error);
                    if (error != null) throw new MockWriteException(MockValues.TypeErrorCode(field.Type), error);
                    values.Add((field, value));
                }
                return (values, annotations);
            }
        }

        static (bool Minimal, bool Given) ReadPrefer(MockRequest request)
        {
            var parts = (request.Prefer ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Any(e => string.Equals(e, "return=minimal", StringComparison.OrdinalIgnoreCase))) return (true, true);
            return (false, parts.Any(e => string.Equals(e, "return=representation", StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>書き込みが成功したあと。仕込んだ障害があれば、書いたうえでそちらを返す。</summary>
        MockResponse AfterWrite(MockRequest request, MockResponse response)
        {
            var fault = TakeFault(FaultTiming.AfterWrite, request.Method);
            return fault == null ? response : FaultResponse(fault);
        }

        MockResponse Create(MockTable table, MockRequest request)
        {
            GetOptions(request);
            var values = ReadBody(table, request);
            var fields = table.DefaultOutputFields();
            object?[] row;
            object? key;
            long rowId;
            lock (_lock)
            {
                rowId = InsertCore(table, values);
                row = ReadRow(table, rowId, fields)!;
                key = ReadRow(table, rowId, new List<MockField> { table.Key })![0];
            }
            var (minimal, given) = ReadPrefer(request);
            MockResponse response;
            if (minimal)
            {
                //実物の公開応答: 204・本文なし・Location は {表}(ROWID=n) (主キーのある表でも)
                response = NoContent();
                response.Headers["Location"] = RowIdUrl(request, table, rowId);
                response.Headers["OData-EntityId"] = RowIdUrl(request, table, rowId);
            }
            else
            {
                response = Json(201, w =>
                {
                    w.WriteStartObject();
                    w.WriteString("@odata.context", $"{DatabaseUrl(request)}/$metadata#{table.Name}/$entity");
                    WriteRow(w, fields, row);
                    w.WriteEndObject();
                });
                response.Headers["Location"] = table.HasPrimaryKey ? EntityUrl(request, table, key) : RowIdUrl(request, table, rowId);
            }
            if (given) response.Headers["Preference-Applied"] = minimal ? "return=minimal" : "return=representation";
            return AfterWrite(request, response);
        }

        /// <summary>
        /// PATCH {表}(キー)。実物と同じく、無いキーへの PATCH は If-Match が無ければ新しい行を作って 201、If-Match: * があれば 404 (error.code "-1023")。
        /// If-Match は * だけを受け付ける (コネクターはほかの値を送らない)。
        /// </summary>
        MockResponse Update(MockTable table, MockField keyField, MockLiteral key, MockRequest request)
        {
            GetOptions(request);
            if (request.IfMatch != null && request.IfMatch.Trim() != "*") return Error(400, "960", $"This mock supports only If-Match: * ('{request.IfMatch}').");
            var value = KeyValue(keyField, key);
            var values = ReadBody(table, request);
            var fields = table.DefaultOutputFields();
            object?[] row;
            long? rowId;
            lock (_lock)
            {
                rowId = FindRowId(table, keyField, value);
                if (rowId == null)
                {
                    if (request.IfMatch != null) return Error(404, "-1023", "Specified record to be updated not found");
                    //無いキーへの PATCH は、URL のキー (主キー) と本文の値で新しい行を作る
                    if (!keyField.IsSystem && values.All(e => e.Field != keyField)) values.Add((keyField, value));
                    var created = InsertCore(table, values);
                    row = ReadRow(table, created, fields)!;
                    var createdResponse = Json(201, w =>
                    {
                        w.WriteStartObject();
                        w.WriteString("@odata.context", $"{DatabaseUrl(request)}/$metadata#{table.Name}/$entity");
                        WriteRow(w, fields, row);
                        w.WriteEndObject();
                    });
                    createdResponse.Headers["Location"] = RowIdUrl(request, table, created);
                    return AfterWrite(request, createdResponse);
                }
                UpdateCore(table, rowId.Value, values);
                row = ReadRow(table, rowId.Value, fields)!;
            }
            var (minimal, given) = ReadPrefer(request);
            var response = minimal ? NoContent() : Json(200, w =>
            {
                w.WriteStartObject();
                w.WriteString("@odata.context", $"{DatabaseUrl(request)}/$metadata#{table.Name}/$entity");
                WriteRow(w, fields, row);
                w.WriteEndObject();
            });
            if (given) response.Headers["Preference-Applied"] = minimal ? "return=minimal" : "return=representation";
            return AfterWrite(request, response);
        }

        MockResponse Delete(MockTable table, MockField keyField, MockLiteral key, MockRequest request)
        {
            GetOptions(request);
            var value = KeyValue(keyField, key);
            lock (_lock)
            {
                var rowId = FindRowId(table, keyField, value);
                //実物 26.0.3: 無いキーの DELETE は 404 + -1023
                if (rowId == null) return Error(404, "-1023", "Specified record to be deleted not found");
                if (IsLocked(table, rowId.Value)) throw LockedError();
                using var command = _db.CreateCommand();
                command.CommandText = $"delete from {MockODataQuery.Quote(table.Name)} where {MockField.RowIdColumn} = @rowid";
                command.Parameters.AddWithValue("@rowid", rowId.Value);
                command.ExecuteNonQuery();
            }
            return AfterWrite(request, NoContent());
        }

        /// <summary>$filter に合う行の ROWID (作った順)。</summary>
        List<long> FindRowIds(MockTable table, MockFilterNode filter)
        {
            using var command = _db.CreateCommand();
            command.CommandText = $"select {MockField.RowIdColumn} from {MockODataQuery.Quote(table.Name)} where {MockODataQuery.ToSql(filter, table, command)} order by {MockField.RowIdColumn}";
            return ReadRows(command, 1).Select(e => Convert.ToInt64(e[0], CultureInfo.InvariantCulture)).ToList();
        }

        static MockResponse WithAffectedRows(MockResponse response, int count)
        {
            response.Headers["fmodata.affected_rows"] = count.ToString(CultureInfo.InvariantCulture);
            return response;
        }

        /// <summary>
        /// PATCH {表}?$filter=...。合う行を全部更新する。実物 26.0.3 と同じく 200 + ヘッダー fmodata.affected_rows (0 件でも 200・行は作らない)。
        /// 本文は {"@context": ..., "value": [更新後の行 ...]}。入れるのは、更新した行のうち更新後も $filter に合う行だけ
        /// (実物 26.0.3: 更新しないフィールドの条件では更新した行が返り、更新したフィールドの条件では affected_rows が 1 でも空だった。合う行が無ければ空。コネクターは読まない)。
        /// ETag は返さず、If-Match は見ない (実物は版を書いても無視する)。合う行にロック中の行があれば、どの行も書かずに 400 / 301。
        /// 途中の行で失敗したときに前の行が戻るか (原子性) は実物で確かめていない (モックは戻さない)。
        /// </summary>
        MockResponse UpdateWhere(MockTable table, MockRequest request)
        {
            var options = GetOptions(request, "$filter");
            var filter = MockODataQuery.ParseFilter(options["$filter"]);
            var values = ReadBody(table, request);
            var fields = table.DefaultOutputFields();
            var rows = new List<object?[]>();
            var count = 0;
            lock (_lock)
            {
                var rowIds = FindRowIds(table, filter);
                if (rowIds.Any(e => IsLocked(table, e))) throw LockedError();
                foreach (var rowId in rowIds) UpdateCore(table, rowId, values);
                var stillMatching = FindRowIds(table, filter).ToHashSet();
                rows.AddRange(rowIds.Where(stillMatching.Contains).Select(e => ReadRow(table, e, fields)!));
                count = rowIds.Count;
            }
            var response = Json(200, w =>
            {
                w.WriteStartObject();
                w.WriteString("@context", $"{DatabaseUrl(request)}/$metadata#{table.Name}");
                w.WriteStartArray("value");
                foreach (var row in rows)
                {
                    w.WriteStartObject();
                    WriteRow(w, fields, row);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            });
            return AfterWrite(request, WithAffectedRows(response, count));
        }

        /// <summary>DELETE {表}?$filter=...。合う行を全部消す。実物 26.0.3 と同じく 204 + ヘッダー fmodata.affected_rows (0 件でも 204)。If-Match は見ない。</summary>
        MockResponse DeleteWhere(MockTable table, MockRequest request)
        {
            var options = GetOptions(request, "$filter");
            var filter = MockODataQuery.ParseFilter(options["$filter"]);
            int count;
            lock (_lock)
            {
                var rowIds = FindRowIds(table, filter);
                if (rowIds.Any(e => IsLocked(table, e))) throw LockedError();
                foreach (var rowId in rowIds)
                {
                    using var command = _db.CreateCommand();
                    command.CommandText = $"delete from {MockODataQuery.Quote(table.Name)} where {MockField.RowIdColumn} = @rowid";
                    command.Parameters.AddWithValue("@rowid", rowId);
                    command.ExecuteNonQuery();
                }
                count = rowIds.Count;
            }
            return AfterWrite(request, WithAffectedRows(NoContent(), count));
        }
    }
}
