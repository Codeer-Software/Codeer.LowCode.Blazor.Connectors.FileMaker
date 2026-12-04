using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FileMaker.Mock
{
    /// <summary>
    /// 値の変換。SQLite には テキスト = TEXT、数字 = long / double、日付 = "yyyy-MM-dd"、時刻 = "HH:mm:ss[.f]"、
    /// タイムスタンプ = 壁時計の "yyyy-MM-ddTHH:mm:ss[.f]" (時差なし) で持つ (文字の並び = 時刻の並び)。空欄は NULL。
    /// </summary>
    internal static class MockValues
    {
        internal static readonly JsonDocumentOptions JsonOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

        const string DateFormat = "yyyy-MM-dd";
        const string TimeFormat = "HH:mm:ss.FFFFFFF";
        const string TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF";
        static readonly string[] TimeInputFormats = { "HH:mm:ss", "HH:mm:ss.FFFFFFF" };
        static readonly string[] TimestampInputFormats = { "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF" };
        static readonly Regex DateRegex = new(@"^\d{4}-\d{2}-\d{2}$", RegexOptions.CultureInvariant);
        static readonly Regex TimeRegex = new(@"^\d{2}:\d{2}:\d{2}(\.\d{1,7})?$", RegexOptions.CultureInvariant);
        static readonly Regex TimestampRegex = new(@"^(\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?)(Z|[+-]\d{2}:\d{2})$", RegexOptions.CultureInvariant);

        internal static bool TryParseDate(string text, out string normalized)
        {
            normalized = string.Empty;
            if (!DateRegex.IsMatch(text) || !DateOnly.TryParseExact(text, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return false;
            normalized = FormatDate(d);
            return true;
        }

        internal static bool TryParseTime(string text, out string normalized)
        {
            normalized = string.Empty;
            if (!TimeRegex.IsMatch(text) || !TimeOnly.TryParseExact(text, TimeInputFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)) return false;
            normalized = FormatTime(t);
            return true;
        }

        /// <summary>"yyyy-MM-ddTHH:mm:ss[.f](Z|±hh:mm)"。時差は捨てて壁時計の値にする。</summary>
        internal static bool TryParseTimestamp(string text, out string normalized)
        {
            normalized = string.Empty;
            var m = TimestampRegex.Match(text);
            if (!m.Success || !DateTime.TryParseExact(m.Groups[1].Value, TimestampInputFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)) return false;
            normalized = FormatTimestamp(dt);
            return true;
        }

        internal static string FormatDate(DateOnly d) => d.ToString(DateFormat, CultureInfo.InvariantCulture);
        internal static string FormatTime(TimeOnly t) => t.ToString(TimeFormat, CultureInfo.InvariantCulture);
        internal static string FormatTimestamp(DateTime dt) => dt.ToString(TimestampFormat, CultureInfo.InvariantCulture);

        /// <summary>整数なら long、それ以外は double (SQLite の NUMERIC に入れる形)。</summary>
        internal static object NormalizeNumber(decimal d)
            => d == decimal.Truncate(d) && long.MinValue <= d && d <= long.MaxValue ? (long)d : (double)d;

        /// <summary>有効数字 digits 桁に丸める (C の %g と同じく double の最近接で丸める)。</summary>
        internal static decimal RoundToSignificantDigits(decimal value, int digits)
            => decimal.Parse(((double)value).ToString("G" + digits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);

        /// <summary>型の合わない値のエラーコード (日付・時刻は FileMaker の入力値の制限のエラー風。数字は実物 26.0.3 の 8309 = 書き込みの本文では ReadNumber が先に断る)。</summary>
        internal static string TypeErrorCode(MockFieldType type) => type switch
        {
            MockFieldType.Number => "8309",
            MockFieldType.Time => "501",
            MockFieldType.Date or MockFieldType.Timestamp => "500",
            _ => "960",
        };

        static string Expected(MockFieldType type) => type switch
        {
            MockFieldType.Number => "a number",
            MockFieldType.Date => "a date string (yyyy-MM-dd)",
            MockFieldType.Time => "a time string (HH:mm:ss)",
            MockFieldType.Timestamp => "a timestamp string (yyyy-MM-ddTHH:mm:ssZ)",
            MockFieldType.Container => "a Base64 string",
            _ => "a string",
        };

        // ---------------------------------------------------------------- オブジェクトフィールド (SQLite には {"name","contentType","base64"} の JSON で持つ)

        /// <summary>中身 → SQLite の値。</summary>
        internal static string StoreContainer(string name, string contentType, byte[] content)
            => JsonSerializer.Serialize(new Dictionary<string, string> { ["name"] = name, ["contentType"] = contentType, ["base64"] = Convert.ToBase64String(content) });

        /// <summary>SQLite の値 → 中身 (空なら null)。</summary>
        internal static MockContainer? ReadContainer(object? value)
        {
            if (value is not string text || text.Length == 0) return null;
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            return new MockContainer(root.GetProperty("name").GetString()!, root.GetProperty("contentType").GetString()!, Convert.FromBase64String(root.GetProperty("base64").GetString()!));
        }

        /// <summary>
        /// 中身の先頭のバイトから種類を推し量る (Claris の OData のガイド: Base64 で書いたファイルの種類はデータの先頭から決める)。
        /// 画像 (PNG・JPEG・GIF・TIFF) と PDF のほかは application/octet-stream。
        /// </summary>
        internal static string SniffContentType(byte[] content)
        {
            static bool StartsWith(byte[] data, params byte[] head) => head.Length <= data.Length && head.Select((b, i) => data[i] == b).All(e => e);
            if (StartsWith(content, 0x89, 0x50, 0x4E, 0x47)) return "image/png";
            if (StartsWith(content, 0xFF, 0xD8, 0xFF)) return "image/jpeg";
            if (StartsWith(content, 0x47, 0x49, 0x46, 0x38)) return "image/gif";
            if (StartsWith(content, 0x49, 0x49, 0x2A, 0x00) || StartsWith(content, 0x4D, 0x4D, 0x00, 0x2A)) return "image/tiff";
            if (StartsWith(content, 0x25, 0x50, 0x44, 0x46)) return "application/pdf";
            return "application/octet-stream";
        }

        //mock-data.json の行の値: {"filename","contentType"?,"base64"}
        static object? ContainerFromJson(MockField field, JsonElement value, out string? error)
        {
            error = null;
            if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty("filename", out var name) && name.ValueKind == JsonValueKind.String &&
                value.TryGetProperty("base64", out var base64) && base64.ValueKind == JsonValueKind.String)
            {
                try
                {
                    var content = Convert.FromBase64String(base64.GetString()!);
                    var contentType = value.TryGetProperty("contentType", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : SniffContentType(content);
                    return StoreContainer(name.GetString()!, contentType, content);
                }
                catch (FormatException)
                {
                }
            }
            error = $"The value of container field '{field.Name}' must be {{\"filename\",\"contentType\",\"base64\"}} or null.";
            return null;
        }

        static string TypeError(MockField field) => $"The value of field '{field.Name}' must be {Expected(field.Type)} or null.";

        /// <summary>要求の本文 (JSON) の値 → SQLite の値。</summary>
        internal static object? FromJson(MockField field, JsonElement value, out string? error)
        {
            error = null;
            if (value.ValueKind == JsonValueKind.Null) return null;
            switch (field.Type)
            {
                case MockFieldType.Container:
                    return ContainerFromJson(field, value, out error);
                case MockFieldType.Text:
                    if (value.ValueKind == JsonValueKind.String)
                    {
                        var s = value.GetString()!;
                        return s.Length == 0 ? null : s;
                    }
                    break;
                case MockFieldType.Number:
                    if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var d)) return NormalizeNumber(d);
                    break;
                default:
                    if (value.ValueKind == JsonValueKind.String) return FromString(field, value.GetString()!, out error);
                    break;
            }
            error = TypeError(field);
            return null;
        }

        static object? FromString(MockField field, string text, out string? error)
        {
            error = null;
            if (text.Length == 0) return null;
            switch (field.Type)
            {
                case MockFieldType.Text:
                    return text;
                case MockFieldType.Number:
                    if (decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d)) return NormalizeNumber(d);
                    break;
                case MockFieldType.Date:
                    if (TryParseDate(text, out var date)) return date;
                    break;
                case MockFieldType.Time:
                    if (TryParseTime(text, out var time)) return time;
                    break;
                case MockFieldType.Timestamp:
                    if (TryParseTimestamp(text, out var timestamp)) return timestamp;
                    break;
            }
            error = TypeError(field);
            return null;
        }

        /// <summary>テストが渡す .NET の値 → SQLite の値。</summary>
        internal static object? FromClr(MockField field, object? value, out string? error)
        {
            error = null;
            switch (value)
            {
                case null:
                case DBNull:
                    return null;
                case JsonElement json:
                    return FromJson(field, json, out error);
                case MockContainer container when field.Type == MockFieldType.Container:
                    return StoreContainer(container.Name, container.ContentType, container.Content);
                case string s when field.Type != MockFieldType.Container:
                    return FromString(field, s, out error);
            }
            switch (field.Type)
            {
                case MockFieldType.Number:
                    switch (value)
                    {
                        case bool b: return b ? 1L : 0L;
                        case int or long or short or byte or uint or ushort or sbyte: return Convert.ToInt64(value, CultureInfo.InvariantCulture);
                        case decimal m: return NormalizeNumber(m);
                        case double or float: return NormalizeNumber(Convert.ToDecimal(value, CultureInfo.InvariantCulture));
                    }
                    break;
                case MockFieldType.Date:
                    if (value is DateOnly date) return FormatDate(date);
                    if (value is DateTime dateTime) return FormatDate(DateOnly.FromDateTime(dateTime));
                    break;
                case MockFieldType.Time:
                    if (value is TimeOnly time) return FormatTime(time);
                    if (value is TimeSpan span) return FormatTime(TimeOnly.FromTimeSpan(span));
                    break;
                case MockFieldType.Timestamp:
                    if (value is DateTime timestamp) return FormatTimestamp(timestamp);
                    if (value is DateTimeOffset offset) return FormatTimestamp(offset.DateTime);
                    break;
            }
            error = TypeError(field);
            return null;
        }

        /// <summary>$filter・キーのリテラル → SQLite の値 (null のリテラルは null)。型が合わなければ error。</summary>
        internal static object? FromLiteral(MockField field, MockLiteral literal, out string? error)
        {
            error = null;
            if (literal.Kind == MockLiteralKind.Null) return null;
            if (field.IsSystem)
            {
                if (literal.Kind == MockLiteralKind.Number) return NormalizeNumber(literal.Number);
            }
            else
            {
                var expected = field.Type switch
                {
                    MockFieldType.Text => MockLiteralKind.String,
                    MockFieldType.Number => MockLiteralKind.Number,
                    MockFieldType.Date => MockLiteralKind.Date,
                    MockFieldType.Time => MockLiteralKind.Time,
                    _ => MockLiteralKind.DateTimeOffset,
                };
                if (literal.Kind == expected) return expected == MockLiteralKind.Number ? NormalizeNumber(literal.Number) : literal.Text;
                //タイムスタンプの列と日付だけのリテラル (2026-12-02) は実物 26.0.3 で通る。比べ方は未確認で、モックは 0:00 の日時として比べる
                if (field.Type == MockFieldType.Timestamp && literal.Kind == MockLiteralKind.Date) return literal.Text + "T00:00:00";
            }
            error = $"The literal {literal.Source} does not match the type of field '{field.Name}' ({field.EdmType}).";
            return null;
        }

        /// <summary>SQLite の値を JSON に書く。</summary>
        internal static void WriteJson(Utf8JsonWriter writer, MockField field, object? value)
        {
            //オブジェクトフィールドは応答の JSON に書かない ($select・既定の応答に入らない)
            if (value == null || value is DBNull || field.Type == MockFieldType.Container)
            {
                writer.WriteNullValue();
                return;
            }
            if (field.IsSystem || field.Type == MockFieldType.Number)
            {
                switch (value)
                {
                    case long l: writer.WriteNumberValue(l); return;
                    case double d: writer.WriteNumberValue((decimal)d); return;
                    case string s when decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var m): writer.WriteNumberValue(m); return;
                }
                writer.WriteNullValue();
                return;
            }
            var text = Convert.ToString(value, CultureInfo.InvariantCulture)!;
            writer.WriteStringValue(field.Type == MockFieldType.Timestamp ? text + "Z" : text);
        }

        /// <summary>SQLite の値 → テストに返す .NET の値 (string / decimal / DateOnly / TimeOnly / DateTime / オブジェクトは MockContainer / ROWID・ROWMODID は long)。</summary>
        internal static object? ToClr(MockField field, object? value)
        {
            if (value == null || value is DBNull) return null;
            if (field.IsSystem) return Convert.ToInt64(value, CultureInfo.InvariantCulture);
            if (field.Type == MockFieldType.Container) return ReadContainer(value);
            var text = Convert.ToString(value, CultureInfo.InvariantCulture)!;
            return field.Type switch
            {
                MockFieldType.Number => value is double d ? (decimal)d : Convert.ToDecimal(value, CultureInfo.InvariantCulture),
                MockFieldType.Date => DateOnly.ParseExact(text, DateFormat, CultureInfo.InvariantCulture),
                MockFieldType.Time => TimeOnly.ParseExact(text, TimeInputFormats, CultureInfo.InvariantCulture),
                MockFieldType.Timestamp => DateTime.ParseExact(text, TimestampInputFormats, CultureInfo.InvariantCulture, DateTimeStyles.None),
                _ => text,
            };
        }
    }
}
