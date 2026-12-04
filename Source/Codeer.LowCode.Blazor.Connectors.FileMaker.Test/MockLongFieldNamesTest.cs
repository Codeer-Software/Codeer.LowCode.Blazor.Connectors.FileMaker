using Codeer.LowCode.Blazor.Connectors.FileMaker.Server;
using Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using FileMaker.Mock;
using System.Globalization;
using System.Text;
using static Codeer.LowCode.Blazor.Connectors.FileMaker.Test.Harness.MockTestUtil;

namespace Codeer.LowCode.Blazor.Connectors.FileMaker.Test
{
    /// <summary>
    /// 日本語の長い列名の列が多い表 ($select が長い) で、値の多い条件・結合先の読み出し・一覧をまたぐ条件が、
    /// URL の上限 (実物 26.0.3 は 8,176 バイトを超えると 414。モックも同じ) を超えずに正しい結果を返すか。
    /// </summary>
    public class MockLongFieldNamesTest
    {
        const int MemberCount = 300;
        const int ColumnCount = 30;

        //列名 1 つは URL で 150 バイトほど ("とても長い日本語の項目名その12" を "..." で囲んで符号化)。30 列で $select は 4,500 バイトほど
        static string MemberColumn(int i) => "とても長い日本語の項目名その" + i.ToString(CultureInfo.InvariantCulture);
        static string DepartmentColumn(int i) => "部署のとても長い日本語の項目名" + i.ToString(CultureInfo.InvariantCulture);
        static string MemberId(int i) => "社員-" + i.ToString("000", CultureInfo.InvariantCulture);
        static string DepartmentCode(int i) => "部署-" + i.ToString("000", CultureInfo.InvariantCulture);

        MockHarness _h = null!;

        [SetUp]
        public async Task SetUp()
        {
            var memberFields = new Dictionary<string, object> { ["社員番号の長い日本語の名前"] = "text", ["所属部署の長い日本語のコード"] = "text" };
            for (var c = 0; c < ColumnCount; c++) memberFields[MemberColumn(c)] = "text";
            var departmentFields = new Dictionary<string, object> { ["部署コードの長い日本語の名前"] = "text", ["部署名"] = "text" };
            for (var c = 0; c < ColumnCount; c++) departmentFields[DepartmentColumn(c)] = "text";

            var mock = MockFileMaker.FromObject(new
            {
                database = "Sales",
                account = new { user = "mock_user", password = "mock-password" },
                tables = new Dictionary<string, object>
                {
                    ["社員 名簿"] = new
                    {
                        key = "社員番号の長い日本語の名前",
                        fields = memberFields,
                        rows = Enumerable.Range(0, MemberCount).Select(i =>
                        {
                            var row = new Dictionary<string, object> { ["社員番号の長い日本語の名前"] = MemberId(i), ["所属部署の長い日本語のコード"] = DepartmentCode(i) };
                            for (var c = 0; c < ColumnCount; c++) row[MemberColumn(c)] = "値 " + i + "-" + c;
                            return row;
                        }).ToArray(),
                    },
                    ["部署 一覧"] = new
                    {
                        key = "部署コードの長い日本語の名前",
                        fields = departmentFields,
                        rows = Enumerable.Range(0, MemberCount).Select(i =>
                        {
                            var row = new Dictionary<string, object> { ["部署コードの長い日本語の名前"] = DepartmentCode(i), ["部署名"] = "部署 " + i };
                            for (var c = 0; c < ColumnCount; c++) row[DepartmentColumn(c)] = "部署の値 " + i + "-" + c;
                            return row;
                        }).ToArray(),
                    },
                    //偶数の社員だけが資格「簿記」を持つ
                    ["資格 一覧"] = new
                    {
                        key = "資格ID",
                        fields = new Dictionary<string, object> { ["資格ID"] = "text", ["保有者の社員番号の長い日本語の名前"] = "text", ["資格名"] = "text" },
                        rows = Enumerable.Range(0, MemberCount).Where(i => i % 2 == 0)
                            .Select(i => new Dictionary<string, object> { ["資格ID"] = "Q-" + i, ["保有者の社員番号の長い日本語の名前"] = MemberId(i), ["資格名"] = "簿記" }).ToArray(),
                    },
                },
            });
            _h = await MockHarness.StartAsync(mock, editDesign: d =>
            {
                var modules = (IEditableModuleDesign)d.Modules;

                var department = new ModuleDesign { Name = "Department", DataSourceName = TestConnections.DataSourceName, DbTable = "部署 一覧" };
                department.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "部署コードの長い日本語の名前", IsManualInput = true });
                department.Fields.Add(new TextFieldDesign { Name = "Name", DbColumn = "部署名" });
                for (var c = 0; c < ColumnCount; c++) department.Fields.Add(new TextFieldDesign { Name = "D" + c, DbColumn = DepartmentColumn(c) });
                modules.Add(department);

                var qualification = new ModuleDesign { Name = "Qualification", DataSourceName = TestConnections.DataSourceName, DbTable = "資格 一覧" };
                qualification.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "資格ID", IsManualInput = true });
                qualification.Fields.Add(new TextFieldDesign { Name = "Owner", DbColumn = "保有者の社員番号の長い日本語の名前" });
                qualification.Fields.Add(new TextFieldDesign { Name = "QualificationName", DbColumn = "資格名" });
                modules.Add(qualification);

