using System.Text.Json;

namespace FileMaker.Mock
{
    /// <summary>フィールドの種類 (FileMaker のフィールドタイプ)。</summary>
    public enum MockFieldType
    {
        /// <summary>テキスト (Edm.String)</summary>
        Text,
        /// <summary>数字 (Edm.Decimal)</summary>
        Number,
        /// <summary>日付 (Edm.Date)</summary>
        Date,
        /// <summary>時刻 (Edm.TimeOfDay)</summary>
        Time,
        /// <summary>タイムスタンプ (Edm.DateTimeOffset)</summary>
        Timestamp,
        /// <summary>
        /// オブジェクト (Edm.Binary。22.0.2 の公開 XML の形。版により Edm.Stream)。既定の応答に入らず、$select・$filter・$orderby・$apply には書けない。
        /// 中身は {表}(キー)/{フィールド}/$value で読み、作成・更新の JSON に Base64 と注釈 (Filename・ContentType) で書く。
        /// </summary>
        Container,
    }

    /// <summary>オブジェクトフィールドの中身。</summary>
    public sealed record MockContainer(string Name, string ContentType, byte[] Content);

    /// <summary>主キーの自動入力。</summary>
    public enum MockAutoKey
    {
        None,
        /// <summary>シリアル番号 (数字。いちばん大きい値の次)</summary>
        Serial,
        /// <summary>UUID (テキスト。大文字)</summary>
        Uuid,
    }

    /// <summary>フィールドの定義。</summary>
    public sealed class MockField
    {
        internal const string RowIdName = "ROWID";
        internal const string RowIdColumn = "__rowid";
        internal const string RowModIdName = "ROWMODID";
        internal const string RowModIdColumn = "__rowmodid";

        internal MockField(string name, MockFieldType type, bool required, bool unique, string? calculation, string? systemColumn = null, string? valueList = null, bool memberOfValueList = false, int? maxLength = null)
        {
            MemberOfValueList = memberOfValueList;
            MaxLength = maxLength;
            Name = name;
            Type = type;
            Required = required;
            Unique = unique;
            Calculation = calculation;
            SystemColumn = systemColumn;
            ValueList = valueList;
        }

        public string Name { get; }
        public MockFieldType Type { get; }

        /// <summary>空欄にできない ($metadata の Nullable="false")。</summary>
        public bool Required { get; }

        /// <summary>値が一意。</summary>
        public bool Unique { get; }

        /// <summary>計算式 (SQLite の式。フィールドは [名前] で書く)。null でなければ計算フィールド。</summary>
        public string? Calculation { get; }

        /// <summary>入力値の制限に使う値一覧の名前 ($metadata の com.filemaker.odata.EnumType の値)。無ければ null。</summary>
        public string? ValueList { get; }

        /// <summary>入力値の制限「値一覧のメンバー」。値一覧に無い値の書き込みは 400 / 506 (実物 26.0.3)。値一覧を付けただけでは制限しない。</summary>
        public bool MemberOfValueList { get; }

        /// <summary>入力値の制限「最大文字数」。超える書き込みは 400 / 511 (実物 26.0.3)。null なら制限なし。</summary>
        public int? MaxLength { get; }

        /// <summary>システムの列 (ROWID / ROWMODID) の SQLite の列名。普通のフィールドは null。</summary>
        internal string? SystemColumn { get; }

        /// <summary>ROWID (レコードの内部 ID)。</summary>
        public bool IsRowId => SystemColumn == RowIdColumn;

        /// <summary>ROWMODID (レコードの修正回数。更新のたびに 1 増える)。</summary>
        public bool IsRowModId => SystemColumn == RowModIdColumn;

        /// <summary>ROWID / ROWMODID。$metadata の Property に並ばず、既定の応答に入らない ($select に書いたときだけ返る)。</summary>
        public bool IsSystem => SystemColumn != null;

        /// <summary>書き込めない (計算フィールド・ROWID・ROWMODID)。</summary>
        public bool IsComputed => Calculation != null || IsSystem;

