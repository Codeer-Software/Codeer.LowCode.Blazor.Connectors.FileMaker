using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>本体の SQL (PostgreSQL 方言) → OData の要求の読み替え。SQL は本体が組む形を手で書いたもの (本体を通す確かめは FileMakerDbAccessorTest)。</summary>
    public class ODataTranslatorTest
    {
        static readonly List<FileMakerTableDefinition> _tables = FileMakerTableDefinition.ParseEdmx(TestMetadata.Edmx);

        static Task<FileMakerTableDefinition> GetDefinition(string name)
            => Task.FromResult(_tables.FirstOrDefault(e => e.Name == name) ?? throw new FileMakerException($"no table {name}", FileMakerErrorKind.NotFound));

        static Task<ODataRead> Translate(string sql, Dictionary<string, object?>? args = null)
            => ODataTranslator.TranslateSelectAsync(sql, args ?? new(), GetDefinition);

        static async Task<string?> Filter(string where, Dictionary<string, object?> args)
            => (await Translate($"select \"Customer\".\"Name\" as \"Customer_Name\" from \"Customer\" where {where}", args)).Filter;

        // ---------------------------------------------------------------- select

        [Test]
        public async Task 列の別名つきのselectはselectと結果のキーになる()
        {
            var read = await Translate("select \"Customer\".\"CustomerID\" as \"Customer_CustomerID\",\r\n\"Customer\".\"顧客 名\" as \"Customer_顧客 名\"\r\nfrom \"Customer\"\r\n\r\n\r\n\r\n");
            Assert.That(read.Table, Is.EqualTo("Customer"));
            Assert.That(read.Columns.Select(e => e.Key), Is.EqualTo(new[] { "Customer_CustomerID", "Customer_顧客 名" }));
            Assert.That(read.ToQuery(), Is.EqualTo("?$select=" + Uri.EscapeDataString("CustomerID,\"顧客 名\"")));
            Assert.That(read.Limit, Is.Null);
        }

        [Test]
        public async Task 条件と並びとページング()
        {
            var read = await Translate(
                "select \"Customer\".\"Name\" as \"Customer_Name\" from \"Customer\" where (\"Customer\".\"CreditLimit\" >= @p0) and (\"Customer\".\"Name\" = @p1)\r\norder by \"Customer\".\"Name\" desc,\r\n\"Customer\".\"StartDate\" \r\nlimit 20 offset 40",
                new() { ["@p0"] = 10m, ["@p1"] = "O'Neil" });
            Assert.That(read.Filter, Is.EqualTo("(CreditLimit ge 10) and (Name eq 'O''Neil')"));
            //ページングつきは並びの最後にキーを足す
            Assert.That(read.OrderBy, Is.EqualTo(new[] { "Name desc", "StartDate", "CustomerID" }));
            Assert.That(read.Limit, Is.EqualTo(20));
            Assert.That(read.Offset, Is.EqualTo(40));
            Assert.That(read.ToQuery(), Is.EqualTo("?$select=Name&$filter=" + Uri.EscapeDataString("(CreditLimit ge 10) and (Name eq 'O''Neil')") +
                "&$orderby=" + Uri.EscapeDataString("Name desc,StartDate,CustomerID") + "&$top=20&$skip=40"));
        }

        [Test]
        public async Task キーで並べていればキーを足さない()
        {
            var read = await Translate("select \"Customer\".\"Name\" as \"Customer_Name\" from \"Customer\" order by \"Customer\".\"CustomerID\" desc limit 10 offset 0");
            Assert.That(read.OrderBy, Is.EqualTo(new[] { "CustomerID desc" }));
            Assert.That(read.ToQuery(), Does.Not.Contain("$skip"));
        }

        [Test]
        public async Task ページングなしはキーを足さない()
        {
            var read = await Translate("select \"Customer\".\"Name\" as \"Customer_Name\" from \"Customer\" order by \"Customer\".\"Name\" ");
            Assert.That(read.OrderBy, Is.EqualTo(new[] { "Name" }));
        }

        [Test]
        public async Task select_starはselectなしで行のキーは列名()
        {
            var read = await Translate("select * from \"Region\" where \"RegionCode\"=@pid0", new() { ["@pid0"] = "R-1" });
            Assert.That(read.IsSelectAll, Is.True);
            Assert.That(read.Columns.Select(e => e.Key), Is.EqualTo(new[] { "RegionCode", "RegionName", "CountryID" }));
            Assert.That(read.ToQuery(), Is.EqualTo("?$filter=" + Uri.EscapeDataString("RegionCode eq 'R-1'")));
        }

        [Test]
        public async Task ROWIDの列がある表のselect_starは全部の列をselectに書く()
        {
            //ROWID / ROWMODID は既定の応答に入らない ($select に書いたときだけ返る)
            var log = await Translate("select * from \"Log\" where \"ROWID\"=@pid0", new() { ["@pid0"] = 5m });
            Assert.That(log.ToQuery(), Is.EqualTo("?$select=" + Uri.EscapeDataString("ROWID,Message") + "&$filter=" + Uri.EscapeDataString("ROWID eq 5")));
            var customer = await Translate("select * from \"Customer\" where \"CustomerID\"=@pid0", new() { ["@pid0"] = "C-1" });
            Assert.That(customer.Columns.Select(e => e.Key), Does.Contain("CustomerID").And.Contain("顧客 名"));
            Assert.That(customer.SelectColumns, Does.Contain("ROWID").And.Contain("ROWMODID").And.Contain("顧客 名"));
        }

        [Test]
        public async Task 件数はcountのパスとfilterだけ()
        {
            var read = await Translate("select count(*) from \"Customer\"  where (\"Customer\".\"Name\" = @p0)", new() { ["@p0"] = "A" });
            Assert.That(read.IsCount, Is.True);
            Assert.That(read.ToCountQuery(), Is.EqualTo("/$count?$filter=" + Uri.EscapeDataString("Name eq 'A'")));
            var all = await Translate("select count(*) from \"Customer\"", new());
            Assert.That(all.ToCountQuery(), Is.EqualTo("/$count"));
        }

        [Test]
        public async Task 結合はOData側では結合せず結合の計画にする()
        {
            var read = await Translate(
                "select \"Customer\".\"Name\" as \"Customer_Name\",\r\n\"Region_0\".\"RegionName\" as \"Region_0_RegionName\",\r\n\"Country_1\".\"CountryName\" as \"Country_1_CountryName\"\r\n" +
                "from \"Customer\"\r\nleft join \"Region\" as \"Region_0\" on \"Customer\".\"RegionCode\"=\"Region_0\".\"RegionCode\"\r\n" +
                "left join \"Country\" as \"Country_1\" on \"Region_0\".\"CountryID\"=CAST(\"Country_1\".\"CountryID\" AS VARCHAR(255))");
            //主表は結合の元の列も読む
            Assert.That(read.SelectColumns, Is.EqualTo(new[] { "Name", "RegionCode" }));
            Assert.That(read.Joins.Select(e => (e.Table, e.Alias, e.SourceAlias, e.SourceColumn, e.DestinationColumn)), Is.EqualTo(new[]
            {
                ("Region", "Region_0", "Customer", "RegionCode", "RegionCode"),
                ("Country", "Country_1", "Region_0", "CountryID", "CountryID"),
            }));
            Assert.That(read.Joins[0].SelectColumns, Is.EqualTo(new[] { "RegionCode", "RegionName", "CountryID" }));
            Assert.That(read.Joins[1].SelectColumns, Is.EqualTo(new[] { "CountryID", "CountryName" }));
        }

        [Test]
        public void 結合先の値のfilter()
        {
            Assert.That(ODataTranslator.JoinFilter("RegionCode", new[] { "'A'", "'B'" }), Is.EqualTo("(RegionCode eq 'A') or (RegionCode eq 'B')"));
            Assert.That(ODataTranslator.JoinFilter("CountryID", new[] { "1" }), Is.EqualTo("CountryID eq 1"));
            //文字の値を数字の列に当てる (結合の片側に CAST が付く形)
            Assert.That(ODataTranslator.LiteralFor(FileMakerColumnKind.Number, "12"), Is.EqualTo("12"));
            Assert.That(ODataTranslator.LiteralFor(FileMakerColumnKind.Number, "x"), Is.Null);
            Assert.That(ODataTranslator.LiteralFor(FileMakerColumnKind.String, 12.0m), Is.EqualTo("'12'"));
        }

        // ---------------------------------------------------------------- 条件

        [TestCase("=", "eq")]
        [TestCase("<>", "ne")]
        [TestCase("<", "lt")]
        [TestCase("<=", "le")]
        [TestCase(">", "gt")]
        [TestCase(">=", "ge")]
        public async Task 比較(string op, string odata)
        {
            Assert.That(await Filter($"\"Customer\".\"CreditLimit\" {op} @p0", new() { ["@p0"] = 1.5m }), Is.EqualTo($"CreditLimit {odata} 1.5"));
        }

        [Test]
        public async Task nullの比較()
        {
            Assert.That(await Filter("\"Customer\".\"Name\" is null", new()), Is.EqualTo("Name eq null"));
            Assert.That(await Filter("\"Customer\".\"Name\" is not null", new()), Is.EqualTo("Name ne null"));
        }

        [Test]
        public async Task likeはエスケープ文字を外してcontainsにする()
        {
            var escape = (char)1;
            var pattern = $"%a{escape}%b{escape}_c{escape}{escape}'d%";
            Assert.That(await Filter("\"Customer\".\"Name\" like @p0 escape @pescape", new() { ["@p0"] = pattern, ["@pescape"] = escape }),
                Is.EqualTo($"contains(Name,'a%b_c{escape}''d')"));
        }

        [TestCase("abc")]
        [TestCase("%ab%c%")]
        [TestCase("%a_c%")]
        [TestCase("ab%")]
        public void percent文字percentの形でないlikeは拒否(string pattern)
        {
            Assert.That(async () => await Filter("\"Customer\".\"Name\" like @p0 escape @pescape", new() { ["@p0"] = pattern, ["@pescape"] = (char)1 }),
                Throws.InstanceOf<FileMakerException>().With.Message.Contains("like pattern"));
        }

        [Test]
        public async Task InとNotIn()
        {
            var args = new Dictionary<string, object?> { ["@p0"] = "A", ["@p1"] = "B" };
            Assert.That(await Filter("\"Customer\".\"RegionCode\" In(@p0, @p1)", args), Is.EqualTo("(RegionCode eq 'A') or (RegionCode eq 'B')"));
            Assert.That(await Filter("\"Customer\".\"RegionCode\" Not In(@p0, @p1)", args), Is.EqualTo("not ((RegionCode eq 'A') or (RegionCode eq 'B'))"));
            Assert.That(await Filter("\"Customer\".\"RegionCode\" In(@p0)", args), Is.EqualTo("RegionCode eq 'A'"));
        }

        [Test]
        public async Task andとorとnotの入れ子()
        {
            var args = new Dictionary<string, object?> { ["@p0"] = "A", ["@p1"] = 1m, ["@p2"] = 2m };
            Assert.That(await Filter("(\"Customer\".\"Name\" = @p0) and (not ((\"Customer\".\"CreditLimit\" = @p1) or (\"Customer\".\"CreditLimit\" = @p2)))", args),
                Is.EqualTo("(Name eq 'A') and (not ((CreditLimit eq 1) or (CreditLimit eq 2)))"));
        }

        [Test]
        public async Task 定数の条件は畳む()
        {
            var args = new Dictionary<string, object?> { ["@p0"] = "A" };
            Assert.That(await Filter("1=1", args), Is.Null);
            Assert.That(await Filter("(\"Customer\".\"Name\" = @p0) and (1=1)", args), Is.EqualTo("Name eq 'A'"));
            Assert.That(await Filter("(\"Customer\".\"Name\" = @p0) or (1=0)", args), Is.EqualTo("Name eq 'A'"));
            Assert.That(await Filter("(\"Customer\".\"Name\" = @p0) or (1=1)", args), Is.Null);
            Assert.That(await Filter("not (1=0)", args), Is.Null);

            var empty = await Translate("select \"Customer\".\"Name\" as \"Customer_Name\" from \"Customer\" where (\"Customer\".\"Name\" = @p0) and (1=0)", args);
            Assert.That(empty.IsEmpty, Is.True);
        }

        [Test]
        public async Task 値のリテラル()
        {
            Assert.That(await Filter("\"Customer\".\"IsActive\" = @p0", new() { ["@p0"] = true }), Is.EqualTo("IsActive eq 1"));
            Assert.That(await Filter("\"Customer\".\"StartDate\" = @p0", new() { ["@p0"] = new DateOnly(2026, 1, 2) }), Is.EqualTo("StartDate eq 2026-01-02"));
            Assert.That(await Filter("\"Customer\".\"OpenTime\" = @p0", new() { ["@p0"] = new TimeOnly(9, 5, 7) }), Is.EqualTo("OpenTime eq 09:05:07"));
            //タイムスタンプは壁時計の値に Z を付ける (UTC に変換しない)
            Assert.That(await Filter("\"Customer\".\"LastModified\" = @p0", new() { ["@p0"] = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Local) }),
                Is.EqualTo("LastModified eq 2026-03-04T05:06:07Z"));
            Assert.That(await Filter("\"Customer\".\"顧客 名\" = @p0", new() { ["@p0"] = "x" }), Is.EqualTo("\"顧客 名\" eq 'x'"));
        }

        //PostgreSQL は日付を 0:00 の日時にして日時と比べる
        [TestCase("=", 0, "StartDate eq 2026-01-02")]
        [TestCase(">", 0, "StartDate gt 2026-01-02")]
        [TestCase(">", 9, "StartDate gt 2026-01-02")]
        [TestCase(">=", 9, "StartDate gt 2026-01-02")]
        [TestCase("<", 9, "StartDate le 2026-01-02")]
        [TestCase("<=", 9, "StartDate le 2026-01-02")]
        [TestCase("<", 0, "StartDate lt 2026-01-02")]
        public async Task 日付の列と日時の値は日付を0時の日時として比べる(string op, int hour, string expected)
        {
            var args = new Dictionary<string, object?> { ["@p0"] = new DateTime(2026, 1, 2, hour, 0, 0) };

            Assert.That(await Filter($"\"Customer\".\"StartDate\" {op} @p0", args), Is.EqualTo(expected));
        }

        //日付の列と時刻のある日時の比較は、日付が空の行は unknown (PostgreSQL の 3 値の論理)。空でない行は「等しい」が偽
        [TestCase("\"Customer\".\"StartDate\" <> @p0", "StartDate ne null")]
        [TestCase("not (\"Customer\".\"StartDate\" = @p0)", "StartDate ne null")]
        [TestCase("\"Customer\".\"StartDate\" Not In(@p0)", "StartDate ne null")]
        [TestCase("not (\"Customer\".\"StartDate\" <> @p0)", null)]
        [TestCase("\"Customer\".\"StartDate\" = @p0", null)]
        [TestCase("\"Customer\".\"StartDate\" In(@p0)", null)]
        public async Task 日付の列と時刻のある日時の比較は日付が空の行を返さない(string where, string? expected)
        {
            var args = new Dictionary<string, object?> { ["@p0"] = new DateTime(2026, 1, 2, 9, 0, 0) };

            var read = await Translate($"select \"Customer\".\"Name\" as \"Customer_Name\" from \"Customer\" where {where}", args);

            //null = 0 行 (要求を送らない)
            Assert.That(read.IsEmpty, Is.EqualTo(expected == null));
            if (expected != null) Assert.That(read.Filter, Is.EqualTo(expected));
        }

        [Test]
        public async Task 日付の列と時刻のある日時の比較をorとInとほかの条件と組み合わせる()
        {
            var args = new Dictionary<string, object?> { ["@p0"] = new DateTime(2026, 1, 2, 9, 0, 0), ["@p1"] = "x", ["@p2"] = new DateTime(2026, 1, 3) };

            Assert.That(await Filter("\"Customer\".\"StartDate\" <> @p0 and \"Customer\".\"Name\" = @p1", args), Is.EqualTo("(StartDate ne null) and (Name eq 'x')"));
            //or の中: 等しいは偽なので消え、not の中では「空でない」になる
            Assert.That(await Filter("(\"Customer\".\"StartDate\" = @p0) or (\"Customer\".\"Name\" = @p1)", args), Is.EqualTo("Name eq 'x'"));
            Assert.That(await Filter("not ((\"Customer\".\"StartDate\" = @p0) or (\"Customer\".\"Name\" = @p1))", args), Is.EqualTo("(StartDate ne null) and (not (Name eq 'x'))"));
            //In の一部だけが時刻入り
            Assert.That(await Filter("\"Customer\".\"StartDate\" In(@p0, @p2)", args), Is.EqualTo("StartDate eq 2026-01-03"));
            Assert.That(await Filter("\"Customer\".\"StartDate\" Not In(@p0, @p2)", args), Is.EqualTo("(StartDate ne null) and (not (StartDate eq 2026-01-03))"));
        }

        [TestCase("\"Customer_0\".\"StartDate\" <> @p0", true)]
        [TestCase("not (\"Customer_0\".\"StartDate\" = @p0)", true)]
        [TestCase("\"Customer_0\".\"StartDate\" Not In(@p0)", true)]
        [TestCase("not (\"Customer_0\".\"StartDate\" <> @p0)", false)]
        [TestCase("\"Customer_0\".\"StartDate\" = @p0", false)]
        public async Task 結合先の日付の列と時刻のある日時の比較も結合先の日付が空の行を返さない(string where, bool matchesNotNull)
        {
            var sql = "select \"Region\".\"RegionName\" as \"Region_RegionName\" from \"Region\" " +
                      "left join \"Customer\" as \"Customer_0\" on \"Region\".\"RegionCode\"=\"Customer_0\".\"RegionCode\" where " + where;

            var read = await Translate(sql, new() { ["@p0"] = new DateTime(2026, 1, 2, 9, 0, 0) });

            //結合先を読む条件: 日付が空でない行 (= 結合先が無い・日付が空の行は返らない) か、何も読まない
            var inSet = (InSetNode)read.Where!;
            Assert.That((inSet.Column, inSet.Source.Table, inSet.Source.Column), Is.EqualTo(("RegionCode", "Customer", "RegionCode")));
            var filter = ODataTranslator.Fold(inSet.Source.Filter);
            if (matchesNotNull) Assert.That(ODataTranslator.Render(filter, true), Is.EqualTo("(StartDate ne null) and (StartDate ne null)"));
            else Assert.That(filter, Is.EqualTo(new ConstNode(false)));
        }

        [Test]
        public async Task 日時の列と日付の値は0時の日時として比べる()
        {
            Assert.That(await Filter("\"Customer\".\"LastModified\" >= @p0", new() { ["@p0"] = new DateOnly(2026, 1, 2) }),
                Is.EqualTo("LastModified ge 2026-01-02T00:00:00Z"));
        }

        [Test]
        public void 突き合わせの値は列の種類に寄せる()
        {
            Assert.That(ODataTranslator.LiteralFor(FileMakerColumnKind.Date, new DateTime(2026, 1, 2)), Is.EqualTo("2026-01-02"));
            Assert.That(ODataTranslator.LiteralFor(FileMakerColumnKind.Date, new DateTime(2026, 1, 2, 9, 0, 0)), Is.Null);
            Assert.That(ODataTranslator.LiteralFor(FileMakerColumnKind.DateTime, new DateOnly(2026, 1, 2)), Is.EqualTo("2026-01-02T00:00:00Z"));
            //読んだ行の値 (日付の列は DateOnly) と同じ突き合わせの文字になる
            Assert.That(ODataTranslator.KeyText(ODataTranslator.NormalizeFor(FileMakerColumnKind.Date, new DateTime(2026, 1, 2))!),
                Is.EqualTo(ODataTranslator.KeyText(new DateOnly(2026, 1, 2))));
        }

        [Test]
        public async Task 小数秒はあるときだけリテラルに出す()
        {
            Assert.That(await Filter("\"Customer\".\"LastModified\" = @p0", new() { ["@p0"] = new DateTime(2026, 3, 4, 5, 6, 7, 250) }),
                Is.EqualTo("LastModified eq 2026-03-04T05:06:07.25Z"));
            Assert.That(await Filter("\"Customer\".\"LastModified\" = @p0", new() { ["@p0"] = new DateTime(2026, 3, 4, 5, 6, 7).AddTicks(1) }),
                Is.EqualTo("LastModified eq 2026-03-04T05:06:07.0000001Z"));
            Assert.That(await Filter("\"Customer\".\"OpenTime\" >= @p0", new() { ["@p0"] = new TimeOnly(9, 5, 7, 500) }), Is.EqualTo("OpenTime ge 09:05:07.5"));
            //キー・結合の値も同じ書式
            Assert.That(ODataTranslator.KeyText(new DateTime(2026, 3, 4, 5, 6, 7, 1)), Is.EqualTo("2026-03-04T05:06:07.001Z"));
            Assert.That(ODataTranslator.LiteralFor(FileMakerColumnKind.Time, new TimeOnly(1, 2, 3, 40)), Is.EqualTo("01:02:03.04"));
        }

        [TestCase("<")]
        [TestCase("<=")]
        [TestCase(">")]
        [TestCase(">=")]
        [TestCase("=")]
        [TestCase("<>")]
        public async Task 値がnullの比較はSQLと同じく0行(string op)
        {
            var read = await Translate($"select \"Customer\".\"Name\" as \"Customer_Name\" from \"Customer\" where \"Customer\".\"CreditLimit\" {op} @p0", new() { ["@p0"] = null });
            Assert.That(read.IsEmpty, Is.True);
            //not を付けても真にならない (unknown)
            var not = await Translate($"select \"Customer\".\"Name\" as \"Customer_Name\" from \"Customer\" where not (\"Customer\".\"CreditLimit\" {op} @p0)", new() { ["@p0"] = DBNull.Value });
            Assert.That(not.IsEmpty, Is.True);
        }

        [Test]
        public async Task 値がnullの比較を含む条件()
        {
            var args = new Dictionary<string, object?> { ["@p0"] = "A", ["@p1"] = null };
            Assert.That(await Filter("(\"Customer\".\"Name\" = @p0) or (\"Customer\".\"CreditLimit\" < @p1)", args), Is.EqualTo("Name eq 'A'"));
            //not (a and unknown) は a が偽のときだけ真
            Assert.That(await Filter("not ((\"Customer\".\"Name\" = @p0) and (\"Customer\".\"CreditLimit\" < @p1))", args), Is.EqualTo("not (Name eq 'A')"));
            //not (a or unknown) は真にならない
            var empty = await Translate("select \"Customer\".\"Name\" as \"Customer_Name\" from \"Customer\" where not ((\"Customer\".\"Name\" = @p0) or (\"Customer\".\"CreditLimit\" < @p1))", args);
            Assert.That(empty.IsEmpty, Is.True);
            //unknown を含まない not はそのまま
            Assert.That(await Filter("(\"Customer\".\"CreditLimit\" < @p1) or (not ((\"Customer\".\"Name\" = @p0) or (\"Customer\".\"Name\" = @p0)))", args),
                Is.EqualTo("not ((Name eq 'A') or (Name eq 'A'))"));
        }

        [Test]
        public async Task Inのnullの要素は落としNotInにnullがあれば0行()
        {
            var args = new Dictionary<string, object?> { ["@p0"] = "A", ["@p1"] = null, ["@p2"] = "B" };
            Assert.That(await Filter("\"Customer\".\"RegionCode\" In(@p0, @p1, @p2)", args), Is.EqualTo("(RegionCode eq 'A') or (RegionCode eq 'B')"));
            Assert.That(await Filter("\"Customer\".\"RegionCode\" In(@p1, @p0)", args), Is.EqualTo("RegionCode eq 'A'"));

            var allNull = await Translate("select \"Customer\".\"Name\" as \"Customer_Name\" from \"Customer\" where \"Customer\".\"RegionCode\" In(@p1, @p1)", args);
            Assert.That(allNull.IsEmpty, Is.True);
            var notIn = await Translate("select \"Customer\".\"Name\" as \"Customer_Name\" from \"Customer\" where \"Customer\".\"RegionCode\" Not In(@p0, @p1)", args);
            Assert.That(notIn.IsEmpty, Is.True);
            //件数も要求を送らない
            var count = await Translate("select count(*) from \"Customer\" where \"Customer\".\"RegionCode\" Not In(@p0, @p1)", args);
            Assert.That(count.IsEmpty, Is.True);
        }

        [Test]
        public void decimalに入らない数値はFileMakerException()
        {
            Assert.That(() => ODataTranslator.Literal(1e300), Throws.InstanceOf<FileMakerException>().With.Message.Contains("out of the range"));
            Assert.That(() => ODataTranslator.Literal(double.NaN), Throws.InstanceOf<FileMakerException>());
            Assert.That(() => ODataTranslator.KeyText(double.PositiveInfinity), Throws.InstanceOf<FileMakerException>());
            Assert.That(ODataTranslator.KeyText(decimal.MaxValue), Is.EqualTo("79228162514264337593543950335"));
            Assert.That(async () => await Filter("\"Customer\".\"CreditLimit\" > @p0", new() { ["@p0"] = 1e300 }), Throws.InstanceOf<FileMakerException>());
        }

        [Test]
        public void 桁あふれのlimitとoffsetは拒否()
        {
            Assert.That(async () => await Translate("select \"Customer\".\"Name\" as \"Customer_Name\" from \"Customer\" limit 99999999999 offset 0"),
                Throws.InstanceOf<FileMakerException>());
        }

        [Test]
        public async Task 値はクエリ文字列としてURLエンコードする()
        {
            var read = await Translate("select \"Customer\".\"Name\" as \"Customer_Name\" from \"Customer\" where \"Customer\".\"Name\" = @p0", new() { ["@p0"] = "a&b=c #日本" });
            Assert.That(read.ToQuery(), Is.EqualTo("?$select=Name&$filter=Name%20eq%20%27a%26b%3Dc%20%23%E6%97%A5%E6%9C%AC%27"));
        }

        // ---------------------------------------------------------------- 結合先の列の条件と並び

        const string JoinSql = "select \"Customer\".\"Name\" as \"Customer_Name\", \"Region_0\".\"RegionName\" as \"Region_0_RegionName\" from \"Customer\" " +
                               "left join \"Region\" as \"Region_0\" on \"Customer\".\"RegionCode\"=\"Region_0\".\"RegionCode\" ";

        const string JoinSql2 = JoinSql + "left join \"Country\" as \"Country_1\" on \"Region_0\".\"CountryID\"=CAST(\"Country_1\".\"CountryID\" AS VARCHAR(255)) ";

        static string Render(FilterNode node) => ODataTranslator.Render(ODataTranslator.Fold(node), true);

        [Test]
        public async Task 結合先の列の条件は結合先を読んで集めた値との一致になる()
        {
            var read = await Translate(JoinSql + "where (\"Region_0\".\"RegionName\" = @p0)", new() { ["@p0"] = "x" });

            //$filter は実行時に値を集めてから作る
            Assert.That(read.Filter, Is.Null);
            var inSet = (InSetNode)read.Where!;
            Assert.That(inSet.Column, Is.EqualTo("RegionCode"));
            Assert.That((inSet.Source.Table, inSet.Source.Column), Is.EqualTo(("Region", "RegionCode")));
            Assert.That(Render(inSet.Source.Filter), Is.EqualTo("RegionName eq 'x'"));
        }

        [Test]
        public async Task 結合先の列のnotは偽になる行を集める()
        {
            var read = await Translate(JoinSql + "where not (\"Region_0\".\"RegionName\" = @p0)", new() { ["@p0"] = "x" });

            //結合先の行が無い行・値が空の行は unknown (返さない)
            var inSet = (InSetNode)read.Where!;
            Assert.That(Render(inSet.Source.Filter), Is.EqualTo("(RegionName ne null) and (not (RegionName eq 'x'))"));
        }

        [Test]
        public async Task 結合先の列のneは空でない値に限る()
        {
            var read = await Translate(JoinSql + "where \"Region_0\".\"RegionName\" <> @p0", new() { ["@p0"] = "x" });

            Assert.That(Render(((InSetNode)read.Where!).Source.Filter), Is.EqualTo("(RegionName ne null) and (RegionName ne 'x')"));
        }

        [Test]
        public async Task 結合先の列のis_nullは結合先が無い行も含む()
        {
            var isNull = await Translate(JoinSql + "where \"Region_0\".\"RegionName\" is null", new());
            var isNotNull = await Translate(JoinSql + "where \"Region_0\".\"RegionName\" is not null", new());
            var notIsNull = await Translate(JoinSql + "where not (\"Region_0\".\"RegionName\" is null)", new());

            //is null = 「値のある結合先」に一致しない (結合元が空・相手が無い行も入る)
            var not = (NotNode)isNull.Where!;
            Assert.That(Render(((InSetNode)not.Child).Source.Filter), Is.EqualTo("RegionName ne null"));
            Assert.That(Render(((InSetNode)isNotNull.Where!).Source.Filter), Is.EqualTo("RegionName ne null"));
            Assert.That(Render(((InSetNode)notIsNull.Where!).Source.Filter), Is.EqualTo("RegionName ne null"));
        }

        [Test]
        public async Task 二段の結合先の列は結合ごとに値を集める()
        {
            var read = await Translate(JoinSql2 + "where \"Country_1\".\"CountryName\" like @p0 escape @pescape", new() { ["@p0"] = "%日本%", ["@pescape"] = "\\" });

            var region = (InSetNode)read.Where!;
            Assert.That((region.Column, region.Source.Table, region.Source.Column), Is.EqualTo(("RegionCode", "Region", "RegionCode")));
            var country = (InSetNode)ODataTranslator.Fold(region.Source.Filter);
            Assert.That((country.Column, country.Source.Table, country.Source.Column), Is.EqualTo(("CountryID", "Country", "CountryID")));
            Assert.That(Render(country.Source.Filter), Is.EqualTo("contains(CountryName,'日本')"));
        }

        [Test]
        public async Task 結合先の列と主表の列の条件の組み合わせ()
        {
            var read = await Translate(JoinSql + "where (\"Customer\".\"Name\" = @p0) or (\"Region_0\".\"RegionName\" = @p1)", new() { ["@p0"] = "a", ["@p1"] = "x" });

            var or = (OrNode)read.Where!;
            Assert.That(or.Children[0], Is.EqualTo(new TermNode("Name eq 'a'")));
            Assert.That(or.Children[1], Is.InstanceOf<InSetNode>());
        }

        [Test]
        public async Task 結合先の列の値がnullの比較は0行()
        {
            var read = await Translate(JoinSql + "where not (\"Region_0\".\"RegionName\" = @p0)", new() { ["@p0"] = null });

            Assert.That(read.IsEmpty, Is.True);
        }

        [Test]
        public async Task 結合先の列の並びはメモリで並べる計画にする()
        {
            var read = await Translate(JoinSql + "order by \"Region_0\".\"RegionName\" desc, \"Customer\".\"Name\" limit 10 offset 20");

            Assert.That(read.HasJoinedOrder, Is.True);
            Assert.That(read.Order, Is.EqualTo(new[] { new ODataOrder("Region_0", "RegionName", true), new ODataOrder("Customer", "Name", false) }));
            //$orderby は主表の列だけ (メモリで並べるときは使わない)
            Assert.That(read.OrderBy, Is.EqualTo(new[] { "Name", "CustomerID" }));
            Assert.That(read.Joins[0].SelectColumns, Does.Contain("RegionName"));
        }

        // ---------------------------------------------------------------- 一覧をまたぐ条件 (exists)

        const string RegionExists = "exists(select 1\r\nfrom \"Region\" where (\"Region\".\"RegionCode\"=\"Customer\".\"RegionCode\") and (\"Region\".\"RegionName\" = @p0)  )";

        static Task<ODataRead> TranslateWhere(string where, Dictionary<string, object?> args)
            => Translate($"select \"Customer\".\"Name\" as \"Customer_Name\" from \"Customer\" where {where}", args);

        [Test]
        public async Task existsは子の表を読んで集めた値との一致になる()
        {
            var read = await TranslateWhere(RegionExists, new() { ["@p0"] = "x" });

            var inSet = (InSetNode)read.Where!;
            Assert.That((inSet.Column, inSet.Source.Table, inSet.Source.Column), Is.EqualTo(("RegionCode", "Region", "RegionCode")));
            Assert.That(Render(inSet.Source.Filter), Is.EqualTo("RegionName eq 'x'"));
        }

        [Test]
        public async Task not_existsは集めた値に一致しない()
        {
            var read = await TranslateWhere("not " + RegionExists, new() { ["@p0"] = "x" });

            Assert.That(((NotNode)read.Where!).Child, Is.InstanceOf<InSetNode>());
        }

        [Test]
        public async Task 相関だけのexists()
        {
            var read = await TranslateWhere("exists(select 1 from \"Region\" where \"Region\".\"RegionCode\"=\"Customer\".\"RegionCode\")", new());

            var inSet = (InSetNode)read.Where!;
            Assert.That(ODataTranslator.Fold(inSet.Source.Filter), Is.EqualTo(new ConstNode(true)));
        }

        [Test]
        public async Task 入れ子のexistsと子の結合先の列()
        {
            var sql = "exists(select 1 from \"Region\" left join \"Country\" as \"Country_0\" on \"Region\".\"CountryID\"=CAST(\"Country_0\".\"CountryID\" AS VARCHAR(255)) " +
                      "where (\"Region\".\"RegionCode\"=\"Customer\".\"RegionCode\") and (\"Country_0\".\"CountryName\" = @p0))";

            var read = await TranslateWhere(sql, new() { ["@p0"] = "日本" });

            var region = (InSetNode)read.Where!;
            var country = (InSetNode)ODataTranslator.Fold(region.Source.Filter);
            Assert.That((country.Column, country.Source.Table), Is.EqualTo(("CountryID", "Country")));
        }

        [TestCase("exists(select 1 from \"Region\" where \"Region\".\"RegionName\" = @p0)", "without a link")]
        [TestCase("exists(select 1 from \"Region\" where (\"Region\".\"RegionCode\"=\"Customer\".\"RegionCode\") or (\"Region\".\"RegionName\" = @p0))", "inside or / not")]
        [TestCase("exists(select 1 from \"Region\" where \"Region\".\"RegionCode\"<>\"Customer\".\"RegionCode\")", "child column = parent column")]
        [TestCase("exists(select 1 from \"Region\" where (\"Region\".\"RegionCode\"=\"Customer\".\"RegionCode\") and (\"Region\".\"CountryID\"=\"Customer\".\"Name\"))", "more than one link")]
        [TestCase("exists(select \"Region\".\"RegionCode\" from \"Region\" where \"Region\".\"RegionCode\"=\"Customer\".\"RegionCode\")", "exists")]
        [TestCase("exists(select 1 from \"Region\" where (\"Region\".\"RegionCode\"=\"Customer\".\"RegionCode\") and (\"Region\".\"RegionName\"=\"Customer\".\"Name\"))", "more than one link")]
        [TestCase("exists(select 1 from \"Region\" where (\"Region\".\"RegionCode\"=\"Customer\".\"RegionCode\") and (\"Customer\".\"Name\" = @p0))", "outer table")]
        [TestCase("exists(select 1 from \"Region\" where \"Region\".\"RegionCode\"=\"Region\".\"RegionName\")", "Comparing two columns")]
        public void 知らない形のexistsは拒否(string where, string message)
        {
            Assert.That(async () => await TranslateWhere(where, new() { ["@p0"] = "x" }), Throws.InstanceOf<FileMakerException>().With.Message.Contains(message));
        }

        [Test]
        public void 結合先を経由した相関は拒否()
        {
            var sql = JoinSql + "where exists(select 1 from \"Country\" where \"Country\".\"CountryID\"=\"Region_0\".\"CountryID\")";

            Assert.That(async () => await Translate(sql, new()), Throws.InstanceOf<FileMakerException>().With.Message.Contains("joined table"));
        }

        [Test]
        public void 列どうしの比較は拒否()
        {
            Assert.That(async () => await Filter("\"Customer\".\"Name\"=\"Customer\".\"RegionCode\"", new()),
                Throws.InstanceOf<FileMakerException>().With.Message.Contains("Comparing two columns"));
        }

        // ---------------------------------------------------------------- 集計

        static Task<ODataAggregate> Aggregate(string sql, Dictionary<string, object?>? args = null)
            => ODataTranslator.TranslateAggregateAsync(sql, args ?? new(), GetDefinition);

        const string AggregateSql =
            "select \"Customer\".\"RegionCode\" as \"g0\", case when \"Customer\".\"RegionCode\" is null then 1 else 0 end as \"z0\", min(\"Region_0\".\"RegionName\") as \"d0\", " +
            "count(*) as \"m0\", sum(\"Customer\".\"CreditLimit\") as \"m1\", count(distinct \"Customer\".\"Name\") as \"m2\", count(*) as \"n\"\r\n" +
            "from \"Customer\"\r\nleft join \"Region\" as \"Region_0\" on \"Customer\".\"RegionCode\"=\"Region_0\".\"RegionCode\"\r\n" +
            "where \"Customer\".\"CreditLimit\" > @p0\r\ngroup by \"Customer\".\"RegionCode\", case when \"Customer\".\"RegionCode\" is null then 1 else 0 end\r\n" +
            "having sum(\"Customer\".\"CreditLimit\") > 100 and count(*) >= -2\r\norder by \"m1\" desc, \"z0\", \"d0\", \"g0\"\r\nlimit 3 offset 0";

        [Test]
        public async Task 集計のSQLを集計の計画にする()
        {
            Assert.That(ODataTranslator.IsAggregate(AggregateSql), Is.True);
            Assert.That(ODataTranslator.IsAggregate("select count(*) from \"Customer\""), Is.False);
            Assert.That(ODataTranslator.IsAggregate(JoinSql), Is.False);

            var plan = await Aggregate(AggregateSql, new() { ["@p0"] = 5m });

            Assert.That(plan.Items.Select(e => e.Alias), Is.EqualTo(new[] { "g0", "z0", "d0", "m0", "m1", "m2", "n" }));
            Assert.That(plan.Groups, Is.EqualTo(new[] { new AggregateColumn("Customer", "RegionCode") }));
            Assert.That(plan.Measures.Select(e => e.Function), Is.EqualTo(new[] { "min", "count", "sum", "countdistinct" }));
            Assert.That(plan.Having.Select(e => (e.Measure.Function, e.Operator, e.Value)), Is.EqualTo(new[] { ("sum", ">", 100m), ("count", ">=", -2m) }));
            Assert.That(plan.OrderBy, Is.EqualTo(new[] { ("m1", true), ("z0", false), ("d0", false), ("g0", false) }));
            Assert.That((plan.Limit, plan.Offset), Is.EqualTo(((int?)3, 0)));
            Assert.That(Render(plan.Where!), Is.EqualTo("CreditLimit gt 5"));
            Assert.That(plan.Joins[0].SelectColumns, Is.EqualTo(new[] { "RegionCode", "RegionName" }));
        }

        [Test]
        public async Task 集計の要求のapply()
        {
            var plan = await Aggregate(AggregateSql, new() { ["@p0"] = 5m });
            var measures = plan.Measures.Where(e => e.Column?.Alias == "Customer").ToList();

            var apply = ODataExecutor.ApplyText(plan, ODataTranslator.Fold(plan.Where!), new List<string> { "RegionCode" }, measures);

            //件数はキーの列の countdistinct (キーは重ならず空でない)
            Assert.That(apply, Is.EqualTo("filter(CreditLimit gt 5)/groupby((RegionCode),aggregate(CustomerID with countdistinct as clb_n,CreditLimit with sum as clb_m0,Name with countdistinct as clb_m1))"));
            var noGroup = ODataExecutor.ApplyText(plan, null, new List<string>(), new List<AggregateFunctionCall> { new("avg", new AggregateColumn("Customer", "顧客 名")) });
            Assert.That(noGroup, Is.EqualTo("aggregate(CustomerID with countdistinct as clb_n,\"顧客 名\" with average as clb_m0)"));
        }

        [Test]
        public async Task グループの数を数えるSQL()
        {
            var sql = "select count(*) from (select 1 as c_l_b_g from \"Customer\" where \"Customer\".\"CreditLimit\" > @p0 group by \"Customer\".\"RegionCode\", " +
                      "case when \"Customer\".\"RegionCode\" is null then 1 else 0 end having sum(\"Customer\".\"CreditLimit\") > 100) c_l_b_agg";
            Assert.That(ODataTranslator.IsAggregate(sql), Is.True);

            var plan = await Aggregate(sql, new() { ["@p0"] = 5m });

            Assert.That(plan.IsGroupCount, Is.True);
            Assert.That(plan.Groups, Is.EqualTo(new[] { new AggregateColumn("Customer", "RegionCode") }));
            Assert.That(plan.Having.Single().Measure, Is.EqualTo(new AggregateFunctionCall("sum", new AggregateColumn("Customer", "CreditLimit"))));
        }

        [Test]
        public async Task 件数だけと候補の順()
        {
            var count = await Aggregate("select count(*) as \"m0\", count(*) as \"n\" from \"Customer\"");
            Assert.That(count.Groups, Is.Empty);
            Assert.That(count.Measures, Is.EqualTo(new[] { new AggregateFunctionCall("count", null) }));

            var rank = await Aggregate("select \"Customer\".\"RegionCode\" as \"g0\", case \"Customer\".\"RegionCode\" when 'B' then 0 when 'A' then 1 else 2 end as \"r0\", count(*) as \"n\" " +
                                       "from \"Customer\" group by \"Customer\".\"RegionCode\", case \"Customer\".\"RegionCode\" when 'B' then 0 when 'A' then 1 else 2 end order by \"r0\", \"g0\"");
            var r = (AggregateRank)rank.Items[1].Expression;
            Assert.That(r.Codes, Is.EqualTo(new[] { ("B", 0), ("A", 1) }));
            Assert.That(r.Else, Is.EqualTo(2));
        }

        //本体の日付の軸 (SqlParts.DateBucket の PostgreSQL) が書く式
        [TestCase("date_trunc('month', \"Customer\".\"StartDate\")", "StartDate", "month", 0, 0)]
        [TestCase("date_trunc('hour', \"Customer\".\"LastModified\")", "LastModified", "hour", 0, 0)]
        [TestCase("date_trunc('week', (\"Customer\".\"LastModified\" + interval '540 minutes'))", "LastModified", "week", 540, 0)]
        [TestCase("date_trunc('day', (\"Customer\".\"LastModified\" + interval '-300 minutes'))", "LastModified", "day", -300, 0)]
        [TestCase("(date_trunc('quarter', \"Customer\".\"StartDate\"))", "StartDate", "quarter", 0, 0)]
        [TestCase("(date_trunc('year', (\"Customer\".\"StartDate\" - interval '3 months')) + interval '3 months')", "StartDate", "year", 0, 3)]
        [TestCase("(date_trunc('quarter', ((\"Customer\".\"LastModified\" + interval '540 minutes') - interval '1 months')) + interval '1 months')", "LastModified", "quarter", 540, 1)]
        public async Task 日付を期間に丸める軸を読む(string expression, string column, string unit, int shift, int fiscal)
        {
            var sql = $"select {expression} as \"g0\", case when {expression} is null then 1 else 0 end as \"z0\", count(*) as \"m0\", count(*) as \"n\" " +
                      $"from \"Customer\" group by {expression}, case when {expression} is null then 1 else 0 end order by \"z0\", \"g0\"";

            var plan = await Aggregate(sql);

            var expected = new AggregateColumn("Customer", column, new DateBucketSpec(unit, shift, fiscal));
            Assert.That(plan.Groups, Is.EqualTo(new[] { expected }));
            Assert.That(plan.Items[1].Expression, Is.EqualTo(new AggregateNullFlag(expected)));
        }

        //PostgreSQL の date_trunc (と interval の足し引き) で計算した値。fiscal = 年度の開始月 - 1
        [TestCase("2026-03-31", "year", 0, 3, "2025-04-01")]
        [TestCase("2026-04-01", "year", 0, 3, "2026-04-01")]
        [TestCase("2026-03-31", "quarter", 0, 3, "2026-01-01")]
        [TestCase("2026-03-29", "week", 0, 0, "2026-03-23")]
        [TestCase("2026-03-30", "week", 0, 0, "2026-03-30")]
        [TestCase("2026-01-04T23:00:00", "week", 540, 0, "2026-01-05")]
        [TestCase("2026-01-01T03:00:00", "day", -300, 0, "2025-12-31")]
        [TestCase("2026-01-01T03:00:00", "month", -300, 0, "2025-12-01")]
        [TestCase("2026-01-01T03:00:00", "year", -300, 0, "2025-01-01")]
        [TestCase("2026-04-01T02:00:00", "year", -300, 3, "2025-04-01")]
        [TestCase("2026-12-31T20:00:00", "month", 540, 0, "2027-01-01")]
        [TestCase("2026-03-04T05:59:59.9", "hour", 0, 0, "2026-03-04T05:00:00")]
        [TestCase("2026-01-31", "month", 0, 0, "2026-01-01")]
        //月末の日: 月を引いて日が無ければその月の末日 (2026-05-31 - 1 か月 = 2026-04-30)
        [TestCase("2026-05-31", "quarter", 0, 1, "2026-05-01")]
        [TestCase("2026-03-31", "quarter", 0, 1, "2026-02-01")]
        [TestCase("2026-05-31", "year", 0, 3, "2026-04-01")]
        public void 日付の期間の丸めはPostgreSQLのdate_truncと同じ値(string value, string unit, int shift, int fiscal, string expected)
        {
            object input = value.Contains('T') ? DateTime.Parse(value, System.Globalization.CultureInfo.InvariantCulture) : DateOnly.Parse(value, System.Globalization.CultureInfo.InvariantCulture);

            var actual = ODataExecutor.Truncate(input, new DateBucketSpec(unit, shift, fiscal));

            Assert.That(actual, Is.EqualTo(DateTime.Parse(expected, System.Globalization.CultureInfo.InvariantCulture)));
        }

        [Test]
        public void 空の日付は丸めても空()
            => Assert.That(ODataExecutor.Truncate(null, new DateBucketSpec("year", 0, 3)), Is.Null);

        [TestCase("to_char(\"Customer\".\"StartDate\", 'YYYY')")]
        [TestCase("date_trunc('decade', \"Customer\".\"StartDate\")")]
        [TestCase("date_trunc('year', \"Customer\".\"StartDate\")")]
        [TestCase("(date_trunc('month', \"Customer\".\"StartDate\"))")]
        [TestCase("(date_trunc('year', (\"Customer\".\"StartDate\" - interval '3 months')) + interval '2 months')")]
        [TestCase("date_trunc('day', (\"Customer\".\"LastModified\" + interval '9 hours'))")]
        [TestCase("extract(year from \"Customer\".\"StartDate\")")]
        public void 本体の日付の軸の形でない日付の式は拒否(string expression)
        {
            var sql = $"select {expression} as \"g0\", count(*) as \"n\" from \"Customer\" group by {expression}";

            Assert.That(async () => await Aggregate(sql), Throws.InstanceOf<FileMakerException>());
        }

        [Test]
        public void 日付でない列は期間に丸められない()
        {
            const string expression = "date_trunc('month', \"Customer\".\"Name\")";
            var sql = $"select {expression} as \"g0\", count(*) as \"n\" from \"Customer\" group by {expression}";

            Assert.That(async () => await Aggregate(sql), Throws.InstanceOf<FileMakerException>().With.Message.Contains("date or timestamp"));
        }

        [Test]
        public async Task 行を選ぶ定義の突き合わせも日付の丸めの式で読む()
        {
            const string month = "date_trunc('month', \"Customer\".\"StartDate\")";
            var inner = $"select {month} as \"g0\", case when {month} is null then 1 else 0 end as \"z0\", count(*) as \"m0\", count(*) as \"n\" from \"Customer\" " +
                        $"group by {month}, case when {month} is null then 1 else 0 end order by \"m0\" desc limit 2 offset 0";
            var sql = $"select {month} as \"g0\", case when {month} is null then 1 else 0 end as \"z0\", count(*) as \"m0\", count(*) as \"n\" from \"Customer\" " +
                      $"inner join ({inner}) c_l_b_sel on ({month} = c_l_b_sel.\"g0\" or ({month} is null and c_l_b_sel.\"g0\" is null)) " +
                      $"group by {month}, case when {month} is null then 1 else 0 end";

            var plan = await Aggregate(sql);

            var expected = new AggregateColumn("Customer", "StartDate", new DateBucketSpec("month", 0, 0));
            Assert.That(plan.Within!.On, Is.EqualTo(new[] { (expected, "g0") }));
            Assert.That(plan.Within.Plan.Groups, Is.EqualTo(new[] { expected }));
        }

        [TestCase("select \"Customer\".\"RegionCode\" as \"g0\", count(*) as \"n\" from \"Customer\" inner join (select \"Region\".\"RegionCode\" as \"g0\", count(*) as \"n\" from \"Region\" group by \"Region\".\"RegionCode\") c_l_b_sel on 1=1 group by \"Customer\".\"RegionCode\"", "another table")]
        [TestCase("select \"Customer\".\"RegionCode\" as \"g0\", count(*) as \"n\" from \"Customer\" inner join (select \"Customer\".\"RegionCode\" as \"g0\", count(*) as \"n\" from \"Customer\" group by \"Customer\".\"RegionCode\") c_l_b_sel on (\"Customer\".\"Name\" = c_l_b_sel.\"n\" or (\"Customer\".\"Name\" is null and c_l_b_sel.\"n\" is null)) group by \"Customer\".\"RegionCode\"", "")]
        [TestCase("select \"Customer\".\"RegionCode\" as \"g0\", count(*) as \"n\" from \"Customer\"", "")]
        [TestCase("select \"Customer\".\"RegionCode\" as \"g0\", \"Customer\".\"Name\" as \"g1\", count(*) as \"n\" from \"Customer\" group by \"Customer\".\"RegionCode\"", "")]
        [TestCase("select \"Customer\".\"RegionCode\" as \"g0\", count(*) as \"n\" from \"Customer\" group by \"Customer\".\"RegionCode\" having sum(\"Customer\".\"CreditLimit\") > @p0", "")]
        [TestCase("select \"Customer\".\"RegionCode\" as \"g0\", count(*) as \"n\" from \"Customer\" group by \"Customer\".\"RegionCode\" order by \"x\"", "")]
        [TestCase("select stddev(\"Customer\".\"CreditLimit\") as \"m0\", count(*) as \"n\" from \"Customer\"", "")]
        public void 知らない形の集計は拒否(string sql, string message)
        {
            Assert.That(async () => await Aggregate(sql, new() { ["@p0"] = 1m }), Throws.InstanceOf<FileMakerException>().With.Message.Contains(message));
        }

        // ---------------------------------------------------------------- 拒否

        [Test]
        public void セミコロンは拒否()
        {
            Assert.That(async () => await Translate("select \"Customer\".\"Name\" as \"Customer_Name\" from \"Customer\"; delete from \"Customer\""),
                Throws.InstanceOf<FileMakerException>());
        }

        [TestCase("select \"Customer\".\"Name\" as \"Customer_Name\" from \"Customer\" where (\"Customer\".\"Name\"::jsonb ->> 'k') = @p0")]
        [TestCase("select \"Customer\".\"Name\" as \"Customer_Name\" from \"Customer\" where lower(\"Customer\".\"Name\") = @p0")]
        [TestCase("select sum(\"Customer\".\"CreditLimit\") as \"s\" from \"Customer\"")]
        [TestCase("select \"Customer\".\"Name\" as \"Customer_Name\" from \"Customer\" inner join \"Region\" as \"r\" on \"Customer\".\"RegionCode\"=\"r\".\"RegionCode\"")]
        [TestCase("select \"Customer\".\"Name\" as \"Customer_Name\" from \"Customer\" group by \"Customer\".\"Name\"")]
        [TestCase("select 1 from \"Customer\"")]
        [TestCase("update \"Customer\" set \"Name\"=@p0")]
        public void 知らない形は拒否(string sql)
        {
            Assert.That(async () => await Translate(sql, new() { ["@p0"] = "x" }), Throws.InstanceOf<FileMakerException>());
        }

        [Test]
        public void 定義に無い列は例外()
        {
            Assert.That(async () => await Translate("select \"Customer\".\"Nothing\" as \"Customer_Nothing\" from \"Customer\""),
                Throws.InstanceOf<FileMakerException>().With.Message.Contains("has no field 'Nothing'"));
        }

        // ---------------------------------------------------------------- 書き込み

        [Test]
        public void insertの1件()
        {
            var insert = ODataTranslator.ParseInsert("insert into \"Customer\"(\"Name\",\"CreditLimit\") values(@p0,@p1) returning \"CustomerID\"");
            Assert.That(insert.Table, Is.EqualTo("Customer"));
            Assert.That(insert.Columns, Is.EqualTo(new[] { "Name", "CreditLimit" }));
            Assert.That(insert.Rows.Single(), Is.EqualTo(new[] { "@p0", "@p1" }));
            Assert.That(insert.ReturningColumn, Is.EqualTo("CustomerID"));
        }

        [Test]
        public void insertの値なし()
        {
            var insert = ODataTranslator.ParseInsert("insert into \"Customer\" default values returning \"CustomerID\"");
            Assert.That(insert.Columns, Is.Empty);
            Assert.That(insert.Rows.Single(), Is.Empty);
        }

        [Test]
        public void insertの一括()
        {
            var insert = ODataTranslator.ParseInsert("insert into \"Customer\" (\"Name\",\"CreditLimit\") values\r\n(@p0,@p1),\r\n(@p2,@p3)");
            Assert.That(insert.Rows, Is.EqualTo(new[] { new[] { "@p0", "@p1" }, new[] { "@p2", "@p3" } }));
            Assert.That(insert.ReturningColumn, Is.Empty);
        }

        [Test]
        public void insertの複合キーのreturningは拒否()
        {
            Assert.That(() => ODataTranslator.ParseInsert("insert into \"OrderLine\"(\"Product\") values(@p0) returning \"OrderID\"|| '\t' ||\"LineNo\""),
                Throws.InstanceOf<FileMakerException>().With.Message.Contains("composite key"));
        }

        [Test]
        public void updateとキーとほかの条件()
        {
            var update = ODataTranslator.ParseUpdate("update \"Customer\" set \"Name\"=@p0,\"CreditLimit\"=@p1 where \"CustomerID\"=@pid0 and (\"Deleted\"<>@pnot_deleted or \"Deleted\" is null) and \"LastModified\"=@poptimistic_current");
            Assert.That(update.Values, Is.EqualTo(new[] { ("Name", "@p0"), ("CreditLimit", "@p1") }));
            Assert.That(update.KeyColumn, Is.EqualTo("CustomerID"));
            Assert.That(update.KeyParameter, Is.EqualTo("@pid0"));
            Assert.That(update.HasOtherConditions, Is.True);
            Assert.That(update.WhereSql, Does.StartWith("\"CustomerID\" = @pid0 and ("));
        }

        [Test]
        public void deleteはキーだけ()
        {
            var delete = ODataTranslator.ParseDelete("delete from \"Customer\" where \"CustomerID\"=@pid0");
            Assert.That(delete.KeyColumn, Is.EqualTo("CustomerID"));
            Assert.That(delete.HasOtherConditions, Is.False);
        }

        [TestCase("delete from \"Customer\" where \"CustomerID\"=@pid0; delete from \"Customer\"")]
        [TestCase("delete from \"Customer\" where \"CustomerID\" in (@p0)")]
        [TestCase("delete from \"Customer\" where \"CustomerID\"=@pid0 or 1=1")]
        public void 知らない形のdeleteは拒否(string sql)
        {
            Assert.That(() => ODataTranslator.ParseDelete(sql), Throws.InstanceOf<FileMakerException>());
        }
    }
}
