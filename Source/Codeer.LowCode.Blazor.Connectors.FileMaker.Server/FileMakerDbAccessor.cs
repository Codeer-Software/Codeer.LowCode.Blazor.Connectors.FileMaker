using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DataIO.Db;
using Codeer.LowCode.Blazor.DataIO.Db.Definition;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using Codeer.LowCode.Blazor.SystemSettings;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Server
{
    /// <summary>
    /// FileMaker をデータソースとして見せる IDbAccessor。FileMaker 用のデータソースへの読み書きは FileMaker の OData API へ、
    /// それ以外のデータソースは包んだ IDbAccessor へそのまま渡す。
    /// FileMaker への書き込みはトランザクションに入らない (1 件ごとに確定し、ロールバックで戻らない)。
    /// </summary>
    public class FileMakerDbAccessor : IDbAccessor
    {
        readonly IDbAccessor _inner;
        readonly Dictionary<string, FileMakerConnection> _connections;
        readonly FileMakerMetadataFile? _metadataFile;

        /// <param name="inner">FileMaker 以外のデータソースを受け持つ IDbAccessor。</param>
        /// <param name="connections">FileMaker への接続 (<see cref="FileMakerConnection.FromDataSources"/>)。</param>
        /// <param name="metadataFile">
        /// 表の定義の出所。指定すると表の定義をこのファイルから読み、FileMaker に取りに行かない (ファイルに無い表は無い)。
        /// デザイナは <see cref="FileMakerMetadataFile.FromProject"/>、Web アプリは <see cref="FileMakerMetadataFile.FromDeployedDesign"/>。
        /// null なら最初の 1 回 FileMaker の $metadata を読み、接続が生きている間持つ。
        /// </param>
        public FileMakerDbAccessor(IDbAccessor inner, IEnumerable<FileMakerConnection> connections, FileMakerMetadataFile? metadataFile = null)
        {
            _inner = inner;
            _connections = connections.ToDictionary(e => e.Settings.Name);
            _metadataFile = metadataFile;
        }

        FileMakerConnection? Find(string dataSourceName)
            => _connections.TryGetValue(dataSourceName, out var connection) ? connection : null;

        //表の定義。表の定義を引くのはここだけ (ファイルを渡されたら FileMaker に取りに行かない)
        Task<FileMakerTableDefinition> GetDefinitionAsync(FileMakerConnection connection, string table)
        {
            if (_metadataFile == null) return connection.GetTableDefinitionAsync(table);
            var definition = _metadataFile.Load(connection.Settings.Name).FirstOrDefault(e => e.Name == table) ?? throw _metadataFile.TableNotFound(connection.Settings.Name, table);
            return Task.FromResult(definition);
        }

        Func<string, Task<FileMakerTableDefinition>> DefinitionResolver(FileMakerConnection connection) => table => GetDefinitionAsync(connection, table);

        public DataSource? GetDataSource(string dataSource)
        {
            if (Find(dataSource) == null) return _inner.GetDataSource(dataSource);
            //本体には PostgreSQL として見せる (識別子を "..." で囲み、limit / offset でページングする方言)。接続の設定は返さない
            return new DataSource { Name = dataSource, DataSourceType = DataSourceType.PostgreSQL };
        }

        public void StartTransaction() => _inner.StartTransaction();
        public Task CommitAsync() => _inner.CommitAsync();
        public Task RollbackAsync() => _inner.RollbackAsync();
        public ValueTask DisposeAsync() => _inner.DisposeAsync();
        public DbTableDefinitionCache? DbTableDefinitionCache => _inner.DbTableDefinitionCache;

        public int CommandTimeoutSeconds
        {
            get => _inner.CommandTimeoutSeconds;
            set => _inner.CommandTimeoutSeconds = value;
        }

        public DbConnection GetConnection(string dataSourceName)
        {
            if (Find(dataSourceName) == null) return _inner.GetConnection(dataSourceName);
            throw new FileMakerException("A FileMaker data source has no database connection (SQL cannot be executed on it directly).");
        }

        public IDbTransaction? GetTransaction(string dataSourceName)
            => Find(dataSourceName) == null ? _inner.GetTransaction(dataSourceName) : null;

        public object? ConvertFieldValueToDbValue(string dataSourceName, string rawDbTypeName, object? value)
            => Find(dataSourceName) == null ? _inner.ConvertFieldValueToDbValue(dataSourceName, rawDbTypeName, value) : value;

        public object? ConvertDbValueToFieldValue(string dataSourceName, object dbValue, Type fieldType)
            => Find(dataSourceName) == null ? _inner.ConvertDbValueToFieldValue(dataSourceName, dbValue, fieldType) : null;

        /// <summary>
        /// FileMaker のデータソースでは、ストアドプロシージャ (CommandType = StoredProcedure) を FileMaker のスクリプトとして実行する。CommandText がスクリプト名。
        /// 入力のパラメータ (Input / InputOutput) が無ければ引数なし、1 つならその値、2 つ以上なら 名前 → 値 の JSON オブジェクトを引数にする。
        /// スクリプトの結果 (Exit Script の値) は ReturnValue (Reader 以外) と、出力のパラメータ (Output / InputOutput / ReturnValue) に入れる。
        /// スクリプトのエラー (scriptResult.code が 0 以外) は FileMakerException。SQL 文は実行できない。
        /// </summary>
        public async Task<DbSqlCommandResult> ExecuteSqlCommandAsync(string dataSourceName, DbSqlCommand command)
        {
            var connection = Find(dataSourceName);
            if (connection == null) return await _inner.ExecuteSqlCommandAsync(dataSourceName, command);
            if (command.CommandType != ExecuteSqlCommandType.StoredProcedure)
                throw new FileMakerException("SQL cannot be executed on a FileMaker data source. To run a FileMaker script, set the command type to StoredProcedure and the script name as the text.");

            var name = command.CommandText.Trim();
            var inputs = command.Parameters.Where(e => e.Direction is ParameterDirection.Input or ParameterDirection.InputOutput).ToList();
            var result = await connection.RunScriptAsync(name, CreateScriptParameter(inputs));
            if (result.Code != 0)
                throw new FileMakerException($"FileMaker script '{name}' failed (error {result.Code.ToString(CultureInfo.InvariantCulture)})" +
                    (string.IsNullOrEmpty(result.ResultParameter) ? "." : $": {result.ResultParameter}"), FileMakerErrorKind.InvalidRequest, null, result.Code.ToString(CultureInfo.InvariantCulture));

            var commandResult = new DbSqlCommandResult { ReturnValue = command.MethodType == ExecuteSqlMethodType.Reader ? null : result.ResultParameter };
            foreach (var parameter in command.Parameters)
            {
                commandResult.ParameterValues.TryAdd(parameter.Name, parameter.Direction == ParameterDirection.Input ? parameter.Value : result.ResultParameter);
            }
            return commandResult;
        }

        //スクリプトの引数 (scriptParameterValue の値の JSON)。入力が無ければ null (本文を空にする)
        static string? CreateScriptParameter(List<DbSqlCommandParameter> inputs)
        {
            if (inputs.Count == 0) return null;
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            {
                if (inputs.Count == 1)
                {
                    //値が無ければ空の文字 (FileMaker の Get(ScriptParameter) が空になる)
                    WriteScriptValue(writer, inputs[0].Value ?? string.Empty);
                }
                else
                {
                    writer.WriteStartObject();
                    foreach (var input in inputs)
                    {
                        writer.WritePropertyName(input.Name);
                        WriteScriptValue(writer, input.Value);
                    }
                    writer.WriteEndObject();
                }
            }
            return System.Text.Encoding.UTF8.GetString(stream.ToArray());
        }

        static void WriteScriptValue(Utf8JsonWriter writer, object? value)
        {
            switch (value)
            {
                case null:
                case DBNull:
                    writer.WriteNullValue();
                    break;
                case string s:
                    writer.WriteStringValue(s);
                    break;
                case bool b:
                    writer.WriteNumberValue(b ? 1 : 0);
                    break;
                case byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal:
                    writer.WriteNumberValue(ODataTranslator.ToDecimal(value) / 1.000000000000000000000000000000000m);
                    break;
                case DateOnly or TimeOnly or DateTime or DateTimeOffset:
                    writer.WriteStringValue(ODataTranslator.KeyText(value));
                    break;
                default:
                    writer.WriteStringValue(Convert.ToString(value, CultureInfo.InvariantCulture));
                    break;
            }
        }

        // ---------------------------------------------------------------- 定義

        public async Task<List<DbTableDefinition>?> GetCustomTableDefinitionsAsync(string dataSourceName)
        {
            var connection = Find(dataSourceName);
            if (connection == null) return await _inner.GetCustomTableDefinitionsAsync(dataSourceName);
            if (_metadataFile != null) return _metadataFile.Load(connection.Settings.Name).Select(e => e.ToTableDefinition()).ToList();
            return (await connection.GetTableDefinitionsAsync()).Select(e => e.ToTableDefinition()).ToList();
        }

        public async Task<DbTableDefinition?> GetCustomTableDefinitionsAsync(string dataSourceName, string tableNames)
        {
            var connection = Find(dataSourceName);
            if (connection == null) return await _inner.GetCustomTableDefinitionsAsync(dataSourceName, tableNames);
            return (await GetDefinitionAsync(connection, tableNames)).ToTableDefinition();
        }

        // ---------------------------------------------------------------- 読み出し

        public async Task<List<IDictionary<string, object>>> QueryAsync(string dataSourceName, string query, Dictionary<string, ParamAndRawDbTypeName> args)
        {
            var connection = Find(dataSourceName);
            if (connection == null) return await _inner.QueryAsync(dataSourceName, query, args);
            return await QueryCoreAsync(connection, query, args.ToDictionary(e => e.Key, e => e.Value.Value));
        }

        async Task<List<IDictionary<string, object>>> QueryCoreAsync(FileMakerConnection connection, string query, Dictionary<string, object?> args)
        {
            if (ODataTranslator.IsAggregate(query))
                return await ODataExecutor.AggregateAsync(connection, await ODataTranslator.TranslateAggregateAsync(query, args, DefinitionResolver(connection)));
            return await ODataExecutor.ReadAsync(connection, await ODataTranslator.TranslateSelectAsync(query, args, DefinitionResolver(connection)));
        }

        //@odata.nextLink をたどって読む。limit があればその行数まで、maxRows を超えたらエラー (黙って切り捨てない)
        internal static async Task<List<JsonElement>> ReadRowsAsync(FileMakerConnection connection, string url, int? limit, int? maxRows)
        {
            var rows = new List<JsonElement>();
            for (string? next = url; next != null;)
            {
                var page = await connection.ReadPageAsync(next);
                rows.AddRange(page.Rows);
                if (maxRows != null && maxRows < rows.Count)
                    throw new FileMakerException($"The query returned more than {maxRows} rows (MaxRows of the FileMaker data source). Narrow the condition or use paging.", FileMakerErrorKind.InvalidRequest);
                if (limit != null && limit <= rows.Count) return rows.Take(limit.Value).ToList();
                next = page.Rows.Count == 0 ? null : page.NextLink;
            }
            return rows;
        }

        //結合先の行: 結合元の値を集めて 50 個ずつ読み、値で突き合わせる (同じ値の行が複数あれば最初の 1 行)。
        //読む行は合わせて MaxRows まで (超えたらエラー。結合先の列が一意でない結合で、ほかの読み出しと同じく上限なしに読まない)
        internal static async Task<List<Dictionary<string, object?>?>> ReadJoinAsync(FileMakerConnection connection, ODataJoin join, List<Dictionary<string, object?>?> sourceRows)
        {
            var maxRows = connection.Settings.MaxRows;
            var read = 0;
            var destination = join.Definition.FindColumn(join.DestinationColumn)!;
            var keys = new List<(string Key, string Literal)>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in sourceRows)
            {
                if (row == null || !row.TryGetValue(join.SourceColumn, out var value) || value == null) continue;
                var key = JoinKey(value);
                if (!seen.Add(key)) continue;
                var literal = ODataTranslator.LiteralFor(destination.Kind, value);
                if (literal != null) keys.Add((key, literal));
            }

            var found = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);
            for (var start = 0; start < keys.Count; start += ODataTranslator.JoinBatchSize)
            {
                var batch = keys.Skip(start).Take(ODataTranslator.JoinBatchSize).ToList();
                var query = ODataTranslator.ToQueryString(new()
                {
                    ("$filter", ODataTranslator.JoinFilter(join.DestinationColumn, batch.Select(e => e.Literal))),
                    ("$select", string.Join(",", join.SelectColumns.Select(ODataTranslator.Name))),
                });
                var elements = await ReadRowsAsync(connection, connection.TableUrl(join.Table) + query, null, maxRows);
                read += elements.Count;
                if (maxRows < read)
                    throw new FileMakerException($"The query returned more than {maxRows} rows (MaxRows of the FileMaker data source). Narrow the condition or use paging.", FileMakerErrorKind.InvalidRequest);
                foreach (var element in elements)
                {
                    var values = ToValues(join.Definition, element);
                    if (!values.TryGetValue(join.DestinationColumn, out var value) || value == null) continue;
                    found.TryAdd(ODataTranslator.KeyText(value), values);
                }
            }

            return sourceRows.Select(row =>
            {
                if (row == null || !row.TryGetValue(join.SourceColumn, out var value) || value == null) return null;
                return found.TryGetValue(JoinKey(value), out var joined) ? joined : null;
            }).ToList();

            //突き合わせの文字は結合先の列の値と同じ書き方にする (日付の列に当てる 0:00 の日時は日付・日時の列に当てる日付は 0:00 の日時)
            string JoinKey(object value) => ODataTranslator.KeyText(ODataTranslator.NormalizeFor(destination.Kind, value) ?? value);
        }

        //OData の行 → 列名と .NET の値 (定義にある列だけ)。オブジェクトフィールドは読まないので、値はいつも「ファイルがあるかは分からない」
        internal static Dictionary<string, object?> ToValues(FileMakerTableDefinition definition, JsonElement row)
        {
            var values = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var column in definition.Columns)
            {
                if (column.Kind == FileMakerColumnKind.Container)
                {
                    values[column.Name] = FileMakerContainers.UnknownValue;
                    continue;
                }
                values[column.Name] = row.TryGetProperty(column.Name, out var element) ? ConvertResult(definition.Name, column, element) : null;
            }
            return values;
        }

        static readonly Regex NumberText = new(@"^[+-]?([0-9]+(\.[0-9]*)?|\.[0-9]+)([eE][+-]?[0-9]+)?$", RegexOptions.CultureInvariant);
        static readonly Regex DateText = new(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}$", RegexOptions.CultureInvariant);
        static readonly Regex TimeText = new(@"^[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,7})?$", RegexOptions.CultureInvariant);
        static readonly Regex DateTimeText = new(@"^([0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,7})?)(Z|[+-][0-9]{2}:[0-9]{2})?$", RegexOptions.CultureInvariant);
        static readonly string[] TimeFormats = { "HH:mm:ss", "HH:mm:ss.FFFFFFF" };
        static readonly string[] DateTimeFormats = { "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF" };

        /// <summary>
        /// FileMaker が返した値 → 列の種類の .NET の値。決まった書式だけを受け付け、読めない値は FileMakerException (別の値や文字のままにしない)。
        /// 数字 = JSON の数値か不変カルチャの数値の文字 / 日付 = yyyy-MM-dd / 時刻 = HH:mm:ss[.小数秒] /
        /// タイムスタンプ = yyyy-MM-ddTHH:mm:ss[.小数秒][Z|±hh:mm] (時差は捨てて壁時計の値)。null と "" は null。
        /// </summary>
        internal static object? ConvertResult(string table, FileMakerColumnDefinition column, JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Null || element.ValueKind == JsonValueKind.Undefined) return null;
            if (element.ValueKind == JsonValueKind.String && element.GetString()!.Length == 0) return null;

            var text = element.ValueKind == JsonValueKind.String ? element.GetString()! : null;
            switch (column.Kind)
            {
                case FileMakerColumnKind.String:
                    if (text != null) return text;
                    if (element.ValueKind == JsonValueKind.Number) return element.GetRawText();
                    break;
                case FileMakerColumnKind.Number:
                    if (element.ValueKind == JsonValueKind.Number && element.TryGetDecimal(out var d)) return d;
                    //IEEE754Compatible で文字になった数値
                    if (text != null && NumberText.IsMatch(text) && decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)) return parsed;
                    break;
                case FileMakerColumnKind.Date:
                    if (text != null && DateText.IsMatch(text) &&
                        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return date;
                    break;
                case FileMakerColumnKind.Time:
                    if (text != null && TimeText.IsMatch(text) &&
                        TimeOnly.TryParseExact(text, TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)) return time;
                    break;
                case FileMakerColumnKind.DateTime:
                    {
                        //時差の部分は捨てて壁時計の値にする (UTC に変換しない)
                        var match = text == null ? null : DateTimeText.Match(text);
                        if (match != null && match.Success &&
                            DateTime.TryParseExact(match.Groups[1].Value, DateTimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateTime)) return dateTime;
                        break;
                    }
            }
            var raw = text ?? element.GetRawText();
            if (100 < raw.Length) raw = raw[..100] + "...";
            var expected = column.Kind switch
            {
                FileMakerColumnKind.Number => "a number",
                FileMakerColumnKind.Date => "a date (yyyy-MM-dd)",
                FileMakerColumnKind.Time => "a time (HH:mm:ss)",
                FileMakerColumnKind.DateTime => "a timestamp (yyyy-MM-ddTHH:mm:ss)",
                _ => "text",
            };
            throw new FileMakerException($"FileMaker returned a value that cannot be read as {expected} (table '{table}', field '{column.Name}'): '{raw}'.", FileMakerErrorKind.Unknown);
        }

        // ---------------------------------------------------------------- オブジェクトフィールドのダウンロード

        /// <summary>オブジェクトフィールドのフィールド (クライアント用パッケージの FileMakerContainerFieldDesign) の型の名前。このパッケージはクライアント用パッケージを参照しないので名前で見る。</summary>
        internal const string ContainerFieldDesignTypeFullName = "Codeer.LowCode.Blazor.Connectors.FileMaker.FileMakerContainerFieldDesign";

        /// <summary>
        /// オブジェクトフィールドのフィールドのファイルを、現在の利用者の権限で読む (ホストのダウンロードの Controller から呼ぶ)。
        /// 手順: モジュールがこのアクセサの FileMaker のデータソースで、フィールドがオブジェクトフィールドのフィールド (オブジェクトフィールドの列) で、Id のフィールドがキーの列であることを確かめる →
        /// io の通常の読み出し (モジュール・行・フィールドの権限が効く) でそのレコードのそのフィールドを読む (読めないフィールドは本体がデータから外す) →
        /// 本体が読んだ行のキーの値で FileMaker から中身を読む ({表}(キー)/{フィールド}/$value。クライアントの文字を URL に入れない) → 空でなければ名前と中身を返す。
        /// どれかが満たせなければ null (理由は区別しない。失敗でも例外を投げない)。
        /// </summary>
        /// <param name="io">現在の利用者の ModuleDataIO。</param>
        /// <param name="designData">io と同じデザイン。</param>
        public async Task<FileMakerContainerFile?> GetContainerAsync(ModuleDataIO io, DesignData designData, string? moduleName, string? id, string? fieldName)
        {
            try
            {
                if (string.IsNullOrEmpty(moduleName) || string.IsNullOrEmpty(fieldName) || string.IsNullOrEmpty(id)) return null;

                var module = designData.Modules.Find(moduleName);
                if (module == null || string.IsNullOrEmpty(module.DataSourceName)) return null;
                var connection = Find(module.DataSourceName);
                if (connection == null) return null;
                var field = module.Fields.FirstOrDefault(e => e.Name == fieldName);
                if (field?.TypeFullName != ContainerFieldDesignTypeFullName) return null;
                //型は名前で見たので、列の名前は公開のプロパティから読む
                if (field.GetType().GetProperty("DbColumn")?.GetValue(field) is not string dbColumn || string.IsNullOrEmpty(dbColumn)) return null;
                var definition = await GetDefinitionAsync(connection, module.DbTable);
                if (definition.FindColumn(dbColumn)?.Kind != FileMakerColumnKind.Container || definition.KeyColumns.Count != 1) return null;
                var idField = module.Fields.OfType<IdFieldDesign>().FirstOrDefault();
                if (idField == null || idField.DbColumn != definition.KeyColumns[0]) return null;

                var condition = new SearchCondition(moduleName)
                {
                    Condition = MultiMatchCondition.And(new FieldValueMatchCondition
                    {
                        SearchTargetVariable = idField.Name + ".Value",
                        Comparison = MatchComparison.Equal,
                        Value = MultiTypeValue.Create(id),
                    }),
                };
                condition.SelectFields.Add(idField.Name);
                condition.SelectFields.Add(fieldName);
                var rows = (await io.GetListAsync(condition, 0)).Items;
                if (rows.Count != 1 || !rows[0].Fields.TryGetValue(fieldName, out var data) || data is not ValueFieldDataBase<string>) return null;
                //キーは本体が読んだ行の値 (クライアントの文字は使わない)。書き込みと同じキーの書式にする (文字は '...' で ' を重ねる・ROWID の書き方も同じ)
                var keyText = rows[0].Fields.TryGetValue(idField.Name, out var idData) ? (idData as IdFieldData)?.Value : null;
                if (string.IsNullOrEmpty(keyText)) return null;
                var key = definition.KeyLiteral(keyText);
                if (key == null) return null;

                var content = await connection.ReadContainerAsync(module.DbTable, key, dbColumn);
                if (content == null) return null;
                return new FileMakerContainerFile(content.FileName ?? dbColumn + Extension(content.ContentType), content.Content);
            }
            catch (Exception)
            {
                return null;
            }
        }

        //ファイル名が分からないときの拡張子 (応答の種類から。OData のガイドが挙げる画像と PDF だけ)
        static string Extension(string? contentType) => contentType?.ToLowerInvariant() switch
        {
            "image/png" => ".png",
            "image/jpeg" => ".jpg",
            "image/gif" => ".gif",
            "image/tiff" => ".tif",
            "application/pdf" => ".pdf",
            _ => string.Empty,
        };

        // ---------------------------------------------------------------- 書き込み

        public async Task<string> InsertAsync(string dataSourceName, string query, Dictionary<string, object?> args)
        {
            var connection = Find(dataSourceName);
            if (connection == null) return await _inner.InsertAsync(dataSourceName, query, args);

            var insert = ODataTranslator.ParseInsert(query);
            if (insert.Rows.Count != 1) throw new FileMakerException("This operation is not supported for a FileMaker data source.");
            return await InsertRowAsync(connection, insert, insert.Rows[0], args);
        }

        public async Task<int> ExecuteAsync(string dataSourceName, string query, Dictionary<string, object?> args)
        {
            var connection = Find(dataSourceName);
            if (connection == null) return await _inner.ExecuteAsync(dataSourceName, query, args);

            if (ODataTranslator.IsUpdate(query))
            {
                var update = ODataTranslator.ParseUpdate(query);
                var definition = await GetWritableDefinitionAsync(connection, update);
                var body = CreateBody(definition, update.Values.Select(e => (e.Column, e.Parameter)), args, false);
                var key = GetKeyLiteral(definition, update, args);
                //送る列が無い (オブジェクトフィールドの読んだままの値だけ) なら書かない。行があるかだけ数えて返す
                if (IsEmptyBody(body)) return await CountAsync(connection, update, args) == 0 ? 0 : 1;
                if (!await ExistsAsync(connection, update, args)) return 0;
                return await connection.UpdateAsync(update.Table, key, body) ? 1 : 0;
            }
            if (ODataTranslator.IsDelete(query))
            {
                var delete = ODataTranslator.ParseDelete(query);
                var definition = await GetWritableDefinitionAsync(connection, delete);
                var key = GetKeyLiteral(definition, delete, args);
                if (!await ExistsAsync(connection, delete, args)) return 0;
                return await connection.DeleteAsync(delete.Table, key) ? 1 : 0;
            }
            if (ODataTranslator.IsInsert(query))
            {
                //一括の追加 (1 件ずつ作る。途中で失敗しても、そこまでに作った行は残る)
                var insert = ODataTranslator.ParseInsert(query);
                var created = new List<string>();
                foreach (var row in insert.Rows)
                {
                    try
                    {
                        created.Add(await InsertRowAsync(connection, insert, row, args));
                    }
                    catch (FileMakerException e) when (1 < insert.Rows.Count)
                    {
                        throw new FileMakerException($"Inserting records into '{insert.Table}' failed: {created.Count} of {insert.Rows.Count} records had been created" +
                            (created.Count == 0 ? "." : $" (keys: {string.Join(", ", created)}).") + " " + e.Message, e.Kind, e.StatusCode, e.ErrorCode, e);
                    }
                }
                return insert.Rows.Count;
            }
            throw new FileMakerException("This operation is not supported for a FileMaker data source.");
        }

        async Task<string> InsertRowAsync(FileMakerConnection connection, ODataInsert insert, List<string> parameters, Dictionary<string, object?> args)
        {
            var definition = await GetDefinitionAsync(connection, insert.Table);
            if (!definition.IsWritable) throw CompositeKey(definition);
            var keyColumn = definition.KeyColumns[0];
            if (!string.IsNullOrEmpty(insert.ReturningColumn) && insert.ReturningColumn != keyColumn) throw IdNotKey(definition);

            var body = CreateBody(definition, insert.Columns.Zip(parameters), args, true);
            var created = await connection.CreateAsync(insert.Table, body);
            var keyDefinition = definition.FindColumn(keyColumn)!;
            //キーは応答の本文から読む。本文が無い (204)・本文にキーの列が無い (ROWID は既定の応答に入らない) ときは Location の URL で読み直す。
            //ここから先は書けたあとなので、キーを読めなければ「作成は済んだがキーが分からない」(POST は再送しない)
            object? key = null;
            try
            {
                if (created.Row is { } row && row.TryGetProperty(keyColumn, out var element)) key = ConvertResult(definition.Name, keyDefinition, element);
                if (key == null && !string.IsNullOrEmpty(created.Location) &&
                    await connection.ReadCreatedAsync(insert.Table, created.Location, keyColumn) is { } reread && reread.TryGetProperty(keyColumn, out var rereadKey))
                    key = ConvertResult(definition.Name, keyDefinition, rereadKey);
            }
            catch (FileMakerException e)
            {
                throw new FileMakerException($"FileMaker created a record in '{insert.Table}' but its key '{keyColumn}' could not be read ({e.Message}). Check the record in FileMaker before retrying.", FileMakerErrorKind.WriteResultUnknown, e);
            }
            if (key == null)
                throw new FileMakerException($"FileMaker created a record in '{insert.Table}' but did not return its key '{keyColumn}'. Check the record in FileMaker before retrying.", FileMakerErrorKind.WriteResultUnknown);
            return ODataTranslator.KeyText(key);
        }

        async Task<FileMakerTableDefinition> GetWritableDefinitionAsync(FileMakerConnection connection, ODataWrite write)
        {
            var definition = await GetDefinitionAsync(connection, write.Table);
            if (!definition.IsWritable) throw CompositeKey(definition);
            if (write.KeyColumn != definition.KeyColumns[0]) throw IdNotKey(definition);
            return definition;
        }

        static FileMakerException CompositeKey(FileMakerTableDefinition definition)
            => new($"A table with a composite key cannot be written through a FileMaker data source (table '{definition.Name}').");

        static FileMakerException IdNotKey(FileMakerTableDefinition definition)
            => new($"A record of FileMaker table '{definition.Name}' can only be written by its key. Bind the Id field to the column '{definition.KeyColumns[0]}'.");

        static string GetKeyLiteral(FileMakerTableDefinition definition, ODataWrite write, Dictionary<string, object?> args)
        {
            var value = args.TryGetValue(write.KeyParameter, out var v) ? v : null;
            var literal = value == null || (value is string s && s.Length == 0) ? null : definition.KeyLiteral(value);
            if (literal == null) throw new FileMakerException($"The key of the FileMaker record to write is missing or invalid (table '{definition.Name}').");
            return literal;
        }

        //キーのほかに条件 (楽観ロック・論理削除) が付いた書き込みは、条件に合う行があるかを先に数えて ($count) 確かめてから、キー指定で書く。
        //確かめてから書くまでの間に別の更新が入ることは防げない。$filter つきの PATCH / DELETE は公式にあるが、何行変わったかの返り方を実物で確かめるまで使わない
        async Task<bool> ExistsAsync(FileMakerConnection connection, ODataWrite write, Dictionary<string, object?> args)
        {
            if (!write.HasOtherConditions) return true;
            return 0 < await CountAsync(connection, write, args);
        }

        //書き込みの where (キーと、楽観ロック・論理削除の条件) に合う行の数
        async Task<decimal> CountAsync(FileMakerConnection connection, ODataWrite write, Dictionary<string, object?> args)
        {
            var rows = await QueryCoreAsync(connection, $"select count(*) from \"{write.Table}\" where {write.WhereSql}", args);
            var count = rows.FirstOrDefault()?.Values.FirstOrDefault();
            return count == null ? 0 : Convert.ToDecimal(count, CultureInfo.InvariantCulture);
        }

        static bool IsEmptyBody(byte[] body) => body.Length == 2 && body[0] == (byte)'{' && body[1] == (byte)'}';

        /// <summary>
        /// 要求の本文。読み取り専用の列は、作成で値が null なら送らず、値があればエラー。更新の対象に入っていればエラー。
        /// 作成では値が null の列は (どの列も) 送らない。新しい行なので送らなければ空で、FileMaker の自動入力 (シリアル番号・UUID・作成日時など) が潰れない。
        /// オブジェクトフィールドはほかの列と同じ本文に Base64 と注釈 (ファイル名・種類) で入る (<see cref="FileMakerContainers.Write"/>)。差し替え・消す以外の値は送らない。
        /// </summary>
        static byte[] CreateBody(FileMakerTableDefinition definition, IEnumerable<(string Column, string Parameter)> values, Dictionary<string, object?> args, bool isInsert)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                foreach (var (name, parameter) in values)
                {
                    var column = definition.FindColumn(name) ?? throw new FileMakerException($"Table '{definition.Name}' has no field '{name}' (or it is not published through OData).");
                    if (!args.TryGetValue(parameter, out var value)) throw new FileMakerException($"The value of parameter '{parameter}' is missing.");
                    if (value is DBNull) value = null;
                    if (column.Kind == FileMakerColumnKind.Container)
                    {
                        //オブジェクトフィールドは差し替え・消すだけ送る (読んだままの値は送らない)。作成では消すものが無いので送らない
                        var change = FileMakerContainers.ParseChange(definition.Name, name, value);
                        if (change.Kind == FileMakerContainers.ChangeKind.None || (isInsert && change.Kind == FileMakerContainers.ChangeKind.Delete)) continue;
                        if (column.IsReadOnly) throw new FileMakerException($"Field '{name}' of FileMaker table '{definition.Name}' is read-only (calculation, summary or record id) and cannot be written.");
                        FileMakerContainers.Write(writer, name, change);
                        continue;
                    }
                    if (column.IsReadOnly)
                    {
                        if (isInsert && value == null) continue;
                        throw new FileMakerException($"Field '{name}' of FileMaker table '{definition.Name}' is read-only (calculation, summary or record id) and cannot be written.");
                    }
                    if (isInsert && value == null) continue;
                    writer.WritePropertyName(name);
                    WriteValue(writer, column.Kind, value);
                }
                writer.WriteEndObject();
            }
            return stream.ToArray();
        }

        static void WriteValue(Utf8JsonWriter writer, FileMakerColumnKind kind, object? value)
        {
            if (value == null)
            {
                writer.WriteNullValue();
                return;
            }
            switch (kind)
            {
                case FileMakerColumnKind.Number:
                    {
                        var number = value switch
                        {
                            bool b => b ? 1m : 0m,
                            string s => decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : throw new FileMakerException($"'{s}' is not a number."),
                            _ => ODataTranslator.ToDecimal(value),
                        };
                        writer.WriteNumberValue(number);
                        break;
                    }
                case FileMakerColumnKind.Date:
                    writer.WriteStringValue(value switch
                    {
                        DateOnly date => ODataTranslator.FormatDate(date),
                        DateTime dateTime => ODataTranslator.FormatDate(DateOnly.FromDateTime(dateTime)),
                        DateTimeOffset offset => ODataTranslator.FormatDate(DateOnly.FromDateTime(offset.DateTime)),
                        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
                    });
                    break;
                case FileMakerColumnKind.Time:
                    writer.WriteStringValue(value switch
                    {
                        TimeOnly time => ODataTranslator.FormatTime(time),
                        TimeSpan span => ODataTranslator.FormatTime(TimeOnly.FromTimeSpan(span)),
                        DateTime dateTime => ODataTranslator.FormatTime(TimeOnly.FromDateTime(dateTime)),
                        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
                    });
                    break;
                case FileMakerColumnKind.DateTime:
                    writer.WriteStringValue(value switch
                    {
                        DateTime dateTime => ODataTranslator.FormatDateTime(dateTime),
                        DateTimeOffset offset => ODataTranslator.FormatDateTime(offset.DateTime),
                        DateOnly date => ODataTranslator.FormatDateTime(date.ToDateTime(TimeOnly.MinValue)),
                        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
                    });
                    break;
                default:
                    writer.WriteStringValue(value switch
                    {
                        bool b => b ? "1" : "0",
                        DateOnly or TimeOnly or DateTime or DateTimeOffset => ODataTranslator.KeyText(value),
                        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
                    });
                    break;
            }
        }
    }
}
