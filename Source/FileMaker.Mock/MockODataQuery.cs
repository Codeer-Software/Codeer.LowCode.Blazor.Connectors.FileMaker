using Microsoft.Data.Sqlite;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace FileMaker.Mock
{
    /// <summary>$filter・$select・$orderby・キーの誤り (400)。Code は応答の error.code。</summary>
    internal sealed class MockODataException : Exception
    {
        public MockODataException(string code, string message) : base(message) => Code = code;
        public string Code { get; }

        public static MockODataException Syntax(string message) => new("960", message);

        /// <summary>実物 26.0.3 の URL の構文の誤り (400 / -1002 "Error: syntax error in URL at: '...'")。</summary>
        public static MockODataException UrlSyntax(string at) => new("-1002", $"Error: syntax error in URL at: '{at}'");

        /// <summary>無いフィールド (実物 26.0.3 は 400 / 8309)。</summary>
        public static MockODataException FieldNotFound(string name) => new("8309", $"The field named '{name}' does not exist in a specified table (9)");
    }

    internal enum MockLiteralKind { Null, String, Number, Date, Time, DateTimeOffset }

    /// <summary>リテラル。Text は 文字 = 値、日付・時刻・タイムスタンプ = 正規化した文字 (タイムスタンプは壁時計)。Source は書かれたままの形。</summary>
    internal sealed record MockLiteral(MockLiteralKind Kind, string Text, decimal Number, string Source);

    internal abstract record MockFilterNode;
    internal sealed record MockAndNode(MockFilterNode Left, MockFilterNode Right) : MockFilterNode;
    internal sealed record MockOrNode(MockFilterNode Left, MockFilterNode Right) : MockFilterNode;
    internal sealed record MockNotNode(MockFilterNode Operand) : MockFilterNode;
    internal sealed record MockCompareNode(string Field, string Operator, MockLiteral Value) : MockFilterNode;
    internal sealed record MockContainsNode(string Field, string Text) : MockFilterNode;

    /// <summary>$apply の集計 1 つ (フィールド with 関数 as 別名)。</summary>
    internal sealed record MockAggregateItem(string Field, string Function, string Alias);

    /// <summary>$apply: groupby((フィールド,...),aggregate(...)) か aggregate(...)。条件は $filter に書く (filter(...) の変換は実物 26.0.3 と同じく 400 / -1002)。</summary>
    internal sealed record MockApply(List<string> GroupBy, List<MockAggregateItem> Aggregates);

    /// <summary>
    /// コネクターが送る形だけを読む再帰下降のパーサーと、SQLite の SQL への変換 (値は必ずパラメータ)。
    /// $filter: eq ne gt ge lt le / and or not / 括弧 / contains(field,'text') / null / 文字・数値・日付・時刻・タイムスタンプのリテラル。
    /// 名前は素の ASCII 識別子か "..." 囲み ($select / $filter / $orderby / $apply のどこでも。Id・Count は囲まないと 400 / -1002)。実物 26.0.3 で確かめた制限: 長さ 0 の文字のリテラル ('') は 400 / -1002・
    /// タイムスタンプは Z で終わるものだけ (時差つき・Z なしは 400 / -1002)・contains の % _ はワイルドカードで \ はエスケープ・比較は大文字小文字などを区別する。
    /// </summary>
    internal static class MockODataQuery
    {
        enum TokenKind { Word, QuotedName, String, Literal, LParen, RParen, Comma, Slash, End }

        sealed record Token(TokenKind Kind, string Text, int Position, MockLiteral? Literal = null);

        static readonly Regex TimestampToken = new(@"\G\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,7})?(Z|[+-]\d{2}:\d{2})?", RegexOptions.CultureInvariant);
        static readonly Regex DateToken = new(@"\G\d{4}-\d{2}-\d{2}", RegexOptions.CultureInvariant);
        static readonly Regex TimeToken = new(@"\G\d{2}:\d{2}:\d{2}(\.\d{1,7})?", RegexOptions.CultureInvariant);
        static readonly Regex NumberToken = new(@"\G-?\d+(\.\d+)?", RegexOptions.CultureInvariant);
        static readonly Regex WordToken = new(@"\G[A-Za-z_][A-Za-z0-9_]*", RegexOptions.CultureInvariant);

        static readonly HashSet<string> Operators = new(StringComparer.Ordinal) { "eq", "ne", "gt", "ge", "lt", "le" };
        static readonly HashSet<string> Reserved = new(StringComparer.Ordinal) { "eq", "ne", "gt", "ge", "lt", "le", "and", "or", "not", "null", "true", "false", "contains", "asc", "desc" };

        /// <summary>囲まずに書けない名前 (実物 26.0.3 で確かめたもの。大文字小文字によらず 400 / -1002。ほかにもあるかは公開されていない)。</summary>
        static readonly HashSet<string> UnquotableNames = new(StringComparer.OrdinalIgnoreCase) { "Id", "Count" };

        static List<Token> Tokenize(string text)
        {
            var tokens = new List<Token>();
            var i = 0;
            while (i < text.Length)
            {
                var c = text[i];
                if (c == ' ' || c == '\t')
                {
                    i++;
                    continue;
                }
                var start = i;
                switch (c)
                {
                    case '(': tokens.Add(new Token(TokenKind.LParen, "(", start)); i++; continue;
                    case ')': tokens.Add(new Token(TokenKind.RParen, ")", start)); i++; continue;
                    case ',': tokens.Add(new Token(TokenKind.Comma, ",", start)); i++; continue;
                    case '/': tokens.Add(new Token(TokenKind.Slash, "/", start)); i++; continue;
                    case '\'':
                        {
                            var sb = new StringBuilder();
                            i++;
                            while (true)
                            {
                                if (i >= text.Length) throw MockODataException.Syntax($"Unterminated string literal at position {start}.");
                                if (text[i] == '\'')
                                {
                                    if (i + 1 < text.Length && text[i + 1] == '\'')
                                    {
                                        sb.Append('\'');
                                        i += 2;
                                        continue;
                                    }
                                    i++;
                                    break;
                                }
                                sb.Append(text[i++]);
                            }
                            var value = sb.ToString();
                            tokens.Add(new Token(TokenKind.String, value, start, new MockLiteral(MockLiteralKind.String, value, 0, text[start..i])));
                            continue;
                        }
                    case '"':
                        {
                            var end = text.IndexOf('"', i + 1);
                            if (end < 0) throw MockODataException.Syntax($"Unterminated quoted name at position {start}.");
                            var name = text[(i + 1)..end];
                            if (name.Length == 0) throw MockODataException.Syntax($"Empty quoted name at position {start}.");
                            tokens.Add(new Token(TokenKind.QuotedName, name, start));
                            i = end + 1;
                            continue;
                        }
                }
                if (char.IsAsciiDigit(c) || c == '-')
                {
                    tokens.Add(ReadLiteral(text, ref i));
                    continue;
                }
                var word = WordToken.Match(text, i);
                if (word.Success)
                {
                    tokens.Add(new Token(TokenKind.Word, word.Value, start));
                    i += word.Length;
                    continue;
                }
                throw MockODataException.Syntax($"Unexpected character '{c}' at position {start}. Names that are not plain ASCII identifiers must be quoted with \"...\".");
            }
            tokens.Add(new Token(TokenKind.End, string.Empty, text.Length));
            return tokens;
        }

        static Token ReadLiteral(string text, ref int i)
        {
            var start = i;
            Match m;
            MockLiteral literal;
            if ((m = TimestampToken.Match(text, i)).Success)
            {
                //実物 26.0.3 は Z で終わるものだけ受け付ける (時差つき・Z なしは -1002)
                if (!m.Value.EndsWith('Z')) throw MockODataException.UrlSyntax(m.Value);
                if (!MockValues.TryParseTimestamp(m.Value, out var normalized)) throw MockODataException.Syntax($"Invalid timestamp literal '{m.Value}'.");
                literal = new MockLiteral(MockLiteralKind.DateTimeOffset, normalized, 0, m.Value);
            }
            else if ((m = DateToken.Match(text, i)).Success && !IsFollowedBy(text, i + m.Length, ':', 'T'))
            {
                if (!MockValues.TryParseDate(m.Value, out var normalized)) throw MockODataException.Syntax($"Invalid date literal '{m.Value}'.");
                literal = new MockLiteral(MockLiteralKind.Date, normalized, 0, m.Value);
            }
            else if ((m = TimeToken.Match(text, i)).Success)
            {
                if (!MockValues.TryParseTime(m.Value, out var normalized)) throw MockODataException.Syntax($"Invalid time literal '{m.Value}'.");
                literal = new MockLiteral(MockLiteralKind.Time, normalized, 0, m.Value);
            }
            else if ((m = NumberToken.Match(text, i)).Success)
            {
                if (!decimal.TryParse(m.Value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
                    throw MockODataException.Syntax($"Invalid number literal '{m.Value}'.");
                literal = new MockLiteral(MockLiteralKind.Number, m.Value, number, m.Value);
            }
            else
            {
                throw MockODataException.Syntax($"Invalid literal at position {start}.");
            }
            i += m.Length;
            //リテラルの直後は区切り (空白・括弧・カンマ・終わり) でなければならない
            if (i < text.Length && text[i] is not (' ' or '\t' or ')' or ',' or '/'))
                throw MockODataException.Syntax($"Unsupported literal at position {start}. Supported literals: 'text', numbers, yyyy-MM-dd, HH:mm:ss, yyyy-MM-ddTHH:mm:ssZ, null.");
            return new Token(TokenKind.Literal, m.Value, start, literal);
        }

        static bool IsFollowedBy(string text, int index, params char[] chars) => index < text.Length && chars.Contains(text[index]);

        sealed class Parser
        {
            readonly List<Token> _tokens;
            int _index;

            public Parser(string text) => _tokens = Tokenize(text);

            Token Peek => _tokens[_index];
            Token PeekAt(int offset) => _tokens[Math.Min(_index + offset, _tokens.Count - 1)];
            Token Next() => _tokens[_index++];

            bool IsWord(Token token, string word) => token.Kind == TokenKind.Word && token.Text == word;

            static MockODataException Unexpected(Token token, string expected)
                => MockODataException.Syntax(token.Kind == TokenKind.End
                    ? $"Unexpected end of expression; expected {expected}."
                    : $"Unexpected '{token.Text}' at position {token.Position}; expected {expected}.");

            Token Expect(TokenKind kind, string expected)
            {
                var token = Next();
                if (token.Kind != kind) throw Unexpected(token, expected);
                return token;
            }

            public void ExpectEnd()
            {
                if (Peek.Kind != TokenKind.End) throw Unexpected(Peek, "end of expression");
            }

            public string ExpectName()
            {
                var token = Next();
                if (token.Kind == TokenKind.QuotedName) return token.Text;
                //実物 26.0.3 は Id・Count (大文字小文字によらず) を囲まずに書くと予約語と読んで 400 / -1002。"..." で囲めば通る
                if (token.Kind == TokenKind.Word && UnquotableNames.Contains(token.Text)) throw new MockODataException("-1002", $"Error: parse failure in URL at: '{token.Text}'");
                if (token.Kind == TokenKind.Word && !Reserved.Contains(token.Text)) return token.Text;
                throw Unexpected(token, "a field name");
            }

            public MockFilterNode ParseOr()
            {
                var left = ParseAnd();
                while (IsWord(Peek, "or"))
                {
                    Next();
                    left = new MockOrNode(left, ParseAnd());
                }
                return left;
            }

            MockFilterNode ParseAnd()
            {
                var left = ParseUnary();
                while (IsWord(Peek, "and"))
                {
                    Next();
                    left = new MockAndNode(left, ParseUnary());
                }
                return left;
            }

            MockFilterNode ParseUnary()
            {
                if (IsWord(Peek, "not"))
                {
                    Next();
                    return new MockNotNode(ParseUnary());
                }
                return ParsePrimary();
            }

            MockFilterNode ParsePrimary()
            {
                if (Peek.Kind == TokenKind.LParen)
                {
                    Next();
                    var inner = ParseOr();
                    Expect(TokenKind.RParen, "')'");
                    return inner;
                }
                if (IsWord(Peek, "contains") && PeekAt(1).Kind == TokenKind.LParen)
                {
                    Next();
                    Next();
                    var field = ExpectName();
                    Expect(TokenKind.Comma, "','");
                    var text = Expect(TokenKind.String, "a string literal");
                    if (text.Text.Length == 0) throw EmptyString(text);
                    Expect(TokenKind.RParen, "')'");
                    return new MockContainsNode(field, text.Text);
                }
                if (Peek.Kind == TokenKind.Word && !Reserved.Contains(Peek.Text) && PeekAt(1).Kind == TokenKind.LParen)
                    throw MockODataException.Syntax($"The function '{Peek.Text}' is not supported. Supported function: contains.");
                var name = ExpectName();
                var op = Next();
                if (op.Kind != TokenKind.Word || !Operators.Contains(op.Text)) throw Unexpected(op, "a comparison operator (eq, ne, gt, ge, lt, le)");
                var value = Next();
                MockLiteral literal;
                if (IsWord(value, "null")) literal = new MockLiteral(MockLiteralKind.Null, string.Empty, 0, "null");
                else if (value.Kind == TokenKind.String && value.Text.Length == 0) throw new MockODataException("-1002", $"Error: parse failure in URL at: ' {op.Text} '''");
                else if (value.Literal != null) literal = value.Literal;
                else throw Unexpected(value, "a literal");
                return new MockCompareNode(name, op.Text, literal);
            }

            //長さ 0 の文字のリテラル ('') は $filter に書けない (実物 26.0.3 は 400 / -1002 "parse failure")
            static MockODataException EmptyString(Token token) => new("-1002", $"Error: parse failure in URL at: '{token.Literal?.Source ?? "''"}'");

            public List<(string Name, bool Descending)> ParseOrderBy()
            {
                var list = new List<(string, bool)>();
                while (true)
                {
                    var name = ExpectName();
                    var descending = false;
                    if (IsWord(Peek, "asc")) Next();
                    else if (IsWord(Peek, "desc"))
                    {
                        Next();
                        descending = true;
                    }
                    list.Add((name, descending));
                    if (Peek.Kind != TokenKind.Comma) break;
                    Next();
                }
                ExpectEnd();
                return list;
            }

            public List<string> ParseNames()
            {
                var list = new List<string>();
                while (true)
                {
                    list.Add(ExpectName());
                    if (Peek.Kind != TokenKind.Comma) break;
                    Next();
                }
                ExpectEnd();
                return list;
            }

            /// <summary>
            /// $apply (コネクターが送る形だけ: groupby・aggregate。関数は sum / min / max / average / countdistinct)。
            /// filter(...) の変換は実物 26.0.3 と同じく 400 / -1002 (条件は $filter に書く)。
            /// </summary>
            public MockApply ParseApply()
            {
                var groupBy = new List<string>();
                if (IsWord(Peek, "filter")) throw MockODataException.UrlSyntax("filter");
                List<MockAggregateItem> items;
                if (IsWord(Peek, "groupby") && PeekAt(1).Kind == TokenKind.LParen)
                {
                    Next();
                    Next();
                    Expect(TokenKind.LParen, "'(' (the list of grouping fields)");
                    while (true)
                    {
                        groupBy.Add(ExpectName());
                        if (Peek.Kind != TokenKind.Comma) break;
                        Next();
                    }
                    Expect(TokenKind.RParen, "')'");
                    Expect(TokenKind.Comma, "','");
                    items = ParseAggregate();
                    Expect(TokenKind.RParen, "')'");
                }
                else
                {
                    items = ParseAggregate();
                }
                ExpectEnd();
                return new MockApply(groupBy, items);
            }

            static readonly HashSet<string> AggregateFunctions = new(StringComparer.Ordinal) { "sum", "min", "max", "average", "countdistinct" };

            List<MockAggregateItem> ParseAggregate()
            {
                if (!IsWord(Peek, "aggregate") || PeekAt(1).Kind != TokenKind.LParen) throw Unexpected(Peek, "groupby(...) or aggregate(...)");
                Next();
                Next();
                var items = new List<MockAggregateItem>();
                while (true)
                {
                    var field = ExpectName();
                    if (!IsWord(Next(), "with")) throw MockODataException.Syntax("Expected 'with' in aggregate(...).");
                    var function = Next();
                    //count など公式の一覧に無い関数は実物 26.0.3 と同じく -1002
                    if (function.Kind != TokenKind.Word || !AggregateFunctions.Contains(function.Text)) throw MockODataException.UrlSyntax(function.Text);
                    if (!IsWord(Next(), "as")) throw MockODataException.Syntax("Expected 'as' in aggregate(...).");
                    var alias = Expect(TokenKind.Word, "an alias");
                    items.Add(new MockAggregateItem(field, function.Text, alias.Text));
                    if (Peek.Kind != TokenKind.Comma) break;
                    Next();
                }
                Expect(TokenKind.RParen, "')'");
                return items;
            }

            public MockLiteral ParseKey()
            {
                var token = Next();
                if (token.Literal == null) throw Unexpected(token, "a key literal ('text' or a number)");
                ExpectEnd();
                return token.Literal;
            }
        }

        public static MockFilterNode ParseFilter(string text)
        {
            var parser = new Parser(text);
            var node = parser.ParseOr();
            parser.ExpectEnd();
            return node;
        }

        public static MockApply ParseApply(string text)
        {
            //aggregate($count as N) は実物 26.0.3 と同じく -1002 (トークンに切る前に断る)
            var at = text.IndexOf("$count", StringComparison.Ordinal);
            if (0 <= at) throw MockODataException.UrlSyntax(text[at..]);
            return new Parser(text).ParseApply();
        }

        public static List<string> ParseSelect(string text) => new Parser(text).ParseNames();

        public static List<(string Name, bool Descending)> ParseOrderBy(string text) => new Parser(text).ParseOrderBy();

        /// <summary>キーの括弧の中 ('C-100' / 100)。</summary>
        public static MockLiteral ParseKey(string text) => new Parser(text).ParseKey();

        // ---------------------------------------------------------------- SQL

        internal static string Quote(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

        /// <summary>
        /// $select・$filter・$orderby・$apply のフィールド。オブジェクトフィールドは 400 (資料に応答の形が無い。コネクターは書かない)。
        /// </summary>
        internal static MockField ResolveField(MockTable table, string name)
        {
            var field = table.FindField(name) ?? throw MockODataException.FieldNotFound(name);
            if (field.Type == MockFieldType.Container)
                throw MockODataException.Syntax($"This mock does not support the container field '{name}' in query options. Read it with {table.Name}(key)/{name}/$value.");
            return field;
        }

        //and / or の左に連なる同じ演算子をたどって、項を左から順に並べる
        static List<MockFilterNode> Flatten(MockFilterNode node)
        {
            var items = new List<MockFilterNode>();
            var current = node;
            while (true)
            {
                var (left, right) = current switch
                {
                    MockAndNode a when node is MockAndNode => (a.Left, a.Right),
                    MockOrNode o when node is MockOrNode => (o.Left, o.Right),
                    _ => ((MockFilterNode?)null, (MockFilterNode?)null),
                };
                if (left == null)
                {
                    items.Add(current);
                    break;
                }
                items.Add(right!);
                current = left;
            }
            items.Reverse();
            return items;
        }

        /// <summary>$filter の構文木 → WHERE の断片。値は command のパラメータにする。</summary>
        public static string ToSql(MockFilterNode node, MockTable table, SqliteCommand command)
        {
            switch (node)
            {
                //同じ演算子の並びは 1 つの括弧に平らにする (値の多い or を入れ子の括弧にすると SQLite が parser stack overflow で断る)
                case MockAndNode:
                    return "(" + string.Join(" AND ", Flatten(node).Select(e => ToSql(e, table, command))) + ")";
                case MockOrNode:
                    return "(" + string.Join(" OR ", Flatten(node).Select(e => ToSql(e, table, command))) + ")";
                case MockNotNode not:
                    return $"(NOT {ToSql(not.Operand, table, command)})";
                case MockContainsNode contains:
                    {
                        var field = ResolveField(table, contains.Field);
                        if (field.IsSystem || field.Type != MockFieldType.Text)
                            throw MockODataException.Syntax($"contains() is supported only for text fields ('{field.Name}' is {field.EdmType}).");
                        //実物 26.0.3: % _ はワイルドカード・\ はエスケープ・大文字小文字などを区別する (ContainsPattern)
                        return $"({ContainsFunction}({Quote(field.Column)}, {AddParameter(command, contains.Text)}))";
                    }
                case MockCompareNode compare:
                    {
                        var field = ResolveField(table, compare.Field);
                        var value = MockValues.FromLiteral(field, compare.Value, out var error);
                        if (error != null) throw MockODataException.Syntax(error);
                        var column = Quote(field.Column);
                        if (value == null)
                        {
                            return compare.Operator switch
                            {
                                "eq" => $"({column} IS NULL)",
                                "ne" => $"({column} IS NOT NULL)",
                                _ => throw MockODataException.Syntax($"null can be compared only with eq or ne."),
                            };
                        }
                        var op = compare.Operator switch
                        {
                            "eq" => "=",
                            "ne" => "<>",
                            "gt" => ">",
                            "ge" => ">=",
                            "lt" => "<",
                            _ => "<=",
                        };
                        return $"({column} {op} {AddParameter(command, value)})";
                    }
                default:
                    throw new InvalidOperationException();
            }
        }

        const string ContainsFunction = "fm_contains";

        static readonly ConcurrentDictionary<string, Regex> ContainsPatterns = new(StringComparer.Ordinal);

        /// <summary>SQLite の接続に、このモックの $filter が使う関数を登録する。</summary>
        internal static void RegisterFunctions(SqliteConnection connection)
            => connection.CreateFunction<string?, string, bool?>(ContainsFunction, (value, pattern) => value == null ? null : ContainsPattern(pattern).IsMatch(value), true);

        /// <summary>
        /// contains の探す文字 → 正規表現 (どこかに現れる)。実物 26.0.3: % は任意の文字の並び・_ は任意の 1 文字・\ は次の 1 文字をそのまま
        /// (\% \_ \\ で文字)。ほかは文字どおり (大文字小文字・全角半角・ひらがなカタカナを区別する)。末尾の \ は文字として扱う (実物は未確認)。
        /// </summary>
        internal static Regex ContainsPattern(string text)
            => ContainsPatterns.GetOrAdd(text, t =>
            {
                var sb = new StringBuilder();
                for (var i = 0; i < t.Length; i++)
                {
                    var c = t[i];
                    if (c == '\\' && i + 1 < t.Length) sb.Append(Regex.Escape(t[++i].ToString()));
                    else if (c == '%') sb.Append(".*");
                    else if (c == '_') sb.Append('.');
                    else sb.Append(Regex.Escape(c.ToString()));
                }
                return new Regex(sb.ToString(), RegexOptions.Singleline | RegexOptions.CultureInvariant);
            });

        /// <summary>
        /// 受けたままの問い合わせ (URL エンコードされたまま) を見て、$select / $orderby / $filter / $apply の文字の値 ('...') と囲んだ名前 ("...") の外で
        /// カンマ・コロンが符号化されていれば (%2C / %3A) 400。実物 26.0.3: $select / $orderby の区切りの %2C は 8309 (区切りと読まずに 1 つの名前と読む)、
        /// 関数の引数の区切りの %2C・日時の値の %3A は -1002。文字の値の中は符号化しても通る。
        /// </summary>
        internal static void CheckRawQuery(string pathAndQuery)
        {
            var q = pathAndQuery.IndexOf('?');
            if (q < 0) return;
            foreach (var part in pathAndQuery[(q + 1)..].Split('&'))
            {
                var eq = part.IndexOf('=');
                if (eq < 0) continue;
                var name = Uri.UnescapeDataString(part[..eq]);
                var names = name is "$select" or "$orderby";
                if (!names && name is not ("$filter" or "$apply")) continue;
                var raw = part[(eq + 1)..];
                var inString = false;
                var inName = false;
                for (var i = 0; i < raw.Length; i++)
                {
                    var start = i;
                    var c = raw[i];
                    var encoded = false;
                    if (c == '%' && i + 2 < raw.Length && Uri.IsHexDigit(raw[i + 1]) && Uri.IsHexDigit(raw[i + 2]))
                    {
                        c = (char)Convert.ToByte(raw.Substring(i + 1, 2), 16);
                        encoded = true;
                        i += 2;
                    }
                    if (c == '\'' && !inName) inString = !inString;
                    else if (c == '"' && !inString) inName = !inName;
                    else if (encoded && !inString && !inName && c is ',' or ':')
                    {
                        if (names && c == ',') throw MockODataException.FieldNotFound(Uri.UnescapeDataString(raw));
                        throw MockODataException.UrlSyntax(raw[start..]);
                    }
                }
            }
        }

        static string AddParameter(SqliteCommand command, object value)
        {
            var name = "@f" + command.Parameters.Count.ToString(CultureInfo.InvariantCulture);
            command.Parameters.AddWithValue(name, value);
            return name;
        }
    }
}
