using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    public class FileMakerTableDefinitionTest
    {
        static List<FileMakerTableDefinition> Parse() => FileMakerTableDefinition.ParseEdmx(TestMetadata.Edmx);

        static string Edmx(string types, string sets, string extra = "") => $"""
            <?xml version="1.0" encoding="utf-8"?>
            <edmx:Edmx Version="4.0" xmlns:edmx="http://docs.oasis-open.org/odata/ns/edmx">
              <edmx:DataServices>
                <Schema Namespace="Ns" Alias="A" xmlns="http://docs.oasis-open.org/odata/ns/edm">
                  {types}
                  <EntityContainer Name="C">{sets}</EntityContainer>
                  {extra}
                </Schema>
              </edmx:DataServices>
            </edmx:Edmx>
            """;

        [Test]
        public void 主キーのある表()
        {
            var customer = Parse().Single(e => e.Name == "Customer");
            Assert.That(customer.KeyColumns, Is.EqualTo(new[] { "CustomerID" }));
            Assert.That(customer.IsWritable, Is.True);
            Assert.That(customer.Columns.Select(e => e.Name), Is.EqualTo(new[]
            {
                "CustomerID", "Name", "CreditLimit", "IsActive", "StartDate", "OpenTime", "LastModified", "RegionCode", "Deleted", "Total", "Photo", "ROWID", "ROWMODID", "顧客 名",
            }));
        }

        [Test]
        public void 主キーの無い表はROWIDを足す()
        {
            var log = Parse().Single(e => e.Name == "Log");
            Assert.That(log.KeyColumns, Is.EqualTo(new[] { "ROWID" }));
            Assert.That(log.Columns[0].Name, Is.EqualTo("ROWID"));
            Assert.That(log.Columns[0].Kind, Is.EqualTo(FileMakerColumnKind.Number));
            Assert.That(log.Columns[0].IsReadOnly, Is.True);
            Assert.That(log.IsWritable, Is.True);
            //ROWID が主キーなので行は 表(n)
            Assert.That((log.RowIdByName, log.KeyLiteral(5m)), Is.EqualTo((false, "5")));
        }

        [Test]
        public void 主キーの列を列にできなければROWID()
        {
            var tables = FileMakerTableDefinition.ParseEdmx(Edmx("""
                <EntityType Name="T"><Key><PropertyRef Name="K" /></Key><Property Name="K" Type="Edm.Binary" /><Property Name="ROWID" Type="Edm.Decimal" /></EntityType>
                """, """<EntitySet Name="T" EntityType="Ns.T" />"""));
            Assert.That(tables.Single().KeyColumns, Is.EqualTo(new[] { "ROWID" }));
            Assert.That(tables.Single().Columns.Count(e => e.Name == "ROWID"), Is.EqualTo(1));
            //FileMaker の主キー (K) があるので、行は 表(ROWID=n) で指す
            Assert.That((tables.Single().RowIdByName, tables.Single().KeyLiteral("7")), Is.EqualTo((true, "ROWID=7")));
        }

        [Test]
        public void 主キーとしてROWIDを書いた表は表nで指す()
        {
            var tables = FileMakerTableDefinition.ParseEdmx(Edmx("""
                <EntityType Name="T"><Key><PropertyRef Name="ROWID" /></Key><Property Name="Memo" Type="Edm.String" /></EntityType>
                """, """<EntitySet Name="T" EntityType="Ns.T" />"""));
            Assert.That((tables.Single().KeyColumns.Single(), tables.Single().RowIdByName), Is.EqualTo(("ROWID", false)));
        }

        [Test]
        public void 複合キーの表は読むだけ()
        {
            var line = Parse().Single(e => e.Name == "OrderLine");
            Assert.That(line.KeyColumns, Is.EqualTo(new[] { "OrderID", "LineNo" }));
            Assert.That(line.IsWritable, Is.False);
        }

        [TestCase("Edm.String", "String")]
        [TestCase("Edm.Decimal", "Number")]
        [TestCase("Edm.Double", "Number")]
        [TestCase("Edm.Int32", "Number")]
        [TestCase("Edm.Int64", "Number")]
        [TestCase("Edm.Date", "Date")]
        [TestCase("Edm.TimeOfDay", "Time")]
        [TestCase("Edm.DateTimeOffset", "DateTime")]
        [TestCase("Edm.Guid", "String")]
        [TestCase("Edm.Unknown", "String")]
        [TestCase("Edm.Binary", "Container")]
        [TestCase("Edm.Stream", "Container")]
        public void 型の対応(string edmType, string kind)
            => Assert.That(FileMakerTableDefinition.GetKind(edmType), Is.EqualTo(Enum.Parse<FileMakerColumnKind>(kind)));

        [TestCase("Collection(Edm.String)")]
        public void 列にしない型(string edmType)
            => Assert.That(FileMakerTableDefinition.GetKind(edmType), Is.Null);

        [Test]
        public void 本体に見せる列の型()
        {
            var table = Parse().Single(e => e.Name == "Customer").ToTableDefinition();
            string Raw(string name) => table.Columns.Single(e => e.Name == name).RawDbTypeName;
            string Net(string name) => table.Columns.Single(e => e.Name == name).NetTypeFullName;
            Assert.That((Raw("Name"), Net("Name")), Is.EqualTo(("varchar", typeof(string).FullName)));
            Assert.That((Raw("CreditLimit"), Net("CreditLimit")), Is.EqualTo(("numeric", typeof(decimal).FullName)));
            Assert.That((Raw("StartDate"), Net("StartDate")), Is.EqualTo(("date", typeof(DateOnly).FullName)));
            Assert.That((Raw("OpenTime"), Net("OpenTime")), Is.EqualTo(("time", typeof(TimeOnly).FullName)));
            Assert.That((Raw("LastModified"), Net("LastModified")), Is.EqualTo(("timestamp", typeof(DateTime).FullName)));
            Assert.That(table.Columns.All(e => e.IsNullable), Is.True);
        }

        [Test]
        public void 読み取り専用の列()
        {
            var customer = Parse().Single(e => e.Name == "Customer");
            Assert.That(customer.Columns.Where(e => e.IsReadOnly).Select(e => e.Name), Is.EqualTo(new[] { "Total", "ROWID", "ROWMODID" }));
        }

        //判定する注釈は名前の一致だけ (実物の $metadata の名前。似た名前を広く拾わない)
        [TestCase("Org.OData.Core.V1.Computed", true, true)]
        [TestCase("com.filemaker.odata.Calculation", true, true)]
        [TestCase("com.filemaker.odata.Summary", true, true)]
        [TestCase("com.filemaker.odata.Global", true, true)]
        [TestCase("com.filemaker.odata.Calculation", false, false)]
        [TestCase("com.filemaker.odata.Global", false, false)]
        [TestCase("Org.OData.Core.V1.Computed", false, false)]
        [TestCase("Core.Computed", true, false)]
        [TestCase("FMCalculation", true, false)]
        [TestCase("Org.OData.Core.V1.Description", true, false)]
        //自動入力の列は書ける
        [TestCase("com.filemaker.odata.AutoGenerated", true, false)]
        [TestCase("com.filemaker.odata.VersionID", true, false)]
        public void 読み取り専用の判定(string term, bool value, bool expected)
            => Assert.That(FileMakerTableDefinition.IsReadOnly("X", new[] { new EdmAnnotation(term, value) }), Is.EqualTo(expected));

        [TestCase("Org.OData.Core.V1.Permission/Read", true)]
        [TestCase(" Org.OData.Core.V1.Permission/Read ", true)]
        [TestCase("Org.OData.Core.V1.Permission/ReadWrite", false)]
        [TestCase("Org.OData.Core.V1.Permission/Read Org.OData.Core.V1.Permission/Write", false)]
        [TestCase("Org.OData.Core.V1.Permission/Write", false)]
        [TestCase("", false)]
        public void Permissionsは読むだけのとき読み取り専用(string enumMember, bool expected)
            => Assert.That(FileMakerTableDefinition.IsReadOnly("X", new[] { new EdmAnnotation("Org.OData.Core.V1.Permissions", null, new[] { enumMember }) }), Is.EqualTo(expected));

        [Test]
        public void ROWIDとROWMODIDは注釈なしでも読み取り専用()
        {
            Assert.That(FileMakerTableDefinition.IsReadOnly("ROWID", Array.Empty<EdmAnnotation>()), Is.True);
            Assert.That(FileMakerTableDefinition.IsReadOnly("ROWMODID", Array.Empty<EdmAnnotation>()), Is.True);
            Assert.That(FileMakerTableDefinition.IsReadOnly("rowid", Array.Empty<EdmAnnotation>()), Is.False);
        }

        [Test]
        public void 注釈の書き方の違い()
        {
            var tables = FileMakerTableDefinition.ParseEdmx(Edmx("""
                <EntityType Name="T">
                  <Key><PropertyRef Name="K" /></Key>
                  <Property Name="K" Type="Edm.String" />
                  <Property Name="Element" Type="Edm.String"><Annotation Term="Org.OData.Core.V1.Computed"><Bool>true</Bool></Annotation></Property>
                  <Property Name="NoValue" Type="Edm.String"><Annotation Term="Org.OData.Core.V1.Computed" /></Property>
                  <Property Name="False" Type="Edm.String"><Annotation Term="Org.OData.Core.V1.Computed" Bool="false" /></Property>
                  <Property Name="External" Type="Edm.String" />
                  <Property Name="AliasExternal" Type="Edm.String" />
                </EntityType>
                """, """<EntitySet Name="T" EntityType="A.T" />""", """
                <Annotations Target="Ns.T/External"><Annotation Term="com.filemaker.odata.Summary" Bool="true" /></Annotations>
                """));
            var t = tables.Single();
            Assert.That(t.Columns.Where(e => e.IsReadOnly).Select(e => e.Name), Is.EqualTo(new[] { "Element", "NoValue", "External" }));
        }

        [Test]
        public void Permissionsの注釈は属性の形と子要素の形の両方を読む()
        {
            var tables = FileMakerTableDefinition.ParseEdmx(Edmx("""
                <EntityType Name="T">
                  <Key><PropertyRef Name="K" /></Key>
                  <Property Name="K" Type="Edm.String" />
                  <Property Name="Child" Type="Edm.String">
                    <Annotation Term="Org.OData.Core.V1.Permissions"><EnumMember>Org.OData.Core.V1.Permission/Read</EnumMember></Annotation>
                  </Property>
                  <Property Name="Attribute" Type="Edm.String"><Annotation Term="Org.OData.Core.V1.Permissions" EnumMember="Org.OData.Core.V1.Permission/Read" /></Property>
                  <Property Name="ReadWrite" Type="Edm.String"><Annotation Term="Org.OData.Core.V1.Permissions" EnumMember="Org.OData.Core.V1.Permission/ReadWrite" /></Property>
                  <Property Name="External" Type="Edm.String" />
                </EntityType>
                """, """<EntitySet Name="T" EntityType="Ns.T" />""", """
                <Annotations Target="Ns.T/External"><Annotation Term="Org.OData.Core.V1.Permissions"><EnumMember>Org.OData.Core.V1.Permission/Read</EnumMember></Annotation></Annotations>
                """));
            Assert.That(tables.Single().Columns.Where(e => e.IsReadOnly).Select(e => e.Name), Is.EqualTo(new[] { "Child", "Attribute", "External" }));
        }

        // ---------------------------------------------------------------- 実物の形 (FileMaker の $metadata を真似た自作の XML)

        //実物 (OData Engine 22.x) の形: 型の名前空間は com.filemaker.odata.<ファイル>.fmp12、型名は表名に _ を付けたもの (表名と一致しない)、
        //主キーの無い型は Key を書かない、ROWID / ROWMODID は Property に並ばない、計算・集計・グローバルは注釈と Permissions (Read)
        const string FileMakerShaped = """
            <?xml version="1.0" encoding="utf-8"?>
            <edmx:Edmx Version="4.01" xmlns:edmx="http://docs.oasis-open.org/odata/ns/edmx">
              <edmx:DataServices>
                <Schema Namespace="com.filemaker.odata.Sample.fmp12" xmlns="http://docs.oasis-open.org/odata/ns/edm">
                  <Annotation Term="ServerVersion" String="OData Engine 22.0.2" />
                  <EntityType Name="Items_">
                    <Annotation Term="com.filemaker.odata.TableID" String="FMTID:1065089" />
                    <Key><PropertyRef Name="ItemID" /></Key>
                    <Property Name="ItemID" Type="Edm.String">
                      <Annotation Term="com.filemaker.odata.FieldID" String="FMFID:1" />
                      <Annotation Term="com.filemaker.odata.AutoGenerated" Bool="true" />
                    </Property>
                    <Property Name="Item Name" Type="Edm.String">
                      <Annotation Term="com.filemaker.odata.FieldID" String="FMFID:2" />
                    </Property>
                    <Property Name="Price" Type="Edm.Decimal" />
                    <Property Name="WithTax" Type="Edm.Decimal">
                      <Annotation Term="com.filemaker.odata.Calculation" Bool="true" />
                      <Annotation Term="Org.OData.Core.V1.Permissions">
                        <EnumMember>Org.OData.Core.V1.Permission/Read</EnumMember>
                      </Annotation>
                    </Property>
                    <Property Name="Total" Type="Edm.Decimal">
                      <Annotation Term="com.filemaker.odata.Summary" Bool="true" />
                      <Annotation Term="Org.OData.Core.V1.Permissions">
                        <EnumMember>Org.OData.Core.V1.Permission/Read</EnumMember>
                      </Annotation>
                    </Property>
                    <Property Name="SearchWord" Type="Edm.String">
                      <Annotation Term="com.filemaker.odata.Global" Bool="true" />
                    </Property>
                    <Property Name="Modified" Type="Edm.DateTimeOffset">
                      <Annotation Term="com.filemaker.odata.VersionID" Bool="true" />
                    </Property>
                    <Property Name="Photo" Type="Edm.Binary" />
                    <Annotation Term="com.filemaker.odata.BestRowID" String="ROWID" />
                    <Annotation Term="com.filemaker.odata.RowVersion" String="ROWMODID" />
                  </EntityType>
                  <EntityType Name="Purchase Orders_">
                    <Annotation Term="com.filemaker.odata.TableID" String="FMTID:1065090" />
                    <Property Name="Memo" Type="Edm.String" />
                    <Property Name="Amount" Type="Edm.Decimal" />
                    <Annotation Term="com.filemaker.odata.BestRowID" String="ROWID" />
                    <Annotation Term="com.filemaker.odata.RowVersion" String="ROWMODID" />
                  </EntityType>
                  <EntityContainer Name="Sample.fmp12">
                    <EntitySet Name="Items" EntityType="com.filemaker.odata.Sample.fmp12.Items_">
                      <Annotation Term="Org.OData.Core.V1.ResourcePath" String="Items" />
                    </EntitySet>
                    <EntitySet Name="Purchase Orders" EntityType="com.filemaker.odata.Sample.fmp12.Purchase Orders_">
                      <Annotation Term="Org.OData.Core.V1.ResourcePath" String="Purchase Orders" />
                    </EntitySet>
                    <EntitySet Name="Items_" EntityType="com.filemaker.odata.Sample.fmp12.Purchase Orders_" />
                  </EntityContainer>
                </Schema>
              </edmx:DataServices>
            </edmx:Edmx>
            """;

        [Test]
        public void 表の型はEntityType属性でたどる()
        {
            var tables = FileMakerTableDefinition.ParseEdmx(FileMakerShaped);
            Assert.That(tables.Select(e => e.Name), Is.EqualTo(new[] { "Items", "Purchase Orders", "Items_" }));
            Assert.That(tables[0].Columns.Select(e => e.Name), Is.EqualTo(new[] { "ItemID", "Item Name", "Price", "WithTax", "Total", "SearchWord", "Modified", "Photo" }));
            //型と同じ名前の表があっても、名前ではなく EntityType 属性の型を使う
            Assert.That(tables[2].Columns.Select(e => e.Name), Is.EqualTo(new[] { "ROWID", "Memo", "Amount" }));
        }

        [Test]
        public void 型の名前を名前空間なしで書いた表は外す()
        {
            var tables = FileMakerTableDefinition.ParseEdmx(Edmx("""
                <EntityType Name="T"><Key><PropertyRef Name="K" /></Key><Property Name="K" Type="Edm.String" /></EntityType>
                """, """<EntitySet Name="T" EntityType="T" /><EntitySet Name="U" EntityType="Ns.T" />"""));
            Assert.That(tables.Select(e => e.Name), Is.EqualTo(new[] { "U" }));
        }

        [Test]
        public void Keyのある表はBestRowIDで上書きしない()
        {
            var items = FileMakerTableDefinition.ParseEdmx(FileMakerShaped)[0];
            Assert.That(items.KeyColumns, Is.EqualTo(new[] { "ItemID" }));
            Assert.That(items.FindColumn("ROWID"), Is.Null);
            Assert.That(items.IsWritable, Is.True);
        }

        [Test]
        public void Keyの無い表はROWIDの列を足してキーにする()
        {
            var orders = FileMakerTableDefinition.ParseEdmx(FileMakerShaped)[1];
            Assert.That(orders.KeyColumns, Is.EqualTo(new[] { "ROWID" }));
            Assert.That(orders.Columns.Select(e => (e.Name, e.Kind, e.IsReadOnly)), Is.EqualTo(new[]
            {
                ("ROWID", FileMakerColumnKind.Number, true), ("Memo", FileMakerColumnKind.String, false), ("Amount", FileMakerColumnKind.Number, false),
            }));
            Assert.That(orders.IsWritable, Is.True);
        }

        [Test]
        public void 実物の形の注釈で読み取り専用を決める()
        {
            var items = FileMakerTableDefinition.ParseEdmx(FileMakerShaped)[0];
            //計算・集計・グローバルは読み取り専用。自動入力 (AutoGenerated)・更新日時 (VersionID) は書ける
            Assert.That(items.Columns.Where(e => e.IsReadOnly).Select(e => e.Name), Is.EqualTo(new[] { "WithTax", "Total", "SearchWord" }));
        }

        [Test]
        public void SQLに書けない名前の表と列は外す()
        {
            var tables = FileMakerTableDefinition.ParseEdmx(Edmx("""
                <EntityType Name="T">
                  <Key><PropertyRef Name="K" /></Key>
                  <Property Name="K" Type="Edm.String" />
                  <Property Name="a&quot;b" Type="Edm.String" />
                  <Property Name="a.b" Type="Edm.String" />
                  <Property Name="K" Type="Edm.String" />
                </EntityType>
                """, """
                <EntitySet Name="T" EntityType="Ns.T" />
                <EntitySet Name="T.x" EntityType="Ns.T" />
                <EntitySet Name="T&quot;x" EntityType="Ns.T" />
                <EntitySet Name="Missing" EntityType="Ns.Missing" />
                """));
            Assert.That(tables.Select(e => e.Name), Is.EqualTo(new[] { "T" }));
            //列名の . は使える (本体は列を "表"."列" と書く)
            Assert.That(tables[0].Columns.Select(e => e.Name), Is.EqualTo(new[] { "K", "a.b" }));
        }

        [Test]
        public void XMLでなければエラー()
            => Assert.Throws<FileMakerException>(() => FileMakerTableDefinition.ParseEdmx("not xml"));
    }
}
