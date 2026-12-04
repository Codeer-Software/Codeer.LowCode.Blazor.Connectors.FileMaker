using Codeer.LowCode.Blazor.DataIO.Db.Definition;
using System.Xml;
using System.Xml.Linq;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Server
{
    enum FileMakerColumnKind
    {
        String,
        /// <summary>数字フィールド (Edm.Decimal / Double / Int32 / Int64 など)。.NET では decimal。</summary>
        Number,
        Date,
        Time,
        /// <summary>タイムスタンプ (Edm.DateTimeOffset)。時差を持たない壁時計の値として扱う。</summary>
        DateTime,
        /// <summary>
        /// オブジェクトフィールド (Edm.Binary / Edm.Stream)。本体へは文字の列 (RawDbTypeName = <see cref="FileMakerTableDefinition.ContainerRawTypeName"/>) として見せる。
        /// 一覧・詳細では中身を読まない (値は <see cref="FileMakerContainers.UnknownValue"/>)。書く値は <see cref="FileMakerContainers"/> の JSON。条件・並び・集計には使えない。
        /// </summary>
        Container,
    }

    /// <summary>$metadata の注釈 1 つ (Term と、真偽の値・列挙の値・文字の値)。</summary>
    readonly record struct EdmAnnotation(string Term, string? Bool, IReadOnlyList<string> EnumMembers, string? String = null)
    {
        public EdmAnnotation(string term, bool value) : this(term, value ? "true" : "false", Array.Empty<string>()) { }

        /// <summary>真偽の注釈の値。値が書かれていなければ true (OData の既定)。</summary>
        public bool IsTrue => Bool == null || string.Equals(Bool.Trim(), "true", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Permissions の値が Read だけか。値は "Org.OData.Core.V1.Permission/Read" の形で、複数は空白区切り (ReadWrite は書ける)。
        /// </summary>
        public bool IsReadPermissionOnly
        {
            get
            {
                var flags = EnumMembers.SelectMany(e => e.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                    .Select(e => e[(e.LastIndexOf('/') + 1)..]).ToList();
                return flags.Count != 0 && flags.All(e => e == "Read");
            }
        }
    }

    class FileMakerColumnDefinition
    {
        /// <summary>フィールド名 (モジュールの DbColumn)。</summary>
        public string Name { get; init; } = string.Empty;
        public FileMakerColumnKind Kind { get; init; }
        /// <summary>計算・集計フィールド・ROWID / ROWMODID など、書き込めない列。</summary>
        public bool IsReadOnly { get; init; }
        /// <summary>
        /// 入力値の制限に使う値一覧 ($metadata の com.filemaker.odata.EnumType の文字の値をそのまま)。無ければ null。
        /// 値一覧の名前 (FileMaker_ValueLists の ValueListName) と同じ形かは実物で未確認なので、書き換えずに持つ。
        /// </summary>
        public string? ValueList { get; init; }
    }

    /// <summary>
    /// 表 (OData の EntitySet = テーブルオカレンス) 1 つの定義。$metadata (EDMX) から作る。
    /// </summary>
    class FileMakerTableDefinition
    {
        internal const string RowIdColumn = "ROWID";
        internal const string RowModIdColumn = "ROWMODID";

        public string Name { get; init; } = string.Empty;
        public List<FileMakerColumnDefinition> Columns { get; } = new();

        /// <summary>主キーの列 ($metadata の Key)。主キーの無い表は ROWID。</summary>
        public List<string> KeyColumns { get; } = new();

        /// <summary>
        /// FileMaker の主キー ($metadata の Key) があるのに ROWID をキーにした表か (主キーがオブジェクトフィールド・列にできない列)。
        /// この表の行は URL で 表(ROWID=n) と書く (表(n) は FileMaker の主キーの値と読まれる)。主キーの無い表は ROWID が主キーなので 表(n)。
        /// </summary>
        public bool RowIdByName { get; set; }

        /// <summary>書き込める表か (主キーが 1 列)。複合キーの表は読むだけ。</summary>
        public bool IsWritable => KeyColumns.Count == 1;

        /// <summary>
        /// 行のキーの値を URL の 表(キー) の括弧の中の書式にする (書き込みとオブジェクトフィールドの読み出しで使う)。
        /// 文字は '...'・数字はそのまま (Docs/05 C23 の T('x') / T(1))。<see cref="RowIdByName"/> の表は ROWID=n (C23 の T(ROWID=n))。書けない値は null。
        /// </summary>
        public string? KeyLiteral(object value)
        {
            var keyColumn = KeyColumns[0];
            var literal = OData.LiteralFor(FindColumn(keyColumn)!.Kind, value);
            return literal != null && RowIdByName && keyColumn == RowIdColumn ? RowIdColumn + "=" + literal : literal;
        }

        public FileMakerColumnDefinition? FindColumn(string name) => Columns.FirstOrDefault(e => e.Name == name);

        public DbTableDefinition ToTableDefinition()
        {
            var table = new DbTableDefinition { Name = Name };
            foreach (var column in Columns)
            {
                var (netType, rawType) = column.Kind switch
                {
                    FileMakerColumnKind.Number => (typeof(decimal), "numeric"),
                    FileMakerColumnKind.Date => (typeof(DateOnly), "date"),
                    FileMakerColumnKind.Time => (typeof(TimeOnly), "time"),
                    //時差を持たない値 (デザイナが DateTimeField の SaveAsUtc を既定でオンにしない列型の名前にしておく)
                    FileMakerColumnKind.DateTime => (typeof(DateTime), "timestamp"),
                    //オブジェクトフィールドは文字の列 (値は JSON)。型の名前で見分けさせる
                    FileMakerColumnKind.Container => (typeof(string), ContainerRawTypeName),
                    _ => (typeof(string), "varchar"),
                };
                table.Columns.Add(new DbColumnDefinition
                {
                    Name = column.Name,
                    NetTypeFullName = netType.FullName!,
                    RawDbTypeName = rawType,
                    //必須の項目も null を許す列として見せる。NOT NULL にすると、本体が空の値を型の既定値 (0・0001-01-01) に置き換えて書いてしまう。
                    //必須かどうかは FileMaker が保存のときに確かめる
                    IsNullable = true,
                });
            }
            return table;
        }

        /// <summary>本体の表の定義 (DbColumnDefinition.RawDbTypeName) でのオブジェクトフィールドの列の型の名前。</summary>
        internal const string ContainerRawTypeName = "filemaker_container";

        /// <summary>本体が SQL に書けない名前 (表は . を含むと スキーマ.表 と読まれる。" は識別子を閉じてしまう)。</summary>
        internal static bool IsUsableTableName(string name) => !string.IsNullOrEmpty(name) && !name.Contains('.') && !name.Contains('"');
        internal static bool IsUsableColumnName(string name) => !string.IsNullOrEmpty(name) && !name.Contains('"');

        // ---------------------------------------------------------------- 読み取り専用の判定

        internal const string CalculationTerm = "com.filemaker.odata.Calculation";
        internal const string SummaryTerm = "com.filemaker.odata.Summary";
        internal const string GlobalTerm = "com.filemaker.odata.Global";
        internal const string ComputedTerm = "Org.OData.Core.V1.Computed";
        internal const string PermissionsTerm = "Org.OData.Core.V1.Permissions";
        internal const string EnumTypeTerm = "com.filemaker.odata.EnumType";

        /// <summary>値一覧の注釈 (com.filemaker.odata.EnumType。FileMaker Server 22.0.1 以降) の値。無ければ null。</summary>
        internal static string? GetValueList(IEnumerable<EdmAnnotation> annotations)
            => annotations.Where(e => e.Term == EnumTypeTerm).Select(e => e.String?.Trim()).FirstOrDefault(e => !string.IsNullOrEmpty(e));

        /// <summary>
        /// 読み取り専用の列か (判定はここ 1 か所)。
        /// FileMaker の計算・集計・グローバルフィールド (com.filemaker.odata.Calculation / Summary / Global)、Org.OData.Core.V1.Computed、
        /// Org.OData.Core.V1.Permissions が Read だけの列、ROWID / ROWMODID。真偽の注釈は値が書かれていなければ true (OData の既定)。
        /// 自動入力の列 (com.filemaker.odata.AutoGenerated・VersionID) は書けるので読み取り専用にしない。
        /// </summary>
        internal static bool IsReadOnly(string columnName, IEnumerable<EdmAnnotation> annotations)
        {
            if (columnName == RowIdColumn || columnName == RowModIdColumn) return true;
            foreach (var annotation in annotations)
            {
                switch (annotation.Term)
                {
                    case CalculationTerm:
                    case SummaryTerm:
                    case GlobalTerm:
                    case ComputedTerm:
                        if (annotation.IsTrue) return true;
                        break;
                    case PermissionsTerm:
                        if (annotation.IsReadPermissionOnly) return true;
                        break;
                }
            }
            return false;
        }

        // ---------------------------------------------------------------- EDMX

        /// <summary>Edm の型 → 列の種類。列にしない型 (コレクション) は null。知らない型は文字。オブジェクトフィールドは版により Edm.Binary か Edm.Stream (Docs/05 A02)。</summary>
        internal static FileMakerColumnKind? GetKind(string edmType)
        {
            switch (edmType)
            {
                case "Edm.String": return FileMakerColumnKind.String;
                case "Edm.Decimal":
                case "Edm.Double":
                case "Edm.Single":
                case "Edm.Int16":
                case "Edm.Int32":
                case "Edm.Int64":
                case "Edm.Byte":
                case "Edm.SByte":
                    return FileMakerColumnKind.Number;
                case "Edm.Date": return FileMakerColumnKind.Date;
                case "Edm.TimeOfDay": return FileMakerColumnKind.Time;
                case "Edm.DateTimeOffset": return FileMakerColumnKind.DateTime;
                case "Edm.Binary":
                case "Edm.Stream":
                    return FileMakerColumnKind.Container;
            }
            if (edmType.StartsWith("Collection(", StringComparison.Ordinal)) return null;
            return FileMakerColumnKind.String;
        }

        /// <summary>
        /// $metadata (EDMX) の表 (EntitySet) を定義にする。名前に . / " を含む表、" を含む列は外す。
        /// 名前空間は版で変わりうるので要素のローカル名で読む。
        /// </summary>
        internal static List<FileMakerTableDefinition> ParseEdmx(string xml)
        {
            var document = ParseXml(xml);

            //外に書かれた注釈 (<Annotations Target="名前空間.型/列">)
            var externalAnnotations = new Dictionary<string, List<EdmAnnotation>>(StringComparer.Ordinal);
            foreach (var annotations in Elements(document.Root, "Annotations"))
            {
                var target = (string?)annotations.Attribute("Target") ?? string.Empty;
                if (!externalAnnotations.TryGetValue(target, out var list)) externalAnnotations[target] = list = new();
                list.AddRange(ReadAnnotations(annotations));
            }

            //型 (名前空間.型名 と 別名.型名 の両方で引けるようにする)。
            //表 (EntitySet) は EntityType 属性 (名前空間つきの型名) で型を引く。FileMaker の型名は表名と違う (表 Addresses → 型 com.filemaker.odata.<ファイル>.fmp12.Addresses_)
            var entityTypes = new Dictionary<string, (XElement Element, string FullName)>(StringComparer.Ordinal);
            foreach (var schema in Elements(document.Root, "Schema"))
            {
                var ns = (string?)schema.Attribute("Namespace") ?? string.Empty;
                var alias = (string?)schema.Attribute("Alias");
                foreach (var type in schema.Elements().Where(e => e.Name.LocalName == "EntityType"))
                {
                    var name = (string?)type.Attribute("Name") ?? string.Empty;
                    var fullName = string.IsNullOrEmpty(ns) ? name : ns + "." + name;
                    entityTypes[fullName] = (type, fullName);
                    if (!string.IsNullOrEmpty(alias)) entityTypes[alias + "." + name] = (type, fullName);
                }
            }

            var tables = new List<FileMakerTableDefinition>();
            foreach (var set in Elements(document.Root, "EntitySet"))
            {
                var name = (string?)set.Attribute("Name") ?? string.Empty;
                if (!IsUsableTableName(name)) continue;
                var typeName = (string?)set.Attribute("EntityType") ?? string.Empty;
                if (!entityTypes.TryGetValue(typeName, out var type)) continue;
                tables.Add(CreateTable(name, type.Element, type.FullName, externalAnnotations));
            }
            return tables;
        }

        static FileMakerTableDefinition CreateTable(string name, XElement type, string typeFullName, Dictionary<string, List<EdmAnnotation>> externalAnnotations)
        {
            var table = new FileMakerTableDefinition { Name = name };
            foreach (var property in type.Elements().Where(e => e.Name.LocalName == "Property"))
            {
                var column = (string?)property.Attribute("Name") ?? string.Empty;
                if (!IsUsableColumnName(column) || table.FindColumn(column) != null) continue;
                var kind = GetKind((string?)property.Attribute("Type") ?? string.Empty);
                if (kind == null) continue;
                var annotations = ReadAnnotations(property).ToList();
                if (externalAnnotations.TryGetValue(typeFullName + "/" + column, out var external)) annotations.AddRange(external);
                table.Columns.Add(new FileMakerColumnDefinition { Name = column, Kind = kind.Value, IsReadOnly = IsReadOnly(column, annotations), ValueList = GetValueList(annotations) });
            }

            var keys = type.Elements().Where(e => e.Name.LocalName == "Key").SelectMany(e => e.Elements().Where(x => x.Name.LocalName == "PropertyRef"))
                .Select(e => (string?)e.Attribute("Name") ?? string.Empty).ToList();
            //主キーの無い表 (と、主キーの列を列にできなかった表・主キーがオブジェクトフィールドの表) は ROWID。FileMaker は ROWID を Property に並べないので、数字・読み取り専用の列として足す。
            //Key のある表は型の注釈 (com.filemaker.odata.BestRowID = ROWID) で上書きしない
            if (keys.Count == 0 || keys.Any(e => table.FindColumn(e) is not { Kind: not FileMakerColumnKind.Container }))
            {
                //FileMaker の主キーがあるのに使えない表は、行を 表(ROWID=n) で指す
                table.RowIdByName = keys.Count != 0 && !(keys.Count == 1 && keys[0] == RowIdColumn);
                keys = new() { RowIdColumn };
            }
            if (keys.Contains(RowIdColumn) && table.FindColumn(RowIdColumn) == null)
                table.Columns.Insert(0, new FileMakerColumnDefinition { Name = RowIdColumn, Kind = FileMakerColumnKind.Number, IsReadOnly = true });
            table.KeyColumns.AddRange(keys);
            return table;
        }

        static XDocument ParseXml(string xml)
        {
            try
            {
                return XDocument.Parse(xml);
            }
            catch (XmlException e)
            {
                throw new FileMakerException("FileMaker: the $metadata response is not valid XML.", FileMakerErrorKind.InvalidRequest, e);
            }
        }

        internal const string ScriptIdTerm = "com.filemaker.odata.ScriptID";

        /// <summary>$metadata のスクリプト (Action Name="Script.名前") の ID (注釈 com.filemaker.odata.ScriptID = "FMSID:n")。名前 → ID。</summary>
        internal static Dictionary<string, string> ParseScriptIds(string xml)
        {
            const string prefix = "Script.";
            var ids = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var action in Elements(ParseXml(xml).Root, "Action"))
            {
                var name = (string?)action.Attribute("Name") ?? string.Empty;
                if (!name.StartsWith(prefix, StringComparison.Ordinal)) continue;
                var id = ReadAnnotations(action).Where(e => e.Term == ScriptIdTerm).Select(e => e.String?.Trim()).FirstOrDefault(e => !string.IsNullOrEmpty(e));
                //ID は FMSID: と数字だけ (URL にそのまま書く)
                if (id != null && id.StartsWith("FMSID:", StringComparison.Ordinal) && id.Length > 6 && id.Skip(6).All(char.IsAsciiDigit)) ids.TryAdd(name[prefix.Length..], id);
            }
            return ids;
        }

        /// <summary>$metadata の値一覧 (EnumType Name="値一覧の名前" の Member)。名前 → 値 (定義の順)。</summary>
        internal static Dictionary<string, List<string>> ParseEnumTypes(string xml)
        {
            var types = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var type in Elements(ParseXml(xml).Root, "EnumType"))
            {
                var name = (string?)type.Attribute("Name");
                if (string.IsNullOrEmpty(name)) continue;
                types.TryAdd(name, type.Elements().Where(e => e.Name.LocalName == "Member").Select(e => (string?)e.Attribute("Name")).Where(e => !string.IsNullOrEmpty(e)).Select(e => e!).ToList());
            }
            return types;
        }

        static IEnumerable<XElement> Elements(XElement? root, string localName)
            => root == null ? Enumerable.Empty<XElement>() : root.Descendants().Where(e => e.Name.LocalName == localName);

        //<Annotation Term="..." Bool="true"/> / <Annotation Term="..."><Bool>true</Bool></Annotation> /
        //<Annotation Term="..." EnumMember="..."/> / <Annotation Term="..."><EnumMember>...</EnumMember></Annotation> /
        //<Annotation Term="..." String="..."/> / <Annotation Term="..."><String>...</String></Annotation>
        static IEnumerable<EdmAnnotation> ReadAnnotations(XElement owner)
        {
            foreach (var annotation in owner.Elements().Where(e => e.Name.LocalName == "Annotation"))
            {
                var term = (string?)annotation.Attribute("Term") ?? string.Empty;
                var boolText = (string?)annotation.Attribute("Bool") ?? annotation.Elements().FirstOrDefault(e => e.Name.LocalName == "Bool")?.Value;
                var enumMembers = new List<string>();
                if ((string?)annotation.Attribute("EnumMember") is { } attribute) enumMembers.Add(attribute);
                enumMembers.AddRange(annotation.Elements().Where(e => e.Name.LocalName == "EnumMember").Select(e => e.Value));
                var stringText = (string?)annotation.Attribute("String") ?? annotation.Elements().FirstOrDefault(e => e.Name.LocalName == "String")?.Value;
                yield return new EdmAnnotation(term, boolText, enumMembers, stringText);
            }
        }
    }
}
