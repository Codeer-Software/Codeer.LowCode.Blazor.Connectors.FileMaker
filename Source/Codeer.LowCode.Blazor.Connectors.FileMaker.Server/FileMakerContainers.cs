using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DataIO.Db;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Server
{
    /// <summary>
    /// オブジェクトフィールドの列の値 (JSON の文字) の読み解き。
    /// 読むと <see cref="UnknownValue"/> (一覧・詳細では中身もファイルがあるかも読まない)。
    /// 書く値は {"Name","ContentType","Base64"} = 差し替え、{"Deleted":true} = 消す、それ以外 (読んだ値のまま・{"HasFile":...} など) = 送らない。
    /// ホストのダウンロードの口は <see cref="GetContainerAsync"/> を呼ぶ。
    /// </summary>
    public static class FileMakerContainers
    {
        /// <summary>オブジェクトフィールドのフィールド (クライアント用パッケージの FileMakerContainerFieldDesign) の型の名前。このパッケージはクライアント用パッケージを参照しないので名前で見る。</summary>
        internal const string ContainerFieldDesignTypeFullName = "Codeer.LowCode.Blazor.Connectors.FileMaker.FileMakerContainerFieldDesign";

        /// <summary>
        /// オブジェクトフィールドのフィールドのファイルを、現在の利用者の権限で読む (ホストのダウンロードの Controller から呼ぶ)。
        /// 手順: モジュールが FileMaker のデータソース (db のコネクターが <see cref="FileMakerConnector"/>) で、フィールドがオブジェクトフィールドのフィールド (オブジェクトフィールドの列) で、Id のフィールドがキーの列であることを確かめる →
        /// io の通常の読み出し (モジュール・行・フィールドの権限が効く) でそのレコードのそのフィールドを読む (読めないフィールドは本体がデータから外す) →
        /// 本体が読んだ行のキーの値で FileMaker から中身を読む ({表}(キー)/{フィールド}/$value。クライアントの文字を URL に入れない) → 空でなければ名前と中身を返す。
        /// どれかが満たせなければ null (理由は区別しない。失敗でも例外を投げない)。
        /// </summary>
        /// <param name="db">io に渡したアクセサ (FileMakerConnector をコネクターに持つ IDbAccessor)。</param>
        /// <param name="io">現在の利用者の ModuleDataIO。</param>
        /// <param name="designData">io と同じデザイン。</param>
        public static async Task<FileMakerContainerFile?> GetContainerAsync(IDbAccessor db, ModuleDataIO io, DesignData designData, string? moduleName, string? id, string? fieldName)
        {
            try
            {
                if (string.IsNullOrEmpty(moduleName) || string.IsNullOrEmpty(fieldName) || string.IsNullOrEmpty(id)) return null;

                var module = designData.Modules.Find(moduleName);
                if (module == null || string.IsNullOrEmpty(module.DataSourceName)) return null;
                if (db.GetConnector(module.DataSourceName) is not FileMakerConnector connector) return null;
                var field = module.Fields.FirstOrDefault(e => e.Name == fieldName);
                if (field?.TypeFullName != ContainerFieldDesignTypeFullName) return null;
                var dbColumn = field.GetDbColumn("Value");
                if (string.IsNullOrEmpty(dbColumn)) return null;
                var definition = await connector.GetDefinitionAsync(module.DbTable);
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

                var content = await connector.Connection.ReadContainerAsync(module.DbTable, key, dbColumn);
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

        /// <summary>読んだ値 (ファイルがあるかは分からない)。</summary>
        internal const string UnknownValue = "{}";

        /// <summary>OData の注釈 (列名@注釈) の名前。作成・Base64 の更新でファイル名と種類を渡す (Claris の OData のガイド「Create a record with a file in a container field」)。</summary>
        internal const string FilenameAnnotation = "@com.filemaker.odata.Filename";
        internal const string ContentTypeAnnotation = "@com.filemaker.odata.ContentType";

        internal enum ChangeKind
        {
            /// <summary>送らない。</summary>
            None,
            /// <summary>差し替える (Name・Base64・ContentType)。</summary>
            Replace,
            /// <summary>消す (null を送る)。</summary>
            Delete,
        }

        internal readonly record struct Change(ChangeKind Kind, string? Name = null, string? ContentType = null, string? Base64 = null);

        /// <summary>
        /// 書き込みの値 → 変更。null・空の文字は送らない。JSON のオブジェクトでない・差し替えに Name が無い / Base64 が読めない・空・Base64 と Deleted の両方を持つ は FileMakerException (InvalidRequest)。
        /// 送るのは Name・ContentType・Base64 だけ (ほかのキーは使わない)。
        /// </summary>
        internal static Change ParseChange(string table, string column, object? value)
        {
            if (value == null || value is DBNull) return new(ChangeKind.None);
            if (value is not string text) throw Invalid(table, column, "the value is not text");
            if (string.IsNullOrWhiteSpace(text)) return new(ChangeKind.None);

            JsonNode? root;
            try
            {
                root = JsonNode.Parse(text);
            }
            catch (JsonException e)
            {
                throw new FileMakerException(Message(table, column, "the value is not JSON"), FileMakerErrorKind.InvalidRequest, e);
            }
            if (root is not JsonObject item) throw Invalid(table, column, "the value is not a JSON object");

            var deleted = item["Deleted"] is JsonValue d && d.TryGetValue<bool>(out var flag) && flag;
            var hasBase64 = item["Base64"] != null;
            if (deleted && hasBase64) throw Invalid(table, column, "the value has both Base64 and Deleted");
            if (deleted) return new(ChangeKind.Delete);
            if (!hasBase64) return new(ChangeKind.None);

            var name = GetString(item, "Name");
            var base64 = GetString(item, "Base64");
            if (string.IsNullOrWhiteSpace(name)) throw Invalid(table, column, "the file to write has no Name");
            if (base64 == null) throw Invalid(table, column, $"the Base64 of '{name}' is not text");
            if (base64.Length == 0) throw Invalid(table, column, $"the file '{name}' is empty");
            var buffer = new byte[base64.Length / 4 * 3];
            if (base64.Length % 4 != 0 || !Convert.TryFromBase64String(base64, buffer, out var length))
                throw Invalid(table, column, $"the Base64 of '{name}' cannot be read");
            var contentType = GetString(item, "ContentType");
            if (string.IsNullOrWhiteSpace(contentType))
                contentType = HasRecognizedSignature(buffer.AsSpan(0, length)) ? null : "application/octet-stream";
            return new(ChangeKind.Replace, name, contentType?.Trim(), base64);
        }

        /// <summary>
        /// 変更を要求の本文に書く。差し替え = "列": Base64・"列@com.filemaker.odata.Filename": 名前・(種類があれば) "列@com.filemaker.odata.ContentType": 種類。
        /// 消す = "列": null。種類が未指定の画像・PDFはFileMakerが判定し、その他はバイナリとして送る。
        /// </summary>
        internal static void Write(Utf8JsonWriter writer, string column, Change change)
        {
            switch (change.Kind)
            {
                case ChangeKind.Replace:
                    writer.WriteString(column, change.Base64);
                    //実物 26.0.3 は名前の %XX を元の文字に戻して保存し、' を生で送ると 400 / 8310 で断る。% と ' を %XX にして送ると、名前がそのまま保存される
                    //(" / \ は実物が _ - _ に置き換えて保存する。%22 などで送っても同じなので、そのまま送る)
                    writer.WriteString(column + FilenameAnnotation, change.Name!.Replace("%", "%25").Replace("'", "%27"));
                    if (change.ContentType != null) writer.WriteString(column + ContentTypeAnnotation, change.ContentType);
                    break;
                case ChangeKind.Delete:
                    writer.WriteNull(column);
                    break;
            }
        }

        //種類の注釈が無く中身も見分けられないデータを、実物 26.0.3 は Base64 の文字のまま保存する (20 バイトが 28 文字で返る)。FileMaker が見分ける画像・PDF だけ注釈なしで送る
        static bool HasRecognizedSignature(ReadOnlySpan<byte> data)
        {
            return data.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a])
                || data.StartsWith((ReadOnlySpan<byte>)[0xff, 0xd8, 0xff])
                || data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8)
                || data.StartsWith((ReadOnlySpan<byte>)[0x49, 0x49, 0x2a, 0x00])
                || data.StartsWith((ReadOnlySpan<byte>)[0x4d, 0x4d, 0x00, 0x2a])
                || data.StartsWith("%PDF-"u8);
        }

        static string? GetString(JsonObject item, string name)
            => item[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

        static string Message(string table, string column, string reason)
            => $"The value of the container field '{column}' of FileMaker table '{table}' is invalid: {reason}. " +
               "Write a JSON object of the file to store ({\"Name\",\"ContentType\",\"Base64\"}) or {\"Deleted\":true} to clear it.";

        static FileMakerException Invalid(string table, string column, string reason)
            => new(Message(table, column, reason), FileMakerErrorKind.InvalidRequest);
    }
}