        public string EdmType => IsSystem ? "Edm.Int64" : Type switch
        {
            MockFieldType.Number => "Edm.Decimal",
            MockFieldType.Date => "Edm.Date",
            MockFieldType.Time => "Edm.TimeOfDay",
            MockFieldType.Timestamp => "Edm.DateTimeOffset",
            MockFieldType.Container => "Edm.Binary",
            _ => "Edm.String",
        };

        internal string Column => SystemColumn ?? Name;
    }

    /// <summary>表 (テーブルオカレンス) の定義。</summary>
    public sealed class MockTable
    {
        readonly List<MockField> _fields;

        internal MockTable(string name, List<MockField> fields, MockField? key, MockAutoKey autoKey)
        {
            Name = name;
            _fields = fields;
            RowId = new MockField(MockField.RowIdName, MockFieldType.Number, true, true, null, MockField.RowIdColumn);
            RowModId = new MockField(MockField.RowModIdName, MockFieldType.Number, true, false, null, MockField.RowModIdColumn);
            Key = key ?? RowId;
            AutoKey = autoKey;
        }

        public string Name { get; }

        /// <summary>フィールド (定義の順。ROWID は含まない)。</summary>
        public IReadOnlyList<MockField> Fields => _fields;

        /// <summary>主キー。主キーの無い表は <see cref="RowId"/>。</summary>
        public MockField Key { get; }

        /// <summary>ROWID (どの表にもある。主キーの無い表ではこれがキー)。</summary>
        public MockField RowId { get; }

        /// <summary>ROWMODID (どの表にもある)。</summary>
        public MockField RowModId { get; }

        public MockAutoKey AutoKey { get; }

        public bool HasPrimaryKey => !Key.IsRowId;

        /// <summary>名前でフィールドを探す (大文字・小文字を区別する。ROWID / ROWMODID も)。</summary>
        public MockField? FindField(string name)
            => name == MockField.RowIdName ? RowId : name == MockField.RowModIdName ? RowModId : _fields.FirstOrDefault(e => e.Name == name);

        /// <summary>
        /// $select が無いときに返すフィールド。ROWID / ROWMODID は入れない (実物と同じ。主キーの無い表でも)。
        /// オブジェクトフィールドも入れない (Claris の OData のガイド: 既定ではオブジェクトと集計以外の全フィールドを返す)。
        /// </summary>
        internal List<MockField> DefaultOutputFields() => _fields.Where(e => e.Type != MockFieldType.Container).ToList();
    }

    /// <summary>連携用のアカウントのほかに、ログインに使えるアカウント。</summary>
    public sealed class MockAccount
    {
        /// <summary>アカウント名 (大文字・小文字は区別しない)。</summary>
        public string User { get; init; } = string.Empty;
        /// <summary>パスワード (大文字・小文字を区別する)。</summary>
        public string Password { get; init; } = string.Empty;
        /// <summary>権限セットの名前 (アカウントを返すスクリプトが返す)。</summary>
        public string PrivilegeSet { get; init; } = string.Empty;
        /// <summary>スクリプトを実行できるか (false ならスクリプトは 200 + scriptResult.code 9。実物 26.0.3 の「スクリプトの実行」の権限が無いアカウント)。既定 true。</summary>
        public bool CanRunScripts { get; init; } = true;
        /// <summary>無効にしたアカウント (正しいパスワードでも 401 / 210)。既定 false。</summary>
        public bool Inactive { get; init; }
    }

    /// <summary>値一覧 1 つ (システム表 FileMaker_ValueList_&lt;名前&gt; の行)。</summary>
    public sealed class MockValueList
    {
        public string Name { get; init; } = string.Empty;
        /// <summary>値 (FirstValues) と、2 つ目のフィールドの値 (SecondValues。無ければ null)。</summary>
        public List<(string Value, string? Display)> Values { get; } = new();
    }

    /// <summary>スクリプトが何をするか。</summary>
    public enum MockScriptAction
    {
        /// <summary>決まった文字を返す (result)。</summary>
        Result,
        /// <summary>引数をそのまま返す。</summary>
        Echo,
        /// <summary>呼んだアカウントの名前と権限セットを JSON で返す ({"accountName":...,"privilegeSetName":...})。</summary>
        Identity,
        /// <summary>スクリプトのエラー (code) を返す。</summary>
        Error,
        /// <summary>表 (table) の行数を返す。field があれば、その値が引数と同じ行だけ数える。</summary>
        Count,
    }

