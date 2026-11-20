using System.Text.Json;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Server
{
    /// <summary>
    /// オブジェクトフィールドの列の値 (JSON の文字) の読み解き。
    /// 読むと <see cref="UnknownValue"/> (一覧・詳細では中身もファイルがあるかも読まない)。
    /// 書く値は {"Name","ContentType","Base64"} = 差し替え、{"Deleted":true} = 消す、それ以外 (読んだ値のまま・{"HasFile":...} など) = 送らない。
    /// </summary>
    static class FileMakerContainers
    {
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
            if (!IsBase64(base64)) throw Invalid(table, column, $"the Base64 of '{name}' cannot be read");
            var contentType = GetString(item, "ContentType");
            return new(ChangeKind.Replace, name, string.IsNullOrWhiteSpace(contentType) ? null : contentType.Trim(), base64);
        }

        /// <summary>
        /// 変更を要求の本文に書く。差し替え = "列": Base64・"列@com.filemaker.odata.Filename": 名前・(種類があれば) "列@com.filemaker.odata.ContentType": 種類。
        /// 消す = "列": null。種類が無ければ注釈を書かない (FileMaker が中身の先頭から推し量る)。
        /// </summary>
        internal static void Write(Utf8JsonWriter writer, string column, Change change)
        {
            switch (change.Kind)
            {
                case ChangeKind.Replace:
                    writer.WriteString(column, change.Base64);
                    writer.WriteString(column + FilenameAnnotation, change.Name);
                    if (change.ContentType != null) writer.WriteString(column + ContentTypeAnnotation, change.ContentType);
                    break;
                case ChangeKind.Delete:
                    writer.WriteNull(column);
                    break;
            }
        }

        static bool IsBase64(string text)
        {
            if (text.Length % 4 != 0) return false;
            var buffer = new byte[text.Length / 4 * 3];
            return Convert.TryFromBase64String(text, buffer, out _);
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
