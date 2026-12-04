using System.Globalization;
using System.Text.Json;

namespace FileMaker.Mock
{
    /// <summary>スクリプトの実行 (POST {db}/Script.{名前}) と、値一覧のシステム表 (GET {db}/FileMaker_ValueLists ・ FileMaker_ValueList_&lt;名前&gt;)。</summary>
    public sealed partial class MockFileMaker
    {
        const string ScriptPrefix = "Script.";
        const string ValueListsTable = "FileMaker_ValueLists";
        const string ValueListTablePrefix = "FileMaker_ValueList_";

        /// <summary>スクリプトの ID ($metadata の Action の注釈 com.filemaker.odata.ScriptID。定義の順に FMSID:1, 2, ...)。</summary>
        static string ScriptId(int index) => "FMSID:" + (index + 1).ToString(CultureInfo.InvariantCulture);

        /// <summary>名前に含むと URL を読めない記号 (実物 26.0.3 は 400 / -1002 "parse failure in URL at: ')'")。</summary>
        static readonly char[] UnparsableNameChars = { ')', '(', '/', '&' };

        static MockODataException NameParseFailure(string name)
            => new("-1002", $"Error: parse failure in URL at: '{UnparsableNameChars.First(e => name.Contains(e))}'");

        /// <summary>
        /// スクリプトを実行する。名前 (Script.名前) か $metadata の ID (Script.FMSID:n) で指す。名前に ( ) / &amp; があると名前では呼べない (400 / -1002。ID なら呼べる)。
        /// 本文は空 (引数なし) か {"scriptParameterValue": 値}。値は文字・数値・オブジェクト (文字にして渡す)。
        /// 応答は 200 の {"scriptResult":{"code":n,"resultParameter":"..."}}。スクリプトのエラーも 200 で code が 0 以外。無いスクリプトは 404 (error -1029。実物 26.0.3 と同じ)。
        /// スクリプトを実行できないアカウント (<see cref="MockAccount.CanRunScripts"/>) は 200 で code 9 (実物 26.0.3)。
        /// </summary>
        MockResponse RunScript(string name, MockRequest request, MockAccount account)
        {
            GetOptions(request);
            if (name.IndexOfAny(UnparsableNameChars) >= 0) throw NameParseFailure(name);
            MockScript? script;
            lock (_lock)
            {
                var index = name.StartsWith("FMSID:", StringComparison.Ordinal) ? Enumerable.Range(0, Scripts.Count).Cast<int?>().FirstOrDefault(e => ScriptId(e!.Value) == name) : null;
                script = index != null ? Scripts[index.Value] : Scripts.FirstOrDefault(e => e.Name == name);
            }
            if (script == null) return Error(404, "-1029", $"Script '{name}' not found");
            if (!account.CanRunScripts) return ScriptResult(request, 9, null);

            string? parameter = null;
            if (!string.IsNullOrEmpty(request.Body))
            {
                try
                {
                    using var body = JsonDocument.Parse(request.Body);
                    var root = body.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 1 || !root.TryGetProperty("scriptParameterValue", out var value))
                        return Error(400, "960", "The body must be {\"scriptParameterValue\": value}.");
                    parameter = value.ValueKind switch
                    {
                        JsonValueKind.String => value.GetString(),
                        JsonValueKind.Null => string.Empty,
                        _ => value.GetRawText(),
                    };
                }
                catch (JsonException)
                {
                    return Error(400, "960", "The body is not valid JSON.");
                }
            }

            int code = 0;
            string? result = null;
            switch (script.Action)
            {
                case MockScriptAction.Result:
                    result = script.Result;
                    break;
                case MockScriptAction.Echo:
                    result = parameter;
                    break;
                case MockScriptAction.Identity:
                    result = JsonSerializer.Serialize(new Dictionary<string, string> { ["accountName"] = account.User, ["privilegeSetName"] = account.PrivilegeSet });
                    break;
                case MockScriptAction.Error:
                    code = script.Code;
                    result = script.Result;
                    break;
                case MockScriptAction.Count:
                    var rows = GetRows(script.Table!);
                    var count = script.Field == null || parameter == null
                        ? rows.Count
                        : rows.Count(e => string.Equals(Convert.ToString(e[script.Field], CultureInfo.InvariantCulture), parameter, StringComparison.Ordinal));
                    result = count.ToString(CultureInfo.InvariantCulture);
                    break;
            }

            return ScriptResult(request, code, result);
        }

        MockResponse ScriptResult(MockRequest request, int code, string? result)
        {
            var response = Json(200, w =>
            {
                w.WriteStartObject();
                w.WriteStartObject("scriptResult");
                w.WriteNumber("code", code);
                if (result != null) w.WriteString("resultParameter", result);
                w.WriteEndObject();
                w.WriteEndObject();
            });
            return AfterWrite(request, response);
        }

        /// <summary>値一覧のシステム表。FileMaker_ValueLists は ValueListName・ValueListId・Source・ModCount、FileMaker_ValueList_&lt;名前&gt; は FirstValues・SecondValues。クエリは受け付けない。</summary>
        MockResponse ReadValueListTable(string resource, MockRequest request)
        {
            GetOptions(request);
            //名前に ( ) / などのある値一覧は、システムの表を名前で指せない (実物 26.0.3 は 400 / -1002。値は $metadata の EnumType にある)
            if (resource.StartsWith(ValueListTablePrefix, StringComparison.Ordinal) && resource.IndexOfAny(UnparsableNameChars) >= 0) throw NameParseFailure(resource);
            if (!PublishValueLists) return TableNotFound(resource);
            List<MockValueList> lists;
            lock (_lock) lists = ValueLists.ToList();
            if (resource == ValueListsTable)
            {
                return Json(200, w =>
                {
                    w.WriteStartObject();
                    w.WriteString("@odata.context", $"{DatabaseUrl(request)}/$metadata#{ValueListsTable}");
                    w.WriteStartArray("value");
                    for (var i = 0; i < lists.Count; i++)
                    {
                        w.WriteStartObject();
                        w.WriteString("ValueListName", lists[i].Name);
                        w.WriteNumber("ValueListId", i + 1);
                        w.WriteString("Source", "Custom");
                        w.WriteNumber("ModCount", 1);
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                    w.WriteEndObject();
                });
            }
            var list = lists.FirstOrDefault(e => e.Name == resource[ValueListTablePrefix.Length..]);
            if (list == null) return TableNotFound(resource);
            return Json(200, w =>
            {
                w.WriteStartObject();
                w.WriteString("@odata.context", $"{DatabaseUrl(request)}/$metadata#{resource}");
                w.WriteStartArray("value");
                foreach (var (value, display) in list.Values)
                {
                    w.WriteStartObject();
                    w.WriteString("FirstValues", value);
                    if (display == null) w.WriteNull("SecondValues");
                    else w.WriteString("SecondValues", display);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            });
        }
    }
}
