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

        /// <summary>
        /// スクリプトを実行する。本文は空 (引数なし) か {"scriptParameterValue": 値}。値は文字・数値・オブジェクト (文字にして渡す)。
        /// 応答は 200 の {"scriptResult":{"code":n,"resultParameter":"..."}}。スクリプトのエラーも 200 で code が 0 以外。無いスクリプトは 404 (error 104)。
        /// </summary>
        MockResponse RunScript(string name, MockRequest request, MockAccount account)
        {
            GetOptions(request);
            MockScript? script;
            lock (_lock) script = Scripts.FirstOrDefault(e => e.Name == name);
            if (script == null) return Error(404, "104", $"Script '{name}' is missing.");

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
            if (!PublishValueLists) return Error(404, "106", $"The table '{resource}' is not found.");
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
            if (list == null) return Error(404, "106", $"The table '{resource}' is not found.");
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
