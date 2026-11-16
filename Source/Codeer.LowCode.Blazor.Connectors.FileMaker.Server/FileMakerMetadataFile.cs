using System.Collections.Concurrent;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Server
{
    /// <summary>
    /// 表の定義 (メタ情報) を保存したファイル。デザイナはこのファイルから表の定義を読む (FileMaker に取りに行かない)。
    /// データソースごとに 1 つ、デザインのプロジェクトのフォルダに置く (filemaker.&lt;データソース名&gt;.metadata.json)。接続の情報は入らない。
    /// </summary>
    public static class FileMakerMetadataFile
    {
        class TableData
        {
            public string Name { get; set; } = string.Empty;
            public List<string> Keys { get; set; } = new();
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

        static readonly ConcurrentDictionary<string, (DateTime LastWriteTimeUtc, List<FileMakerTableDefinition> Tables)> _cache = new(StringComparer.OrdinalIgnoreCase);
        static readonly ConcurrentDictionary<string, SemaphoreSlim> _updateLocks = new(StringComparer.OrdinalIgnoreCase);

        //テストで置き換えの途中の失敗を起こすための差し替え口 (一時ファイルに書いたあと、読み直す前に呼ぶ)
        internal static Action<string>? AfterTemporaryFileWritten { get; set; }

        public static string GetPath(string directory, string dataSourceName)
        {
            var name = string.Concat(dataSourceName.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            return Path.Combine(directory, $"filemaker.{name}.metadata.json");
        }

        /// <summary>
        /// FileMaker から $metadata を読み直して、ファイルに保存する。値一覧もシステム表から読んで入れる (読めなければ値一覧なしで保存する)。
        /// 同じフォルダの一時ファイルに書いて読み直して確かめてから置き換える (途中で失敗しても前のファイルが残る)。同じデータソースの更新は直列にする。
        /// </summary>
        public static async Task UpdateAsync(FileMakerConnection connection, string directory)
        {
            var path = GetPath(directory, connection.Settings.Name);
            var updateLock = _updateLocks.GetOrAdd(Path.GetFullPath(path), _ => new SemaphoreSlim(1, 1));
            await updateLock.WaitAsync();
            try
            {
                var tables = await connection.ReloadTableDefinitionsAsync();
                var valueLists = await connection.ReadValueListsAsync();
                await SaveAsync(path, tables, valueLists);
            }
            finally
            {
                updateLock.Release();
            }
        }

        static async Task SaveAsync(string path, List<FileMakerTableDefinition> tables, List<FileMakerConnection.ValueList>? valueLists)
        {
            var data = new FileData
            {
                Tables = tables.OrderBy(e => e.Name, StringComparer.Ordinal).Select(table => new TableData
                {
                    Name = table.Name,
                    Keys = table.KeyColumns.ToList(),
                    Columns = table.Columns.Select(e => new ColumnData { Name = e.Name, Kind = e.Kind, ReadOnly = e.IsReadOnly, ValueList = e.ValueList }).ToList(),
                }).ToList(),
                ValueLists = valueLists?.OrderBy(e => e.Name, StringComparer.Ordinal).Select(list => new ValueListData
                {
                    Name = list.Name,
                    Values = list.Values.Select(e => new ValueListItemData { Value = e.Value, DisplayText = e.DisplayText }).ToList(),
                }).ToList(),
            };
            var text = JsonSerializer.Serialize(data, _jsonOptions);

            var temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
            try
            {
                await File.WriteAllTextAsync(temporary, text);
                AfterTemporaryFileWritten?.Invoke(temporary);
                //書けた内容を読み直して、同じ定義になることを確かめてから置き換える
                var written = Parse(await File.ReadAllTextAsync(temporary), path);
                if (written.Count != tables.Count || written.Sum(e => e.Columns.Count) != tables.Sum(e => e.Columns.Count))
                    throw new FileMakerException($"The FileMaker metadata file '{Path.GetFileName(path)}' could not be written correctly.");
                File.Move(temporary, path, true);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }

        /// <summary>保存してある定義。ファイルが無ければ null。</summary>
        internal static List<FileMakerTableDefinition>? Load(string directory, string dataSourceName)
        {
            var path = GetPath(directory, dataSourceName);
            if (!File.Exists(path)) return null;
            var lastWriteTimeUtc = File.GetLastWriteTimeUtc(path);
            if (_cache.TryGetValue(path, out var cached) && cached.LastWriteTimeUtc == lastWriteTimeUtc) return cached.Tables;
            var tables = Parse(File.ReadAllText(path), path);
            _cache[path] = (lastWriteTimeUtc, tables);
            return tables;
        }

        static List<FileMakerTableDefinition> Parse(string text, string path)
        {
            FileData? data;
            try
            {
                data = JsonSerializer.Deserialize<FileData>(text, _jsonOptions);
            }
            catch (JsonException e)
            {
                throw new FileMakerException($"The FileMaker metadata file '{Path.GetFileName(path)}' cannot be read. Update the FileMaker metadata again.", FileMakerErrorKind.NotSupported, e);
            }
            var tables = new List<FileMakerTableDefinition>();
            foreach (var table in data?.Tables ?? new())
            {
                if (!FileMakerTableDefinition.IsUsableTableName(table.Name)) continue;
                var definition = new FileMakerTableDefinition { Name = table.Name };
                foreach (var column in table.Columns.Where(e => FileMakerTableDefinition.IsUsableColumnName(e.Name)))
                {
                    definition.Columns.Add(new FileMakerColumnDefinition { Name = column.Name, Kind = column.Kind, IsReadOnly = column.ReadOnly, ValueList = column.ValueList });
                }
                definition.KeyColumns.AddRange(table.Keys.Count == 0 ? new() { FileMakerTableDefinition.RowIdColumn } : table.Keys);
                tables.Add(definition);
            }
            return tables;
        }
    }
}