    /// <summary>スクリプト 1 つ (POST {db}/Script.{名前})。</summary>
    public sealed class MockScript
    {
        public string Name { get; init; } = string.Empty;
        public MockScriptAction Action { get; init; }
        public string? Result { get; init; }
        public int Code { get; init; }
        public string? Table { get; init; }
        public string? Field { get; init; }
    }

    /// <summary>mock-data.json の読み取り。</summary>
    internal sealed class MockDefinition
    {
        public string Database { get; private set; } = "Sales";
        public string User { get; private set; } = "mock_user";
        public string Password { get; private set; } = "mock-password";
        public string PrivilegeSet { get; private set; } = "[Full Access]";
        public int MaxPageSize { get; private set; } = 10000;
        public List<MockTable> Tables { get; } = new();
        public List<(MockTable Table, JsonElement Row)> Rows { get; } = new();
        public List<MockAccount> Accounts { get; } = new();
        public List<MockValueList> ValueLists { get; } = new();
        public List<MockScript> Scripts { get; } = new();

        static InvalidDataException Fail(string message) => new("mock data: " + message);

        public static MockDefinition Read(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object) throw Fail("最上位はオブジェクトにしてください。");
            var definition = new MockDefinition();
            foreach (var property in root.EnumerateObject())
            {
                switch (property.Name)
                {
                    case "database":
                        definition.Database = ReadName(property.Value, "database");
                        break;
                    case "account":
                        if (property.Value.ValueKind != JsonValueKind.Object) throw Fail("account は { \"user\": ..., \"password\": ... } にしてください。");
                        foreach (var a in property.Value.EnumerateObject())
                        {
                            if (a.Value.ValueKind != JsonValueKind.String) throw Fail($"account.{a.Name} は文字列にしてください。");
                            if (a.Name == "user") definition.User = a.Value.GetString()!;
                            else if (a.Name == "password") definition.Password = a.Value.GetString()!;
                            else if (a.Name == "privilegeSet") definition.PrivilegeSet = a.Value.GetString()!;
                            else throw Fail($"account に知らないキー '{a.Name}' があります。");
                        }
                        break;
                    case "accounts":
                        if (property.Value.ValueKind != JsonValueKind.Array) throw Fail("accounts は配列にしてください。");
                        foreach (var a in property.Value.EnumerateArray()) definition.Accounts.Add(ReadAccount(a));
                        break;
                    case "valueLists":
                        if (property.Value.ValueKind != JsonValueKind.Object) throw Fail("valueLists はオブジェクト (値一覧の名前 → 値の配列) にしてください。");
                        foreach (var list in property.Value.EnumerateObject()) definition.ValueLists.Add(ReadValueList(list.Name, list.Value));
                        break;
                    case "scripts":
                        if (property.Value.ValueKind != JsonValueKind.Object) throw Fail("scripts はオブジェクト (スクリプト名 → 定義) にしてください。");
                        foreach (var script in property.Value.EnumerateObject()) definition.Scripts.Add(ReadScript(script.Name, script.Value));
                        break;
                    case "maxPageSize":
                        if (property.Value.ValueKind != JsonValueKind.Number || !property.Value.TryGetInt32(out var max) || max < 1)
                            throw Fail("maxPageSize は 1 以上の整数にしてください。");
                        definition.MaxPageSize = max;
                        break;
                    case "tables":
                        if (property.Value.ValueKind != JsonValueKind.Object) throw Fail("tables はオブジェクト (表名 → 定義) にしてください。");
                        foreach (var table in property.Value.EnumerateObject()) definition.ReadTable(table.Name, table.Value);
                        break;
                    default:
                        throw Fail($"知らないキー '{property.Name}' があります。");
                }
            }
            definition.Validate();
            return definition;
        }

