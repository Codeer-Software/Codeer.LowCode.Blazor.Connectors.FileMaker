using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.DataIO.Db.Definition;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Server
{
    /// <summary>
    /// FileMaker のデータソース 1 つを受け持つコネクター。本体が渡す問い合わせを FileMaker の OData API の要求にする。
    /// ホストは本体に渡す IDbAccessor のコネクターにする: <c>new DbAccessor(dataSources) { Connectors = connections.Select(e => new FileMakerConnector(e, metadataFile)).ToArray() }</c>。
    /// FileMaker への書き込みはトランザクションに入らない (1 件ごとに確定し、ロールバックで戻らない)。
    /// ExecuteSqlField のストアドプロシージャは FileMaker のスクリプトとして実行する (<see cref="CallProcedureAsync"/>)。
    /// </summary>
    public class FileMakerConnector : IDataSourceProcedureConnector
    {
        readonly FileMakerConnection _connection;
        readonly FileMakerMetadataFile? _metadataFile;

        /// <param name="connection">FileMaker への接続 (<see cref="FileMakerConnection.FromDataSources"/>)。</param>
        /// <param name="metadataFile">
        /// 表の定義の出所。指定すると表の定義をこのファイルから読み、FileMaker に取りに行かない (ファイルに無い表は無い)。
        /// デザイナは <see cref="FileMakerMetadataFile.FromProject"/>、Web アプリは <see cref="FileMakerMetadataFile.FromDeployedDesign"/>。
        /// null なら最初の 1 回 FileMaker の $metadata を読み、接続が生きている間持つ。
        /// </param>
        public FileMakerConnector(FileMakerConnection connection, FileMakerMetadataFile? metadataFile = null)
        {
            _connection = connection;
            _metadataFile = metadataFile;
        }

        internal FileMakerConnection Connection => _connection;

        public string DataSourceName => _connection.Settings.Name;

        // ---------------------------------------------------------------- 定義

        //表の定義。表の定義を引くのはここだけ (ファイルを渡されたら FileMaker に取りに行かない)
        internal Task<FileMakerTableDefinition> GetDefinitionAsync(string table)
        {
            if (_metadataFile == null) return _connection.GetTableDefinitionAsync(table);
            var definition = _metadataFile.Load(DataSourceName).FirstOrDefault(e => e.Name == table) ?? throw _metadataFile.TableNotFound(DataSourceName, table);
            return Task.FromResult(definition);
        }

        public async Task<List<DbTableDefinition>> GetTableDefinitionsAsync()
        {
            if (_metadataFile != null) return _metadataFile.Load(DataSourceName).Select(e => e.ToTableDefinition()).ToList();
            return (await _connection.GetTableDefinitionsAsync()).Select(e => e.ToTableDefinition()).ToList();
        }

        //表が無いときは理由 (公開されていない・メタ情報の更新が要る) を伝える例外にする
        public async Task<DbTableDefinition?> GetTableDefinitionAsync(string tableName)
            => (await GetDefinitionAsync(tableName)).ToTableDefinition();

        // ---------------------------------------------------------------- 読み出し

        public async Task<ConnectorSelectResult> SelectAsync(ConnectorSelectQuery query)
            => await ODataExecutor.ReadAsync(_connection, await ODataBuilder.SelectAsync(query, GetDefinitionAsync));

        public async Task<ConnectorAggregateResult> AggregateAsync(ConnectorAggregateQuery query)
            => await ODataExecutor.AggregateAsync(_connection, await ODataBuilder.AggregateAsync(query, GetDefinitionAsync));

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

        //結合先の行: 結合元の値を集めて URL に収まる数ずつ読み、値で突き合わせる (同じ値の行が複数あれば最初の 1 行)。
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
                var literal = OData.LiteralFor(destination.Kind, value);
                if (literal != null) keys.Add((key, literal));
            }

            var found = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);
            //1 回の $filter に入れる値は URL での長さで区切る
            var room = OData.FilterRoom(connection.TableUrl(join.Table), OData.SelectLength(join.SelectColumns));
            foreach (var batch in OData.Batches(keys, e => OData.ValueCost(join.DestinationColumn, e.Literal), room))
            {
                var query = OData.ToQueryString(new()
                {
                    ("$filter", OData.JoinFilter(join.DestinationColumn, batch.Select(e => e.Literal))),
                    ("$select", string.Join(",", join.SelectColumns.Select(OData.Name))),
                });
                var elements = await ReadRowsAsync(connection, connection.TableUrl(join.Table) + query, null, maxRows);
                read += elements.Count;
                if (maxRows < read)
                    throw new FileMakerException($"The query returned more than {maxRows} rows (MaxRows of the FileMaker data source). Narrow the condition or use paging.", FileMakerErrorKind.InvalidRequest);
                foreach (var element in elements)
                {
                    var values = ToValues(join.Definition, element);
                    if (!values.TryGetValue(join.DestinationColumn, out var value) || value == null) continue;
                    found.TryAdd(OData.KeyText(value), values);
                }
            }

            return sourceRows.Select(row =>
            {
                if (row == null || !row.TryGetValue(join.SourceColumn, out var value) || value == null) return null;
                return found.TryGetValue(JoinKey(value), out var joined) ? joined : null;
            }).ToList();

            //突き合わせの文字は結合先の列の値と同じ書き方にする (日付の列に当てる 0:00 の日時は日付・日時の列に当てる日付は 0:00 の日時)
            string JoinKey(object value) => OData.KeyText(OData.NormalizeFor(destination.Kind, value) ?? value);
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
        /// タイムスタンプ = yyyy-MM-ddTHH:mm:ss[.小数秒][Z|±hh:mm] (時差は捨てて壁時計の値。Kind は Unspecified)。null と "" は null。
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

        // ---------------------------------------------------------------- 書き込み

        public async Task<ConnectorInsertResult> InsertAsync(ConnectorInsertCommand command)
        {
            var definition = await GetDefinitionAsync(command.TableName);
            if (!definition.IsWritable || 1 < command.KeyColumnNames.Count) throw CompositeKey(definition);
            var keyColumn = definition.KeyColumns[0];
            if (command.KeyColumnNames.Count != 1 || command.KeyColumnNames[0] != keyColumn) throw IdNotKey(definition);

            var body = CreateBody(definition, command.Values, true);
            var created = await _connection.CreateAsync(command.TableName, body);
            var keyDefinition = definition.FindColumn(keyColumn)!;
            //キーは応答の本文から読む。本文が無い (204)・本文にキーの列が無い (ROWID は既定の応答に入らない) ときは Location の URL で読み直す。
            //ここから先は書けたあとなので、キーを読めなければ「作成は済んだがキーが分からない」(POST は再送しない)
            object? key = null;
            try
            {
                if (created.Row is { } row && row.TryGetProperty(keyColumn, out var element)) key = ConvertResult(definition.Name, keyDefinition, element);
                if (key == null && !string.IsNullOrEmpty(created.Location) &&
                    await _connection.ReadCreatedAsync(command.TableName, created.Location, keyColumn) is { } reread && reread.TryGetProperty(keyColumn, out var rereadKey))
                    key = ConvertResult(definition.Name, keyDefinition, rereadKey);
            }
            catch (FileMakerException e)
            {
                throw new FileMakerException($"FileMaker created a record in '{command.TableName}' but its key '{keyColumn}' could not be read ({e.Message}). Check the record in FileMaker before retrying.", FileMakerErrorKind.WriteResultUnknown, e);
            }
            if (key == null)
                throw new FileMakerException($"FileMaker created a record in '{command.TableName}' but did not return its key '{keyColumn}'. Check the record in FileMaker before retrying.", FileMakerErrorKind.WriteResultUnknown);
            return new ConnectorInsertResult { KeyValues = new[] { key } };
        }

        public async Task<ConnectorUpdateResult> UpdateAsync(ConnectorUpdateCommand command)
        {
            var definition = await GetWritableDefinitionAsync(command.TableName, command.Key);
            var body = CreateBody(definition, command.Values, false);
            var key = GetKeyLiteral(definition, command.Key[0].Value);
            //送る列が無い (オブジェクトフィールドの読んだままの値だけ) なら書かない。行があるかだけ数えて返す
            if (IsEmptyBody(body)) return new ConnectorUpdateResult { IsUpdated = await ODataExecutor.CountAsync(_connection, command.TableName, await UpdateFilterAsync(definition, command)) != 0 };
            //キーのほかに条件 (楽観ロックの版・削除済みでないこと) が付いた更新は、条件つきの PATCH 1 回で書く (条件の判定と書き込みの間に別の更新が入らない)。
            //合う行が無ければ 0 件で、行は作られない (実物 26.0.3 で確認)
            if (command.ExpectedVersion != null || command.Where != null)
            {
                var filter = OData.Fold(await UpdateFilterAsync(definition, command));
                if (filter is ConstNode constant && !constant.Value) return new ConnectorUpdateResult { IsUpdated = false };
                return new ConnectorUpdateResult { IsUpdated = await _connection.UpdateWhereAsync(command.TableName, OData.Render(filter, true), body) != 0 };
            }
            return new ConnectorUpdateResult { IsUpdated = await _connection.UpdateAsync(command.TableName, key, body) };
        }

        public async Task<ConnectorDeleteResult> DeleteAsync(ConnectorDeleteCommand command)
        {
            var definition = await GetWritableDefinitionAsync(command.TableName, command.Key);
            //無い行の削除 (404) は何もしない
            await _connection.DeleteAsync(command.TableName, GetKeyLiteral(definition, command.Key[0].Value));
            return new ConnectorDeleteResult();
        }

        async Task<FileMakerTableDefinition> GetWritableDefinitionAsync(string table, List<ConnectorColumnValue> key)
        {
            var definition = await GetDefinitionAsync(table);
            if (!definition.IsWritable || 1 < key.Count) throw CompositeKey(definition);
            if (key.Count != 1 || key[0].ColumnName != definition.KeyColumns[0]) throw IdNotKey(definition);
            return definition;
        }

        static FileMakerException CompositeKey(FileMakerTableDefinition definition)
            => new($"A table with a composite key cannot be written through a FileMaker data source (table '{definition.Name}').");

        static FileMakerException IdNotKey(FileMakerTableDefinition definition)
            => new($"A record of FileMaker table '{definition.Name}' can only be written by its key. Bind the Id field to the column '{definition.KeyColumns[0]}'.");

        static string GetKeyLiteral(FileMakerTableDefinition definition, object? value)
        {
            var literal = value == null || (value is string s && s.Length == 0) ? null : definition.KeyLiteral(value);
            if (literal == null) throw new FileMakerException($"The key of the FileMaker record to write is missing or invalid (table '{definition.Name}').");
            return literal;
        }

        //更新の対象の行の条件 (キー・版・条件)
        async Task<FilterNode> UpdateFilterAsync(FileMakerTableDefinition definition, ConnectorUpdateCommand command)
        {
            var scope = await ODataBuilder.ScopeAsync(new ConnectorRowSource { TableName = command.TableName }, GetDefinitionAsync);
            var conditions = new List<ConnectorCondition>
            {
                new ConnectorCompareCondition { Column = new() { Name = command.Key[0].ColumnName }, Comparison = ConnectorComparison.Equal, Value = command.Key[0].Value! },
            };
            if (command.ExpectedVersion is { } version)
            {
                //版の値が null なら「その列が空であること」
                var column = new ConnectorColumnRef { Name = version.ColumnName };
                conditions.Add(version.Value == null
                    ? new ConnectorIsNullCondition { Column = column }
                    : new ConnectorCompareCondition { Column = column, Comparison = ConnectorComparison.Equal, Value = version.Value });
            }
            if (command.Where != null) conditions.Add(command.Where);
            var filter = await ODataBuilder.WhereAsync(conditions.Count == 1 ? conditions[0] : new ConnectorAndCondition { Conditions = conditions }, scope, GetDefinitionAsync);
            if (OData.HasInSet(filter)) throw new FileMakerException($"The condition of the update is not supported for a FileMaker data source (table '{definition.Name}').");
            return filter;
        }

        static bool IsEmptyBody(byte[] body) => body.Length == 2 && body[0] == (byte)'{' && body[1] == (byte)'}';

        /// <summary>
        /// 要求の本文。読み取り専用の列は、作成で値が null なら送らず、値があればエラー。更新の対象に入っていればエラー。
        /// 作成では値が null の列は (どの列も) 送らない。新しい行なので送らなければ空で、FileMaker の自動入力 (シリアル番号・UUID・作成日時など) が潰れない。
        /// オブジェクトフィールドはほかの列と同じ本文に Base64 と注釈 (ファイル名・種類) で入る (<see cref="FileMakerContainers.Write"/>)。差し替え・消す以外の値は送らない。
        /// </summary>
        static byte[] CreateBody(FileMakerTableDefinition definition, List<ConnectorColumnValue> values, bool isInsert)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                foreach (var item in values)
                {
                    var name = item.ColumnName;
                    var column = definition.FindColumn(name) ?? throw new FileMakerException($"Table '{definition.Name}' has no field '{name}' (or it is not published through OData).");
                    var value = item.Value is DBNull ? null : item.Value;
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
                            _ => OData.ToDecimal(value),
                        };
                        //文字で送る (JSON の数で送ると実物が有効数字 6 桁に丸める = FileMakerConnection.CreateWriteRequest)
                        writer.WriteStringValue(number.ToString(CultureInfo.InvariantCulture));
                        break;
                    }
                case FileMakerColumnKind.Date:
                    writer.WriteStringValue(value switch
                    {
                        DateOnly date => OData.FormatDate(date),
                        DateTime dateTime => OData.FormatDate(DateOnly.FromDateTime(dateTime)),
                        DateTimeOffset offset => OData.FormatDate(DateOnly.FromDateTime(offset.DateTime)),
                        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
                    });
                    break;
                case FileMakerColumnKind.Time:
                    writer.WriteStringValue(value switch
                    {
                        TimeOnly time => OData.FormatTime(time),
                        TimeSpan span => OData.FormatTime(TimeOnly.FromTimeSpan(span)),
                        DateTime dateTime => OData.FormatTime(TimeOnly.FromDateTime(dateTime)),
                        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
                    });
                    break;
                case FileMakerColumnKind.DateTime:
                    writer.WriteStringValue(value switch
                    {
                        DateTime dateTime => OData.FormatDateTime(dateTime),
                        DateTimeOffset offset => OData.FormatDateTime(offset.DateTime),
                        DateOnly date => OData.FormatDateTime(date.ToDateTime(TimeOnly.MinValue)),
                        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
                    });
                    break;
                default:
                    writer.WriteStringValue(value switch
                    {
                        bool b => b ? "1" : "0",
                        DateOnly or TimeOnly or DateTime or DateTimeOffset => OData.KeyText(value),
                        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
                    });
                    break;
            }
        }

        // ---------------------------------------------------------------- スクリプト

        /// <summary>
        /// 名前で呼ぶ処理 (ExecuteSqlField のストアドプロシージャ) を FileMaker のスクリプトとして実行する。名前がスクリプト名。
        /// 引数が無ければ引数なし、1 つならその値、2 つ以上なら 名前 → 値 の JSON オブジェクトを引数にする。
        /// スクリプトの結果 (Exit Script の値) は戻り値 (本体が「実行の結果」と方向が戻り値のパラメータに当てる) と、受け取る出力 (方向が出力・入出力のパラメータ) の全部に入れる。
        /// スクリプトのエラー (scriptResult.code が 0 以外) は FileMakerException。送り直さない。
        /// </summary>
        public async Task<ConnectorProcedureResult> CallProcedureAsync(ConnectorProcedureCall call)
        {
            var result = await _connection.RunScriptAsync(call.Name, CreateScriptParameter(call.Arguments));
            if (result.Code != 0)
                throw new FileMakerException($"FileMaker script '{call.Name}' failed (error {result.Code.ToString(CultureInfo.InvariantCulture)})" +
                    (string.IsNullOrEmpty(result.ResultParameter) ? "." : $": {result.ResultParameter}"), FileMakerErrorKind.InvalidRequest, null, result.Code.ToString(CultureInfo.InvariantCulture));

            return new ConnectorProcedureResult { ReturnValue = result.ResultParameter, OutputValues = call.OutputNames.Select(_ => (object?)result.ResultParameter).ToArray() };
        }

        //スクリプトの引数 (scriptParameterValue の値の JSON)。引数が無ければ null (本文を空にする)
        static string? CreateScriptParameter(List<ConnectorProcedureArgument> arguments)
        {
            if (arguments.Count == 0) return null;
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            {
                if (arguments.Count == 1)
                {
                    //値が無ければ空の文字 (FileMaker の Get(ScriptParameter) が空になる)
                    WriteScriptValue(writer, arguments[0].Value ?? string.Empty);
                }
                else
                {
                    writer.WriteStartObject();
                    foreach (var argument in arguments)
                    {
                        writer.WritePropertyName(argument.Name);
                        WriteScriptValue(writer, argument.Value);
                    }
                    writer.WriteEndObject();
                }
            }
            return Encoding.UTF8.GetString(stream.ToArray());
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
                    //末尾の 0 を落とす (12.50 → 12.5)
                    writer.WriteNumberValue(OData.ToDecimal(value) / 1.000000000000000000000000000000000m);
                    break;
                case DateOnly or TimeOnly or DateTime or DateTimeOffset:
                    writer.WriteStringValue(OData.KeyText(value));
                    break;
                default:
                    writer.WriteStringValue(Convert.ToString(value, CultureInfo.InvariantCulture));
                    break;
            }
        }
    }
}
