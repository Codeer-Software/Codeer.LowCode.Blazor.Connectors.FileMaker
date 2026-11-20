using Codeer.LowCode.Blazor.DesignLogic;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Server
{
    /// <summary>
    /// 表の定義 (メタ情報) と値一覧を保存したファイル (filemaker.&lt;データソース名&gt;.metadata.json)。デザインのプロジェクトのサーバー専用ファイルに置き、
    /// デザインと一緒に配られる (App.zip に入る)。デザイナも Web アプリもこのファイルから表の定義を読む (FileMaker に取りに行かない)。
    /// 接続の情報 (URL・アカウント・パスワード) は入らない。値一覧は画面を作るときの手がかり (実行時は読まない)。
    /// </summary>
    public sealed class FileMakerMetadataFile
    {
        class TableData
        {
            public string Name { get; set; } = string.Empty;
            public List<string> Keys { get; set; } = new();
            /// <summary>FileMaker の主キーがあるのに ROWID をキーにした表 (行を 表(ROWID=n) で指す)。そうでなければ書かない。</summary>
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
            public bool RowIdByName { get; set; }
            public List<ColumnData> Columns { get; set; } = new();
        }

        class ColumnData
        {
            public string Name { get; set; } = string.Empty;
            public FileMakerColumnKind Kind { get; set; }
            public bool ReadOnly { get; set; }
            /// <summary>入力値の制限に使う値一覧 ($metadata の com.filemaker.odata.EnumType の値のまま)。無ければ書かない。</summary>
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? ValueList { get; set; }
        }

        class ValueListData
        {
            public string Name { get; set; } = string.Empty;
            public List<ValueListItemData> Values { get; set; } = new();
        }

        class ValueListItemData
        {
            /// <summary>値 (FirstValues)。</summary>
            public string Value { get; set; } = string.Empty;
            /// <summary>表示 (SecondValues)。2 つ目のフィールドを使わない値一覧は書かない。</summary>
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? DisplayText { get; set; }
        }

        class FileData
        {
            public List<TableData> Tables { get; set; } = new();
            /// <summary>値一覧 (システム表 FileMaker_ValueLists から)。システム表を読めなかったときは書かない。</summary>
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public List<ValueListData>? ValueLists { get; set; }
        }

        static readonly JsonSerializerOptions _jsonOptions = new()
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            Converters = { new JsonStringEnumConverter() },
        };

        static readonly ConcurrentDictionary<string, SemaphoreSlim> _updateLocks = new(StringComparer.OrdinalIgnoreCase);

        //読んだ定義 (場所とデータソースごと)。中身 (プロジェクト) か App.zip の更新日時と大きさ (配られたデザイン) が変わるまで使い回す。
        //値は差し替えるだけで中を変えないので、読む側はロックなしで使える。同じ場所を同時に読み直すのは 1 つだけ (Entry のロック)
        sealed class Entry
        {
            public object Sync { get; } = new();
            public (object Stamp, List<FileMakerTableDefinition> Tables)? Loaded { get; set; }
        }

        static readonly ConcurrentDictionary<string, Entry> _cache = new(StringComparer.OrdinalIgnoreCase);

        readonly string _directory;
        readonly bool _isDeployedDesign;

        FileMakerMetadataFile(string directory, bool isDeployedDesign)
        {
            //空は今のフォルダ (本体が App.zip を探す場所と同じ)
            _directory = string.IsNullOrEmpty(directory) ? Directory.GetCurrentDirectory() : Path.GetFullPath(directory);
            _isDeployedDesign = isDeployedDesign;
        }

        /// <summary>デザインのプロジェクトのファイル (デザイナ用)。</summary>
        /// <param name="projectDirectory">デザインのプロジェクトのフォルダ。</param>
        public static FileMakerMetadataFile FromProject(string projectDirectory) => new(projectDirectory, false);

        /// <summary>配られたデザイン (App.zip) の中のファイル (Web アプリ用)。App.zip が差し替わると次の読み出しから新しい内容になる。</summary>
        /// <param name="designFileDirectory">App.zip のあるフォルダ。</param>
        public static FileMakerMetadataFile FromDeployedDesign(string designFileDirectory) => new(designFileDirectory, true);

        //データソース名の文字 (日本語なども含む)・数字・_・-・. 以外は _ (OS に依らない。Windows のデザイナと Linux の Web アプリで同じ名前になる)
        internal static string GetFileName(string dataSourceName)
            => $"filemaker.{string.Concat(dataSourceName.Select(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.' ? c : '_'))}.metadata.json";

        /// <summary>
        /// FileMaker から $metadata を読み直して、プロジェクトのサーバー専用ファイルに保存する (次のデプロイでデザインと一緒に配られる)。
        /// 値一覧もシステム表から読んで入れる (読めなければ値一覧なしで保存する)。
        /// 読めなければファイルを変えない。書き終えてから置き換える (途中で失敗しても前のファイルが残る)。同じファイルの更新は直列にする。
        /// </summary>
        /// <param name="connection">FileMaker への接続。</param>
        /// <param name="projectDirectory">デザインのプロジェクトのフォルダ。</param>
        public static async Task UpdateAsync(FileMakerConnection connection, string projectDirectory)
        {
            var fileName = GetFileName(connection.Settings.Name);
            var updateLock = _updateLocks.GetOrAdd(Path.Combine(Path.GetFullPath(projectDirectory), fileName), _ => new SemaphoreSlim(1, 1));
            await updateLock.WaitAsync();
            try
            {
                var tables = await connection.ReloadTableDefinitionsAsync();
                var valueLists = await connection.ReadValueListsAsync();
                var bytes = Serialize(tables, valueLists);
                //書く内容を読み直して、同じ定義になることを確かめてから書く
                var written = Parse(bytes, fileName);
                if (written.Count != tables.Count || written.Sum(e => e.Columns.Count) != tables.Sum(e => e.Columns.Count))
                    throw new FileMakerException($"The FileMaker metadata file '{fileName}' could not be written correctly.");
                DesignDataFileManager.WriteProjectServerFile(projectDirectory, fileName, bytes);
            }
            finally
            {
                updateLock.Release();
            }
        }

        static byte[] Serialize(List<FileMakerTableDefinition> tables, List<FileMakerConnection.ValueList>? valueLists)
        {
            var data = new FileData
            {
                Tables = tables.OrderBy(e => e.Name, StringComparer.Ordinal).Select(table => new TableData
                {
                    Name = table.Name,
                    Keys = table.KeyColumns.ToList(),
                    RowIdByName = table.RowIdByName,
                    Columns = table.Columns.Select(e => new ColumnData { Name = e.Name, Kind = e.Kind, ReadOnly = e.IsReadOnly, ValueList = e.ValueList }).ToList(),
                }).ToList(),
                ValueLists = valueLists?.OrderBy(e => e.Name, StringComparer.Ordinal).Select(list => new ValueListData
                {
                    Name = list.Name,
                    Values = list.Values.Select(e => new ValueListItemData { Value = e.Value, DisplayText = e.DisplayText }).ToList(),
                }).ToList(),
            };
            return Encoding.UTF8.GetBytes(JsonSerializer.Serialize(data, _jsonOptions));
        }

        /// <summary>このファイルの表の定義。ファイルが無ければ空。</summary>
        internal List<FileMakerTableDefinition> Load(string dataSourceName)
        {
            var fileName = GetFileName(dataSourceName);
            var entry = _cache.GetOrAdd((_isDeployedDesign ? "zip|" : "project|") + _directory + "|" + fileName, _ => new Entry());
            lock (entry.Sync)
            {
                if (_isDeployedDesign)
                {
                    //App.zip の更新日時と大きさで差し替えを知る (読む前に取る。読む間に差し替わっても、次の読み出しで日時が違うので読み直す)
                    var stamp = ZipStamp();
                    if (entry.Loaded is { } loaded && loaded.Stamp.Equals(stamp)) return loaded.Tables;
                    using var stream = DesignDataFileManager.GetServerFile(_directory, fileName);
                    var tables = stream == null ? new List<FileMakerTableDefinition>() : Parse(stream.ToArray(), fileName);
                    entry.Loaded = (stamp, tables);
                    return tables;
                }
                else
                {
                    //プロジェクトのファイルは中身で比べる (小さいファイルなので読むのは毎回。解釈は変わったときだけ)
                    var bytes = DesignDataFileManager.ReadProjectServerFile(_directory, fileName);
                    var content = bytes == null ? string.Empty : Convert.ToBase64String(bytes);
                    if (entry.Loaded is { } loaded && loaded.Stamp.Equals(content)) return loaded.Tables;
                    var tables = bytes == null ? new List<FileMakerTableDefinition>() : Parse(bytes, fileName);
                    entry.Loaded = (content, tables);
                    return tables;
                }
            }
        }

        //App.zip の名前は本体の配置の決まり (DesignDataFileManager が読む <フォルダ>/App.zip)
        (bool Exists, DateTime LastWriteTimeUtc, long Length) ZipStamp()
        {
            var zip = new FileInfo(Path.Combine(_directory, "App.zip"));
            return zip.Exists ? (true, zip.LastWriteTimeUtc, zip.Length) : (false, default, 0);
        }

        /// <summary>表がファイルに無いときのエラー (どこを直せばよいかを入れる)。</summary>
        internal FileMakerException TableNotFound(string dataSourceName, string table)
            => new(_isDeployedDesign
                ? $"Table '{table}' is not in the FileMaker metadata ({GetFileName(dataSourceName)}) of the deployed design. Update the FileMaker metadata in the designer and deploy the design again."
                : $"Table '{table}' is not in the FileMaker metadata ({GetFileName(dataSourceName)}) of the design project. Update the FileMaker metadata (Tools menu of the designer).",
                FileMakerErrorKind.NotFound);

        static List<FileMakerTableDefinition> Parse(byte[] bytes, string fileName)
        {
            FileData? data;
            try
            {
                data = JsonSerializer.Deserialize<FileData>(bytes, _jsonOptions);
            }
            catch (JsonException e)
            {
                throw new FileMakerException($"The FileMaker metadata file '{fileName}' cannot be read. Update the FileMaker metadata again.", FileMakerErrorKind.NotSupported, e);
            }
            var tables = new List<FileMakerTableDefinition>();
            foreach (var table in data?.Tables ?? new())
            {
                //手で直したファイルの null (要素・Columns・Keys) は無いものとして読む
                if (table == null || !FileMakerTableDefinition.IsUsableTableName(table.Name)) continue;
                var definition = new FileMakerTableDefinition { Name = table.Name, RowIdByName = table.RowIdByName };
                foreach (var column in (table.Columns ?? new()).Where(e => e != null && FileMakerTableDefinition.IsUsableColumnName(e.Name)))
                {
                    definition.Columns.Add(new FileMakerColumnDefinition { Name = column.Name, Kind = column.Kind, IsReadOnly = column.ReadOnly, ValueList = column.ValueList });
                }
                definition.KeyColumns.AddRange(table.Keys == null || table.Keys.Count == 0 ? new() { FileMakerTableDefinition.RowIdColumn } : table.Keys);
                tables.Add(definition);
            }
            return tables;
        }
    }
}