        static MockAccount ReadAccount(JsonElement value)
        {
            if (value.ValueKind != JsonValueKind.Object) throw Fail("accounts の要素は { \"user\": ..., \"password\": ..., \"privilegeSet\": ... } にしてください。");
            string? user = null, password = null, privilegeSet = null;
            bool canRunScripts = true, inactive = false;
            foreach (var a in value.EnumerateObject())
            {
                if (a.Name is "canRunScripts" or "inactive")
                {
                    if (a.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw Fail($"accounts の {a.Name} は true / false にしてください。");
                    if (a.Name == "canRunScripts") canRunScripts = a.Value.GetBoolean();
                    else inactive = a.Value.GetBoolean();
                    continue;
                }
                if (a.Value.ValueKind != JsonValueKind.String) throw Fail($"accounts の {a.Name} は文字列にしてください。");
                switch (a.Name)
                {
                    case "user": user = a.Value.GetString(); break;
                    case "password": password = a.Value.GetString(); break;
                    case "privilegeSet": privilegeSet = a.Value.GetString(); break;
                    default: throw Fail($"accounts に知らないキー '{a.Name}' があります。");
                }
            }
            if (string.IsNullOrEmpty(user) || password == null) throw Fail("accounts の要素には user と password が要ります。");
            return new MockAccount { User = user, Password = password, PrivilegeSet = privilegeSet ?? string.Empty, CanRunScripts = canRunScripts, Inactive = inactive };
        }

        static MockValueList ReadValueList(string name, JsonElement value)
        {
            if (string.IsNullOrWhiteSpace(name)) throw Fail("値一覧の名前が空です。");
            if (value.ValueKind != JsonValueKind.Array) throw Fail($"値一覧 '{name}' は配列 (\"値\" か {{ \"value\": ..., \"display\": ... }}) にしてください。");
            var list = new MockValueList { Name = name };
            foreach (var item in value.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    list.Values.Add((item.GetString()!, null));
                    continue;
                }
                if (item.ValueKind != JsonValueKind.Object) throw Fail($"値一覧 '{name}' の要素は文字列か {{ \"value\": ..., \"display\": ... }} にしてください。");
                string? v = null, display = null;
                foreach (var p in item.EnumerateObject())
                {
                    if (p.Value.ValueKind != JsonValueKind.String) throw Fail($"値一覧 '{name}' の {p.Name} は文字列にしてください。");
                    if (p.Name == "value") v = p.Value.GetString();
                    else if (p.Name == "display") display = p.Value.GetString();
                    else throw Fail($"値一覧 '{name}' に知らないキー '{p.Name}' があります。");
                }
                if (v == null) throw Fail($"値一覧 '{name}' の要素に value がありません。");
                list.Values.Add((v, display));
            }
            return list;
        }