                var member = new ModuleDesign { Name = "Member", DataSourceName = TestConnections.DataSourceName, DbTable = "社員 名簿" };
                member.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "社員番号の長い日本語の名前", IsManualInput = true });
                for (var c = 0; c < ColumnCount; c++) member.Fields.Add(new TextFieldDesign { Name = "M" + c, DbColumn = MemberColumn(c) });
                member.Fields.Add(new LinkFieldDesign
                {
                    Name = "Department", DbColumn = "所属部署の長い日本語のコード", SearchCondition = new SearchCondition("Department"), ValueVariable = "Id.Value", DisplayTextVariable = "Name.Value",
                });
                //リンク先の列 (結合先の $select も長くする)
                for (var c = 0; c < ColumnCount; c++) member.Fields.Add(new TextFieldDesign { Name = "Department.D" + c, DbColumn = DepartmentColumn(c) });
                member.Fields.Add(new ListFieldDesign
                {
                    Name = "Qualifications",
                    SearchCondition = new SearchCondition("Qualification")
                    {
                        Condition = MultiMatchCondition.And(new FieldVariableMatchCondition { SearchTargetVariable = "Owner.Value", Comparison = MatchComparison.Equal, Variable = "Id.Value" }),
                    },
                });
                modules.Add(member);
            });
        }

        [TearDown]
        public async Task TearDown() => await _h.DisposeAsync();

        void AssertUrlsFit()
        {
            Assert.That(_h.Mock.Requests.Select(e => Encoding.UTF8.GetByteCount(e.PathAndQuery)), Has.All.LessThanOrEqualTo(MockFileMaker.MaxUrlBytes));
            Assert.That(_h.Mock.Requests, Is.Not.Empty);
        }

        //社員の行が、自分の列と所属部署の列を正しく持っている
        static void AssertMember(ModuleData item)
        {
            var i = int.Parse(Id(item)[3..], CultureInfo.InvariantCulture);
            Assert.That(Field<TextFieldData>(item, "M" + (ColumnCount - 1))!.Value, Is.EqualTo("値 " + i + "-" + (ColumnCount - 1)));
            Assert.That(Field<LinkFieldData>(item, "Department")!.DisplayText, Is.EqualTo("部署 " + i));
            Assert.That(Field<TextFieldData>(item, "Department.D" + (ColumnCount - 1))!.Value, Is.EqualTo("部署の値 " + i + "-" + (ColumnCount - 1)));
        }

        [Test]
        public void 列名を合わせたselectは4000バイトを超える()
        {
            //この表で確かめる前提 ($select だけで上限の半分を超える)
            var select = OData.ToQueryString(new() { ("$select", string.Join(",", Enumerable.Range(0, ColumnCount).Select(c => OData.Name(MemberColumn(c))))) });
            Assert.That(select.Length, Is.GreaterThan(4000));
        }

        [Test]
        public async Task 列が多く長い表で値の多いInは414にならず正しい行を返す()
        {
            //250 個の値 (偶数の社員と、無い値)。値だけで URL の 10,000 バイトを超え、$select と合わせると 1 回に入らない
            var values = Enumerable.Range(0, 250).Select(i => i % 2 == 0 ? MemberId(i) : "無い-" + i).ToList();
            var search = new SearchCondition("Member") { Condition = Match("Id.Value", MatchComparison.In, MultiTypeValue.Create(values)), LimitCount = 20 };

            var result = await _h.IO.GetListAsync(search, 1);

            var expected = Enumerable.Range(0, 250).Where(i => i % 2 == 0).Select(MemberId).OrderByDescending(e => e, StringComparer.Ordinal).ToList();
            Assert.That(result.TotalCount, Is.EqualTo(expected.Count));
            Assert.That(result.Items.Select(Id), Is.EqualTo(expected.Skip(20).Take(20)));
            foreach (var item in result.Items) AssertMember(item);
            AssertUrlsFit();
        }

        [Test]
        public async Task 列が多く長い表で値の多いNotInは414にならず正しい行を返す()
        {
            var values = Enumerable.Range(0, 250).Select(MemberId).ToList();
            var search = new SearchCondition("Member") { Condition = Match("Id.Value", MatchComparison.NotIn, MultiTypeValue.Create(values)) };

            var result = await _h.IO.GetListAsync(search, 0);

            Assert.That(result.Items.Select(Id), Is.EquivalentTo(Enumerable.Range(250, MemberCount - 250).Select(MemberId)));
            AssertUrlsFit();
        }

        [Test]
        public async Task 列が多く長い結合先の読み出しは414にならず全部の行に結合する()
        {
            //300 人の所属部署 (300 部署) を読む。部署のキーと 30 の長い列で、1 回には入らない
            var result = await _h.IO.GetListAsync(new SearchCondition("Member"), 0);

            Assert.That(result.Items, Has.Count.EqualTo(MemberCount));
            foreach (var item in result.Items) AssertMember(item);
            Assert.That(_h.ListRequests("部署 一覧"), Has.Count.GreaterThan(1));
            AssertUrlsFit();
        }

        [Test]
        public async Task 列が多く長い表で一覧をまたぐ条件は414にならず正しい行を返す()
        {
            //資格「簿記」を持つ社員 (150 人)。集めた社員番号で、列の多い社員の表を絞る
            var exists = Match("Qualifications.QualificationName.Value", MatchComparison.Equal, new StringValue { Value = "簿記" });
            var notExists = MultiMatchCondition.And(exists);
            ((MultiMatchCondition)notExists).IsNot = true;

            var ids = (await _h.IO.GetListAsync(new SearchCondition("Member") { Condition = exists }, 0)).Items;
            var notIds = (await _h.IO.GetListAsync(new SearchCondition("Member") { Condition = notExists }, 0)).Items;

            Assert.That(ids.Select(Id), Is.EquivalentTo(Enumerable.Range(0, MemberCount).Where(i => i % 2 == 0).Select(MemberId)));
            Assert.That(notIds.Select(Id), Is.EquivalentTo(Enumerable.Range(0, MemberCount).Where(i => i % 2 != 0).Select(MemberId)));
            foreach (var item in ids.Concat(notIds)) AssertMember(item);
            AssertUrlsFit();
        }
    }
}