        static MockScript ReadScript(string name, JsonElement value)
        {
            //( ) / & は使える (名前では呼べず、$metadata の ID で呼ぶ = 実物 26.0.3)
            if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(new[] { '\'', '"', '?', '#', '$' }) >= 0 || name.StartsWith("FMSID:", StringComparison.Ordinal)) throw Fail($"スクリプト名 '{name}' に使えない文字があります。");
            if (value.ValueKind != JsonValueKind.Object) throw Fail($"スクリプト '{name}' の定義はオブジェクトにしてください。");
            var action = MockScriptAction.Result;
            string? result = null, table = null, field = null;
            var code = 0;
            foreach (var p in value.EnumerateObject())
            {
                switch (p.Name)
                {
                    case "action":
                        action = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() switch
                        {
                            "result" => MockScriptAction.Result,
                            "echo" => MockScriptAction.Echo,
                            "identity" => MockScriptAction.Identity,
                            "error" => MockScriptAction.Error,
                            "count" => MockScriptAction.Count,
                            _ => throw Fail($"スクリプト '{name}' の action は result / echo / identity / error / count のどれかにしてください。"),
                        } : throw Fail($"スクリプト '{name}' の action は文字列にしてください。");
                        break;
                    case "result":
                        if (p.Value.ValueKind != JsonValueKind.String) throw Fail($"スクリプト '{name}' の result は文字列にしてください。");
                        result = p.Value.GetString();
                        break;
                    case "code":
                        if (p.Value.ValueKind != JsonValueKind.Number || !p.Value.TryGetInt32(out code)) throw Fail($"スクリプト '{name}' の code は整数にしてください。");
                        break;
                    case "table":
                        if (p.Value.ValueKind != JsonValueKind.String) throw Fail($"スクリプト '{name}' の table は文字列にしてください。");
                        table = p.Value.GetString();
                        break;
                    case "field":
                        if (p.Value.ValueKind != JsonValueKind.String) throw Fail($"スクリプト '{name}' の field は文字列にしてください。");
                        field = p.Value.GetString();
                        break;
                    default:
                        throw Fail($"スクリプト '{name}' に知らないキー '{p.Name}' があります。");
                }
            }
            if (action == MockScriptAction.Count && table == null) throw Fail($"スクリプト '{name}' (count) には table が要ります。");
            if (action == MockScriptAction.Error && code == 0) throw Fail($"スクリプト '{name}' (error) には 0 でない code が要ります。");
            return new MockScript { Name = name, Action = action, Result = result, Code = code, Table = table, Field = field };
        }

        //読み終えたあとの確かめ (スクリプトが数える表・フィールドがあるか)
        void Validate()
        {
            foreach (var script in Scripts.Where(e => e.Table != null))
            {
                var table = Tables.FirstOrDefault(e => e.Name == script.Table) ?? throw Fail($"スクリプト '{script.Name}' の table '{script.Table}' がありません。");
                if (script.Field != null && table.FindField(script.Field) == null) throw Fail($"スクリプト '{script.Name}' の field '{script.Field}' が表 '{table.Name}' にありません。");
            }
        }

        static string ReadName(JsonElement value, string what)
        {
            if (value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString())) throw Fail($"{what} は空でない文字列にしてください。");
            var name = value.GetString()!;
            if (name.IndexOfAny(new[] { '/', '(', ')', '\'', '"', '?', '#', '$' }) >= 0) throw Fail($"{what} '{name}' に使えない文字があります。");
            return name;
        }

        void ReadTable(string name, JsonElement value)
        {
            if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(new[] { '/', '(', ')', '\'', '"', '?', '#' }) >= 0 || name.StartsWith('$'))
                throw Fail($"表名 '{name}' に使えない文字があります。");
            if (Tables.Any(e => e.Name == name)) throw Fail($"表 '{name}' が 2 回あります。");
            if (value.ValueKind != JsonValueKind.Object) throw Fail($"表 '{name}' の定義はオブジェクトにしてください。");

            string? keyName = null;
            var autoKey = MockAutoKey.None;
            var fields = new List<MockField>();
            JsonElement? rows = null;
            foreach (var property in value.EnumerateObject())
            {
                switch (property.Name)
                {
                    case "key":
                        if (property.Value.ValueKind != JsonValueKind.String) throw Fail($"表 '{name}' の key は文字列にしてください。");
                        keyName = property.Value.GetString();
                        break;
                    case "autoKey":
                        autoKey = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() switch
                        {
                            "serial" => MockAutoKey.Serial,
                            "uuid" => MockAutoKey.Uuid,
                            "none" => MockAutoKey.None,
                            _ => throw Fail($"表 '{name}' の autoKey は serial / uuid / none のどれかにしてください。"),
                        } : throw Fail($"表 '{name}' の autoKey は文字列にしてください。");
                        break;
                    case "fields":
                        if (property.Value.ValueKind != JsonValueKind.Object) throw Fail($"表 '{name}' の fields はオブジェクトにしてください。");
                        foreach (var f in property.Value.EnumerateObject()) fields.Add(ReadField(name, f.Name, f.Value, fields));
                        break;
                    case "rows":
                        if (property.Value.ValueKind != JsonValueKind.Array) throw Fail($"表 '{name}' の rows は配列にしてください。");
                        rows = property.Value;
                        break;
                    default:
                        throw Fail($"表 '{name}' に知らないキー '{property.Name}' があります。");
                }
            }
            if (fields.Count == 0) throw Fail($"表 '{name}' にフィールドがありません。");

            MockField? key = null;
            if (keyName != null)
            {
                var found = fields.FirstOrDefault(e => e.Name == keyName) ?? throw Fail($"表 '{name}' の key '{keyName}' がフィールドにありません。");
                if (found.Calculation != null) throw Fail($"表 '{name}' の key '{keyName}' に計算フィールドは使えません。");
                if (found.Type == MockFieldType.Container) throw Fail($"表 '{name}' の key '{keyName}' にオブジェクトフィールドは使えません。");
                //主キーは必須・一意
                key = new MockField(found.Name, found.Type, true, true, null);
                fields[fields.IndexOf(found)] = key;
            }
            if (autoKey == MockAutoKey.Serial && key?.Type != MockFieldType.Number) throw Fail($"表 '{name}' の autoKey: serial は数字の key が要ります。");
            if (autoKey == MockAutoKey.Uuid && key?.Type != MockFieldType.Text) throw Fail($"表 '{name}' の autoKey: uuid はテキストの key が要ります。");

            var table = new MockTable(name, fields, key, autoKey);
            Tables.Add(table);
            if (rows != null)
            {
                foreach (var row in rows.Value.EnumerateArray()) Rows.Add((table, row.Clone()));
            }
        }

        static MockField ReadField(string table, string name, JsonElement value, List<MockField> fields)
        {
            if (string.IsNullOrEmpty(name) || name.Contains('"') || name.StartsWith("__", StringComparison.Ordinal) || name is MockField.RowIdName or MockField.RowModIdName)
                throw Fail($"表 '{table}' のフィールド名 '{name}' は使えません。");
            if (fields.Any(e => e.Name == name)) throw Fail($"表 '{table}' のフィールド '{name}' が 2 回あります。");

            string? typeName = null;
            var required = false;
            var unique = false;
            string? calculation = null;
            string? valueList = null;
            var memberOfValueList = false;
            int? maxLength = null;
            if (value.ValueKind == JsonValueKind.String) typeName = value.GetString();
            else if (value.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in value.EnumerateObject())
                {
                    switch (p.Name)
                    {
                        case "type": typeName = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : null; break;
                        case "required": required = p.Value.ValueKind == JsonValueKind.True; break;
                        case "unique": unique = p.Value.ValueKind == JsonValueKind.True; break;
                        case "memberOfValueList": memberOfValueList = p.Value.ValueKind == JsonValueKind.True; break;
                        case "maxLength":
                            if (p.Value.ValueKind != JsonValueKind.Number || !p.Value.TryGetInt32(out var length) || length <= 0)
                                throw Fail($"表 '{table}' のフィールド '{name}' の maxLength は 1 以上の整数にしてください。");
                            maxLength = length;
                            break;
                        case "calculation":
                            if (p.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(p.Value.GetString()))
                                throw Fail($"表 '{table}' のフィールド '{name}' の calculation は空でない文字列 (SQLite の式) にしてください。");
                            calculation = p.Value.GetString();
                            break;
                        case "valueList":
                            if (p.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(p.Value.GetString()))
                                throw Fail($"表 '{table}' のフィールド '{name}' の valueList は空でない文字列 (値一覧の名前) にしてください。");
                            valueList = p.Value.GetString();
                            break;
                        default: throw Fail($"表 '{table}' のフィールド '{name}' に知らないキー '{p.Name}' があります。");
                    }
                }
            }
            var type = typeName switch
            {
                "text" => MockFieldType.Text,
                "number" => MockFieldType.Number,
                "date" => MockFieldType.Date,
                "time" => MockFieldType.Time,
                "timestamp" => MockFieldType.Timestamp,
                "container" => MockFieldType.Container,
                _ => throw Fail($"表 '{table}' のフィールド '{name}' の type は text / number / date / time / timestamp / container のどれかにしてください。"),
            };
            if (type == MockFieldType.Container && (calculation != null || unique || valueList != null))
                throw Fail($"表 '{table}' のオブジェクトフィールド '{name}' に calculation / unique / valueList は付けられません。");
            if (calculation != null && (required || unique)) throw Fail($"表 '{table}' の計算フィールド '{name}' に required / unique は付けられません。");
            if (memberOfValueList && valueList == null) throw Fail($"表 '{table}' のフィールド '{name}' の memberOfValueList には valueList が要ります。");
            if (maxLength != null && type != MockFieldType.Text) throw Fail($"表 '{table}' のフィールド '{name}' の maxLength はテキストのフィールドにだけ付けられます。");
            return new MockField(name, type, required, unique, calculation, null, valueList, memberOfValueList, maxLength);
        }
    }
}
